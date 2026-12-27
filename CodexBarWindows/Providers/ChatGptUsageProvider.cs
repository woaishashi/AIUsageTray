using System.Globalization;
using System.Net;
using CodexBarWindows.Services;

namespace CodexBarWindows.Providers;

/// <summary>
/// ChatGPT と Codex の共用枠。残量計と PC の画面（縮小表示の行・詳細表示のカード）に出す。
/// </summary>
internal sealed class ChatGptUsageProvider : IUsageProvider
{
    public const string ProviderId = "chatgpt";

    private readonly HttpClient _httpClient;
    private readonly string? _authPath;
    private readonly Func<DateTimeOffset> _clock;

    public ChatGptUsageProvider(HttpClient httpClient, string? authPath = null, Func<DateTimeOffset>? clock = null)
    {
        _httpClient = httpClient;
        _authPath = authPath;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public string Id => ProviderId;

    // 画面と通知に出る名前。残量計の画面の名前に合わせる
    public string DisplayName => "GPT";

    public async Task<ProviderSnapshot> FetchAsync(CancellationToken cancellationToken)
    {
        var auth = ChatGptUsageClient.ReadAuth(_authPath ?? ChatGptUsageClient.DefaultAuthPath());
        if (auth is null)
        {
            return Snapshot(ProviderStatus.Unavailable, "Codex のログインがありません");
        }

        ChatGptUsage usage;
        try
        {
            usage = await ChatGptUsageClient.FetchAsync(_httpClient, auth, cancellationToken);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return Snapshot(ProviderStatus.Unavailable, "Codex のログインが切れています（Codex を開くと戻ります）");
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // 時間切れは TaskCanceledException で来るので、ここで Error にする
            // ForDisplay は 180 字で切るので、先にトークンを消す。逆だと長いトークンの頭が残る
            return Snapshot(ProviderStatus.Error, "ChatGPT の取得に失敗",
                SecretSafeText.ForDisplay(ex.Message.Replace(auth.AccessToken, "[redacted]")));
        }

        var windows = new List<UsageWindow>();
        foreach (var window in usage.Windows)
        {
            var (name, kind) = window.WindowSeconds <= 21600 ? ("5時間", WindowKind.Session) : ("週間", WindowKind.Weekly);
            if (windows.Any(existing => existing.Kind == kind))
            {
                continue;
            }

            windows.Add(new UsageWindow(name, $"{Percent(window.UsedPercent)} 使用", window.ResetsAt, window.UsedPercent, kind));
        }

        return Snapshot(ProviderStatus.Available,
            $"5時間 {Used(windows, WindowKind.Session)} ／ 週間 {Used(windows, WindowKind.Weekly)}", "", windows, usage.Plan);
    }

    private ProviderSnapshot Snapshot(ProviderStatus status, string summary, string details = "", IReadOnlyList<UsageWindow>? windows = null, string? plan = null) =>
        new(ProviderId, DisplayName, status, summary, details, windows ?? Array.Empty<UsageWindow>(), _clock(), plan);

    private static string Used(List<UsageWindow> windows, string kind) =>
        windows.FirstOrDefault(window => window.Kind == kind)?.UsedPercent is double used ? Percent(used) : "—";

    private static string Percent(double used) => string.Format(CultureInfo.InvariantCulture, "{0:0}%", used);
}
