using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CodexBarWindows.Services;

internal sealed record GcpBillingSettings(string KeyFilePath, string Table);

internal sealed record GcpCostSummary(decimal MonthCost, decimal TodayCost, string Currency);

/// <summary>
/// Google Cloud の請求の書き出し（BigQuery）から、Gemini の今月の額を読む部品。
/// サービスアカウントの鍵のファイルで署名した JWT をトークンに替え、BigQuery へ問い合わせる。
/// </summary>
internal static class GcpBillingClient
{
    public const string KeyFileEnv = "AIUSAGETRAY_GCP_KEY_FILE";
    public const string TableEnv = "AIUSAGETRAY_GCP_BILLING_TABLE";
    public const string TokenUri = "https://oauth2.googleapis.com/token";
    public const string Scope = "https://www.googleapis.com/auth/bigquery";

    private const string QueryTemplate =
        "SELECT IFNULL(SUM(cost), 0) AS month_cost, IFNULL(SUM(IF(usage_start_time >= @today, cost, 0)), 0) AS today_cost, ANY_VALUE(currency) AS currency FROM `{TABLE}` WHERE usage_start_time >= @month AND (LOWER(service.description) LIKE '%gemini%' OR LOWER(service.description) LIKE '%generative language%')";

    /// <summary>鍵のファイルと表は、環境変数が先、無ければ設定（id "robot"）。どちらかが空なら null。</summary>
    public static GcpBillingSettings? ResolveSettings(ProviderConfig? robotConfig)
    {
        var keyFile = OpenAIAdminClient.FirstNonEmpty(Environment.GetEnvironmentVariable(KeyFileEnv), robotConfig?.KeyFile);
        var table = OpenAIAdminClient.FirstNonEmpty(Environment.GetEnvironmentVariable(TableEnv), robotConfig?.BillingTable);
        return keyFile is null || table is null ? null : new GcpBillingSettings(keyFile, table);
    }

    /// <summary>「プロジェクト.データセット.表」の 3 つ。半角の英数字・_・- だけ。</summary>
    public static bool IsValidTable(string? table)
    {
        if (string.IsNullOrEmpty(table))
        {
            return false;
        }

        var parts = table.Split('.');
        return parts.Length == 3 && parts.All(p => p.Length > 0 && p.All(IsTableChar));
    }

    public static async Task<GcpCostSummary> FetchMonthCostAsync(
        HttpClient http,
        GcpBillingSettings settings,
        DateTimeOffset monthStart,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!IsValidTable(settings.Table))
        {
            throw new InvalidOperationException("表の名前の形が違います");
        }

        if (!File.Exists(settings.KeyFilePath))
        {
            throw new InvalidOperationException("鍵のファイルが見つかりません");
        }

        var assertion = BuildAssertion(settings.KeyFilePath, now);
        var accessToken = await FetchAccessTokenAsync(http, assertion, cancellationToken);

        var utcNow = now.UtcDateTime;
        var queryBody = JsonSerializer.Serialize(new
        {
            query = QueryTemplate.Replace("{TABLE}", settings.Table),
            useLegacySql = false,
            timeoutMs = 15000,
            maxResults = 1,
            parameterMode = "NAMED",
            queryParameters = new[]
            {
                Parameter("month", FormatUtc(monthStart.UtcDateTime)),
                Parameter("today", FormatUtc(utcNow.Date))
            }
        });

        var project = settings.Table.Split('.')[0];
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://bigquery.googleapis.com/bigquery/v2/projects/{project}/queries")
        {
            Content = new StringContent(queryBody, Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var response = await http.SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var message = ReadErrorMessage(text);
            throw new InvalidOperationException(message is null
                ? $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}"
                : $"HTTP {(int)response.StatusCode}: {message}");
        }

        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        if (!root.TryGetProperty("jobComplete", out var done) || done.ValueKind != JsonValueKind.True)
        {
            throw new InvalidOperationException("問い合わせが時間内に終わりません");
        }

        return ReadRow(root);
    }

    private static string BuildAssertion(string keyFilePath, DateTimeOffset now)
    {
        const string Unreadable = "鍵のファイルを読めません";
        string clientEmail;
        using var rsa = RSA.Create();
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(keyFilePath));
            clientEmail = document.RootElement.GetProperty("client_email").GetString() ?? "";
            rsa.ImportFromPem(document.RootElement.GetProperty("private_key").GetString() ?? "");
        }
        catch (Exception)
        {
            // 元の例外の文には鍵の断片が入りうるので、固定の文に替える
            throw new InvalidOperationException(Unreadable);
        }

        if (clientEmail.Length == 0)
        {
            throw new InvalidOperationException(Unreadable);
        }

        var issuedAt = now.ToUnixTimeSeconds();
        var header = Base64Url(Encoding.UTF8.GetBytes("{\"alg\":\"RS256\",\"typ\":\"JWT\"}"));
        var claims = Base64Url(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["iss"] = clientEmail,
            ["scope"] = Scope,
            ["aud"] = TokenUri,
            ["iat"] = issuedAt,
            ["exp"] = issuedAt + 3600
        })));
        try
        {
            var signature = rsa.SignData(Encoding.ASCII.GetBytes(header + "." + claims), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return header + "." + claims + "." + Base64Url(signature);
        }
        catch (CryptographicException)
        {
            // 公開鍵だけの鍵は取り込めるが、署名できない
            throw new InvalidOperationException(Unreadable);
        }
    }

    private static async Task<string> FetchAccessTokenAsync(HttpClient http, string assertion, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenUri)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
                ["assertion"] = assertion
            })
        };

        using var response = await http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
        }

        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.TryGetProperty("access_token", out var token)
                && token.ValueKind == JsonValueKind.String
                && !string.IsNullOrEmpty(token.GetString()))
            {
                return token.GetString()!;
            }
        }
        catch (JsonException)
        {
        }

        throw new InvalidOperationException("トークンを受け取れません");
    }

    private static GcpCostSummary ReadRow(JsonElement root)
    {
        if (!root.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() == 0
            || !rows[0].TryGetProperty("f", out var cells) || cells.ValueKind != JsonValueKind.Array)
        {
            return new GcpCostSummary(0m, 0m, "");
        }

        string? Cell(int i) => i < cells.GetArrayLength()
                               && cells[i].TryGetProperty("v", out var v)
                               && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

        decimal Amount(int i) => Cell(i) is { } s
            ? decimal.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture)
            : 0m;

        return new GcpCostSummary(Amount(0), Amount(1), Cell(2) ?? "");
    }

    private static string? ReadErrorMessage(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("message", out var message)
                && message.ValueKind == JsonValueKind.String
                && !string.IsNullOrEmpty(message.GetString()))
            {
                return message.GetString();
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private static object Parameter(string name, string value) => new
    {
        name,
        parameterType = new { type = "TIMESTAMP" },
        parameterValue = new { value }
    };

    private static string FormatUtc(DateTime utc) =>
        utc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "+00:00";

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool IsTableChar(char c) =>
        c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-';
}
