using System.Globalization;
using CodexBarWindows.Services;

namespace CodexBarWindows.Providers;

/// <summary>
/// ロボットの今月の使用量。数字の元は 2 つ。
/// Gemini は機体（CoreS3）が LAN へ送る今月の合計（RobotUsageStore）、GPT は OpenAI の Admin API の今月の額。
/// ドルは 1 ドル 150 円の概算で円にする。
/// </summary>
internal sealed class RobotUsageProvider : IUsageProvider
{
    public const string ProviderId = "robot";
    public const decimal UsdJpy = 150m;
    public const int MonthlyLimitYen = 3000;

    private const string Dot = "  ·  ";

    private enum OpenAIState
    {
        NotFetched,
        NotConfigured,
        Fetched,
        Failed
    }

    // 覚えている OpenAI の結果。まとめて差し替えるので、読む側は 1 つ取り出せばよい
    private sealed record OpenAIResult(OpenAIState State, OpenAICostSummary? Cost, OpenAIUsageSummary? Usage, string? Error);

    private readonly ConfigLocator _configLocator;
    private readonly HttpClient _httpClient;
    private readonly RobotUsageStore _store;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private OpenAIResult _openAi = new(OpenAIState.NotFetched, null, null, null);

    public RobotUsageProvider(ConfigLocator configLocator, HttpClient httpClient, RobotUsageStore store, Func<DateTimeOffset>? clock = null)
    {
        _configLocator = configLocator;
        _httpClient = httpClient;
        _store = store;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public string Id => ProviderId;

    public string DisplayName => "ロボット";

    /// <summary>OpenAI を取りに行き、結果を覚えてから Current を返す。</summary>
    public async Task<ProviderSnapshot> FetchAsync(CancellationToken cancellationToken)
    {
        var now = _clock();
        var openAiConfig = _configLocator.Resolve().Config?.GetProvider("openai");
        var (adminKey, _) = OpenAIAdminClient.ResolveAdminKey(openAiConfig);
        if (string.IsNullOrWhiteSpace(adminKey))
        {
            Remember(new OpenAIResult(OpenAIState.NotConfigured, null, null, null));
            return Current(now);
        }

        var projectId = OpenAIAdminClient.ResolveProjectId(openAiConfig);
        // GPT の「今月」「今日」は UTC の月・日で数える（概算）
        var utc = now.UtcDateTime;
        var startTime = new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero);

        OpenAICostSummary cost;
        try
        {
            cost = await OpenAIAdminClient.FetchCostsAsync(_httpClient, adminKey, projectId, startTime, now, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // 時間切れは TaskCanceledException で来る。外へ出すと機体の数字まで画面から消える
            // 鍵の形（sk-…・Bearer …）に加えて、設定した鍵そのものも文から消す
            var message = SecretSafeText.ForDisplay(ex.Message).Replace(adminKey, "[redacted]");
            Remember(new OpenAIResult(OpenAIState.Failed, null, null, message));
            return Current(now);
        }

        OpenAIUsageSummary? usage = null;
        try
        {
            usage = await OpenAIAdminClient.FetchUsageAsync(_httpClient, adminKey, projectId, startTime, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // トークンが取れなくても額は使う
        }

        Remember(new OpenAIResult(OpenAIState.Fetched, cost, usage, null));
        return Current(now);
    }

    /// <summary>通信しない。覚えている OpenAI の結果と、store の今の値で作る。</summary>
    public ProviderSnapshot Current(DateTimeOffset now)
    {
        var g = _store.Summarize(now, "gemini");
        OpenAIResult o;
        lock (_gate)
        {
            o = _openAi;
        }

        if (!g.HasData && o.State == OpenAIState.NotConfigured)
        {
            return new ProviderSnapshot(ProviderId, DisplayName, ProviderStatus.Unavailable, "機体の数字も OpenAI の鍵もありません", "",
                Array.Empty<UsageWindow>(), now, "概算");
        }

        if (!g.HasData && o.State == OpenAIState.NotFetched)
        {
            return new ProviderSnapshot(ProviderId, DisplayName, ProviderStatus.Pending, "確認中", "",
                Array.Empty<UsageWindow>(), now, "概算");
        }

        double? geminiYen = g.HasData ? g.MonthYen : null;
        var gotCost = o.State == OpenAIState.Fetched && o.Cost is not null;
        double? gptYen = gotCost ? (double)(o.Cost!.TotalCost * UsdJpy) : null;
        var total = (geminiYen ?? 0) + (gptYen ?? 0);
        var today = g.TodayYen + (gotCost ? (double)(o.Cost!.TodayCost * UsdJpy) : 0);
        var turns = g.HasData ? $"（{g.TurnsToday}往復）" : "";

        var gptText = gotCost
            ? Yen(gptYen!.Value)
            : o.State switch
            {
                OpenAIState.NotConfigured => "未設定",
                OpenAIState.Failed => "取得失敗",
                _ => "確認中"
            };
        var details = $"ロボット 今月 {Yen(total)}（概算）{Dot}Gemini {(geminiYen is double gy ? Yen(gy) : "未受信")}{Dot}GPT {gptText}{Dot}今日 {Yen(today)}{turns}";

        var rest = MonthlyLimitYen - Math.Round(total, 0, MidpointRounding.AwayFromZero);
        var limitText = rest >= 0 ? $"上限まで {Yen(rest)}" : $"上限を {Yen(-rest)} 超過";
        var totalSummary = $"今日 {Yen(today)}{(g.HasData ? $" · {g.TurnsToday} 往復" : "")}\u3000／\u3000{limitText}";

        var windows = new List<UsageWindow>
        {
            new("今月の合計", totalSummary, null, total / MonthlyLimitYen * 100, WindowKind.RobotTotal, Yen(total)),
            GeminiWindow(geminiYen, total, g),
            GptWindow(o, gptYen, total)
        };

        return new ProviderSnapshot(ProviderId, DisplayName,
            o.State == OpenAIState.Failed ? ProviderStatus.Warning : ProviderStatus.Available,
            $"今月 {Yen(total)} / 上限 {Yen(MonthlyLimitYen)}", details, windows, now, "概算");
    }

    private void Remember(OpenAIResult result)
    {
        lock (_gate)
        {
            _openAi = result;
        }
    }

    private static UsageWindow GeminiWindow(double? yen, double total, RobotUsageSummary g)
    {
        if (yen is not double value)
        {
            return new UsageWindow("Gemini（CoreS3）", "機体からの数字をまだ受け取っていません", null, null, WindowKind.RobotPart, "—");
        }

        return new UsageWindow("Gemini（CoreS3）", "機体が数えたトークン × 単価" + TokenText(g.MonthInputTokens, g.MonthOutputTokens),
            null, Share(value, total), WindowKind.RobotPart, Yen(value));
    }

    // 合計に占める割合（%）。合計が 0 なら 0
    private static double Share(double value, double total) => total == 0 ? 0 : value / total * 100;

    private static UsageWindow GptWindow(OpenAIResult o, double? yen, double total)
    {
        const string Name = "GPT（OpenAI）";
        if (yen is double value)
        {
            var dollars = o.Cost!.TotalCost.ToString("0.00", CultureInfo.InvariantCulture);
            var rate = UsdJpy.ToString("0", CultureInfo.InvariantCulture);
            return new UsageWindow(Name, $"OpenAI の請求 ${dollars} × {rate} 円" + TokenText(o.Usage?.InputTokens, o.Usage?.OutputTokens),
                null, Share(value, total), WindowKind.RobotPart, Yen(value));
        }

        var summary = o.State switch
        {
            OpenAIState.NotConfigured => "管理用の鍵（OPENAI_ADMIN_KEY）が未設定",
            OpenAIState.Failed => "OpenAI の取得に失敗: " + o.Error,
            _ => "確認中"
        };
        return new UsageWindow(Name, summary, null, null, WindowKind.RobotPart, "—");
    }

    // 入力と出力の両方があるときだけ付ける
    private static string TokenText(long? tokensIn, long? tokensOut) =>
        tokensIn is long i && tokensOut is long o ? $" · 入力 {Tokens(i)} ／ 出力 {Tokens(o)}" : "";

    private static string Tokens(long value)
    {
        if (value >= 999_500)
        {
            return (value / 1_000_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "M";
        }

        if (value >= 1000)
        {
            return (value / 1000.0).ToString("0", CultureInfo.InvariantCulture) + "K";
        }

        return value.ToString(CultureInfo.InvariantCulture);
    }

    private static string Yen(double yen) =>
        "¥" + Math.Round(yen, 0, MidpointRounding.AwayFromZero).ToString("N0", CultureInfo.InvariantCulture);
}
