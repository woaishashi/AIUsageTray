using System.Globalization;
using CodexBarWindows.Services;

namespace CodexBarWindows.Providers;

/// <summary>
/// ロボットの今月の使用量。数字の元は 2 つ。
/// Gemini は Google Cloud の請求の書き出し（BigQuery）、GPT は OpenAI の Admin API の今月の額。
/// ドルは、月に一度取り直す 1 ドルの値（UsdJpyRate）で円にする。
/// </summary>
internal sealed class RobotUsageProvider : IUsageProvider
{
    public const string ProviderId = "robot";
    public const int MonthlyLimitYen = 3000;
    public static readonly TimeSpan GeminiRefreshInterval = TimeSpan.FromMinutes(30);

    private const string Dot = "  ·  ";

    private enum FetchState
    {
        NotFetched,
        NotConfigured,
        Fetched,
        Failed
    }

    // 覚えている結果。まとめて差し替えるので、読む側は 1 つ取り出せばよい
    private sealed record OpenAIResult(FetchState State, OpenAICostSummary? Cost, OpenAIUsageSummary? Usage, string? Error);

    private sealed record GeminiResult(FetchState State, GcpCostSummary? Cost, string? Error, DateTimeOffset FetchedAt, GcpBillingSettings? Settings);

    private readonly ConfigLocator _configLocator;
    private readonly HttpClient _httpClient;
    private readonly Func<DateTimeOffset> _clock;
    private readonly UsdJpyRate _usdJpy = new();
    private readonly object _gate = new();
    private OpenAIResult _openAi = new(FetchState.NotFetched, null, null, null);
    private GeminiResult _gemini = new(FetchState.NotFetched, null, null, default, null);

    public RobotUsageProvider(ConfigLocator configLocator, HttpClient httpClient, Func<DateTimeOffset>? clock = null)
    {
        _configLocator = configLocator;
        _httpClient = httpClient;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public string Id => ProviderId;

    public string DisplayName => "ロボット";

    /// <summary>OpenAI と Gemini を取りに行き、結果を覚えてから Current を返す。</summary>
    public async Task<ProviderSnapshot> FetchAsync(CancellationToken cancellationToken)
    {
        var now = _clock();
        var config = _configLocator.Resolve().Config;
        // 「今月」「今日」は UTC の月・日で数える（概算）
        var utc = now.UtcDateTime;
        var monthStart = new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero);

        await _usdJpy.RefreshAsync(_httpClient, Path.Combine(_configLocator.Resolve().ConfigDirectory, UsdJpyRate.CacheFileName), now, cancellationToken);
        await FetchOpenAIAsync(config?.GetProvider("openai"), now, monthStart, cancellationToken);
        await FetchGeminiAsync(config?.GetProvider(ProviderId), now, monthStart, cancellationToken);
        return Current(now);
    }

    private async Task FetchOpenAIAsync(ProviderConfig? openAiConfig, DateTimeOffset now, DateTimeOffset startTime, CancellationToken cancellationToken)
    {
        var (adminKey, _) = OpenAIAdminClient.ResolveAdminKey(openAiConfig);
        if (string.IsNullOrWhiteSpace(adminKey))
        {
            RememberOpenAI(new OpenAIResult(FetchState.NotConfigured, null, null, null));
            return;
        }

        var projectId = OpenAIAdminClient.ResolveProjectId(openAiConfig);

        OpenAICostSummary cost;
        try
        {
            cost = await OpenAIAdminClient.FetchCostsAsync(_httpClient, adminKey, projectId, startTime, now, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // 時間切れは TaskCanceledException で来る。外へ出すと Gemini の数字まで画面から消える
            // 鍵の形（sk-…・Bearer …）に加えて、設定した鍵そのものも文から消す
            var message = SecretSafeText.ForDisplay(ex.Message).Replace(adminKey, "[redacted]");
            RememberOpenAI(new OpenAIResult(FetchState.Failed, null, null, message));
            return;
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

        RememberOpenAI(new OpenAIResult(FetchState.Fetched, cost, usage, null));
    }

    private async Task FetchGeminiAsync(ProviderConfig? robotConfig, DateTimeOffset now, DateTimeOffset monthStart, CancellationToken cancellationToken)
    {
        var settings = GcpBillingClient.ResolveSettings(robotConfig);
        if (settings is null)
        {
            RememberGemini(new GeminiResult(FetchState.NotConfigured, null, null, now, null));
            return;
        }

        GeminiResult previous;
        lock (_gate)
        {
            previous = _gemini;
        }

        // 取り直さないのは、取れた結果があり、30 分以内で、同じ UTC の日で、設定も同じとき
        var reuse = previous.State == FetchState.Fetched
                    && previous.Settings == settings
                    && now >= previous.FetchedAt
                    && now - previous.FetchedAt < GeminiRefreshInterval
                    && previous.FetchedAt.UtcDateTime.Date == now.UtcDateTime.Date;
        if (reuse)
        {
            return;
        }

        try
        {
            var cost = await GcpBillingClient.FetchMonthCostAsync(_httpClient, settings, monthStart, now, cancellationToken);
            RememberGemini(cost.Currency is "JPY" or "USD" or ""
                ? new GeminiResult(FetchState.Fetched, cost, null, now, settings)
                : GeminiFailure(previous, settings, now, $"通貨 {cost.Currency} は未対応"));
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            RememberGemini(GeminiFailure(previous, settings, now, SecretSafeText.ForDisplay(ex.Message)));
        }
    }

    // 失敗の結果。同じ設定で今月すでに取れた額があれば残す（1 回の失敗で合計が減って見えないように）。
    // 残した額の FetchedAt は、その額を取った時刻のまま
    private static GeminiResult GeminiFailure(GeminiResult previous, GcpBillingSettings settings, DateTimeOffset now, string error)
    {
        var then = previous.FetchedAt.UtcDateTime;
        var keep = previous.Cost is not null && previous.Settings == settings
                   && then.Year == now.UtcDateTime.Year && then.Month == now.UtcDateTime.Month;
        return keep
            ? previous with { State = FetchState.Failed, Error = error }
            : new GeminiResult(FetchState.Failed, null, error, now, settings);
    }

    /// <summary>通信しない。覚えている結果で作る。</summary>
    public ProviderSnapshot Current(DateTimeOffset now)
    {
        OpenAIResult o;
        GeminiResult g;
        lock (_gate)
        {
            o = _openAi;
            g = _gemini;
        }

        var usdJpy = _usdJpy.Value;
        if (g.State == FetchState.NotConfigured && o.State == FetchState.NotConfigured)
        {
            return new ProviderSnapshot(ProviderId, DisplayName, ProviderStatus.Unavailable, "Google の請求の設定も OpenAI の鍵もありません", "",
                Array.Empty<UsageWindow>(), now, "概算");
        }

        if (!IsSettled(g.State) && !IsSettled(o.State))
        {
            return new ProviderSnapshot(ProviderId, DisplayName, ProviderStatus.Pending, "確認中", "",
                Array.Empty<UsageWindow>(), now, "概算");
        }

        // 失敗でも、残した額があれば出す。「今日」に入れるのは、その額を取った日（UTC）のうちだけ
        double? geminiYen = g.Cost is null ? null : GeminiYen(g.Cost.MonthCost, g.Cost.Currency, usdJpy);
        double geminiToday = g.Cost is not null && g.FetchedAt.UtcDateTime.Date == now.UtcDateTime.Date
            ? GeminiYen(g.Cost.TodayCost, g.Cost.Currency, usdJpy)
            : 0;
        var gotCost = o.State == FetchState.Fetched && o.Cost is not null;
        double? gptYen = gotCost ? (double)(o.Cost!.TotalCost * usdJpy) : null;
        var total = (geminiYen ?? 0) + (gptYen ?? 0);
        var today = geminiToday + (gotCost ? (double)(o.Cost!.TodayCost * usdJpy) : 0);

        var geminiText = geminiYen is double gy ? Yen(gy) : StateText(g.State);
        var gptText = gptYen is double py ? Yen(py) : StateText(o.State);
        var details = $"ロボット 今月 {Yen(total)}（概算）{Dot}Gemini {geminiText}{Dot}GPT {gptText}{Dot}今日 {Yen(today)}";

        var rest = MonthlyLimitYen - Math.Round(total, 0, MidpointRounding.AwayFromZero);
        var limitText = rest >= 0 ? $"上限まで {Yen(rest)}" : $"上限を {Yen(-rest)} 超過";
        var totalSummary = $"今日 {Yen(today)}\u3000／\u3000{limitText}";

        var windows = new List<UsageWindow>
        {
            new("今月の合計", totalSummary, null, total / MonthlyLimitYen * 100, WindowKind.RobotTotal, Yen(total), geminiYen is null && gptYen is null ? null : total),
            GeminiWindow(g, geminiYen, total, usdJpy),
            GptWindow(o, gptYen, total, usdJpy)
        };

        var failed = g.State == FetchState.Failed || o.State == FetchState.Failed;
        return new ProviderSnapshot(ProviderId, DisplayName,
            failed ? ProviderStatus.Warning : ProviderStatus.Available,
            $"今月 {Yen(total)} / 上限 {Yen(MonthlyLimitYen)}", details, windows, now, "概算");
    }

    // 取りに行った結果が出ている（取れた・取れなかった）
    private static bool IsSettled(FetchState state) => state is FetchState.Fetched or FetchState.Failed;

    private static string StateText(FetchState state) => state switch
    {
        FetchState.NotConfigured => "未設定",
        FetchState.Failed => "取得失敗",
        _ => "確認中"
    };

    private static double GeminiYen(decimal amount, string currency, decimal usdJpy) =>
        currency == "USD" ? (double)(amount * usdJpy) : (double)amount;

    private void RememberOpenAI(OpenAIResult result)
    {
        lock (_gate)
        {
            _openAi = result;
        }
    }

    private void RememberGemini(GeminiResult result)
    {
        lock (_gate)
        {
            _gemini = result;
        }
    }

    private static UsageWindow GeminiWindow(GeminiResult g, double? yen, double total, decimal usdJpy)
    {
        const string Name = "Gemini（Google）";
        var failedText = "Google の取得に失敗: " + g.Error;
        if (yen is double value)
        {
            var summary = g.State == FetchState.Failed ? failedText
                : g.Cost!.Currency == "USD"
                    ? $"Google の請求 ${g.Cost.MonthCost.ToString("0.00", CultureInfo.InvariantCulture)} × {usdJpy.ToString("0", CultureInfo.InvariantCulture)} 円（半日〜1 日遅れ）"
                    : "Google の請求（半日〜1 日遅れ）";
            return new UsageWindow(Name, summary, null, Share(value, total), WindowKind.RobotPart, Yen(value), value);
        }

        var text = g.State switch
        {
            FetchState.NotConfigured => "請求の書き出し（BigQuery）が未設定",
            FetchState.Failed => failedText,
            _ => "確認中"
        };
        return new UsageWindow(Name, text, null, null, WindowKind.RobotPart, "—");
    }

    // 合計に占める割合（%）。合計が 0 なら 0
    private static double Share(double value, double total) => total == 0 ? 0 : value / total * 100;

    private static UsageWindow GptWindow(OpenAIResult o, double? yen, double total, decimal usdJpy)
    {
        const string Name = "GPT（OpenAI）";
        if (yen is double value)
        {
            var dollars = o.Cost!.TotalCost.ToString("0.00", CultureInfo.InvariantCulture);
            var rate = usdJpy.ToString("0", CultureInfo.InvariantCulture);
            return new UsageWindow(Name, $"OpenAI の請求 ${dollars} × {rate} 円" + TokenText(o.Usage?.InputTokens, o.Usage?.OutputTokens),
                null, Share(value, total), WindowKind.RobotPart, Yen(value), value);
        }

        var summary = o.State switch
        {
            FetchState.NotConfigured => "管理用の鍵（OPENAI_ADMIN_KEY）が未設定",
            FetchState.Failed => "OpenAI の取得に失敗: " + o.Error,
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
