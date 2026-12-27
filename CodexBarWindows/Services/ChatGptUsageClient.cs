using System.Net.Http.Headers;
using System.Text.Json;

namespace CodexBarWindows.Services;

internal sealed record ChatGptWindow(double UsedPercent, DateTimeOffset? ResetsAt, long WindowSeconds);

internal sealed record ChatGptUsage(string? Plan, IReadOnlyList<ChatGptWindow> Windows);

internal sealed record ChatGptAuth(string AccessToken, string? AccountId);

/// <summary>
/// ChatGPT と Codex の共用枠を、Codex のログインで読む部品。公開の仕様ではない。
/// 認証ファイルは読むだけで、書き換えない（ログインの更新は Codex に任せる）。
/// </summary>
internal static class ChatGptUsageClient
{
    public const string UsageUrl = "https://chatgpt.com/backend-api/wham/usage";

    /// <summary>CODEX_HOME があれば &lt;CODEX_HOME&gt;\auth.json、無ければ &lt;ユーザーのフォルダ&gt;\.codex\auth.json。</summary>
    public static string DefaultAuthPath()
    {
        var home = Environment.GetEnvironmentVariable("CODEX_HOME");
        return string.IsNullOrWhiteSpace(home)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "auth.json")
            : Path.Combine(home, "auth.json");
    }

    /// <summary>ファイルが無い・読めない・JSON でない・access_token が空なら null。</summary>
    public static ChatGptAuth? ReadAuth(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (Object(document.RootElement, "tokens") is not JsonElement tokens)
            {
                return null;
            }

            var accessToken = Text(tokens, "access_token");
            return string.IsNullOrEmpty(accessToken) ? null : new ChatGptAuth(accessToken, Text(tokens, "account_id"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static JsonElement? Object(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object
            ? value
            : null;

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static async Task<ChatGptUsage> FetchAsync(HttpClient http, ChatGptAuth auth, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, UsageUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        if (!string.IsNullOrEmpty(auth.AccountId))
        {
            request.Headers.Add("ChatGPT-Account-Id", auth.AccountId);
        }

        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.ParseAdd("AIUsageTray");

        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            // 応答の本文は文に入れない
            throw new HttpRequestException("ChatGPT usage request failed: " + (int)response.StatusCode, null, response.StatusCode);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        return Parse(document.RootElement);
    }

    // 読むのは plan_type と 2 つの窓だけ。email などの欄は読まない
    private static ChatGptUsage Parse(JsonElement root)
    {
        var windows = new List<ChatGptWindow>();
        if (Object(root, "rate_limit") is JsonElement limit)
        {
            foreach (var name in new[] { "primary_window", "secondary_window" })
            {
                if (Object(limit, name) is not JsonElement window
                    || Number(window, "used_percent") is not double used
                    || Number(window, "limit_window_seconds") is not double seconds)
                {
                    continue;
                }

                DateTimeOffset? resetsAt = Number(window, "reset_at") is double reset
                    ? DateTimeOffset.FromUnixTimeSeconds((long)reset)
                    : null;
                windows.Add(new ChatGptWindow(used, resetsAt, (long)seconds));
            }
        }

        return new ChatGptUsage(Text(root, "plan_type"), windows);
    }

    private static double? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : null;
}
