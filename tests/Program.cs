using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexBarWindows;
using CodexBarWindows.Providers;
using CodexBarWindows.Services;

internal static class Program
{
    private static int _checks;
    private static byte[] RenderAt(Control view, float dpi)
    {
        using var bitmap = new Bitmap(view.Width, view.Height);
        bitmap.SetResolution(dpi, dpi);
        using (var g = Graphics.FromImage(bitmap))
        {
            var onPaint = typeof(Control).GetMethod("OnPaint", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            onPaint.Invoke(view, [new PaintEventArgs(g, new Rectangle(Point.Empty, view.Size))]);
        }
        using var stream = new MemoryStream();
        bitmap.SetResolution(96, 96);
        bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Bmp);
        return stream.ToArray();
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new Exception(label);
        _checks++; Console.WriteLine("PASS " + label);
    }

    [STAThread]
    private static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.DpiUnaware);
        var now = DateTimeOffset.Now;
        // Codex は 2026-12-21 に外した。古い設定などで Codex のデータが紛れ込んでも、表示にも残量計にも出さない。
        ProviderSnapshot codex = new("codex", "Codex", ProviderStatus.Available, "ローカルログの使用量", "",
            [new("週間", "32% 使用", now.AddDays(2), 32, WindowKind.Weekly)], now, "Pro", "過去30日: 2.3M トークン", "gpt-test");
        ProviderSnapshot claude = new("claude", "Claude", ProviderStatus.Available, "セッション 24% 使用", "",
            [new("セッション", "", now.AddHours(3), 24, WindowKind.Session), new("週間", "", now.AddDays(4), 45, WindowKind.Weekly),
             new("週間 (Sonnet)", "", now.AddDays(4), 12, WindowKind.ModelWeekly), new("週間 (Opus)", "", now.AddDays(4), 67, WindowKind.ModelWeekly)],
            now, "Max", "過去30日: 4.5M トークン");

        // 残量計（丸型LCD）へ送る1行
        Check(GaugeLine.Build([codex, claude], now) == "U,24,180,45,-1,-1,-1,-1,-1,-1,-1", "gauge line: Claude used percent and reset minutes; a codex snapshot is ignored");
        Check(GaugeLine.Build([], now) == "U,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1", "gauge line: no providers is all unknown");
        Check(GaugeLine.Build([ProviderSnapshot.Error("claude", "Claude", new Exception("x"))], now) == "U,-1,-1,-1,-1,-1,-1,-1,-1,-1,-1", "gauge line: failed fetch is unknown, not zero");
        ProviderSnapshot claudePastReset = new("claude", "Claude", ProviderStatus.Available, "", "",
            [new("セッション", "", now.AddMinutes(-10), 80, WindowKind.Session), new("週間", "", now.AddDays(2), 99.5, WindowKind.Weekly)], now);
        Check(GaugeLine.Build([claudePastReset], now) == "U,0,-1,100,-1,-1,-1,-1,-1,-1,-1", "gauge line: window past its reset counts as unused; used rounds like the app");
        ProviderSnapshot claudeSoon = new("claude", "Claude", ProviderStatus.Available, "", "",
            [new("セッション", "", now.AddSeconds(90), 150, WindowKind.Session)], now);
        Check(GaugeLine.Build([claudeSoon], now) == "U,100,2,-1,-1,-1,-1,-1,-1,-1,-1", "gauge line: over 100% used clamps to 100; reset minutes round up");

        if (args.Contains("--live"))
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            claude = new ClaudeUsageProvider(http).FetchAsync(default).GetAwaiter().GetResult();
            Console.WriteLine(JsonSerializer.Serialize(new { claude.ProviderId, claude.Status, claude.Plan, claude.Windows }));
            Check(claude.Windows.Any(w => w.Kind == WindowKind.Weekly), "live Claude weekly quota");
            // 実物の Codex のログインで ChatGPT の枠を読み、残量計へ送る 1 行を出す（数字だけ。メールなどは出さない）
            var chatGptLive = new ChatGptUsageProvider(http).FetchAsync(default).GetAwaiter().GetResult();
            Console.WriteLine("live gauge line: " + GaugeLine.Build([claude, chatGptLive], DateTimeOffset.Now));
            Check(chatGptLive.Windows.Any(w => w.Kind == WindowKind.Session), "live ChatGPT five-hour quota");
        }
        Directory.CreateDirectory(".tmp");
        using var form = new PopoverView(() => { }, () => { }, () => { });
        form.SetSnapshots([codex, claude], "");
        form.Size = new Size(form.PreferredLogicalWidth, form.PreferredLogicalHeight);
        // 列は 5時間・週間・Sonnet・Opus。行は Claude だけ。
        if (!args.Contains("--live")) Check(form.Size == new Size(9 + 54 + 8 + 88 * 4 - 10 + 9, 55), "compact Claude-only size");
        using (var claudeOnly = new Bitmap(form.Width, form.Height))
        {
            form.DrawToBitmap(claudeOnly, new Rectangle(Point.Empty, form.Size));
            claudeOnly.Save(args.Contains("--live") ? ".tmp/compact-claude-live.png" : ".tmp/compact-claude-test.png");
        }
        // 描画先の DPI（メイン画面の拡大率）で文字の大きさが変わらないこと。変わると縮小表示の文字が切れる。
        Check(RenderAt(form, 96).SequenceEqual(RenderAt(form, 120)), "text size does not depend on the system DPI");
        Check(form.ContextMenuStrip!.Items.Cast<ToolStripItem>().All(item => !item.Text!.Contains("Codex")), "right-click menu has no Codex item");
        using var window = new StatusForm(() => { }, () => { }, () => { });
        window.SetSnapshots([codex, claude], "");
        var compactSize = window.Size;
        var view = window.Controls[0];
        var mouseDown = typeof(Control).GetMethod("OnMouseDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        mouseDown.Invoke(view, [new MouseEventArgs(MouseButtons.Left, 2, 100, 30, 0)]);
        Check(window.Width == 420, "double-click expands to a single Claude card");
        using var expanded = new Bitmap(window.Width, window.Height);
        view.DrawToBitmap(expanded, new Rectangle(Point.Empty, view.Size));
        expanded.Save(".tmp/overview-expanded.png");
        // Codex のデータが届いても、詳細表示は Claude だけのときと同じ絵になる。
        using (var claudeWindow = new StatusForm(() => { }, () => { }, () => { }))
        {
            claudeWindow.SetSnapshots([claude], "");
            var claudeView = claudeWindow.Controls[0];
            mouseDown.Invoke(claudeView, [new MouseEventArgs(MouseButtons.Left, 2, 100, 30, 0)]);
            Check(RenderAt(view, 96).SequenceEqual(RenderAt(claudeView, 96)), "details ignore Codex data");
        }
        mouseDown.Invoke(view, [new MouseEventArgs(MouseButtons.Left, 1, 240, 35, 0)]);
        Check(window.Size == compactSize, "compact button restores window");
        // 23: 通知領域のメニューの 1 行
        Check(TrayApplicationContext.FormatUsageWindow(new UsageWindow("今月の合計", "S", null, 7.05, WindowKind.RobotTotal, "¥212")) == "今月の合計: ¥212 · S", "tray menu 23: a window with a value");
        Check(TrayApplicationContext.FormatUsageWindow(new UsageWindow("5時間", "S")) == "5時間: S", "tray menu 23: a window without a value");
        Check(TrayApplicationContext.FormatUsageWindow(new UsageWindow("5時間", "S", T0)).StartsWith("5時間: S; ") && TrayApplicationContext.FormatUsageWindow(new UsageWindow("5時間", "S", T0)).Length > "5時間: S; ".Length,
            "tray menu 23: a reset time follows after a semicolon");
        OpenAIProviderChecks();
        OpenAIFetchChecks();
        GcpBillingChecks();
        RobotProviderChecks();
        UsdJpyChecks();
        ProviderOrderChecks();
        RobotViewChecks(claude, now);
        GaugeLineChecks(T0);
        ChatGptChecks();
        GaugeExtrasChecks(claude);
        GptViewChecks(claude, now);
        Console.WriteLine($"{_checks} checks passed.");
    }

    // ---- 残量計の1行（GPT・Fable・ロボットの欄） ----
    private static ProviderSnapshot Snap(string id, DateTimeOffset now, params UsageWindow[] windows) =>
        new(id, id, ProviderStatus.Available, "", "", windows, now);

    private static void GaugeLineChecks(DateTimeOffset now)
    {
        string[] Fields(params ProviderSnapshot[] snapshots) => GaugeLine.Build(snapshots, now).Split(',');

        ProviderSnapshot Claude(params UsageWindow[] models) => Snap("claude", now,
            [new("セッション", "", now.AddHours(3), 24, WindowKind.Session), new("週間", "", now.AddDays(4), 45, WindowKind.Weekly), .. models]);
        var sonnet = new UsageWindow("週間 (Sonnet)", "", now.AddDays(4), 12, WindowKind.ModelWeekly);

        var chatgpt = Snap("chatgpt", now,
            new("5時間", "", now.AddSeconds(36 * 60 + 4), 5, WindowKind.Session), new("週間", "", now.AddDays(6), 3, WindowKind.Weekly));
        var g1 = GaugeLine.Build([Claude(sonnet, new UsageWindow("週間 (Fable)", "", now.AddDays(4), 67, WindowKind.ModelWeekly)), chatgpt], now);
        Check(g1 == "U,24,180,45,5,37,3,67,-1,-1,-1", "gauge G1: Claude, ChatGPT and Fable values are sent");

        var g2 = Fields(Claude(sonnet, new UsageWindow("週間 (Opus)", "", now.AddDays(4), 67, WindowKind.ModelWeekly)));
        Check(g2[7] == "-1", "gauge G2: without a Fable window the Fable field is unknown");

        var g3 = Fields(Claude(sonnet, new UsageWindow("週間 (FABLE 5)", "", now.AddDays(4), 88.5, WindowKind.ModelWeekly)));
        Check(g3[7] == "89", "gauge G3: the Fable window is found whatever the case of its name");

        var g4 = Fields(Claude(new UsageWindow("週間 (Fable)", "", now.AddMinutes(-10), 80, WindowKind.ModelWeekly)));
        Check(g4[7] == "0", "gauge G4: a Fable window past its reset counts as unused");

        var g5 = Fields(ProviderSnapshot.Error("chatgpt", "ChatGPT", new Exception("x")));
        Check(string.Join(",", g5[4..7]) == "-1,-1,-1", "gauge G5: a failed ChatGPT fetch is unknown");

        var g6 = Fields(Snap("chatgpt", now,
            new("5時間", "", now.AddMinutes(-1), 90, WindowKind.Session), new("週間", "", now.AddDays(6), 100.4, WindowKind.Weekly)));
        Check(string.Join(",", g6[4..7]) == "0,-1,100", "gauge G6: ChatGPT windows follow the same rules as Claude");

        var g12 = Fields(Snap("codex", now,
            new("5時間", "", now.AddHours(1), 50, WindowKind.Session), new("週間", "", now.AddDays(1), 60, WindowKind.Weekly)));
        Check(string.Join(",", g12[4..7]) == "-1,-1,-1", "gauge G12: a codex snapshot does not fill the GPT fields");

        var g14 = Fields(Claude(new UsageWindow("Fable の案内", "", null, 99, WindowKind.Info), new UsageWindow("週間 (Fable)", "", now.AddDays(4), 67, WindowKind.ModelWeekly)));
        Check(g14[7] == "67", "gauge G14: only a model-weekly window fills the Fable field");

        UsageWindow Total(double? amount) => new("今月の合計", "", null, null, WindowKind.RobotTotal, null, amount);
        UsageWindow Part(string name, double? amount) => new(name, "", null, null, WindowKind.RobotPart, null, amount);
        string Yen(params UsageWindow[] windows) => string.Join(",", Fields(Snap("robot", now, windows))[8..11]);

        Check(Yen(Total(212.4), Part("Gemini（Google）", 180.5), Part("GPT（OpenAI）", 31.9)) == "212,181,32", "gauge G7: the robot's yen amounts are sent");
        Check(Yen(Total(180), Part("Gemini（Google）", 180), Part("GPT（OpenAI）", null)) == "180,180,-1", "gauge G8: a part without an amount is unknown");
        Check(Yen(Part("Gemini（Google）", 180), Part("GPT（OpenAI）", 32), Total(212)) == "212,180,32", "gauge G15: the robot windows are found whatever their order");
        foreach (var amount in new[] { 99999.4, 99999.5, 123456d })
            Check(Yen(Total(amount)) == "99999,-1,-1", $"gauge G9: {amount.ToString(System.Globalization.CultureInfo.InvariantCulture)} yen clamps to 99999");
        foreach (var (amount, expected) in new[] { (0.4, "0"), (0.5, "1"), (-3d, "0") })
            Check(Yen(Total(amount)) == expected + ",-1,-1", $"gauge G10: {amount.ToString(System.Globalization.CultureInfo.InvariantCulture)} yen is sent as {expected}");
        Check(Yen() == "-1,-1,-1", "gauge G11: a robot snapshot without windows is unknown");
        Check(Yen(Total(null)) == "-1,-1,-1", "gauge G13: a total without an amount is unknown");
    }

    // ---- ChatGPT の枠（ChatGptUsageClient / ChatGptUsageProvider） ----
    // 応答は決めた状態と本文。要求の URI・メソッド・ヘッダーを控える。実物の ChatGPT へは送らない
    private sealed class FakeChatGpt : HttpMessageHandler
    {
        public readonly List<(Uri Uri, HttpMethod Method, Dictionary<string, string> Headers)> Requests = new();
        public int Status = 200;
        public string Body = ChatGptOk;
        public Exception? Throws;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.RequestUri!, request.Method,
                request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase)));
            if (Throws is not null) throw Throws;
            return Task.FromResult(new HttpResponseMessage((System.Net.HttpStatusCode)Status)
            {
                Content = new StringContent(Body, Encoding.UTF8, "application/json")
            });
        }
    }

    private const string ChatGptOk = """{"plan_type":"plus","email":"someone@example.com","rate_limit":{"primary_window":{"used_percent":5,"limit_window_seconds":18000,"reset_at":1798377945},"secondary_window":{"used_percent":3,"limit_window_seconds":604800,"reset_at":1798939950}}}""";
    private const string ChatGptAuthJson = """{"tokens":{"access_token":"tok-ABC123","account_id":"acc-1"}}""";

    // 一時フォルダに認証ファイルを書いて 1 回取る。authJson が null ならファイルを置かない
    private static ProviderSnapshot FetchChatGpt(FakeChatGpt fake, string? authJson = ChatGptAuthJson, CancellationToken cancellationToken = default)
    {
        ProviderSnapshot? result = null;
        WithTempDir(dir =>
        {
            var path = Path.Combine(dir, "auth.json");
            if (authJson is not null) File.WriteAllText(path, authJson);
            using var http = new HttpClient(fake);
            result = new ChatGptUsageProvider(http, path, () => T0).FetchAsync(cancellationToken).GetAwaiter().GetResult();
        });
        return result!;
    }

    private static void ChatGptChecks()
    {
        var fake = new FakeChatGpt();
        var s = FetchChatGpt(fake);
        Check(s.ProviderId == "chatgpt" && s.DisplayName == "GPT" && s.Status == ProviderStatus.Available && s.RefreshedAt == T0, "chatgpt C1: id, name, status and time");
        Check(s.Summary == "5時間 5% ／ 週間 3%" && s.Plan == "plus", "chatgpt C1: summary and plan");
        Check(s.Windows.Count == 2
              && s.Windows[0] == new UsageWindow("5時間", "5% 使用", DateTimeOffset.FromUnixTimeSeconds(1798377945), 5, WindowKind.Session)
              && s.Windows[1] == new UsageWindow("週間", "3% 使用", DateTimeOffset.FromUnixTimeSeconds(1798939950), 3, WindowKind.Weekly),
            "chatgpt C1: the two windows");

        var (uri, method, headers) = fake.Requests.Single();
        Check(method == HttpMethod.Get && uri.ToString() == "https://chatgpt.com/backend-api/wham/usage", "chatgpt C2: a GET to the usage address");
        Check(headers["Authorization"] == "Bearer tok-ABC123" && headers["ChatGPT-Account-Id"] == "acc-1" && headers["User-Agent"] == "AIUsageTray" && headers["Accept"].Contains("application/json"),
            "chatgpt C2: the four headers");

        fake = new FakeChatGpt();
        s = FetchChatGpt(fake, """{"tokens":{"access_token":"tok-ABC123"}}""");
        Check(!fake.Requests.Single().Headers.ContainsKey("ChatGPT-Account-Id") && s.Status == ProviderStatus.Available, "chatgpt C3: without an account id the header is not sent");

        bool NoLogin(ProviderSnapshot x, FakeChatGpt f) =>
            x.Status == ProviderStatus.Unavailable && x.Summary == "Codex のログインがありません" && x.Windows.Count == 0 && f.Requests.Count == 0;
        fake = new FakeChatGpt();
        Check(NoLogin(FetchChatGpt(fake, null), fake), "chatgpt C4: no auth file, no request");
        foreach (var (label, json) in new[] { ("not JSON", "not json"), ("no tokens", """{"other":1}"""), ("empty token", """{"tokens":{"access_token":""}}""") })
        {
            fake = new FakeChatGpt();
            Check(NoLogin(FetchChatGpt(fake, json), fake), $"chatgpt C5: {label} counts as no login");
        }

        foreach (var status in new[] { 401, 403 })
        {
            s = FetchChatGpt(new FakeChatGpt { Status = status, Body = "{}" });
            Check(s.Status == ProviderStatus.Unavailable && s.Summary == "Codex のログインが切れています（Codex を開くと戻ります）" && s.Windows.Count == 0,
                $"chatgpt C6: HTTP {status} means the login has expired");
        }

        bool Failed(ProviderSnapshot x) => x.Status == ProviderStatus.Error && x.Summary == "ChatGPT の取得に失敗" && x.Windows.Count == 0;
        s = FetchChatGpt(new FakeChatGpt { Status = 500, Body = "secret-body tok-ABC123" });
        Check(Failed(s) && s.Details.Contains("500") && !s.Details.Contains("secret-body") && !s.Details.Contains("tok-ABC123"), "chatgpt C7: HTTP 500 shows the status, not the body");
        s = FetchChatGpt(new FakeChatGpt { Throws = new HttpRequestException("boom tok-ABC123") });
        Check(Failed(s) && !s.Details.Contains("tok-ABC123") && s.Details.Contains("[redacted]"), "chatgpt C8: the token is removed from the failure text");
        var longToken = "tok-" + new string('x', 296);
        s = FetchChatGpt(new FakeChatGpt { Throws = new HttpRequestException("boom " + longToken) },
            "{\"tokens\":{\"access_token\":\"" + longToken + "\"}}");
        Check(Failed(s) && !s.Details.Contains(new string('x', 10)), "chatgpt C8b: a long token leaves no head after the cut");
        Check(Failed(FetchChatGpt(new FakeChatGpt { Body = "not json" })), "chatgpt C9: a body that is not JSON is an error");

        string Win(string used, string? seconds = "18000", string? reset = "1798377945") =>
            "{\"used_percent\":" + used + (seconds is null ? "" : ",\"limit_window_seconds\":" + seconds) + (reset is null ? "" : ",\"reset_at\":" + reset) + "}";
        ProviderSnapshot Windows(string primary, string secondary) => FetchChatGpt(new FakeChatGpt
        {
            Body = "{\"plan_type\":\"plus\",\"rate_limit\":{\"primary_window\":" + primary + ",\"secondary_window\":" + secondary + "}}"
        });
        UsageWindow? Of(ProviderSnapshot x, string kind) => x.Windows.SingleOrDefault(w => w.Kind == kind);

        s = Windows(Win("40", "604800"), Win("7"));
        Check(Of(s, WindowKind.Session)?.UsedPercent == 7 && Of(s, WindowKind.Weekly)?.UsedPercent == 40, "chatgpt C10: the length decides the kind, not the order");

        foreach (var (seconds, kind) in new[] { ("21600", WindowKind.Session), ("21601", WindowKind.Weekly) })
        {
            s = Windows(Win("1", seconds), "null");
            Check(s.Windows.Count == 1 && s.Windows[0].Kind == kind, $"chatgpt C11: a window of {seconds} seconds is {kind}");
        }

        s = FetchChatGpt(new FakeChatGpt { Body = """{"plan_type":"plus","rate_limit":null}""" });
        Check(s.Status == ProviderStatus.Available && s.Windows.Count == 0 && s.Summary == "5時間 — ／ 週間 —", "chatgpt C12: a null rate limit gives no window");
        s = FetchChatGpt(new FakeChatGpt { Body = """{"plan_type":"plus"}""" });
        Check(s.Status == ProviderStatus.Available && s.Windows.Count == 0, "chatgpt C12: a missing rate limit gives no window");
        s = Windows(Win("5"), "null");
        Check(s.Windows.Count == 1 && s.Windows[0].Kind == WindowKind.Session && s.Summary == "5時間 5% ／ 週間 —", "chatgpt C12: a null window is left out");
        s = Windows(Win("\"5\""), Win("3", "604800"));
        Check(s.Windows.Count == 1 && s.Windows[0].Kind == WindowKind.Weekly, "chatgpt C12: a used_percent that is text is left out");
        s = Windows(Win("5", null), Win("3", "604800"));
        Check(s.Windows.Count == 1 && s.Windows[0].Kind == WindowKind.Weekly, "chatgpt C12: a window without its length is left out");
        s = Windows(Win("5", "\"18000\""), Win("3", "604800"));
        Check(s.Windows.Count == 1 && s.Windows[0].Kind == WindowKind.Weekly, "chatgpt C12: a length that is text is left out");

        foreach (var reset in new[] { null, "null" })
        {
            s = Windows(Win("5", reset: reset), "null");
            Check(s.Windows.Count == 1 && s.Windows[0].ResetsAt is null && s.Windows[0].UsedPercent == 5, $"chatgpt C13: reset_at {reset ?? "missing"} keeps the used percent");
        }

        s = Windows(Win("5"), Win("9"));
        Check(s.Windows.Count == 1 && s.Windows[0].UsedPercent == 5, "chatgpt C14: only the first window of a kind is used");

        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            var threw = false;
            try { FetchChatGpt(new FakeChatGpt(), cancellationToken: cancelled.Token); }
            catch (OperationCanceledException) { threw = true; }
            Check(threw, "chatgpt C15: a cancelled token is rethrown");
        }

        s = FetchChatGpt(new FakeChatGpt { Throws = new TaskCanceledException("timeout") });
        Check(Failed(s), "chatgpt C16: a timeout is an error");

        s = Windows(Win("5.5"), Win("6.4", "604800"));
        Check(s.Summary == "5時間 6% ／ 週間 6%", "chatgpt C17: the percent is rounded like the app");

        WithTempDir(dir =>
        {
            WithEnv([("CODEX_HOME", dir)], () =>
                Check(ChatGptUsageClient.DefaultAuthPath() == Path.Combine(dir, "auth.json"), "chatgpt C18: CODEX_HOME decides the auth file"));
            WithEnv([("CODEX_HOME", null)], () =>
                Check(ChatGptUsageClient.DefaultAuthPath() == Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "auth.json"),
                    "chatgpt C18: without CODEX_HOME the auth file is under the user folder"));
            // 場所を渡さない提供元は、CODEX_HOME の認証ファイルを読む
            File.WriteAllText(Path.Combine(dir, "auth.json"), ChatGptAuthJson);
            WithEnv([("CODEX_HOME", dir)], () =>
            {
                var sent = new FakeChatGpt();
                using var http = new HttpClient(sent);
                var fetched = new ChatGptUsageProvider(http).FetchAsync(default).GetAwaiter().GetResult();
                Check(fetched.Status == ProviderStatus.Available && sent.Requests.Single().Headers["Authorization"] == "Bearer tok-ABC123",
                    "chatgpt C18: a provider without a path reads the default auth file");
            });
        });

        Check(!JsonSerializer.Serialize(FetchChatGpt(new FakeChatGpt())).Contains("someone@example.com"), "chatgpt C19: the email is not kept in the snapshot");

        WithEnv([("CODEX_HOME", "   ")], () =>
            Check(ChatGptUsageClient.DefaultAuthPath() == Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "auth.json"),
                "chatgpt C20: a blank CODEX_HOME is ignored"));

        WithTempDir(dir => Check(ChatGptUsageClient.ReadAuth(dir) is null, "chatgpt C21: a folder given as the auth file reads as no login"));

        s = FetchChatGpt(new FakeChatGpt { Body = "[]" });
        Check(s.Status == ProviderStatus.Available && s.Windows.Count == 0, "chatgpt C22: a response that is not an object gives no window");
        fake = new FakeChatGpt();
        Check(NoLogin(FetchChatGpt(fake, "[]"), fake), "chatgpt C22: an auth file that is not an object counts as no login");

        s = Windows("\"x\"", Win("3", "604800"));
        Check(s.Windows.Count == 1 && s.Windows[0].Kind == WindowKind.Weekly, "chatgpt C23: a window that is text is left out");

        fake = new FakeChatGpt();
        Check(NoLogin(FetchChatGpt(fake, """{"tokens":{"access_token":123}}"""), fake), "chatgpt C24: a token that is a number counts as no login");

        fake = new FakeChatGpt();
        FetchChatGpt(fake, """{"tokens":{"access_token":"tok-ABC123","account_id":""}}""");
        Check(!fake.Requests.Single().Headers.ContainsKey("ChatGPT-Account-Id"), "chatgpt C25: an empty account id sends no header");

        s = Windows(Win("5.5"), "null");
        Check(s.Windows[0].UsedPercent == 5.5, "chatgpt C26: the snapshot keeps the unrounded percent");

        s = FetchChatGpt(new FakeChatGpt { Throws = new HttpRequestException(new string('e', 400)) });
        Check(s.Details == new string('e', 180), "chatgpt C27: a long failure text is cut for display");
    }

    // ---- 残量計へ渡す一覧と、ChatGPT を使うかどうか（TrayApplicationContext） ----
    private sealed class StubProvider(Func<CancellationToken, ProviderSnapshot> fetch) : IUsageProvider
    {
        public string Id => "chatgpt";
        public string DisplayName => "ChatGPT";
        public Task<ProviderSnapshot> FetchAsync(CancellationToken cancellationToken) => Task.FromResult(fetch(cancellationToken));
    }

    private static void GaugeExtrasChecks(ProviderSnapshot claude)
    {
        IReadOnlyList<ProviderSnapshot> With(IUsageProvider? chatGpt, CancellationToken ct = default) =>
            TrayApplicationContext.WithGaugeExtrasAsync([claude], chatGpt, ct).GetAwaiter().GetResult();

        var list = With(null);
        Check(list.Count == 1 && list[0] == claude, "gauge extras T1: without ChatGPT the list is unchanged");
        list = With(new StubProvider(_ => Snap("chatgpt", T0)));
        Check(list.Count == 2 && list[0] == claude && list[1].ProviderId == "chatgpt", "gauge extras T2: ChatGPT is added at the end");
        list = With(new StubProvider(_ => throw new InvalidOperationException("x")));
        Check(list.Count == 2 && list[1].ProviderId == "chatgpt" && list[1].Status == ProviderStatus.Error, "gauge extras T3: a failure becomes an error snapshot");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var threw = false;
        try { With(new StubProvider(ct => throw new OperationCanceledException(ct)), cancelled.Token); }
        catch (OperationCanceledException) { threw = true; }
        Check(threw, "gauge extras T4: a cancel is rethrown");

        var sent = new List<IReadOnlyList<ProviderSnapshot>>();
        void Send(IUsageProvider? chatGpt, CancellationToken ct = default)
        {
            sent.Clear();
            TrayApplicationContext.SendToGaugeAsync([claude], chatGpt, sent.Add, ct).GetAwaiter().GetResult();
        }

        Send(new StubProvider(_ => Snap("chatgpt", T0)));
        Check(sent.Count == 1 && sent[0].Count == 2 && sent[0][0] == claude && sent[0][1].ProviderId == "chatgpt", "gauge send T8a: the list with ChatGPT is sent once");
        Send(null);
        Check(sent.Count == 1 && sent[0].Count == 1 && sent[0][0] == claude, "gauge send T8b: without ChatGPT the list is still sent");
        Exception? escaped = null;
        try { Send(new StubProvider(ct => throw new OperationCanceledException(ct)), cancelled.Token); }
        catch (Exception ex) { escaped = ex; }
        Check(escaped is null && sent.Count == 0, "gauge send T8c: a cancel sends nothing and does not escape");
        Send(new StubProvider(_ => throw new InvalidOperationException("x")));
        Check(sent.Count == 1 && sent[0].Count == 2 && sent[0][1].Status == ProviderStatus.Error, "gauge send T8d: a failure is sent as an error snapshot");

        WithTempDir(dir =>
        {
            var path = Path.Combine(dir, "config.json");
            WithEnv([("CODEXBAR_CONFIG", path)], () =>
            {
                using var http = new HttpClient();
                File.WriteAllText(path, """{"version":1,"providers":[{"id":"claude","enabled":true}]}""");
                Check(TrayApplicationContext.BuildProviders(new ConfigLocator(), http).All(p => p.Id != "chatgpt"), "gauge extras T5: ChatGPT is not among the providers shown on the PC");
                Check(TrayApplicationContext.IsChatGptEnabled(new ConfigLocator()), "gauge extras T6: ChatGPT is on when the config does not name it");
                foreach (var enabled in new[] { false, true })
                {
                    File.WriteAllText(path, "{\"version\":1,\"providers\":[{\"id\":\"chatgpt\",\"enabled\":" + (enabled ? "true" : "false") + "}]}");
                    Check(TrayApplicationContext.IsChatGptEnabled(new ConfigLocator()) == enabled, $"gauge extras T6: enabled {enabled} is followed");
                }

                File.WriteAllText(path, """{"version":1,"providers":[{"id":"claude","enabled":true}]}""");
                Check(TrayApplicationContext.BuildChatGptProvider(new ConfigLocator(), http)?.Id == "chatgpt", "gauge extras T7: a ChatGPT provider is made when the config does not name it");
                File.WriteAllText(path, """{"version":1,"providers":[{"id":"chatgpt","enabled":false}]}""");
                Check(TrayApplicationContext.BuildChatGptProvider(new ConfigLocator(), http) is null, "gauge extras T7: no ChatGPT provider when it is turned off");
                File.WriteAllText(path, """{"version":1,"providers":[{"id":"chatgpt","enabled":true}]}""");
                Check(TrayApplicationContext.BuildChatGptProvider(new ConfigLocator(), http)?.Id == "chatgpt", "gauge extras T7: a ChatGPT provider is made when it is turned on");
            });
        });
    }

    // ---- G. PC の画面の GPT（縮小表示の行・詳細表示のカード・通知領域） ----
    private static readonly Color GptAccentColor = Color.FromArgb(126, 214, 190);
    private const int GptCardHeight = 309;      // 155 + 77 * 2（5時間・週間）
    private const string GptLoggedOut = "Codex のログインが切れています（Codex を開くと戻ります）";

    private static ProviderSnapshot MakeGpt(DateTimeOffset now, double session = 12, double weekly = 55) =>
        new("chatgpt", "GPT", ProviderStatus.Available, "5時間 12% ／ 週間 55%", "",
            [new("5時間", "12% 使用", now.AddHours(4), session, WindowKind.Session), new("週間", "55% 使用", now.AddDays(5), weekly, WindowKind.Weekly)],
            now, "plus");

    private static void GptViewChecks(ProviderSnapshot claude, DateTimeOffset now)
    {
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var down = typeof(Control).GetMethod("OnMouseDown", flags)!;
        void Click(Control v, int x, int y, int clicks = 1) => down.Invoke(v, [new MouseEventArgs(MouseButtons.Left, clicks, x, y, 0)]);
        StatusForm Open(params ProviderSnapshot[] snapshots)
        {
            var form = new StatusForm(() => { }, () => { }, () => { });
            form.SetSnapshots(snapshots, "");
            return form;
        }
        Color Pixel(Control v, int x, int y)
        {
            using var bmp = new Bitmap(new MemoryStream(RenderAt(v, 96)));
            return bmp.GetPixel(x, y);
        }
        var gpt = MakeGpt(now);
        var robot = MakeRobot(now);
        var loggedOut = new ProviderSnapshot("chatgpt", "GPT", ProviderStatus.Unavailable, GptLoggedOut, "", [], now);

        // G1 縮小表示の大きさ。GPT の行の分だけ高くなり（55 → 82）、幅は変わらない
        using (var v = CompactView(claude, gpt))
        {
            Check(v.Size == new Size(422, 82), "gpt view G1: Claude and GPT are 422x82");
            using var bitmap = new Bitmap(v.Width, v.Height);
            v.DrawToBitmap(bitmap, new Rectangle(Point.Empty, v.Size));
            bitmap.Save(".tmp/compact-gpt-test.png");
        }
        using (var v = CompactView(claude, robot, gpt))
        {
            Check(v.Size == new Size(510, 82), "gpt view G1: with the robot column it is 510x82");
            using var bitmap = new Bitmap(v.Width, v.Height);
            v.DrawToBitmap(bitmap, new Rectangle(Point.Empty, v.Size));
            bitmap.Save(".tmp/compact-gpt-robot-test.png");
        }
        using (var v = CompactView(claude, loggedOut))
            Check(v.Size == new Size(422, 82), "gpt view G1: a GPT row without values keeps its row");

        // G2 GPT の行の棒。棒は y=71〜73、5時間の列は x=71 から、週間の列は x=159 から、幅 78
        using (var v = CompactView(claude, robot, gpt))
        {
            Check(CompactPixel(v, 73, 72).ToArgb() == GptAccentColor.ToArgb(), "gpt view G2: the five-hour bar has the GPT colour");
            Check(CompactPixel(v, 85, 72).ToArgb() != GptAccentColor.ToArgb(), "gpt view G2: 12% does not reach x=85");
            Check(CompactPixel(v, 195, 72).ToArgb() == GptAccentColor.ToArgb(), "gpt view G2: the weekly bar reaches x=195 at 55%");
            Check(CompactPixel(v, 206, 72).ToArgb() != GptAccentColor.ToArgb(), "gpt view G2: 55% does not reach x=206");
            Check(CompactPixel(v, 73, 45).ToArgb() == ClaudeAccentColor.ToArgb(), "gpt view G2: the Claude bar keeps the Claude colour");
            Check(CompactPixel(v, 425, 45).ToArgb() == RobotAccentColor.ToArgb(), "gpt view G2: the robot bar stays on the first row");
            Check(CompactPixel(v, 425, 72).ToArgb() != RobotAccentColor.ToArgb(), "gpt view G2: nothing of the robot on the GPT row");
        }
        foreach (var (percent, expected) in new[] { (89.9, GptAccentColor), (90.0, RobotErrorColor) })
        {
            using var v = CompactView(claude, MakeGpt(now, percent));
            Check(CompactPixel(v, 100, 72).ToArgb() == expected.ToArgb(), $"gpt view G2: bar colour at {percent}%");
        }

        // G3 ポインタの文
        using (var v = CompactView(claude, gpt))
        {
            RenderAt(v, 96);
            Check(v.TipAt(new Point(20, 58)).StartsWith("GPT plus  ·  5時間 12% ／ 週間 55%"), "gpt view G3: the name shows plan and summary");
            // 値の字（列の左 38）の上では値そのもの、その右では枠の説明
            Check(v.TipAt(new Point(80, 58)) == "12%" && v.TipAt(new Point(170, 58)) == "55%", "gpt view G3: the values are 12% and 55%");
            Check(v.TipAt(new Point(140, 58)).StartsWith("5時間  12% 使用  ·  リセット "), "gpt view G3: the five-hour column shows its window");
            Check(v.TipAt(new Point(230, 58)).StartsWith("週間  55% 使用  ·  リセット "), "gpt view G3: the weekly column shows its window");
            Check(v.TipAt(new Point(140, 30)).Contains("セッション"), "gpt view G3: the Claude row keeps its own tip");
        }

        // G4 値が取れていないとき。「—」を出さず、理由の文を 5時間の列の左端（x=71）から出す
        using (var v = CompactView(claude, loggedOut))
        {
            RenderAt(v, 96);
            Check(v.TipAt(new Point(72, 58)) == GptLoggedOut && v.TipAt(new Point(300, 58)) == GptLoggedOut && v.TipAt(new Point(412, 58)) == GptLoggedOut,
                "gpt view G4: the reason fills the row from x=71 to the right edge");
            Check(v.TipAt(new Point(20, 58)).StartsWith("GPT"), "gpt view G4: the name stays");
        }
        using (var v = CompactView(claude, ProviderSnapshot.Pending("chatgpt", "GPT")))
        {
            RenderAt(v, 96);
            Check(v.TipAt(new Point(72, 58)) == "確認中", "gpt view G4: a pending GPT row says so");
        }
        // 取得済みで窓が片方だけなら、無い方は「—」
        using (var v = CompactView(claude, new ProviderSnapshot("chatgpt", "GPT", ProviderStatus.Available, "s", "", [new("週間", "55% 使用", now.AddDays(5), 55, WindowKind.Weekly)], now)))
        {
            RenderAt(v, 96);
            Check(v.TipAt(new Point(72, 58)) == "—", "gpt view G4: a fetched GPT without the five-hour window shows a dash");
        }
        // 取得済みで窓が 1 つも無いときも「—」（要約の文は出さない）
        using (var v = CompactView(claude, new ProviderSnapshot("chatgpt", "GPT", ProviderStatus.Available, "s", "", [], now)))
        {
            RenderAt(v, 96);
            Check(v.TipAt(new Point(72, 58)) == "—" && v.TipAt(new Point(160, 58)) == "—", "gpt view G4: a fetched GPT without windows shows two dashes");
        }
        // 失敗でも前の窓が残っていれば、値を出す（文で潰さない）
        using (var v = CompactView(claude, gpt with { Status = ProviderStatus.Error }))
        {
            RenderAt(v, 96);
            Check(v.TipAt(new Point(140, 58)).StartsWith("5時間  12% 使用"), "gpt view G4: a failed GPT with windows still shows them");
        }

        // G5 縮小表示のダブルクリック。GPT の行（y=51 から下）なら GPT のカード
        var claudeHeight = 157 + ClaudeCardHeight + 16;
        var gptHeight = 157 + GptCardHeight + 16;
        var robotHeight = 157 + RobotCardHeight + 16;
        foreach (var (x, y, expected, what) in new[]
                 {
                     (100, 50, claudeHeight, "y=50 is still the Claude row"), (100, 51, gptHeight, "y=51 is the GPT row"),
                     (460, 30, robotHeight, "the robot column on the first row opens the robot card"), (460, 60, gptHeight, "the GPT row wins under the robot column"),
                 })
        {
            using var w = Open(claude, robot, gpt);
            Click(w.Controls[0], x, y, 2);
            Check(w.Size == new Size(420, expected), "gpt view G5: " + what);
        }
        using (var w = Open(claude, robot))
        {
            Click(w.Controls[0], 100, 52, 2);
            Check(w.Height == claudeHeight, "gpt view G5: without GPT the lower edge opens the Claude card");
        }

        // G6 カードの並びは Claude → GPT → OpenAI → ロボット。点は 4 つで、左から x=185・199・213・227（幅 7）
        var openai = new ProviderSnapshot("openai", "OpenAI", ProviderStatus.Available, "ok", "",
            [new("セッション", "", now.AddHours(3), 10, WindowKind.Session), new("週間", "", now.AddDays(4), 20, WindowKind.Weekly)], now, "API");
        using (var w = Open(claude, openai, robot, gpt))
        {
            var v = (PopoverView)w.Controls[0];
            var opened = new List<string>();
            v.UrlOpener = opened.Add;
            Click(v, 100, 30, 2);
            Check(w.Height == 157 + ClaudeCardHeight + 16, "gpt view G6: the first card is Claude");
            RenderAt(v, 96);
            Click(v, 200, 300);
            Check(w.Height == gptHeight, "gpt view G6: the second card is GPT");
            Check(Pixel(v, 202, 91 + GptCardHeight + 8).ToArgb() == GptAccentColor.ToArgb(), "gpt view G6: the second dot has the GPT colour");
            Check(Pixel(v, 188, 91 + GptCardHeight + 8).ToArgb() != ClaudeAccentColor.ToArgb(), "gpt view G6: the first dot is not lit");
            // 棒は幅 338（x=41 から）。12% は x=81 まで、55% は x=226 まで
            Check(Pixel(v, 60, 91 + 95 + 34).ToArgb() == GptAccentColor.ToArgb() && Pixel(v, 100, 91 + 95 + 34).ToArgb() != GptAccentColor.ToArgb(), "gpt view G6: the five-hour meter is 12% in the GPT colour");
            Check(Pixel(v, 200, 91 + 95 + 77 + 34).ToArgb() == GptAccentColor.ToArgb() && Pixel(v, 260, 91 + 95 + 77 + 34).ToArgb() != GptAccentColor.ToArgb(), "gpt view G6: the weekly meter is 55% in the GPT colour");
            using (var bmp = new Bitmap(new MemoryStream(RenderAt(v, 96)))) bmp.Save(".tmp/detail-gpt-test.png");
            // G7 GPT のカードに「モデル別の週間枠」の欄は無い
            var tips = Enumerable.Range(0, GptCardHeight).Select(dy => v.TipAt(new Point(45, 91 + dy))).Distinct().ToList();
            Check(tips.Contains("5時間") && tips.Contains("週間") && tips.Any(t => t.StartsWith("取得 ")), "gpt view G7: the card has the two meters and the fetch time");
            Check(!tips.Contains("モデル別の週間枠") && !tips.Contains("追加の使用量情報なし") && !tips.Contains("取得元からの提供なし"), "gpt view G7: the card has no per-model part");
            // G8 「使用状況 ↗」
            Click(v, 341, 91 + GptCardHeight - 30);
            Check(opened.SequenceEqual(["https://chatgpt.com/codex/settings/usage"]) && w.Height == gptHeight, "gpt view G8: the usage link opens the ChatGPT page and stays on the card");
            RenderAt(v, 96);
            Click(v, 200, 300);
            Check(w.Height == 157 + 420 + 16, "gpt view G6: the third card is OpenAI");
            RenderAt(v, 96);
            var openaiTips = Enumerable.Range(0, 420).Select(dy => v.TipAt(new Point(45, 91 + dy))).Distinct().ToList();
            Check(openaiTips.Contains("モデル別の週間枠"), "gpt view G7: the OpenAI card keeps its per-model part");
            Click(v, 341, 91 + 420 - 30);
            Check(opened.Count == 2 && opened[1] == "https://platform.openai.com/usage", "gpt view G8: the OpenAI link is unchanged");
            RenderAt(v, 96);
            Click(v, 200, 300);
            Check(w.Height == robotHeight, "gpt view G6: the last card is the robot");
            RenderAt(v, 96);
            Click(v, 200, 300);
            Check(w.Height == 157 + ClaudeCardHeight + 16, "gpt view G6: and then Claude again");
        }
        // 値が取れていない GPT のカードも、5時間・週間の 2 段（高さは同じ）
        using (var w = Open(claude, loggedOut))
        {
            Click(w.Controls[0], 100, 60, 2);
            Check(w.Height == gptHeight, "gpt view G6: a GPT card without values has the same height");
        }

        // G9 画面に出す一覧（ChatGPT の取得が済むまで）
        var stub = new StubProvider(_ => gpt);
        var list = TrayApplicationContext.WithChatGptForScreen([claude, robot], null, [claude, gpt]);
        Check(list.Count == 2 && list[0] == claude && list[1] == robot, "gpt view G9: without the ChatGPT provider nothing is added");
        list = TrayApplicationContext.WithChatGptForScreen([claude, robot], stub, []);
        Check(list.Count == 3 && list[0] == claude && list[1] == robot && list[2].ProviderId == "chatgpt" && list[2].DisplayName == "ChatGPT" && list[2].Status == ProviderStatus.Pending,
            "gpt view G9: the first time GPT is pending, at the end");
        list = TrayApplicationContext.WithChatGptForScreen([claude, robot], stub, [robot, gpt, claude]);
        Check(list.Count == 3 && list[0] == claude && list[1] == robot && list[2] == gpt, "gpt view G9: later the previous GPT values stay until the new ones come");

        // G10 通知領域のアイコンの棒は増やさない
        var icon = TrayApplicationContext.ForTrayIcon([claude, openai, robot, gpt]);
        Check(icon.Count == 2 && icon[0] == claude && icon[1] == openai, "gpt view G10: the tray icon leaves out the robot and GPT");
    }

    // ---- F. 画面（PopoverView・StatusForm） ----
    private const string RobotDetails = "ロボット 今月 ¥212（概算）  ·  Gemini ¥150  ·  GPT ¥62  ·  今日 ¥55";

    // H1 と同じ中身の手作りの snapshot。合計の棒の割合だけ変えられる
    private static ProviderSnapshot MakeRobot(DateTimeOffset now, double totalPercent = 7.05, string totalValue = "¥212", double? geminiPercent = 70.92, string geminiValue = "¥150") =>
        new("robot", "ロボット", ProviderStatus.Available, "今月 ¥212 / 上限 ¥3,000", RobotDetails,
            [new("今月の合計", "今日 ¥55\u3000／\u3000上限まで ¥2,788", null, totalPercent, WindowKind.RobotTotal, totalValue),
             new("Gemini（Google）", "Google の請求（半日〜1 日遅れ）", null, geminiPercent, WindowKind.RobotPart, geminiValue),
             new("GPT（OpenAI）", "OpenAI の請求 $0.41 × 150 円 · 入力 310K ／ 出力 22K", null, 29.08, WindowKind.RobotPart, "¥62")],
            now, "概算");

    private static readonly Color RobotAccentColor = Color.FromArgb(159, 184, 245);
    private static readonly Color RobotErrorColor = Color.FromArgb(214, 77, 96);

    private static PopoverView CompactView(params ProviderSnapshot[] snapshots)
    {
        var v = new PopoverView(() => { }, () => { }, () => { });
        v.SetSnapshots(snapshots, "");
        v.Size = new Size(v.PreferredLogicalWidth, v.PreferredLogicalHeight);
        return v;
    }

    private static Color CompactPixel(PopoverView v, int x, int y)
    {
        using var bitmap = new Bitmap(v.Width, v.Height);
        v.DrawToBitmap(bitmap, new Rectangle(Point.Empty, v.Size));
        return bitmap.GetPixel(x, y);
    }

    private static void RobotViewChecks(ProviderSnapshot claude, DateTimeOffset now)
    {
        var robot = MakeRobot(now);
        // F1 縮小表示の大きさと絵
        using var view = CompactView(claude, robot);
        Check(view.PreferredLogicalWidth == 510 && view.PreferredLogicalHeight == 55, "robot view F1: compact size with the robot column is 510x55");
        using (var bitmap = new Bitmap(view.Width, view.Height))
        {
            view.DrawToBitmap(bitmap, new Rectangle(Point.Empty, view.Size));
            bitmap.Save(".tmp/compact-robot-test.png");
        }
        // F2 ポインタの文
        RenderAt(view, 96);
        Check(view.TipAt(new Point(430, 30)) == RobotDetails && view.TipAt(new Point(470, 30)) == RobotDetails, "robot view F2: the whole robot column shows the details");
        Check(view.TipAt(new Point(140, 30)).Contains("セッション"), "robot view F2: the Claude column keeps its own tip");
        // F3 窓が無いとき
        var none = new ProviderSnapshot("robot", "ロボット", ProviderStatus.Unavailable, "Google の請求の設定も OpenAI の鍵もありません", "", Array.Empty<UsageWindow>(), now, "概算");
        using (var noneView = CompactView(claude, none))
        {
            RenderAt(noneView, 96);
            Check(noneView.PreferredLogicalWidth == 510 && noneView.TipAt(new Point(430, 30)) == "Google の請求の設定も OpenAI の鍵もありません", "robot view F3: a robot without windows shows its summary");
        }
        // F4 棒の色
        foreach (var (percent, expected) in new[] { (50.0, RobotAccentColor), (89.9, RobotAccentColor), (90.0, RobotErrorColor) })
        {
            using var v = CompactView(claude, MakeRobot(now, percent));
            Check(CompactPixel(v, 433, 45).ToArgb() == expected.ToArgb(), $"robot view F4: bar colour at {percent}%");
        }
        using (var v = CompactView(claude, MakeRobot(now, 7.05)))
        {
            var c = CompactPixel(v, 433, 45).ToArgb();
            Check(c != RobotAccentColor.ToArgb() && c != RobotErrorColor.ToArgb(), "robot view F4: a short bar does not reach x=433");
            Check(CompactPixel(v, 425, 45).ToArgb() == RobotAccentColor.ToArgb(), "robot view F4: a short bar starts at the left edge");
        }
        using (var v = CompactView(claude, MakeRobot(now, 0)))
            Check(CompactPixel(v, 425, 45).ToArgb() != RobotAccentColor.ToArgb(), "robot view F4: zero percent draws no bar");
        // 24: 0% は棒の左端（x=423 から）に 1 画素も出さない
        using (var v = CompactView(claude, MakeRobot(now, 0)))
            foreach (var x in new[] { 423, 424, 425 })
            {
                var c = CompactPixel(v, x, 45).ToArgb();
                Check(c != RobotAccentColor.ToArgb() && c != RobotErrorColor.ToArgb(), $"robot view 24: zero percent leaves x={x} without the bar colour");
            }
        // 25: 100% を超えても棒は列（x=423〜500）の外へ出ない
        using (var v = CompactView(claude, MakeRobot(now, 150)))
        {
            Check(CompactPixel(v, 500, 45).ToArgb() == RobotErrorColor.ToArgb(), "robot view 25: over 100% the bar fills up to the column's right edge");
            foreach (var x in new[] { 501, 502 })
            {
                var c = CompactPixel(v, x, 45).ToArgb();
                Check(c != RobotErrorColor.ToArgb() && c != RobotAccentColor.ToArgb(), $"robot view 25: over 100% the bar does not reach x={x}");
            }
        }
        // F7 Claude の取得失敗がロボットの列に重ならない
        var claudeFail = new ProviderSnapshot("claude", "Claude", ProviderStatus.Error, "取得に失敗しました。もう一度お試しください。", "", [], now);
        using (var failView = CompactView(claudeFail, robot))
        {
            RenderAt(failView, 96);
            Check(failView.Size == new Size(334, 55), "robot view F7: size with a failed Claude is 334x55");
            Check(failView.TipAt(new Point(260, 30)) == RobotDetails, "robot view F7: the failure text does not cover the robot column");
        }
        DetailChecks(claude, now);
    }

    // ---- I. 詳細表示（カードは 1 枚。枠をクリックすると次のカードへ） ----
    private static readonly Color ClaudeAccentColor = Color.FromArgb(236, 177, 143);
    private static readonly Color OpenAIAccentColor = Color.FromArgb(159, 184, 245);
    private const int ClaudeCardHeight = 574;   // 266 + 77 * 4（5時間・週間・Sonnet・Opus）
    private const int RobotCardHeight = 386;    // 155 + 77 * 3

    private static void DetailChecks(ProviderSnapshot claude, DateTimeOffset now)
    {
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var down = typeof(Control).GetMethod("OnMouseDown", flags)!;
        var wheel = typeof(Control).GetMethod("OnMouseWheel", flags)!;
        var move = typeof(Control).GetMethod("OnMouseMove", flags)!;
        void Click(Control v, int x, int y, int clicks = 1) => down.Invoke(v, [new MouseEventArgs(MouseButtons.Left, clicks, x, y, 0)]);
        StatusForm Open(params ProviderSnapshot[] snapshots)
        {
            var form = new StatusForm(() => { }, () => { }, () => { });
            form.SetSnapshots(snapshots, "");
            return form;
        }
        // 描いてから押す（ボタンは描いたときにだけ作られる）
        Color Pixel(Control v, int x, int y)
        {
            using var bmp = new Bitmap(new MemoryStream(RenderAt(v, 96)));
            return bmp.GetPixel(x, y);
        }
        // 色が accent に近い画素の、いちばん端から端まで。横（y を固定）か縦（x を固定）に from〜to を調べる
        (int First, int Last) DotSpan(Control v, Color accent, int from, int to, int fixedAt, bool horizontal)
        {
            using var bmp = new Bitmap(new MemoryStream(RenderAt(v, 96)));
            var hits = Enumerable.Range(from, to - from + 1).Where(i =>
            {
                var c = horizontal ? bmp.GetPixel(i, fixedAt) : bmp.GetPixel(fixedAt, i);
                return Math.Abs(c.R - accent.R) + Math.Abs(c.G - accent.G) + Math.Abs(c.B - accent.B) < 150;
            }).ToList();
            return hits.Count == 0 ? (-1, -1) : (hits[0], hits[^1]);
        }
        var robot = MakeRobot(now);
        var openai = new ProviderSnapshot("openai", "OpenAI", ProviderStatus.Available, "ok", "",
            [new("セッション", "", now.AddHours(3), 10, WindowKind.Session), new("週間", "", now.AddDays(4), 20, WindowKind.Weekly)], now, "API");

        // I1 縮小表示の左側をダブルクリックすると Claude のカード。点は 2 つで、1 つ目が Claude の色
        using (var w = Open(claude, robot))
        {
            var v = w.Controls[0];
            Click(v, 100, 30, 2);
            Check(w.Size == new Size(420, 157 + ClaudeCardHeight + 16), "detail I1: the Claude card with room for the dots");
            Check(Pixel(v, 202, 91 + ClaudeCardHeight + 8).ToArgb() == ClaudeAccentColor.ToArgb(), "detail I1: the first dot has the Claude colour");
            Check(Pixel(v, 216, 91 + ClaudeCardHeight + 8).ToArgb() != RobotAccentColor.ToArgb(), "detail I1: the second dot is not lit");
            using (var bmp = new Bitmap(new MemoryStream(RenderAt(v, 96)))) bmp.Save(".tmp/detail-claude-test.png");
            // I1b 点は直径 7 で、左上は (199, 670)（カードの下端 665 から 5 下）。
            // GDI+ は半画素ずらして描くので、色が満ちる画素は x 200〜205・y 671〜676（両端の 199・206 と 670・677 は薄い）
            Check(DotSpan(v, ClaudeAccentColor, 190, 212, 673, true) == (200, 205), "detail I1b: the first dot is solid from x 200 to 205");
            Check(DotSpan(v, ClaudeAccentColor, 660, 685, 202, false) == (671, 676), "detail I1b: the first dot is solid from y 671 to 676");
            // 点いていない点も見える（すぐ上の地より明るい）
            Check(Pixel(v, 216, 673).GetBrightness() - Pixel(v, 216, 667).GetBrightness() > 0.05f, "detail I1b: the unlit dot is visible");

            // I2 カードの中をクリックするとロボットのカード
            RenderAt(v, 96);
            Click(v, 200, 300);
            Check(w.Size == new Size(420, 157 + RobotCardHeight + 16), "detail I2: a click in the card shows the robot card");
            Check(Pixel(v, 216, 485).ToArgb() == RobotAccentColor.ToArgb(), "detail I2: the second dot has the robot colour");
            Check(Pixel(v, 202, 485).ToArgb() != ClaudeAccentColor.ToArgb(), "detail I2: the first dot is not lit");
            using (var bmp = new Bitmap(new MemoryStream(RenderAt(v, 96)))) bmp.Save(".tmp/detail-robot-test.png");
            // I2b 2 つ目の点は、間を 7 あけた左上 (213, 482)（カードの下端 477 から 5 下）。色が満ちる画素は x 214〜219・y 483〜488
            Check(DotSpan(v, RobotAccentColor, 207, 226, 485, true) == (214, 219), "detail I2b: the second dot is solid from x 214 to 219");
            Check(DotSpan(v, RobotAccentColor, 472, 497, 216, false) == (483, 488), "detail I2b: the second dot is solid from y 483 to 488");

            // I3 もう 1 回クリックすると最初へ戻る
            Click(v, 200, 300);
            Check(w.Size == new Size(420, 157 + ClaudeCardHeight + 16), "detail I3: the next click goes back to the first card");
            Check(Pixel(v, 202, 91 + ClaudeCardHeight + 8).ToArgb() == ClaudeAccentColor.ToArgb() && Pixel(v, 216, 91 + ClaudeCardHeight + 8).ToArgb() != RobotAccentColor.ToArgb(), "detail I3: the dots follow");

            // I14 カードの上は手の形
            RenderAt(v, 96);
            move.Invoke(v, [new MouseEventArgs(MouseButtons.None, 0, 200, 300, 0)]);
            Check(v.Cursor == Cursors.Hand, "detail I14: the pointer is a hand over the card");

            // I15 切り替わるのはカードの中だけ。カードは (20, 91) から幅 380・高さ 574
            var claudeSize = new Size(420, 157 + ClaudeCardHeight + 16);
            var robotSize = new Size(420, 157 + RobotCardHeight + 16);
            foreach (var (x, y) in new[] { (19, 300), (400, 300), (200, 90), (200, 91 + ClaudeCardHeight), (202, 91 + ClaudeCardHeight + 8), (100, 91 + ClaudeCardHeight + 60) })
            {
                RenderAt(v, 96);
                Click(v, x, y);
                Check(w.Size == claudeSize, $"detail I15: a click at ({x}, {y}) outside the card changes nothing");
            }
            foreach (var (x, y) in new[] { (20, 91), (399, 91 + ClaudeCardHeight - 1) })
            {
                RenderAt(v, 96);
                Click(v, x, y);
                Check(w.Size == robotSize, $"detail I15: a click at ({x}, {y}) on the edge of the card switches");
                RenderAt(v, 96);
                Click(v, 200, 300);
                Check(w.Size == claudeSize, "detail I15: and a click in the robot card goes back");
            }
        }

        // I4・I5 縮小表示のどこでダブルクリックするかで、開くカードを決める
        using (var w = Open(claude, robot))
        {
            Click(w.Controls[0], 460, 30, 2);
            Check(w.Height == 157 + RobotCardHeight + 16, "detail I4: a double click on the robot column opens the robot card");
        }
        using (var w = Open(claude, robot))
        {
            Click(w.Controls[0], 417, 30, 2);
            Check(w.Height == 157 + ClaudeCardHeight + 16, "detail I5: x=417 is still the Claude column");
        }
        using (var w = Open(claude, robot))
        {
            Click(w.Controls[0], 418, 30, 2);
            Check(w.Height == 157 + RobotCardHeight + 16, "detail I5: x=418 is the robot column");
        }

        // I6 カードが 1 枚なら、クリックしても替わらず点も出ない
        using (var w = Open(claude))
        {
            var v = w.Controls[0];
            Click(v, 100, 30, 2);
            Check(w.Height == 157 + ClaudeCardHeight, "detail I6: one card has no room for dots");
            var before = RenderAt(v, 96);
            Click(v, 200, 300);
            Check(w.Height == 157 + ClaudeCardHeight && before.SequenceEqual(RenderAt(v, 96)), "detail I6: a click in a single card changes nothing");
            move.Invoke(v, [new MouseEventArgs(MouseButtons.None, 0, 200, 300, 0)]);
            Check(v.Cursor != Cursors.Hand, "detail I14: no hand over a single card");
        }

        // I7 ホイールを回しても絵は変わらない
        using (var w = Open(claude, robot))
        {
            var v = w.Controls[0];
            Click(v, 100, 30, 2);
            var before = RenderAt(v, 96);
            wheel.Invoke(v, [new MouseEventArgs(MouseButtons.None, 0, 100, 300, -3000)]);
            Check(before.SequenceEqual(RenderAt(v, 96)), "detail I7: the wheel does not scroll");
        }

        // I4b ロボットが無いときは、縮小表示の右端でダブルクリックしても Claude のカード
        using (var w = Open(claude, openai))
        {
            // 列が 4 つなので、ロボットの列があれば x=418 から先がその列になる
            Check(w.Controls[0].Width == 422, "detail I4b: the compact view without the robot is 422 wide");
            Click(w.Controls[0], 420, 30, 2);
            Check(w.Height == 157 + ClaudeCardHeight + 16, "detail I4b: without the robot the right end opens the Claude card");
        }

        // I8b Claude と OpenAI のカードの「使用状況 ↗」
        using (var w = Open(claude, openai))
        {
            var v = (PopoverView)w.Controls[0];
            var opened = new List<string>();
            v.UrlOpener = opened.Add;
            Click(v, 100, 30, 2);
            RenderAt(v, 96);
            Click(v, 341, 91 + ClaudeCardHeight - 30);
            Check(opened.SequenceEqual(["https://claude.ai/settings/usage"]) && w.Height == 157 + ClaudeCardHeight + 16, "detail I8b: the Claude usage link opens the Claude page and stays on the card");
            RenderAt(v, 96);
            Click(v, 200, 300);
            RenderAt(v, 96);
            Click(v, 341, 91 + 420 - 30);
            Check(opened.SequenceEqual(["https://claude.ai/settings/usage", "https://platform.openai.com/usage"]), "detail I8b: the OpenAI usage link opens the OpenAI page");
        }

        // I8 「使用状況 ↗」
        using (var w = Open(claude, robot))
        {
            var v = (PopoverView)w.Controls[0];
            var opened = new List<string>();
            v.UrlOpener = opened.Add;
            Click(v, 460, 30, 2);
            RenderAt(v, 96);
            Click(v, 341, 447);
            Check(opened.SequenceEqual(["https://aistudio.google.com/usage"]) && w.Height == 157 + RobotCardHeight + 16, "detail I8: the usage link opens the Google page and stays on the card");
        }

        // I9 「縮小表示」のボタンと右クリックのメニューは、出していたカードを覚えている
        using (var w = Open(claude, robot))
        {
            var v = (PopoverView)w.Controls[0];
            var compact = w.Size;
            Click(v, 460, 30, 2);
            RenderAt(v, 96);
            Click(v, 240, 35);
            Check(w.Size == compact, "detail I9: the compact button goes back to the compact size");
            v.ToggleLayout();
            Check(w.Height == 157 + RobotCardHeight + 16, "detail I9: toggling again shows the same card");
        }

        // I10 カードの中のダブルクリックは縮小表示へ戻る
        using (var w = Open(claude, robot))
        {
            var v = w.Controls[0];
            var compact = w.Size;
            Click(v, 460, 30, 2);
            Click(v, 200, 300, 2);
            Check(w.Size == compact, "detail I10: a double click in the card goes back to the compact view");
        }

        // I11 合計の棒の色
        Color RobotBar(ProviderSnapshot r, int x, int y)
        {
            using var w = Open(claude, r);
            var v = w.Controls[0];
            Click(v, 460, 30, 2);
            return Pixel(v, x, y);
        }
        Check(RobotBar(MakeRobot(now, 50), 45, 219).ToArgb() == RobotAccentColor.ToArgb(), "detail I11: total bar at 50%");
        Check(RobotBar(MakeRobot(now, 89.9), 45, 219).ToArgb() == RobotAccentColor.ToArgb(), "detail I11: total bar at 89.9%");
        Check(RobotBar(MakeRobot(now, 90), 45, 219).ToArgb() == RobotErrorColor.ToArgb(), "detail I11: total bar at 90% is red");
        Check(RobotBar(MakeRobot(now, geminiPercent: 95), 45, 296).ToArgb() == RobotAccentColor.ToArgb(), "detail I11b: part bar is never red");
        var noNumber = RobotBar(MakeRobot(now, geminiPercent: null, geminiValue: "—"), 45, 296).ToArgb();
        Check(noNumber != RobotAccentColor.ToArgb() && noNumber != RobotErrorColor.ToArgb(), "detail I11c: a part without a number has no bar");

        // I12 3 枚。クリックのたびに高さと点が変わる
        using (var w = Open(claude, openai, robot))
        {
            var v = w.Controls[0];
            Click(v, 100, 30, 2);
            var heights = new List<int> { w.Height };
            // 点 i の中心は x = 192 + 14 * i + 3
            Color Dot(int i, int cardHeight) => Pixel(v, 192 + 14 * i + 3, 91 + cardHeight + 8);
            Check(Dot(0, ClaudeCardHeight).ToArgb() == ClaudeAccentColor.ToArgb() && Dot(1, ClaudeCardHeight).ToArgb() != OpenAIAccentColor.ToArgb() && Dot(2, ClaudeCardHeight).ToArgb() != OpenAIAccentColor.ToArgb(), "detail I12: three dots, the first is lit");
            RenderAt(v, 96);
            Click(v, 200, 300);
            heights.Add(w.Height);
            Check(Dot(1, 420).ToArgb() == OpenAIAccentColor.ToArgb() && Dot(0, 420).ToArgb() != ClaudeAccentColor.ToArgb() && Dot(2, 420).ToArgb() != OpenAIAccentColor.ToArgb(), "detail I12: the second dot is lit on the OpenAI card");
            RenderAt(v, 96);
            Click(v, 200, 300);
            heights.Add(w.Height);
            Check(Dot(2, RobotCardHeight).ToArgb() == RobotAccentColor.ToArgb() && Dot(1, RobotCardHeight).ToArgb() != OpenAIAccentColor.ToArgb(), "detail I12: the third dot is lit on the robot card");
            RenderAt(v, 96);
            Click(v, 200, 300);
            heights.Add(w.Height);
            Check(heights.SequenceEqual([157 + ClaudeCardHeight + 16, 593, 559, 157 + ClaudeCardHeight + 16]), "detail I12: the height changes with each click");

            // I16 ロボットのカードを出している間に提供元が減ったら、残っている最後のカードを出す
            RenderAt(v, 96);
            Click(v, 200, 300);
            RenderAt(v, 96);
            Click(v, 200, 300);
            Check(w.Height == 559, "detail I16: the robot card is on show");
            w.SetSnapshots([claude, openai], "");
            // 点が 2 つのとき、2 つ目の中心は x = 216
            Check(w.Size == new Size(420, 593) && Pixel(v, 216, 91 + 420 + 8).ToArgb() == OpenAIAccentColor.ToArgb(), "detail I16: with the robot gone the last card left is shown");
            w.SetSnapshots([claude], "");
            Check(w.Size == new Size(420, 157 + ClaudeCardHeight), "detail I16: with one provider left its card is shown without dots");
        }

        // I17 縮小表示では、カードのある高さへポインタが行っても手の形にしない（窓を引きずっている間）
        using (var w = Open(claude, robot))
        {
            var v = w.Controls[0];
            RenderAt(v, 96);
            move.Invoke(v, [new MouseEventArgs(MouseButtons.None, 0, 200, 300, 0)]);
            Check(v.Cursor == Cursors.Default, "detail I17: no hand in the compact view");
        }
    }

    // ---- E. 提供元の並び（TrayApplicationContext.BuildProviders） ----
    private static void ProviderOrderChecks()
    {
        var dir = Path.Combine(Path.GetTempPath(), "aiusagetray-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var http = new HttpClient();
            string Ids(string? json)
            {
                var path = Path.Combine(dir, "config.json");
                if (json is null) path = Path.Combine(dir, "missing.json");
                else File.WriteAllText(path, json);
                var ids = "";
                WithEnv([("CODEXBAR_CONFIG", path)], () =>
                    ids = string.Join(", ", TrayApplicationContext.BuildProviders(new ConfigLocator(), http).Select(p => p.Id)));
                return ids;
            }
            Check(Ids("""{"version":1,"providers":[{"id":"openai","enabled":false}]}""") == "claude, robot", "provider order: openai off leaves claude and robot");
            Check(Ids("""{"version":1,"providers":[{"id":"openai","enabled":false},{"id":"robot","enabled":false}]}""") == "claude", "provider order: robot off leaves claude");
            Check(Ids(null) == "claude, openai, robot", "provider order: no config enables everything");
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    // ---- G. Google の請求（GcpBillingClient） ----
    private const string TestClientEmail = "reader@test-proj.iam.gserviceaccount.com";
    private const string TokenOk = """{"access_token":"test-access-token","expires_in":3599,"token_type":"Bearer"}""";

    private static string BqRows(string a, string b, string c) =>
        "{\"jobComplete\":true,\"rows\":[{\"f\":[" + a + "," + b + "," + c + "]}]}";

    private static string BqOk(string month, string today, string currency) =>
        BqRows("{\"v\":\"" + month + "\"}", "{\"v\":\"" + today + "\"}", "{\"v\":\"" + currency + "\"}");

    // oauth2.googleapis.com と bigquery.googleapis.com の応答を分ける偽物。要求の URI・Authorization・本文を控える
    private sealed class FakeGoogle : HttpMessageHandler
    {
        public readonly List<(Uri Uri, string? Authorization, string Body)> Requests = new();
        public readonly List<(string Method, string? ContentType)> Sent = new();
        public int TokenStatus = 200, QueryStatus = 200;
        public string TokenBody = TokenOk;
        public string QueryBody = BqOk("212.4", "38.5", "JPY");
        public Exception? QueryThrows;
        public CancellationTokenSource? CancelOnQuery;

        public int Tokens => Requests.Count(r => r.Uri.Host == "oauth2.googleapis.com");
        public int Queries => Requests.Count(r => r.Uri.Host == "bigquery.googleapis.com");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.RequestUri!, request.Headers.Authorization?.ToString(), body));
            Sent.Add((request.Method.Method, request.Content?.Headers.ContentType?.MediaType));
            var isToken = request.RequestUri!.Host == "oauth2.googleapis.com";
            if (!isToken && CancelOnQuery is not null)
            {
                CancelOnQuery.Cancel();
                throw new OperationCanceledException("query cancelled", CancelOnQuery.Token);
            }
            if (!isToken && QueryThrows is not null) throw QueryThrows;
            var status = isToken ? TokenStatus : QueryStatus;
            return new HttpResponseMessage((System.Net.HttpStatusCode)status)
            {
                Content = new StringContent(isToken ? TokenBody : QueryBody, Encoding.UTF8, "application/json")
            };
        }
    }

    // テスト用の鍵のファイル。RSA は使い捨て。公開鍵で署名を確かめる
    private static string WriteKeyFile(string dir, RSA rsa, string name = "key.json")
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["client_email"] = TestClientEmail,
            ["private_key"] = rsa.ExportPkcs8PrivateKeyPem()
        }));
        return path;
    }

    private static void WithTempDir(Action<string> body)
    {
        var dir = Path.Combine(Path.GetTempPath(), "aiusagetray-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try { body(dir); }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    // 例外の文を取り出す。例外が出なければ null
    private static string? FetchError(FakeGoogle fake, GcpBillingSettings settings, DateTimeOffset? now = null)
    {
        using var http = new HttpClient(fake);
        try
        {
            GcpBillingClient.FetchMonthCostAsync(http, settings, new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), now ?? T0, default).GetAwaiter().GetResult();
            return null;
        }
        catch (InvalidOperationException ex) { return ex.Message; }
    }

    private static GcpCostSummary Fetch(FakeGoogle fake, GcpBillingSettings settings)
    {
        using var http = new HttpClient(fake);
        return GcpBillingClient.FetchMonthCostAsync(http, settings, new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), T0, default).GetAwaiter().GetResult();
    }

    private static byte[] Base64UrlDecode(string text)
    {
        var s = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }

    private static void GcpBillingChecks()
    {
        var envBoth = new[] { (GcpBillingClient.KeyFileEnv, (string?)@"C:\k.json"), (GcpBillingClient.TableEnv, (string?)"p.d.t") };
        var noEnv = new[] { (GcpBillingClient.KeyFileEnv, (string?)null), (GcpBillingClient.TableEnv, (string?)null) };
        var cfg = new ProviderConfig { Id = "robot", KeyFile = @"C:\c.json", BillingTable = "a.b.c" };

        // G1〜G5 設定の読み方
        WithEnv(envBoth, () => Check(GcpBillingClient.ResolveSettings(null) == new GcpBillingSettings(@"C:\k.json", "p.d.t"), "gcp G1: both environment variables give the settings"));
        WithEnv([(GcpBillingClient.KeyFileEnv, @"C:\k.json"), (GcpBillingClient.TableEnv, null)], () =>
            Check(GcpBillingClient.ResolveSettings(null) is null, "gcp G2: only a key file gives no settings"));
        WithEnv(noEnv, () => Check(GcpBillingClient.ResolveSettings(cfg) == new GcpBillingSettings(@"C:\c.json", "a.b.c"), "gcp G3: the config is used without the environment"));
        WithEnv(envBoth, () => Check(GcpBillingClient.ResolveSettings(cfg) == new GcpBillingSettings(@"C:\k.json", "p.d.t"), "gcp G4: the environment comes before the config"));
        WithEnv([(GcpBillingClient.KeyFileEnv, @"  C:\k.json "), (GcpBillingClient.TableEnv, "  p.d.t\t")], () =>
            Check(GcpBillingClient.ResolveSettings(null) == new GcpBillingSettings(@"C:\k.json", "p.d.t"), "gcp G5: surrounding spaces are dropped"));
        WithEnv(noEnv, () => Check(GcpBillingClient.ResolveSettings(null) is null && GcpBillingClient.ResolveSettings(new ProviderConfig()) is null,
            "gcp G2b: nothing anywhere gives no settings"));

        // G6・G7 表の名前の形
        Check(GcpBillingClient.IsValidTable("p.d.t") && GcpBillingClient.IsValidTable("my-proj.billing_export.gcp_billing_export_v1_0123AB_CDEF45_678901"), "gcp G6: valid table names");
        foreach (var bad in new string?[] { "p.d", "p.d.t.x", "p..t", "p.d.t t", "p.d.t`", "p.d.t;", "", null })
            Check(!GcpBillingClient.IsValidTable(bad), $"gcp G7: invalid table name '{bad ?? "null"}'");

        WithTempDir(dir =>
        {
            using var rsa = RSA.Create(2048);
            var keyPath = WriteKeyFile(dir, rsa);
            var good = new GcpBillingSettings(keyPath, "my-proj.ds.tbl");

            // G8 表の名前が違う
            var fake = new FakeGoogle();
            Check(FetchError(fake, good with { Table = "p.d" }) == "表の名前の形が違います" && fake.Requests.Count == 0, "gcp G8: a bad table name stops before any request");

            // G9 鍵のファイルが無い
            fake = new FakeGoogle();
            Check(FetchError(fake, good with { KeyFilePath = Path.Combine(dir, "nothing.json") }) == "鍵のファイルが見つかりません" && fake.Requests.Count == 0, "gcp G9: a missing key file stops before any request");

            // G10 鍵のファイルが読めない
            var broken = Path.Combine(dir, "broken.json");
            File.WriteAllText(broken, "{");
            var shortKey = Path.Combine(dir, "short.json");
            File.WriteAllText(shortKey, "{\"client_email\":\"" + TestClientEmail + "\",\"private_key\":\"x\"}");
            var noEmail = Path.Combine(dir, "noemail.json");
            File.WriteAllText(noEmail, "{\"private_key\":\"x\"}");
            // 鍵は正しいが、client_email が空
            var emptyEmail = Path.Combine(dir, "emptyemail.json");
            File.WriteAllText(emptyEmail, File.ReadAllText(good.KeyFilePath).Replace(TestClientEmail, ""));
            // 取り込めるが署名できない鍵（公開鍵だけ）
            var publicOnly = Path.Combine(dir, "publiconly.json");
            using (var other = RSA.Create(2048))
                File.WriteAllText(publicOnly, JsonSerializer.Serialize(new Dictionary<string, string>
                {
                    ["client_email"] = TestClientEmail,
                    ["private_key"] = other.ExportSubjectPublicKeyInfoPem()
                }));
            foreach (var path in new[] { broken, shortKey, noEmail, emptyEmail, publicOnly })
            {
                fake = new FakeGoogle();
                Check(FetchError(fake, good with { KeyFilePath = path }) == "鍵のファイルを読めません" && fake.Requests.Count == 0, $"gcp G10: an unreadable key file ({Path.GetFileName(path)}) stops before any request");
            }

            // G11 通信の中身
            fake = new FakeGoogle();
            Fetch(fake, good);
            Check(fake.Requests.Count == 2, "gcp G11: two requests");
            var (tokenUri, _, tokenBody) = fake.Requests[0];
            Check(tokenUri.ToString() == "https://oauth2.googleapis.com/token", "gcp G11: the token request goes to the fixed address");
            var form = System.Web.HttpUtility.ParseQueryString(tokenBody);
            Check(form["grant_type"] == "urn:ietf:params:oauth:grant-type:jwt-bearer", "gcp G11: grant_type");
            var parts = (form["assertion"] ?? "").Split('.');
            Check(parts.Length == 3, "gcp G11: the assertion has three parts");
            using var header = JsonDocument.Parse(Base64UrlDecode(parts[0]));
            Check(header.RootElement.GetProperty("alg").GetString() == "RS256" && header.RootElement.GetProperty("typ").GetString() == "JWT", "gcp G11: the JWT header");
            using var claims = JsonDocument.Parse(Base64UrlDecode(parts[1]));
            var c = claims.RootElement;
            Check(c.GetProperty("iss").GetString() == TestClientEmail, "gcp G11: iss is the client email");
            Check(c.GetProperty("scope").GetString() == "https://www.googleapis.com/auth/bigquery", "gcp G11: scope");
            Check(c.GetProperty("aud").GetString() == "https://oauth2.googleapis.com/token", "gcp G11: aud");
            Check(c.GetProperty("iat").GetInt64() == 1797987600 && c.GetProperty("exp").GetInt64() == 1797991200, "gcp G11: iat is now and exp is an hour later");
            Check(rsa.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), Base64UrlDecode(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
                "gcp G11: the signature verifies with the public key");
            Check(!parts[0].Contains('=') && !parts[1].Contains('=') && !parts[2].Contains('=') && !parts[2].Contains('+') && !parts[2].Contains('/'), "gcp G11: base64url without padding");
            var (queryUri, queryAuth, queryBody) = fake.Requests[1];
            Check(queryUri.ToString() == "https://bigquery.googleapis.com/bigquery/v2/projects/my-proj/queries", "gcp G11: the query goes to the project of the table");
            Check(queryAuth == "Bearer test-access-token", "gcp G11: the query carries the access token");
            using var q = JsonDocument.Parse(queryBody);
            var qr = q.RootElement;
            Check(!qr.GetProperty("useLegacySql").GetBoolean() && qr.GetProperty("parameterMode").GetString() == "NAMED" && qr.GetProperty("timeoutMs").GetInt32() == 15000, "gcp G11: query options");
            var sql = qr.GetProperty("query").GetString()!;
            Check(sql.Contains("`my-proj.ds.tbl`") && sql.Contains("usage_start_time >= @month") && sql.Contains("'%gemini%'") && sql.Contains("'%generative language%'"), "gcp G11: the query text");
            var ps = qr.GetProperty("queryParameters").EnumerateArray().ToDictionary(p => p.GetProperty("name").GetString()!, p => p.GetProperty("parameterValue").GetProperty("value").GetString());
            Check(ps["month"] == "2026-12-01 00:00:00+00:00" && ps["today"] == "2026-12-23 00:00:00+00:00", "gcp G11: month and today parameters are in UTC");

            // G12〜G14 応答の読み方
            var got = Fetch(new FakeGoogle(), good);
            Check(got.MonthCost == 212.4m && got.TodayCost == 38.5m && got.Currency == "JPY", "gcp G12: month, today and currency");
            got = Fetch(new FakeGoogle { QueryBody = BqRows("{\"v\":null}", "{\"v\":null}", "{\"v\":null}") }, good);
            Check(got.MonthCost == 0m && got.TodayCost == 0m && got.Currency == "", "gcp G13: null values are zero");
            got = Fetch(new FakeGoogle { QueryBody = "{\"jobComplete\":true}" }, good);
            Check(got.MonthCost == 0m && got.TodayCost == 0m && got.Currency == "", "gcp G13: no rows is zero");
            got = Fetch(new FakeGoogle { QueryBody = BqOk("1.5E-05", "0", "USD") }, good);
            Check(got.MonthCost == 0.000015m && got.Currency == "USD", "gcp G14: an exponent form is read");

            // G15〜G17 問い合わせの失敗
            Check(FetchError(new FakeGoogle { QueryBody = "{\"jobComplete\":false}" }, good) == "問い合わせが時間内に終わりません", "gcp G15: an unfinished job");
            Check(FetchError(new FakeGoogle { QueryStatus = 403, QueryBody = "{\"error\":{\"message\":\"Access Denied: no permission\"}}" }, good) == "HTTP 403: Access Denied: no permission", "gcp G16: the error message is shown");
            Check(FetchError(new FakeGoogle { QueryStatus = 500, QueryBody = "{}" }, good)!.StartsWith("HTTP 500"), "gcp G17: an error without a message");

            // G18 トークンの口の失敗。鍵も assertion も文に出さない
            fake = new FakeGoogle { TokenStatus = 400, TokenBody = "{\"error\":\"invalid_grant\"}" };
            var error = FetchError(fake, good)!;
            var assertion = System.Web.HttpUtility.ParseQueryString(fake.Requests[0].Body)["assertion"]!;
            Check(error.StartsWith("HTTP 400") && fake.Queries == 0, "gcp G18: a token failure stops before the query");
            Check(!error.Contains(assertion) && !error.Contains("PRIVATE KEY") && !error.Contains(parts[2]), "gcp G18: the message has no assertion and no key");

            // G19 トークンが無い
            var noToken = new FakeGoogle { TokenBody = "{}" };
            Check(FetchError(noToken, good) == "トークンを受け取れません" && noToken.Queries == 0, "gcp G19: no access token in the response");
            foreach (var body in new[] { "{\"access_token\":\"\"}", "{\"access_token\":123}", "not json" })
            {
                noToken = new FakeGoogle { TokenBody = body };
                Check(FetchError(noToken, good) == "トークンを受け取れません" && noToken.Queries == 0, $"gcp G19: a token response of '{body}' is refused");
            }

            // G20 要求の形（メソッド・本文の種類・問い合わせの文・引数の型）
            fake = new FakeGoogle();
            Fetch(fake, good);
            Check(fake.Sent[0] == ("POST", "application/x-www-form-urlencoded") && fake.Sent[1] == ("POST", "application/json"), "gcp G20: both requests are POST with the right content type");
            using (var sentQuery = JsonDocument.Parse(fake.Requests[1].Body))
            {
                Check(sentQuery.RootElement.GetProperty("query").GetString() ==
                      "SELECT IFNULL(SUM(cost), 0) AS month_cost, IFNULL(SUM(IF(usage_start_time >= @today, cost, 0)), 0) AS today_cost, ANY_VALUE(currency) AS currency "
                      + "FROM `my-proj.ds.tbl` WHERE usage_start_time >= @month "
                      + "AND (LOWER(service.description) LIKE '%gemini%' OR LOWER(service.description) LIKE '%generative language%')",
                    "gcp G20: the whole query text");
                Check(sentQuery.RootElement.GetProperty("maxResults").GetInt32() == 1, "gcp G20: one row is asked for");
                Check(sentQuery.RootElement.GetProperty("queryParameters").EnumerateArray().All(p => p.GetProperty("parameterType").GetProperty("type").GetString() == "TIMESTAMP")
                      && sentQuery.RootElement.GetProperty("queryParameters").GetArrayLength() == 2, "gcp G20: two TIMESTAMP parameters");
            }

            // G20b 鍵のファイルに別の token_uri があっても、送り先は変えない
            var otherUri = Path.Combine(dir, "otheruri.json");
            File.WriteAllText(otherUri, File.ReadAllText(good.KeyFilePath).TrimEnd('}') + ",\"token_uri\":\"https://example.invalid/token\"}");
            fake = new FakeGoogle();
            Fetch(fake, good with { KeyFilePath = otherUri });
            using (var sentClaims = JsonDocument.Parse(Base64UrlDecode(System.Web.HttpUtility.ParseQueryString(fake.Requests[0].Body)["assertion"]!.Split('.')[1])))
                Check(fake.Requests[0].Uri.ToString() == "https://oauth2.googleapis.com/token" && sentClaims.RootElement.GetProperty("aud").GetString() == "https://oauth2.googleapis.com/token",
                    "gcp G20b: a token_uri in the key file is not used");

            // G21 月の初めと今日は、時差つきの時刻でも UTC で送る
            fake = new FakeGoogle();
            using (var http = new HttpClient(fake))
                GcpBillingClient.FetchMonthCostAsync(http, good, new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(9)),
                    new DateTimeOffset(2026, 12, 23, 5, 0, 0, TimeSpan.FromHours(9)), default).GetAwaiter().GetResult();
            using (var sentQuery = JsonDocument.Parse(fake.Requests[1].Body))
            {
                var sentParams = sentQuery.RootElement.GetProperty("queryParameters").EnumerateArray().ToDictionary(p => p.GetProperty("name").GetString()!, p => p.GetProperty("parameterValue").GetProperty("value").GetString());
                Check(sentParams["month"] == "2026-12-01 00:00:00+00:00" && sentParams["today"] == "2026-12-22 00:00:00+00:00", "gcp G21: an offset time is sent as the UTC month start and the UTC day");
            }

            // G22 失敗の文。本文に message が無い・空・JSON でないときは、状態と理由だけ
            Check(FetchError(new FakeGoogle { QueryStatus = 500, QueryBody = "{}" }, good) == "HTTP 500 Internal Server Error", "gcp G22: a query error without a message");
            Check(FetchError(new FakeGoogle { QueryStatus = 403, QueryBody = "{\"error\":{\"message\":\"\"}}" }, good) == "HTTP 403 Forbidden", "gcp G22: a query error with an empty message");
            Check(FetchError(new FakeGoogle { QueryStatus = 502, QueryBody = "<html>bad gateway</html>" }, good) == "HTTP 502 Bad Gateway", "gcp G22: a query error that is not JSON");
            Check(FetchError(new FakeGoogle { TokenStatus = 401, TokenBody = "{\"error\":\"invalid_client\"}" }, good) == "HTTP 401 Unauthorized", "gcp G22: a token error shows the status and the reason only");

            // G23 列が足りない行でも読む
            got = Fetch(new FakeGoogle { QueryBody = "{\"jobComplete\":true,\"rows\":[{\"f\":[{\"v\":\"12.5\"},{\"v\":\"1.5\"}]}]}" }, good);
            Check(got.MonthCost == 12.5m && got.TodayCost == 1.5m && got.Currency == "", "gcp G23: a row without the currency cell");

            // G24 小数点が「,」の地域の設定でも、額は同じに読む
            var culture = System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
                got = Fetch(new FakeGoogle { QueryBody = BqOk("1234.5", "0.25", "JPY") }, good);
                Check(got.MonthCost == 1234.5m && got.TodayCost == 0.25m, "gcp G24: amounts are read the same under a comma-decimal culture");
            }
            finally { System.Globalization.CultureInfo.CurrentCulture = culture; }

            // G25 鍵が空の鍵のファイル
            var emptyKey = Path.Combine(dir, "emptykey.json");
            File.WriteAllText(emptyKey, "{\"client_email\":\"" + TestClientEmail + "\",\"private_key\":\"\"}");
            fake = new FakeGoogle();
            Check(FetchError(fake, good with { KeyFilePath = emptyKey }) == "鍵のファイルを読めません" && fake.Requests.Count == 0, "gcp G25: an empty private key stops before any request");
        });

        // G26 設定の名前と、空白だけの環境変数
        Check(GcpBillingClient.KeyFileEnv == "AIUSAGETRAY_GCP_KEY_FILE" && GcpBillingClient.TableEnv == "AIUSAGETRAY_GCP_BILLING_TABLE", "gcp G26: the environment variable names are the documented ones");
        WithEnv([("AIUSAGETRAY_GCP_KEY_FILE", "  "), ("AIUSAGETRAY_GCP_BILLING_TABLE", "\t")], () =>
            Check(GcpBillingClient.ResolveSettings(cfg) == new GcpBillingSettings(@"C:\c.json", "a.b.c"), "gcp G26: blank environment variables fall back to the config"));

        // G27 表の名前に使える字の端
        Check(GcpBillingClient.IsValidTable("az.AZ.09") && GcpBillingClient.IsValidTable("a_-.z_-.0_-"), "gcp G27: the first and last letters and digits are allowed");
        foreach (var bad in new[] { "p.d.t{", "p.d.t:", "p.d.t@", "p.d.t/", "p.d.t[", "p.d.t\u3042", "p.d.t\uFF21" })
            Check(!GcpBillingClient.IsValidTable(bad), $"gcp G27: the character next to the allowed range is refused ('{bad}')");
    }

    // ---- H. ロボットの提供元（RobotUsageProvider） ----
    // OpenAI と Google の偽物を、host で振り分ける 1 つの handler
    private sealed class Both : HttpMessageHandler
    {
        public readonly FakeOpenAI OpenAI = new();
        public readonly FakeGoogle Google = new();
        public readonly FakeRate Rate = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var host = request.RequestUri!.Host;
            HttpMessageHandler target = host is "oauth2.googleapis.com" or "bigquery.googleapis.com" ? Google
                : host == "api.frankfurter.dev" ? Rate : OpenAI;
            return new HttpMessageInvoker(target, false).SendAsync(request, cancellationToken);
        }
    }

    // 為替の API の偽物。何も決めなければ 150 円を返す（前からある検査の額を変えないため）
    private sealed class FakeRate : HttpMessageHandler
    {
        public readonly List<Uri> Requests = new();
        public int Status = 200;
        public string Body = RateJson("150");
        public Exception? Throws;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            if (Throws is not null) throw Throws;
            return Task.FromResult(new HttpResponseMessage((System.Net.HttpStatusCode)Status)
            {
                Content = new StringContent(Body, Encoding.UTF8, "application/json")
            });
        }
    }

    private static string RateJson(string jpy) => "{\"amount\":1.0,\"base\":\"USD\",\"date\":\"2026-12-24\",\"rates\":{\"JPY\":" + jpy + "}}";

    // ---- K. 1 ドルの値（UsdJpyRate） ----
    private static void UsdJpyChecks()
    {
        var dec23 = new DateTimeOffset(2026, 12, 23, 1, 0, 0, TimeSpan.Zero);
        decimal Refresh(UsdJpyRate rate, FakeRate fake, string path, DateTimeOffset now)
        {
            using var http = new HttpClient(fake);
            rate.RefreshAsync(http, path, now, default).GetAwaiter().GetResult();
            return rate.Value;
        }

        Check(new UsdJpyRate().Value == 162m && UsdJpyRate.Fallback == 162m, "usdjpy K1: before anything is read the rate is 162 yen");
        Check(UsdJpyRate.Endpoint == "https://api.frankfurter.dev/v1/latest?base=USD&symbols=JPY" && UsdJpyRate.CacheFileName == "usdjpy.json", "usdjpy K1: the address and the file name are the documented ones");

        // K2 初めて：取りに行き、丸めて覚える。同じ月は取り直さない
        WithTempDir(dir =>
        {
            var path = Path.Combine(dir, "usdjpy.json");
            var fake = new FakeRate { Body = RateJson("161.95") };
            var rate = new UsdJpyRate();
            Check(Refresh(rate, fake, path, dec23) == 162m, "usdjpy K2: 161.95 is rounded to 162");
            Check(fake.Requests.Count == 1 && fake.Requests[0].AbsoluteUri == "https://api.frankfurter.dev/v1/latest?base=USD&symbols=JPY", "usdjpy K2: one request to the rate address");
            Check(File.ReadAllText(path) == "{\"month\":\"2026-12\",\"rate\":162}", "usdjpy K2: the month and the rate are written to the file");
            fake.Body = RateJson("170");
            Check(Refresh(rate, fake, path, new DateTimeOffset(2026, 12, 31, 23, 59, 59, TimeSpan.Zero)) == 162m && fake.Requests.Count == 1, "usdjpy K2: no new request until the last second of the UTC month");
            Check(Refresh(rate, fake, path, new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero)) == 170m && fake.Requests.Count == 2, "usdjpy K2: the first refresh of the next UTC month asks again");
            Check(File.ReadAllText(path) == "{\"month\":\"2027-01\",\"rate\":170}", "usdjpy K2: the file is replaced for the new month");
            // 月は UTC で数える。日本時間の 1/1 8:59 はまだ UTC の 12 月
            var jst = TimeSpan.FromHours(9);
            var other = new UsdJpyRate();
            var fake2 = new FakeRate { Body = RateJson("180") };
            File.WriteAllText(path, "{\"month\":\"2026-12\",\"rate\":162}");
            Check(Refresh(other, fake2, path, new DateTimeOffset(2027, 1, 1, 8, 59, 59, jst)) == 162m && fake2.Requests.Count == 0, "usdjpy K2: 8:59 JST on the 1st is still the old UTC month");
            Check(Refresh(other, fake2, path, new DateTimeOffset(2027, 1, 1, 9, 0, 0, jst)) == 180m && fake2.Requests.Count == 1, "usdjpy K2: 9:00 JST on the 1st is the new UTC month");
        });

        // K3 起動し直しても、ファイルの値を使う
        WithTempDir(dir =>
        {
            var path = Path.Combine(dir, "usdjpy.json");
            File.WriteAllText(path, "{\"month\":\"2026-12\",\"rate\":158}");
            var fake = new FakeRate { Body = RateJson("170") };
            Check(Refresh(new UsdJpyRate(), fake, path, dec23) == 158m && fake.Requests.Count == 0, "usdjpy K3: a rate saved for this month is used without a request");
        });

        // K4 取れない：前の月の値を使い続け、1 時間あけて取り直す
        WithTempDir(dir =>
        {
            var path = Path.Combine(dir, "usdjpy.json");
            File.WriteAllText(path, "{\"month\":\"2026-11\",\"rate\":155}");
            var fake = new FakeRate { Status = 500 };
            var rate = new UsdJpyRate();
            Check(Refresh(rate, fake, path, dec23) == 155m && fake.Requests.Count == 1, "usdjpy K4: a failed request keeps last month's rate");
            Check(File.ReadAllText(path) == "{\"month\":\"2026-11\",\"rate\":155}", "usdjpy K4: a failed request does not touch the file");
            Check(Refresh(rate, fake, path, dec23.AddMinutes(59).AddSeconds(59)) == 155m && fake.Requests.Count == 1, "usdjpy K4: no retry within the hour");
            Check(Refresh(rate, fake, path, dec23.AddHours(1)) == 155m && fake.Requests.Count == 2, "usdjpy K4: a retry after exactly one hour");
            Check(UsdJpyRate.RetryInterval == TimeSpan.FromHours(1), "usdjpy K4: the retry interval is one hour");
            // 時計が戻ったら待たない
            Check(Refresh(rate, fake, path, dec23.AddMinutes(-1)) == 155m && fake.Requests.Count == 3, "usdjpy K4: a clock that went back does not block the retry");
            fake.Status = 200;
            fake.Body = RateJson("160.4");
            Check(Refresh(rate, fake, path, dec23.AddHours(3)) == 160m && fake.Requests.Count == 4, "usdjpy K4: the next success replaces the rate");
            // 成功の後に次の月で失敗しても、待ち時間は前の失敗から数えない
            fake.Status = 500;
            var jan = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
            Check(Refresh(rate, fake, path, jan) == 160m && fake.Requests.Count == 5, "usdjpy K4: next month's failure keeps the rate");
        });

        // K4b 失敗の後に取れたら、待ち時間は消える（月が変わってすぐ取りに行く）
        WithTempDir(dir =>
        {
            var path = Path.Combine(dir, "usdjpy.json");
            var fake = new FakeRate { Status = 500 };
            var rate = new UsdJpyRate();
            var late = new DateTimeOffset(2026, 12, 31, 22, 30, 0, TimeSpan.Zero);
            Refresh(rate, fake, path, late);
            fake.Status = 200;
            Check(Refresh(rate, fake, path, late.AddHours(1)) == 150m && fake.Requests.Count == 2, "usdjpy K4b: the retry succeeds");
            fake.Body = RateJson("151");
            Check(Refresh(rate, fake, path, late.AddMinutes(90)) == 151m && fake.Requests.Count == 3, "usdjpy K4b: after a success the new month is asked at once");
        });

        // K5 取れず、覚えた値も無い：162 円
        WithTempDir(dir =>
        {
            var path = Path.Combine(dir, "usdjpy.json");
            foreach (var (fake, label) in new[]
                     {
                         (new FakeRate { Status = 404 }, "a 404"),
                         (new FakeRate { Throws = new HttpRequestException("no network") }, "a network error"),
                         (new FakeRate { Throws = new TaskCanceledException("timeout") }, "a timeout"),
                         (new FakeRate { Body = "not json" }, "a body that is not JSON"),
                         (new FakeRate { Body = "[]" }, "a body that is an array"),
                         (new FakeRate { Body = "{\"rates\":[]}" }, "rates that are not an object"),
                         (new FakeRate { Body = "{\"rates\":{\"EUR\":0.9}}" }, "rates without JPY"),
                         (new FakeRate { Body = RateJson("\"161.95\"") }, "a rate given as text"),
                         (new FakeRate { Body = RateJson("null") }, "a null rate")
                     })
            {
                Check(Refresh(new UsdJpyRate(), fake, path, dec23) == 162m && fake.Requests.Count == 1 && !File.Exists(path), $"usdjpy K5: {label} falls back to 162 yen and writes nothing");
            }
        });

        // K6 範囲の端（丸めた後で 50〜500 円）と丸め方
        WithTempDir(dir =>
        {
            var path = Path.Combine(dir, "usdjpy.json");
            foreach (var (body, expected) in new[] { ("49.4", 162m), ("49.5", 50m), ("500.4", 500m), ("500.5", 162m), ("0", 162m), ("-161", 162m), ("161.5", 162m), ("162.5", 163m), ("162.4", 162m) })
            {
                if (File.Exists(path)) File.Delete(path);
                Check(Refresh(new UsdJpyRate(), new FakeRate { Body = RateJson(body) }, path, dec23) == expected, $"usdjpy K6: a rate of {body} gives {expected}");
            }
            Check(UsdJpyRate.Min == 50m && UsdJpyRate.Max == 500m, "usdjpy K6: the accepted range is 50 to 500 yen");
        });

        // K7 覚えたファイルが読めない形なら、無いものとして取り直す
        WithTempDir(dir =>
        {
            var path = Path.Combine(dir, "usdjpy.json");
            foreach (var bad in new[] { "broken", "[]", "{\"month\":\"2026-12\"}", "{\"rate\":158}", "{\"month\":202612,\"rate\":158}", "{\"month\":\"2026-12\",\"rate\":\"158\"}", "{\"month\":\"2026-12\",\"rate\":49}", "{\"month\":\"2026-12\",\"rate\":501}" })
            {
                File.WriteAllText(path, bad);
                var fake = new FakeRate { Body = RateJson("171") };
                Check(Refresh(new UsdJpyRate(), fake, path, dec23) == 171m && fake.Requests.Count == 1, $"usdjpy K7: an unreadable file is fetched again ('{bad}')");
            }
            // 読めないファイルで、取るのにも失敗したら 162 円（前の値を引きずらない）
            File.WriteAllText(path, "{\"month\":\"2026-12\",\"rate\":501}");
            Check(Refresh(new UsdJpyRate(), new FakeRate { Status = 500 }, path, dec23) == 162m, "usdjpy K7: an unreadable file and a failed request give 162 yen");
            // 端の値は読む
            File.WriteAllText(path, "{\"month\":\"2026-12\",\"rate\":50}");
            Check(Refresh(new UsdJpyRate(), new FakeRate(), path, dec23) == 50m, "usdjpy K7: a saved rate of 50 is read");
            File.WriteAllText(path, "{\"month\":\"2026-12\",\"rate\":500}");
            Check(Refresh(new UsdJpyRate(), new FakeRate(), path, dec23) == 500m, "usdjpy K7: a saved rate of 500 is read");
        });

        // K8 ファイルの場所が変わったら読み直す。書けない場所でも、動いているあいだは覚えている
        WithTempDir(dir =>
        {
            var a = Path.Combine(dir, "a.json");
            var b = Path.Combine(dir, "b.json");
            File.WriteAllText(a, "{\"month\":\"2026-12\",\"rate\":158}");
            File.WriteAllText(b, "{\"month\":\"2026-12\",\"rate\":140}");
            var rate = new UsdJpyRate();
            var fake = new FakeRate();
            Check(Refresh(rate, fake, a, dec23) == 158m && Refresh(rate, fake, b, dec23) == 140m && fake.Requests.Count == 0, "usdjpy K8: another file path is read again");
            // 読めないファイルへ変わったら、前の場所の月と値を引きずらない
            var c = Path.Combine(dir, "c.json");
            File.WriteAllText(c, "broken");
            var failing = new FakeRate { Status = 500 };
            Check(Refresh(rate, failing, c, dec23) == 162m && failing.Requests.Count == 1, "usdjpy K8: an unreadable file at another path drops the old month and rate");
            // 場所が変わったら、失敗の後の待ち時間も数え直す
            var d = Path.Combine(dir, "d.json");
            Check(Refresh(rate, failing, d, dec23.AddMinutes(1)) == 162m && failing.Requests.Count == 2, "usdjpy K8: another path does not wait for the retry interval");
            var missing = Path.Combine(dir, "no-such-folder", "usdjpy.json");
            var fake2 = new FakeRate { Body = RateJson("166") };
            Check(Refresh(rate, fake2, missing, dec23) == 166m && Refresh(rate, fake2, missing, dec23) == 166m && fake2.Requests.Count == 1, "usdjpy K8: a rate that cannot be saved is still kept in memory");
        });

        // K9 取り消しは外へ出す
        WithTempDir(dir =>
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            using var http = new HttpClient(new FakeRate { Throws = new OperationCanceledException(cts.Token) });
            var thrown = false;
            try { new UsdJpyRate().RefreshAsync(http, Path.Combine(dir, "usdjpy.json"), dec23, cts.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { thrown = true; }
            Check(thrown, "usdjpy K9: a cancelled refresh is not swallowed");
        });

        // K10 ロボットの額に使われる。覚える場所は設定ファイルと同じフォルダ
        WithRobotConfig("test-admin-key", true, env =>
        {
            var net = new Both { Google = { QueryBody = BqOk("1.00", "0.10", "USD") }, Rate = { Body = RateJson("161.95") } };
            using var http = new HttpClient(net);
            var provider = new RobotUsageProvider(env.Locator, http, () => T0);
            var s = provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(s.Windows[1].Value == "¥162" && s.Windows[1].Summary == "Google の請求 $1.00 × 162 円（半日〜1 日遅れ）", "usdjpy K10: the Gemini dollars are converted at the fetched rate");
            Check(s.Windows[2].Value == "¥66" && s.Windows[2].Summary == "OpenAI の請求 $0.41 × 162 円 · 入力 310K ／ 出力 22K", "usdjpy K10: the GPT dollars are converted at the fetched rate");
            Check(s.Summary == "今月 ¥228 / 上限 ¥3,000" && s.Windows[0].Summary == "今日 ¥34\u3000／\u3000上限まで ¥2,772", "usdjpy K10: the total and today use the fetched rate");
            Check(File.ReadAllText(Path.Combine(Path.GetDirectoryName(env.ConfigPath)!, "usdjpy.json")) == "{\"month\":\"2026-12\",\"rate\":162}", "usdjpy K10: the rate is saved next to the config file");
            provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(net.Rate.Requests.Count == 1 && net.OpenAI.Requests.Count == 4, "usdjpy K10: the rate is asked once, not at every refresh");
        });

        // K11 為替が取れなくても、額は 162 円で出る（状態は正常のまま）
        WithRobotConfig(null, true, env =>
        {
            var net = new Both { Google = { QueryBody = BqOk("2.00", "0", "USD") }, Rate = { Status = 500 } };
            using var http = new HttpClient(net);
            var s = FetchRobot(env, http);
            Check(s.Status == ProviderStatus.Available && s.Windows[1].Value == "¥324", "usdjpy K11: a failed rate request leaves the robot card on 162 yen");
        });
    }

    // 一時フォルダの設定ファイルと鍵のファイル。robot に keyFile・billingTable を書く（gemini が false なら書かない）
    private sealed class RobotEnv(string dir, string? openAiKey, bool gemini)
    {
        public string ConfigPath { get; } = Path.Combine(dir, "config.json");
        public string KeyPath { get; set; } = "";
        public bool Gemini { get; set; } = gemini;
        public ConfigLocator Locator => new();

        public void Write(string table = "my-proj.ds.tbl")
        {
            var robot = new Dictionary<string, object?> { ["id"] = "robot", ["enabled"] = true };
            if (Gemini)
            {
                robot["keyFile"] = KeyPath;
                robot["billingTable"] = table;
            }
            var openai = new Dictionary<string, object?> { ["id"] = "openai", ["enabled"] = false, ["apiKey"] = openAiKey };
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["version"] = 1,
                ["providers"] = new[] { openai, robot }
            }));
        }
    }

    private static void WithRobotConfig(string? openAiKey, bool gemini, Action<RobotEnv> body, string? projectId = null)
    {
        WithTempDir(dir =>
        {
            using var rsa = RSA.Create(2048);
            var env = new RobotEnv(dir, openAiKey, gemini) { KeyPath = WriteKeyFile(dir, rsa) };
            env.Write();
            WithEnv([("CODEXBAR_CONFIG", env.ConfigPath), ("OPENAI_ADMIN_KEY", null), ("OPENAI_PROJECT_ID", projectId),
                     (GcpBillingClient.KeyFileEnv, null), (GcpBillingClient.TableEnv, null)], () => body(env));
        });
    }

    private static ProviderSnapshot FetchRobot(RobotEnv env, HttpClient http, Func<DateTimeOffset>? clock = null) =>
        new RobotUsageProvider(env.Locator, http, clock ?? (() => T0)).FetchAsync(default).GetAwaiter().GetResult();

    private static void RobotProviderChecks()
    {
        const string Dot = "  ·  ";
        // H1 両方ある
        WithRobotConfig("test-admin-key", true, env =>
        {
            var net = new Both { Google = { QueryBody = BqOk("150", "38", "JPY") } };
            using var http = new HttpClient(net);
            var provider = new RobotUsageProvider(env.Locator, http, () => T0);
            var s = provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(s.Status == ProviderStatus.Available && s.ProviderId == "robot" && s.DisplayName == "ロボット" && s.Plan == "概算", "robot provider H1: status, id, name and plan");
            Check(s.RefreshedAt == T0, "robot provider H1: the snapshot carries the time of the fetch");
            Check(s.Summary == "今月 ¥212 / 上限 ¥3,000", "robot provider H1: summary");
            Check(s.Details == "ロボット 今月 ¥212（概算）" + Dot + "Gemini ¥150" + Dot + "GPT ¥62" + Dot + "今日 ¥55", "robot provider H1: details");
            Check(s.Windows.Count == 3, "robot provider H1: three windows");
            var w0 = s.Windows[0];
            Check(w0.Name == "今月の合計" && w0.Value == "¥212" && w0.Kind == WindowKind.RobotTotal && Near(w0.UsedPercent!.Value, 7.05, 0.001), "robot provider H1: total window");
            Check(w0.Summary == "今日 ¥55\u3000／\u3000上限まで ¥2,788", "robot provider H1: total window summary");
            var w1 = s.Windows[1];
            Check(w1.Name == "Gemini（Google）" && w1.Value == "¥150" && w1.Kind == WindowKind.RobotPart && Near(w1.UsedPercent!.Value, 70.92, 0.01), "robot provider H1: Gemini window");
            Check(w1.Summary == "Google の請求（半日〜1 日遅れ）", "robot provider H1: Gemini window summary");
            var w2 = s.Windows[2];
            Check(w2.Name == "GPT（OpenAI）" && w2.Value == "¥62" && w2.Kind == WindowKind.RobotPart && Near(w2.UsedPercent!.Value, 29.08, 0.01), "robot provider H1: GPT window");
            Check(w2.Summary == "OpenAI の請求 $0.41 × 150 円 · 入力 310K ／ 出力 22K", "robot provider H1: GPT window summary");
            Check(Near(w0.Amount!.Value, 211.5) && Near(w1.Amount!.Value, 150) && Near(w2.Amount!.Value, 61.5), "robot amount R1: the unrounded yen of total, Gemini and GPT");
            Check(net.OpenAI.Requests.Count == 2 && net.OpenAI.Requests.All(r => r.Authorization == "Bearer test-admin-key") && net.OpenAI.Requests.All(r => r.Uri.Query.Contains("start_time=1796083200")),
                "robot provider H1: two OpenAI requests with the key and the start of the month");
            // 通信しない更新
            var again = provider.Current(T0);
            Check(again.Summary == "今月 ¥212 / 上限 ¥3,000" && net.OpenAI.Requests.Count == 2 && net.Google.Requests.Count == 2, "robot provider H1: Current does not call anyone");
            using var sent = JsonDocument.Parse(net.Google.Requests[1].Body);
            Check(sent.RootElement.GetProperty("queryParameters").EnumerateArray().Any(p => p.GetProperty("name").GetString() == "month"
                      && p.GetProperty("parameterValue").GetProperty("value").GetString() == "2026-12-01 00:00:00+00:00"), "robot provider H1: the Google query starts at the UTC month start");
        });

        // H2 Gemini が USD、OpenAI の鍵なし
        WithRobotConfig(null, true, env =>
        {
            var net = new Both { Google = { QueryBody = BqOk("1.00", "0.10", "USD") } };
            using var http = new HttpClient(net);
            var s = FetchRobot(env, http);
            Check(s.Windows[1].Value == "¥150" && s.Windows[1].Summary == "Google の請求 $1.00 × 150 円（半日〜1 日遅れ）", "robot provider H2: a USD amount is converted at 150 yen");
            Check(s.Windows[0].Summary == "今日 ¥15\u3000／\u3000上限まで ¥2,850", "robot provider H2: total window summary");
            Check(s.Windows[2].Value == "—" && s.Windows[2].UsedPercent is null && s.Windows[2].Summary == "管理用の鍵（OPENAI_ADMIN_KEY）が未設定" && net.OpenAI.Requests.Count == 0,
                "robot provider H2: GPT is not configured and not called");
            Check(s.Windows[2].Amount is null && Near(s.Windows[0].Amount!.Value, 150), "robot amount R2: without an OpenAI key the GPT amount is null and the total is Gemini");
            Check(s.Details == "ロボット 今月 ¥150（概算）" + Dot + "Gemini ¥150" + Dot + "GPT 未設定" + Dot + "今日 ¥15", "robot provider H2: details");
        });

        // H3 Gemini の設定なし
        WithRobotConfig("test-admin-key", false, env =>
        {
            var net = new Both();
            using var http = new HttpClient(net);
            var s = FetchRobot(env, http);
            Check(s.Status == ProviderStatus.Available && s.Summary == "今月 ¥62 / 上限 ¥3,000", "robot provider H3: GPT only summary");
            Check(s.Windows[1].Value == "—" && s.Windows[1].UsedPercent is null && s.Windows[1].Summary == "請求の書き出し（BigQuery）が未設定", "robot provider H3: Gemini window is not configured");
            Check(Near(s.Windows[2].UsedPercent!.Value, 100) && net.Google.Requests.Count == 0, "robot provider H3: no request goes to Google");
            Check(s.Details == "ロボット 今月 ¥62（概算）" + Dot + "Gemini 未設定" + Dot + "GPT ¥62" + Dot + "今日 ¥17", "robot provider H3: details");
            Check(s.Windows[1].Amount is null && Near(s.Windows[0].Amount!.Value, 61.5), "robot amount R3: without Gemini settings the Gemini amount is null and the total is GPT");
        });

        // R5 Gemini の端数のある額（USD 1.01 × 150 = 151.5 円）
        WithRobotConfig(null, true, env =>
        {
            using var http = new HttpClient(new Both { Google = { QueryBody = BqOk("1.01", "0", "USD") } });
            var s = FetchRobot(env, http);
            Check(Near(s.Windows[1].Amount!.Value, 151.5), "robot amount R5: the Gemini amount is not rounded");
        });

        // R4 どちらの額も取れていない（OpenAI は失敗、Gemini は未設定）
        WithRobotConfig("test-admin-key", false, env =>
        {
            using var http = new HttpClient(new Both { OpenAI = { CostsStatus = 401 } });
            var s = FetchRobot(env, http);
            Check(s.Windows[0].Amount is null && s.Windows[0].Value == "¥0", "robot amount R4: with no amount at all the total amount is null");
        });

        // H4 どちらも設定なし
        WithRobotConfig(null, false, env =>
        {
            var net = new Both();
            using var http = new HttpClient(net);
            var s = FetchRobot(env, http);
            Check(s.Status == ProviderStatus.Unavailable && s.Summary == "Google の請求の設定も OpenAI の鍵もありません" && s.Details == "" && s.Windows.Count == 0
                  && net.OpenAI.Requests.Count == 0 && net.Google.Requests.Count == 0, "robot provider H4: nothing to show");
            Check(s.Plan == "概算", "robot provider H4: the plan label stays");
            // 時計を渡さなければ、いまの時刻を使う
            var before = DateTimeOffset.Now;
            var real = new RobotUsageProvider(env.Locator, http).FetchAsync(default).GetAwaiter().GetResult();
            Check(real.RefreshedAt >= before && real.RefreshedAt <= DateTimeOffset.Now, "robot provider H4: without a clock the current time is used");
        });

        // H5 Google の問い合わせが 403
        WithRobotConfig("test-admin-key", true, env =>
        {
            var net = new Both { Google = { QueryStatus = 403, QueryBody = "{\"error\":{\"message\":\"Access Denied: no permission\"}}" } };
            using var http = new HttpClient(net);
            var s = FetchRobot(env, http);
            Check(s.Status == ProviderStatus.Warning && s.Summary == "今月 ¥62 / 上限 ¥3,000" && s.Windows[1].Value == "—", "robot provider H5: a Google failure is a warning");
            Check(s.Windows[1].Summary == "Google の取得に失敗: HTTP 403: Access Denied: no permission", "robot provider H5: the Google failure text");
            Check(s.Details == "ロボット 今月 ¥62（概算）" + Dot + "Gemini 取得失敗" + Dot + "GPT ¥62" + Dot + "今日 ¥17", "robot provider H5: details name the failure");
        });

        // H6 OpenAI の額が 401
        WithRobotConfig("test-admin-key", true, env =>
        {
            var net = new Both { OpenAI = { CostsStatus = 401 }, Google = { QueryBody = BqOk("150", "0", "JPY") } };
            using var http = new HttpClient(net);
            var s = FetchRobot(env, http);
            Check(s.Status == ProviderStatus.Warning && s.Summary == "今月 ¥150 / 上限 ¥3,000" && Near(s.Windows[1].UsedPercent!.Value, 100), "robot provider H6: an OpenAI failure keeps Gemini");
            Check(s.Windows[2].Value == "—" && s.Windows[2].Summary.StartsWith("OpenAI の取得に失敗: ") && !s.Windows[2].Summary.Contains("test-admin-key"), "robot provider H6: failure text has no key");
            Check(s.Details == "ロボット 今月 ¥150（概算）" + Dot + "Gemini ¥150" + Dot + "GPT 取得失敗" + Dot + "今日 ¥0", "robot provider H6: details name the failure");
        });

        // H7 通貨が未対応
        WithRobotConfig(null, true, env =>
        {
            var net = new Both { Google = { QueryBody = BqOk("10", "1", "EUR") } };
            using var http = new HttpClient(net);
            var s = FetchRobot(env, http);
            Check(s.Status == ProviderStatus.Warning && s.Windows[1].Summary == "Google の取得に失敗: 通貨 EUR は未対応" && s.Windows[1].Value == "—", "robot provider H7: an unsupported currency fails");
        });

        // H8 まだ取っていない
        WithRobotConfig("test-admin-key", true, env =>
        {
            var net = new Both();
            using var http = new HttpClient(net);
            var s = new RobotUsageProvider(env.Locator, http, () => T0).Current(T0);
            Check(s.Status == ProviderStatus.Pending && s.Summary == "確認中" && s.Windows.Count == 0 && net.OpenAI.Requests.Count == 0 && net.Google.Requests.Count == 0, "robot provider H8: before the first fetch it is pending");
            Check(s.Plan == "概算" && s.Details == "", "robot provider H8: the plan label stays and there are no details");
        });

        // H9 Gemini は 30 分に 1 回、OpenAI は毎回
        WithRobotConfig("test-admin-key", true, env =>
        {
            var net = new Both();
            using var http = new HttpClient(net);
            var clock = T0;
            var provider = new RobotUsageProvider(env.Locator, http, () => clock);
            provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(net.Google.Requests.Count == 2, "robot provider H9: the first fetch calls Google");
            provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(net.Google.Requests.Count == 2 && net.OpenAI.Requests.Count == 4, "robot provider H9: a second fetch at the same instant does not call Google");
            clock = T0.AddMinutes(29).AddSeconds(59);
            provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(net.Google.Requests.Count == 2 && net.OpenAI.Requests.Count == 6, "robot provider H9: under 30 minutes Google is not called but OpenAI is");
            clock = T0.AddMinutes(30);
            provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(net.Google.Requests.Count == 4 && net.OpenAI.Requests.Count == 8, "robot provider H9: at 30 minutes Google is called again");
        });

        // H10 失敗は覚えない。1 分後に取り直す
        WithRobotConfig(null, true, env =>
        {
            var net = new Both { Google = { QueryStatus = 403, QueryBody = "{\"error\":{\"message\":\"Access Denied: no permission\"}}" } };
            using var http = new HttpClient(net);
            var clock = T0;
            var provider = new RobotUsageProvider(env.Locator, http, () => clock);
            provider.FetchAsync(default).GetAwaiter().GetResult();
            net.Google.QueryStatus = 200;
            net.Google.QueryBody = BqOk("150", "0", "JPY");
            clock = T0.AddMinutes(1);
            var s = provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(net.Google.Requests.Count == 4 && s.Windows[1].Value == "¥150", "robot provider H10: a failed Google fetch is retried at the next fetch");
        });

        // H11 時計が戻ったら取り直す
        WithRobotConfig(null, true, env =>
        {
            var net = new Both();
            using var http = new HttpClient(net);
            var clock = T0.AddHours(1);
            var provider = new RobotUsageProvider(env.Locator, http, () => clock);
            provider.FetchAsync(default).GetAwaiter().GetResult();
            clock = T0;
            provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(net.Google.Requests.Count == 4, "robot provider H11: a clock that went back refetches");
        });

        // H12 Google への要求の途中の取り消しは外へ出す
        WithRobotConfig(null, true, env =>
        {
            using var cts = new CancellationTokenSource();
            var net = new Both { Google = { CancelOnQuery = cts } };
            using var http = new HttpClient(net);
            var threw = false;
            try { new RobotUsageProvider(env.Locator, http, () => T0).FetchAsync(cts.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { threw = true; }
            Check(threw, "robot provider H12: a cancel during the Google request is rethrown");
        });

        // H12b OpenAI は取れ、Google が取り消しで終わった後。Gemini は「確認中」のまま出す
        WithRobotConfig("test-admin-key", true, env =>
        {
            using var cts = new CancellationTokenSource();
            var net = new Both { Google = { CancelOnQuery = cts } };
            using var http = new HttpClient(net);
            var provider = new RobotUsageProvider(env.Locator, http, () => T0);
            try { provider.FetchAsync(cts.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
            var s = provider.Current(T0);
            Check(s.Status == ProviderStatus.Available && s.Windows[1].Value == "—" && s.Windows[1].Summary == "確認中" && s.Windows[1].UsedPercent is null, "robot provider H12b: Gemini stays pending after a cancel");
            Check(s.Details == "ロボット 今月 ¥62（概算）" + Dot + "Gemini 確認中" + Dot + "GPT ¥62" + Dot + "今日 ¥17", "robot provider H12b: details say Gemini is pending");
        });

        // H17 日をまたいだら 30 分未満でも取り直す
        WithRobotConfig(null, true, env =>
        {
            var net = new Both();
            using var http = new HttpClient(net);
            var clock = T0;
            var provider = new RobotUsageProvider(env.Locator, http, () => clock);
            provider.FetchAsync(default).GetAwaiter().GetResult();
            clock = new DateTimeOffset(2026, 12, 23, 23, 50, 0, TimeSpan.Zero);
            provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(net.Google.Requests.Count == 4, "robot provider H17: after 30 minutes Google is called again");
            clock = new DateTimeOffset(2026, 12, 24, 0, 10, 0, TimeSpan.Zero);
            provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(net.Google.Requests.Count == 6, "robot provider H17: a new UTC day refetches within 30 minutes");
        });

        // H17b 日の区切りは UTC。時差つきの時計（日本時間）で、同じ日付のうちに UTC の日が変わる
        WithRobotConfig(null, true, env =>
        {
            var net = new Both();
            using var http = new HttpClient(net);
            var jst = TimeSpan.FromHours(9);
            var clock = new DateTimeOffset(2026, 12, 23, 8, 45, 0, jst);
            var provider = new RobotUsageProvider(env.Locator, http, () => clock);
            provider.FetchAsync(default).GetAwaiter().GetResult();
            clock = new DateTimeOffset(2026, 12, 23, 8, 59, 59, jst);
            provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(net.Google.Requests.Count == 2, "robot provider H17b: 08:59:59 JST is still the same UTC day");
            // 最初の取得から 25 分。30 分の決まりでは取り直さないが、UTC の日が変わった
            clock = new DateTimeOffset(2026, 12, 23, 9, 10, 0, jst);
            provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(net.Google.Requests.Count == 4, "robot provider H17b: 09:10 JST is a new UTC day and refetches within 30 minutes");
        });

        // H18 表の名前を変えたら取り直す
        WithRobotConfig(null, true, env =>
        {
            var net = new Both();
            using var http = new HttpClient(net);
            var clock = T0;
            var provider = new RobotUsageProvider(env.Locator, http, () => clock);
            provider.FetchAsync(default).GetAwaiter().GetResult();
            env.Write("other-proj.ds.tbl");
            clock = T0.AddMinutes(1);
            provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(net.Google.Requests.Count == 4 && net.Google.Requests[3].Uri.ToString() == "https://bigquery.googleapis.com/bigquery/v2/projects/other-proj/queries",
                "robot provider H18: a changed table refetches from the new project");
        });

        // H19 取れた後の失敗では、前に取れた今月の額を残す。次に取れたら新しい額に替わる
        WithRobotConfig("test-admin-key", true, env =>
        {
            var net = new Both { Google = { QueryBody = BqOk("150", "38", "JPY") } };
            using var http = new HttpClient(net);
            var clock = T0;
            var provider = new RobotUsageProvider(env.Locator, http, () => clock);
            provider.FetchAsync(default).GetAwaiter().GetResult();
            net.Google.QueryStatus = 403;
            net.Google.QueryBody = "{\"error\":{\"message\":\"Access Denied: no permission\"}}";
            clock = T0.AddMinutes(31);
            var s = provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(s.Status == ProviderStatus.Warning && s.Summary == "今月 ¥212 / 上限 ¥3,000", "robot provider H19: a later Google failure keeps the month total");
            Check(s.Windows[1].Value == "¥150" && Near(s.Windows[1].UsedPercent!.Value, 70.92, 0.01), "robot provider H19: the Gemini amount stays");
            Check(s.Windows[1].Summary == "Google の取得に失敗: HTTP 403: Access Denied: no permission", "robot provider H19: the Gemini window names the failure");
            Check(s.Details.Contains("Gemini ¥150") && s.Windows[0].Summary == "今日 ¥55\u3000／\u3000上限まで ¥2,788", "robot provider H19: details and today keep the amount");
            clock = T0.AddMinutes(32);
            s = provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(net.Google.Requests.Count == 6 && s.Windows[1].Value == "¥150" && s.Windows[1].Summary.StartsWith("Google の取得に失敗: "), "robot provider H19: a second failure still keeps the amount");
            net.Google.QueryStatus = 200;
            net.Google.QueryBody = BqOk("180", "40", "JPY");
            clock = T0.AddMinutes(33);
            s = provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(s.Status == ProviderStatus.Available && s.Windows[1].Value == "¥180" && s.Windows[1].Summary == "Google の請求（半日〜1 日遅れ）", "robot provider H19: the next success replaces the kept amount");
        });

        // H20 残すのは同じ月の額だけ。日が変わったら「今日」には入れない
        foreach (var (later, value, today) in new[]
                 {
                     (new DateTimeOffset(2026, 12, 24, 0, 10, 0, TimeSpan.Zero), "¥150", "今日 ¥0\u3000／\u3000上限まで ¥2,850"),
                     (new DateTimeOffset(2026, 12, 31, 23, 59, 59, TimeSpan.Zero), "¥150", "今日 ¥0\u3000／\u3000上限まで ¥2,850"),
                     (new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), "—", "今日 ¥0\u3000／\u3000上限まで ¥3,000"),
                     (new DateTimeOffset(2027, 12, 23, 9, 0, 0, TimeSpan.Zero), "—", "今日 ¥0\u3000／\u3000上限まで ¥3,000")
                 })
            WithRobotConfig(null, true, env =>
            {
                var net = new Both { Google = { QueryBody = BqOk("150", "38", "JPY") } };
                using var http = new HttpClient(net);
                var clock = T0;
                var provider = new RobotUsageProvider(env.Locator, http, () => clock);
                var first = provider.FetchAsync(default).GetAwaiter().GetResult();
                Check(first.Windows[0].Summary == "今日 ¥38\u3000／\u3000上限まで ¥2,850", "robot provider H20: today counts on the day of the fetch");
                net.Google.QueryStatus = 403;
                clock = later;
                var s = provider.FetchAsync(default).GetAwaiter().GetResult();
                Check(s.Windows[1].Value == value && s.Windows[0].Summary == today, $"robot provider H20: after a failure at {later:yyyy-MM-dd HH:mm} the kept amount is {value}");
            });

        // H20b 同じ年でも、月が変わったら残さない
        WithRobotConfig(null, true, env =>
        {
            var net = new Both { Google = { QueryBody = BqOk("150", "38", "JPY") } };
            using var http = new HttpClient(net);
            var clock = new DateTimeOffset(2026, 11, 30, 23, 50, 0, TimeSpan.Zero);
            var provider = new RobotUsageProvider(env.Locator, http, () => clock);
            provider.FetchAsync(default).GetAwaiter().GetResult();
            net.Google.QueryStatus = 403;
            clock = new DateTimeOffset(2026, 12, 1, 0, 5, 0, TimeSpan.Zero);
            var s = provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(s.Windows[1].Value == "—", "robot provider H20b: a failure in the next month of the same year drops the amount");
        });

        // H20c 残す額の日と月の区切りも UTC。日本時間の同じ日・同じ月のうちに、UTC の日・月が変わる
        foreach (var (firstDay, value, today) in new[] { (23, "¥150", "今日 ¥0\u3000／\u3000上限まで ¥2,850"), (1, "—", "今日 ¥0\u3000／\u3000上限まで ¥3,000") })
            WithRobotConfig(null, true, env =>
            {
                var net = new Both { Google = { QueryBody = BqOk("150", "38", "JPY") } };
                using var http = new HttpClient(net);
                var jst = TimeSpan.FromHours(9);
                var clock = new DateTimeOffset(2026, 12, firstDay, 8, 50, 0, jst);
                var provider = new RobotUsageProvider(env.Locator, http, () => clock);
                provider.FetchAsync(default).GetAwaiter().GetResult();
                net.Google.QueryStatus = 403;
                clock = new DateTimeOffset(2026, 12, firstDay, 9, 10, 0, jst);
                var s = provider.FetchAsync(default).GetAwaiter().GetResult();
                Check(s.Windows[1].Value == value && s.Windows[0].Summary == today, $"robot provider H20c: a failure at 09:10 JST on December {firstDay} gives {value}");
            });

        // H21 設定が変わった後の失敗では、前の表の額を残さない
        WithRobotConfig(null, true, env =>
        {
            var net = new Both { Google = { QueryBody = BqOk("150", "38", "JPY") } };
            using var http = new HttpClient(net);
            var clock = T0;
            var provider = new RobotUsageProvider(env.Locator, http, () => clock);
            provider.FetchAsync(default).GetAwaiter().GetResult();
            env.Write("other-proj.ds.tbl");
            net.Google.QueryStatus = 403;
            clock = T0.AddMinutes(1);
            var s = provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(s.Windows[1].Value == "—" && s.Windows[1].UsedPercent is null, "robot provider H21: a failure on a changed table drops the old amount");
        });

        // H23 取れた後に設定を消したら、前の額は出さない
        WithRobotConfig(null, true, env =>
        {
            var net = new Both { Google = { QueryBody = BqOk("150", "38", "JPY") } };
            using var http = new HttpClient(net);
            var clock = T0;
            var provider = new RobotUsageProvider(env.Locator, http, () => clock);
            provider.FetchAsync(default).GetAwaiter().GetResult();
            env.Gemini = false;
            env.Write();
            clock = T0.AddMinutes(1);
            var s = provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(s.Status == ProviderStatus.Unavailable && s.Windows.Count == 0 && net.Google.Requests.Count == 2, "robot provider H23: removing the setting drops the amount without a request");
        });

        // H22 取れた後に通貨が未対応へ変わっても、前の額を残す
        WithRobotConfig(null, true, env =>
        {
            var net = new Both { Google = { QueryBody = BqOk("150", "38", "JPY") } };
            using var http = new HttpClient(net);
            var clock = T0;
            var provider = new RobotUsageProvider(env.Locator, http, () => clock);
            provider.FetchAsync(default).GetAwaiter().GetResult();
            net.Google.QueryBody = BqOk("10", "1", "EUR");
            clock = T0.AddMinutes(31);
            var s = provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(s.Status == ProviderStatus.Warning && s.Windows[1].Value == "¥150" && s.Windows[1].Summary == "Google の取得に失敗: 通貨 EUR は未対応", "robot provider H22: an unsupported currency after a success keeps the amount");
        });

        // H13・H14 上限の境目と丸め
        foreach (var (amount, percent, value, tail) in new[] { ("2998.5", 99.95, "¥2,999", "上限まで ¥1"), ("3000", 100.0, "¥3,000", "上限まで ¥0"), ("3001", 100.0333, "¥3,001", "上限を ¥1 超過"), ("3200", 106.6667, "¥3,200", "上限を ¥200 超過") })
            WithRobotConfig(null, true, env =>
            {
                using var http = new HttpClient(new Both { Google = { QueryBody = BqOk(amount, "0", "JPY") } });
                var s = FetchRobot(env, http);
                Check(Near(s.Windows[0].UsedPercent!.Value, percent, 0.001) && s.Windows[0].Value == value && s.Windows[0].Summary == "今日 ¥0\u3000／\u3000" + tail, $"robot provider H13/H14: {amount} yen against the limit");
            });

        // H15 行が null
        WithRobotConfig(null, true, env =>
        {
            using var http = new HttpClient(new Both { Google = { QueryBody = BqRows("{\"v\":null}", "{\"v\":null}", "{\"v\":null}") } });
            var s = FetchRobot(env, http);
            Check(s.Status == ProviderStatus.Available && s.Windows[1].Value == "¥0" && s.Windows[1].UsedPercent == 0 && s.Windows[1].Summary == "Google の請求（半日〜1 日遅れ）", "robot provider H15: a null row is zero yen");
        });

        // H16 Google の例外の文に鍵の形があっても出さない
        WithRobotConfig(null, true, env =>
        {
            using var http = new HttpClient(new Both { Google = { QueryThrows = new HttpRequestException("bad key sk-other-12345678") } });
            var s = FetchRobot(env, http);
            Check(s.Windows[1].Summary.StartsWith("Google の取得に失敗: ") && !s.Windows[1].Summary.Contains("sk-other-12345678") && !s.Details.Contains("sk-other-12345678"),
                "robot provider H16: a key-shaped text is in no summary");
        });

        // OpenAI 側（store の無い形）
        // D6 トークンだけ 500
        WithRobotConfig("test-admin-key", false, env =>
        {
            using var http = new HttpClient(new Both { OpenAI = { UsageStatus = 500 } });
            var s = FetchRobot(env, http);
            Check(s.Status == ProviderStatus.Available && s.Windows[2].Value == "¥62" && s.Windows[2].Summary == "OpenAI の請求 $0.41 × 150 円", "robot provider D6: token failure keeps the cost");
        });
        // D9 プロジェクト
        WithRobotConfig("test-admin-key", false, env =>
        {
            var net = new Both();
            using var http = new HttpClient(net);
            FetchRobot(env, http);
            Check(Req(net.OpenAI, 0).Contains("project_ids=proj_test"), "robot provider D9: project id is sent");
        }, projectId: "proj_test");
        // D11 時間切れ
        WithRobotConfig("test-admin-key", false, env =>
        {
            using var http = new HttpClient(new Both { OpenAI = { CostsTimeout = true } });
            var s = FetchRobot(env, http);
            Check(s.Status == ProviderStatus.Warning && s.Windows[2].Value == "—", "robot provider D11: a cost timeout is a warning");
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            var threw = false;
            try { new RobotUsageProvider(env.Locator, http, () => T0).FetchAsync(cancelled.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { threw = true; }
            Check(threw, "robot provider D11: a cancelled token is rethrown");
            using var http2 = new HttpClient(new Both { OpenAI = { UsageTimeout = true } });
            s = FetchRobot(env, http2);
            Check(s.Status == ProviderStatus.Available && s.Windows[2].Value == "¥62" && s.Windows[2].Summary == "OpenAI の請求 $0.41 × 150 円", "robot provider D11: a token timeout keeps the cost");
        });
        // 14: usage の途中の取り消しは外へ出す
        WithRobotConfig("test-admin-key", false, env =>
        {
            using var cts = new CancellationTokenSource();
            using var http = new HttpClient(new Both { OpenAI = { CancelOnUsage = cts } });
            var threw = false;
            try { new RobotUsageProvider(env.Locator, http, () => T0).FetchAsync(cts.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { threw = true; }
            Check(threw, "robot provider 14: a cancel during the usage request is rethrown");
        });
        // 16: 鍵を文に出さない
        WithRobotConfig("test-admin-key", false, env =>
        {
            using var http = new HttpClient(new Both { OpenAI = { CostsThrows = new HttpRequestException("bad key test-admin-key or sk-other-12345678") } });
            var s = FetchRobot(env, http);
            Check(s.Windows[2].Summary == "OpenAI の取得に失敗: bad key [redacted] or [redacted]", "robot provider 16: the failure is shown without the keys");
            Check(!s.Summary.Contains("test-admin-key") && s.Windows.All(w => !w.Summary.Contains("test-admin-key") && !w.Summary.Contains("sk-other-12345678")), "robot provider 16: no key in any summary");
        });
        // D14 月の始まりは UTC
        WithRobotConfig("test-admin-key", false, env =>
        {
            var net = new Both();
            using var http = new HttpClient(net);
            var jan = new DateTimeOffset(2027, 1, 1, 8, 0, 0, TimeSpan.FromHours(9));
            FetchRobot(env, http, () => jan);
            Check(Req(net.OpenAI, 0).Contains("start_time=1796083200"), "robot provider D14: month start is decided in UTC");
        });
        // 21: OpenAI の要求の URI
        WithRobotConfig("test-admin-key", false, env =>
        {
            var net = new Both();
            using var http = new HttpClient(net);
            FetchRobot(env, http);
            Check(net.OpenAI.Requests[0].Uri.PathAndQuery == "/v1/organization/costs?start_time=1796083200&bucket_width=1d&limit=31&group_by=line_item", "openai request 21: costs URI");
            Check(net.OpenAI.Requests[1].Uri.PathAndQuery == "/v1/organization/usage/completions?start_time=1796083200&bucket_width=1d&limit=31&group_by=model", "openai request 21: usage URI");
        });
        WithRobotConfig("test-admin-key", false, env =>
        {
            var net = new Both();
            using var http = new HttpClient(net);
            FetchRobot(env, http);
            Check(net.OpenAI.Requests[0].Uri.Query.EndsWith("&project_ids=proj_test") && net.OpenAI.Requests[1].Uri.Query.EndsWith("&project_ids=proj_test"), "openai request 21: both requests carry the project");
        }, projectId: "proj_test");
    }

    // ---- 偽の OpenAI と設定の共通部品 ----
    private static string Req(FakeOpenAI fake, int i) => fake.Requests[i].Uri.Query;

    private const string CostsJson = """{"data":[{"start_time":1797897600,"results":[{"amount":{"value":0.30,"currency":"usd"}}]},{"start_time":1797984000,"results":[{"amount":{"value":0.11,"currency":"usd"}}]}]}""";
    private const string UsageJson = """{"data":[{"start_time":1797984000,"results":[{"input_tokens":310000,"output_tokens":22000,"num_model_requests":40}]}]}""";

    private sealed class FakeOpenAI : HttpMessageHandler
    {
        public readonly List<(Uri Uri, string? Authorization)> Requests = new();
        public int CostsStatus = 200, UsageStatus = 200;
        public bool CostsTimeout, UsageTimeout;
        // 追加の設定: costs の応答本文の差し替え、costs で投げる例外、usage の要求が来たら取り消してから投げる元
        public string? CostsBody;
        public Exception? CostsThrows;
        public CancellationTokenSource? CancelOnUsage;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.RequestUri!, request.Headers.Authorization?.ToString()));
            var isCosts = request.RequestUri!.AbsolutePath == "/v1/organization/costs";
            if (isCosts && CostsThrows is not null) throw CostsThrows;
            if (!isCosts && CancelOnUsage is not null)
            {
                CancelOnUsage.Cancel();
                throw new OperationCanceledException("usage cancelled", CancelOnUsage.Token);
            }
            if (isCosts && CostsTimeout || !isCosts && UsageTimeout) throw new TaskCanceledException("timeout");
            var status = isCosts ? CostsStatus : UsageStatus;
            var response = new HttpResponseMessage((System.Net.HttpStatusCode)status)
            {
                Content = new StringContent(status == 200 ? (isCosts ? CostsBody ?? CostsJson : UsageJson) : "{}", Encoding.UTF8, "application/json")
            };
            return Task.FromResult(response);
        }
    }

    // 環境変数を一時的に変え、終わったら元へ戻す
    private static void WithEnv(IEnumerable<(string Name, string? Value)> values, Action body)
    {
        var list = values.ToList();
        var saved = list.Select(v => (v.Name, Old: Environment.GetEnvironmentVariable(v.Name))).ToList();
        try
        {
            foreach (var (name, value) in list) Environment.SetEnvironmentVariable(name, value);
            body();
        }
        finally
        {
            foreach (var (name, old) in saved) Environment.SetEnvironmentVariable(name, old);
        }
    }

    // 一時フォルダに設定ファイルを作り、OpenAI の鍵と CODEXBAR_CONFIG を差し替えて body を回す。
    // Google の環境変数は必ず null にする（本物の環境変数を読まない）
    private static void WithOpenAIConfig(string? apiKey, Action<ConfigLocator> body, string? projectId = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "aiusagetray-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "config.json");
            var key = apiKey is null ? "null" : "\"" + apiKey + "\"";
            File.WriteAllText(path, "{\"version\":1,\"providers\":[{\"id\":\"openai\",\"enabled\":false,\"apiKey\":" + key + "}]}");
            WithEnv([("CODEXBAR_CONFIG", path), ("OPENAI_ADMIN_KEY", null), ("OPENAI_PROJECT_ID", projectId),
                     ("AIUSAGETRAY_GCP_KEY_FILE", null), ("AIUSAGETRAY_GCP_BILLING_TABLE", null)], () => body(new ConfigLocator()));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    // ---- D10. 既存の OpenAI の提供元が壊れていないこと ----
    private static void OpenAIProviderChecks()
    {
        WithOpenAIConfig("test-admin-key", locator =>
        {
            var fake = new FakeOpenAI();
            using var http = new HttpClient(fake);
            var snapshot = new OpenAIUsageProvider(locator, http).FetchAsync(default).GetAwaiter().GetResult();
            Check(snapshot.Status == ProviderStatus.Available, "openai provider: fetch is available");
            Check(snapshot.Windows.Select(w => w.Name).SequenceEqual(["Cost today", "Cost 30d", "Requests 30d", "Tokens 30d"]), "openai provider: window names are unchanged");
            Check(snapshot.Windows[1].Summary == "$0.41", "openai provider: 30 day cost is the sum of the buckets");
            Check(snapshot.Windows[2].Summary == 40L.ToString("N0", System.Globalization.CultureInfo.CurrentCulture), "openai provider: requests are summed");
            var costs = OpenAIAdminClient.FetchCostsAsync(http, "test-admin-key", null, T0.AddDays(-30), T0, default).GetAwaiter().GetResult();
            Check(costs.TotalCost == 0.41m && costs.TodayCost == 0.11m && costs.Currency == "usd", "openai admin client: today is counted from the given now");
        });
    }

    // ---- OpenAI の取得（OpenAIAdminClient / OpenAIUsageProvider）の追加検査 18〜22 ----
    private static void OpenAIFetchChecks()
    {
        // 18: 「今日」は引数 now の UTC の日。now は UTC で 2026-12-31 23:00。bucket は UTC の前日（12/30）と当日（12/31）
        using (var http = new HttpClient(new FakeOpenAI
        {
            CostsBody = """{"data":[{"start_time":1798588800,"results":[{"amount":{"value":0.5,"currency":"usd"}}]},{"start_time":1798675200,"results":[{"amount":{"value":0.25,"currency":"usd"}}]}]}"""
        }))
        {
            var now = new DateTimeOffset(2027, 1, 1, 8, 0, 0, TimeSpan.FromHours(9));
            var costs = OpenAIAdminClient.FetchCostsAsync(http, "test-admin-key", null, now.AddDays(-30), now, default).GetAwaiter().GetResult();
            Check(costs.TodayCost == 0.25m && costs.TotalCost == 0.75m, "openai admin client 18: today is the UTC day of the given now");
        }

        // 27: 数が文字列で来ても読む（額の value と、bucket の start_time）
        using (var http = new HttpClient(new FakeOpenAI
        {
            CostsBody = """{"data":[{"start_time":"1798588800","results":[{"amount":{"value":"0.5","currency":"usd"}}]},{"start_time":"1798675200","results":[{"amount":{"value":"0.25","currency":"usd"}}]}]}"""
        }))
        {
            var now = new DateTimeOffset(2027, 1, 1, 8, 0, 0, TimeSpan.FromHours(9));
            var costs = OpenAIAdminClient.FetchCostsAsync(http, "test-admin-key", null, now.AddDays(-30), now, default).GetAwaiter().GetResult();
            Check(costs.TotalCost == 0.75m, "openai admin client 27: an amount given as text is read");
            Check(costs.TodayCost == 0.25m, "openai admin client 27: a start_time given as text is read");
        }

        // 19: 鍵の優先順
        var cfgOnly = new ProviderConfig { ApiKey = "cfg-key", WorkspaceID = "proj_cfg" };
        WithEnv([("OPENAI_ADMIN_KEY", "env-key")], () =>
            Check(OpenAIAdminClient.ResolveAdminKey(cfgOnly) == ("env-key", true), "openai admin client 19: the environment key comes first"));
        WithEnv([("OPENAI_ADMIN_KEY", null)], () =>
        {
            Check(OpenAIAdminClient.ResolveAdminKey(cfgOnly) == ("cfg-key", false), "openai admin client 19: the config key is used without the environment key");
            Check(string.IsNullOrEmpty(OpenAIAdminClient.ResolveAdminKey(new ProviderConfig()).Key) && string.IsNullOrEmpty(OpenAIAdminClient.ResolveAdminKey(null).Key),
                "openai admin client 19: no key anywhere gives no key");
        });

        // 20: プロジェクトの優先順
        WithEnv([("OPENAI_PROJECT_ID", null)], () =>
            Check(OpenAIAdminClient.ResolveProjectId(cfgOnly) == "proj_cfg", "openai admin client 20: the config project is used without the environment"));
        WithEnv([("OPENAI_PROJECT_ID", "proj_env")], () =>
            Check(OpenAIAdminClient.ResolveProjectId(cfgOnly) == "proj_env", "openai admin client 20: the environment project comes first"));

        // 22: OpenAIUsageProvider のトークン・鍵の出どころ・30 日前
        WithOpenAIConfig("test-admin-key", locator =>
        {
            var fake = new FakeOpenAI();
            using var http = new HttpClient(fake);
            var before = DateTimeOffset.UtcNow;
            var s = new OpenAIUsageProvider(locator, http).FetchAsync(default).GetAwaiter().GetResult();
            Check(s.Windows.First(w => w.Name == "Tokens 30d").Summary.Contains("332,000"), "openai provider 22: tokens are input plus output");
            Check(s.Details.Contains("config key") && !s.Details.Contains("env key"), "openai provider 22: the config key is named");
            var m = System.Text.RegularExpressions.Regex.Match(fake.Requests[0].Uri.Query, @"start_time=(\d+)");
            var start = DateTimeOffset.FromUnixTimeSeconds(long.Parse(m.Groups[1].Value));
            Check(Math.Abs((start - before.AddDays(-30)).TotalSeconds) <= 120, "openai provider 22: the window starts 30 days before now");
            WithEnv([("OPENAI_ADMIN_KEY", "env-key")], () =>
            {
                var envSnapshot = new OpenAIUsageProvider(locator, http).FetchAsync(default).GetAwaiter().GetResult();
                Check(envSnapshot.Details.Contains("env key") && !envSnapshot.Details.Contains("config key"), "openai provider 22: the environment key is named");
            });
        });
    }

    private static readonly DateTimeOffset T0 = new(2026, 12, 23, 10, 0, 0, TimeSpan.FromHours(9));

    private static bool Near(double actual, double expected, double tolerance = 1e-9) => Math.Abs(actual - expected) < tolerance;
}
