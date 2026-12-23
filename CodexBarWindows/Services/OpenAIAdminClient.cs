using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace CodexBarWindows.Services;

internal sealed record OpenAICostSummary(decimal TotalCost, decimal TodayCost, string Currency);

internal sealed record OpenAIUsageSummary(long InputTokens, long OutputTokens, long Requests)
{
    public long TotalTokens => InputTokens + OutputTokens;
}

/// <summary>OpenAI の Admin API（額とトークン）を取りに行く部品。OpenAIUsageProvider とロボットの提供元が共有する。</summary>
internal static class OpenAIAdminClient
{
    /// <summary>環境変数 OPENAI_ADMIN_KEY が先、無ければ設定の openai.apiKey。どちらも無ければ Key は null。</summary>
    public static (string? Key, bool FromEnvironment) ResolveAdminKey(ProviderConfig? openAiProvider)
    {
        var key = FirstNonEmpty(Environment.GetEnvironmentVariable("OPENAI_ADMIN_KEY"));
        if (!string.IsNullOrWhiteSpace(key))
        {
            return (key, true);
        }

        key = FirstNonEmpty(openAiProvider?.ApiKey);
        return (string.IsNullOrWhiteSpace(key) ? null : key, false);
    }

    /// <summary>環境変数 OPENAI_PROJECT_ID が先、無ければ設定の openai.workspaceID。</summary>
    public static string? ResolveProjectId(ProviderConfig? openAiProvider)
    {
        return FirstNonEmpty(
            Environment.GetEnvironmentVariable("OPENAI_PROJECT_ID"),
            openAiProvider?.WorkspaceID);
    }

    public static async Task<OpenAICostSummary> FetchCostsAsync(
        HttpClient http,
        string adminKey,
        string? projectId,
        DateTimeOffset startTime,
        DateTimeOffset now,
        CancellationToken ct)
    {
        using var document = await GetJsonAsync(
            http,
            BuildAdminUri("/v1/organization/costs", startTime, projectId, "line_item"),
            adminKey,
            ct);

        return ParseCostSummary(document.RootElement, now);
    }

    public static async Task<OpenAIUsageSummary> FetchUsageAsync(
        HttpClient http,
        string adminKey,
        string? projectId,
        DateTimeOffset startTime,
        CancellationToken ct)
    {
        using var document = await GetJsonAsync(
            http,
            BuildAdminUri("/v1/organization/usage/completions", startTime, projectId, "model"),
            adminKey,
            ct);

        return ParseUsageSummary(document.RootElement);
    }

    private static async Task<JsonDocument> GetJsonAsync(
        HttpClient http,
        Uri uri,
        string adminKey,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    private static Uri BuildAdminUri(
        string path,
        DateTimeOffset startTime,
        string? projectId,
        string groupBy)
    {
        var builder = new UriBuilder("https", "api.openai.com")
        {
            Path = path
        };

        var query = new List<string>
        {
            $"start_time={startTime.ToUnixTimeSeconds()}",
            "bucket_width=1d",
            "limit=31",
            $"group_by={Uri.EscapeDataString(groupBy)}"
        };

        if (!string.IsNullOrWhiteSpace(projectId))
        {
            query.Add($"project_ids={Uri.EscapeDataString(projectId)}");
        }

        builder.Query = string.Join("&", query);
        return builder.Uri;
    }

    private static OpenAICostSummary ParseCostSummary(JsonElement root, DateTimeOffset now)
    {
        var total = 0m;
        var today = 0m;
        var currency = "USD";
        // 「今日」は now を UTC にした日付の 0 時から
        var todayStart = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).ToUnixTimeSeconds();

        foreach (var bucket in GetDataBuckets(root))
        {
            var isToday = TryGetInt64(bucket, "start_time", out var startTime) && startTime >= todayStart;
            if (!bucket.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var result in results.EnumerateArray())
            {
                if (!result.TryGetProperty("amount", out var amount) || amount.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (amount.TryGetProperty("currency", out var currencyElement)
                    && currencyElement.ValueKind == JsonValueKind.String)
                {
                    currency = currencyElement.GetString() ?? currency;
                }

                if (TryGetDecimal(amount, "value", out var value))
                {
                    total += value;
                    if (isToday)
                    {
                        today += value;
                    }
                }
            }
        }

        return new OpenAICostSummary(total, today, currency);
    }

    private static OpenAIUsageSummary ParseUsageSummary(JsonElement root)
    {
        long inputTokens = 0;
        long outputTokens = 0;
        long requests = 0;

        foreach (var bucket in GetDataBuckets(root))
        {
            if (!bucket.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var result in results.EnumerateArray())
            {
                inputTokens += GetInt64OrZero(result, "input_tokens");
                outputTokens += GetInt64OrZero(result, "output_tokens");
                requests += GetInt64OrZero(result, "num_model_requests");
            }
        }

        return new OpenAIUsageSummary(inputTokens, outputTokens, requests);
    }

    private static IEnumerable<JsonElement> GetDataBuckets(JsonElement root)
    {
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var bucket in data.EnumerateArray())
        {
            yield return bucket;
        }
    }

    private static long GetInt64OrZero(JsonElement element, string propertyName)
    {
        return TryGetInt64(element, propertyName, out var value) ? value : 0;
    }

    private static bool TryGetInt64(JsonElement element, string propertyName, out long value)
    {
        value = 0;
        if (!element.TryGetProperty(propertyName, out var property))
        {
            return false;
        }

        return property.ValueKind switch
        {
            JsonValueKind.Number => property.TryGetInt64(out value),
            JsonValueKind.String => long.TryParse(property.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value),
            _ => false
        };
    }

    private static bool TryGetDecimal(JsonElement element, string propertyName, out decimal value)
    {
        value = 0;
        if (!element.TryGetProperty(propertyName, out var property))
        {
            return false;
        }

        return property.ValueKind switch
        {
            JsonValueKind.Number => property.TryGetDecimal(out value),
            JsonValueKind.String => decimal.TryParse(property.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out value),
            _ => false
        };
    }

    internal static string? FirstNonEmpty(params string?[] values)
    {
        return values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();
    }
}
