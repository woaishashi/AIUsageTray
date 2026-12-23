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
        Check(GaugeLine.Build([codex, claude], now) == "U,24,180,45,-1,-1,-1", "gauge line: Claude used percent and reset minutes; Codex fields are always unknown");
        Check(GaugeLine.Build([], now) == "U,-1,-1,-1,-1,-1,-1", "gauge line: no providers is all unknown");
        Check(GaugeLine.Build([ProviderSnapshot.Error("claude", "Claude", new Exception("x"))], now) == "U,-1,-1,-1,-1,-1,-1", "gauge line: failed fetch is unknown, not zero");
        ProviderSnapshot claudePastReset = new("claude", "Claude", ProviderStatus.Available, "", "",
            [new("セッション", "", now.AddMinutes(-10), 80, WindowKind.Session), new("週間", "", now.AddDays(2), 99.5, WindowKind.Weekly)], now);
        Check(GaugeLine.Build([claudePastReset], now) == "U,0,-1,100,-1,-1,-1", "gauge line: window past its reset counts as unused; used rounds like the app");
        ProviderSnapshot claudeSoon = new("claude", "Claude", ProviderStatus.Available, "", "",
            [new("セッション", "", now.AddSeconds(90), 150, WindowKind.Session)], now);
        Check(GaugeLine.Build([claudeSoon], now) == "U,100,2,-1,-1,-1,-1", "gauge line: over 100% used clamps to 100; reset minutes round up");

        if (args.Contains("--live"))
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            claude = new ClaudeUsageProvider(http).FetchAsync(default).GetAwaiter().GetResult();
            Console.WriteLine(JsonSerializer.Serialize(new { claude.ProviderId, claude.Status, claude.Plan, claude.Windows }));
            Check(claude.Windows.Any(w => w.Kind == WindowKind.Weekly), "live Claude weekly quota");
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
        RobotPacketChecks();
        RobotStoreChecks();
        RobotListenerChecks();
        OpenAIProviderChecks();
        OpenAIFetchChecks();
        RobotProviderChecks();
        ProviderOrderChecks();
        RobotViewChecks(claude, now);
        Console.WriteLine($"{_checks} checks passed.");
    }

    // ---- F. 画面（PopoverView・StatusForm） ----
    private const string RobotDetails = "ロボット 今月 ¥212（概算）  ·  Gemini ¥150  ·  GPT ¥62  ·  今日 ¥47（2往復）";

    // D1 と同じ中身の手作りの snapshot。合計の棒の割合だけ変えられる
    private static ProviderSnapshot MakeRobot(DateTimeOffset now, double totalPercent = 7.05, string totalValue = "¥212", double? geminiPercent = 70.92, string geminiValue = "¥150") =>
        new("robot", "ロボット", ProviderStatus.Available, "今月 ¥212 / 上限 ¥3,000", RobotDetails,
            [new("今月の合計", "今日 ¥47 · 2 往復\u3000／\u3000上限まで ¥2,788", null, totalPercent, WindowKind.RobotTotal, totalValue),
             new("Gemini（CoreS3）", "機体が数えたトークン × 単価 · 入力 1.2M ／ 出力 86K", null, geminiPercent, WindowKind.RobotPart, geminiValue),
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
        var none = new ProviderSnapshot("robot", "ロボット", ProviderStatus.Unavailable, "機体の数字も OpenAI の鍵もありません", "", Array.Empty<UsageWindow>(), now, "概算");
        using (var noneView = CompactView(claude, none))
        {
            RenderAt(noneView, 96);
            Check(noneView.PreferredLogicalWidth == 510 && noneView.TipAt(new Point(430, 30)) == "機体の数字も OpenAI の鍵もありません", "robot view F3: a robot without windows shows its summary");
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
        // F5 詳細表示にロボットのカードが出る
        var wheel = typeof(Control).GetMethod("OnMouseWheel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var down = typeof(Control).GetMethod("OnMouseDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        byte[] DetailPicture(ProviderSnapshot r, out byte[] beforeScroll, string? savePath = null)
        {
            using var form = new StatusForm(() => { }, () => { }, () => { });
            form.SetSnapshots([claude, r], "");
            var v = form.Controls[0];
            down.Invoke(v, [new MouseEventArgs(MouseButtons.Left, 2, 100, 30, 0)]);
            beforeScroll = RenderAt(v, 96);
            wheel.Invoke(v, [new MouseEventArgs(MouseButtons.None, 0, 100, 300, -3000)]);
            var after = RenderAt(v, 96);
            if (savePath is not null)
            {
                using var bmp = new Bitmap(new MemoryStream(after));
                bmp.Save(savePath);
            }
            return after;
        }
        var picA = DetailPicture(robot, out var beforeA, ".tmp/overview-robot-test.png");
        var picB = DetailPicture(MakeRobot(now, totalValue: "¥999"), out var beforeB);
        Check(beforeA.SequenceEqual(beforeB), "robot view F5: before scrolling only the Claude card is visible");
        Check(!picA.SequenceEqual(picB), "robot view F5: the robot card shows after scrolling down");
        // F5b 詳細のカードの棒の色
        Color DetailPixel(ProviderSnapshot r, int x, int y)
        {
            using var bmp = new Bitmap(new MemoryStream(DetailPicture(r, out _)));
            return bmp.GetPixel(x, y);
        }
        Check(DetailPixel(MakeRobot(now, 50), 45, 408).ToArgb() == RobotAccentColor.ToArgb(), "robot view F5b: total bar at 50%");
        Check(DetailPixel(MakeRobot(now, 89.9), 45, 408).ToArgb() == RobotAccentColor.ToArgb(), "robot view F5b: total bar at 89.9%");
        Check(DetailPixel(MakeRobot(now, 90), 45, 408).ToArgb() == RobotErrorColor.ToArgb(), "robot view F5b: total bar at 90% is red");
        Check(DetailPixel(MakeRobot(now, geminiPercent: 95), 45, 485).ToArgb() == RobotAccentColor.ToArgb(), "robot view F5b: part bar is never red");
        Check(DetailPixel(MakeRobot(now, geminiPercent: null, geminiValue: "—"), 45, 485).ToArgb() != RobotAccentColor.ToArgb(), "robot view F5b: a part without a number has no bar");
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
                    ids = string.Join(", ", TrayApplicationContext.BuildProviders(new ConfigLocator(), http, new RobotUsageStore(null)).Select(p => p.Id)));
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

    // ---- D. ロボットの提供元（RobotUsageProvider） ----
    // Gemini は今月 150、今日 30、2 往復（トークン付き）
    private static RobotUsageStore GeminiStore(double yen = 150, long? tokensIn = 1200000, long? tokensOut = 86000)
    {
        var store = new RobotUsageStore(null);
        store.Apply(Pk("A", 120), T0);
        store.Apply(Pk("A", 135), T0);
        store.Apply(Pk("A", yen, tokensIn: tokensIn, tokensOut: tokensOut), T0);
        return store;
    }

    private static string Req(FakeOpenAI fake, int i) => fake.Requests[i].Uri.Query;

    private static void RobotProviderChecks()
    {
        const string Dot = "  ·  ";
        // D1 両方ある
        WithOpenAIConfig("test-admin-key", locator =>
        {
            var fake = new FakeOpenAI();
            using var http = new HttpClient(fake);
            var store = GeminiStore();
            var provider = new RobotUsageProvider(locator, http, store, () => T0);
            var s = provider.FetchAsync(default).GetAwaiter().GetResult();
            Check(s.Status == ProviderStatus.Available && s.ProviderId == "robot" && s.DisplayName == "ロボット" && s.Plan == "概算", "robot provider D1: status, id, name and plan");
            Check(s.Summary == "今月 ¥212 / 上限 ¥3,000", "robot provider D1: summary");
            Check(s.Details == "ロボット 今月 ¥212（概算）" + Dot + "Gemini ¥150" + Dot + "GPT ¥62" + Dot + "今日 ¥47（2往復）", "robot provider D1: details");
            Check(s.Windows.Count == 3, "robot provider D1: three windows");
            var w0 = s.Windows[0];
            Check(w0.Name == "今月の合計" && w0.Value == "¥212" && w0.Kind == "robot-total" && Near(w0.UsedPercent!.Value, 7.05, 0.001), "robot provider D1: total window");
            Check(w0.Summary == "今日 ¥47 · 2 往復\u3000／\u3000上限まで ¥2,788", "robot provider D1: total window summary");
            var w1 = s.Windows[1];
            Check(w1.Name == "Gemini（CoreS3）" && w1.Value == "¥150" && w1.Kind == "robot-part" && Near(w1.UsedPercent!.Value, 70.92, 0.01), "robot provider D1: Gemini window");
            Check(w1.Summary == "機体が数えたトークン × 単価 · 入力 1.2M ／ 出力 86K", "robot provider D1: Gemini window summary");
            var w2 = s.Windows[2];
            Check(w2.Name == "GPT（OpenAI）" && w2.Value == "¥62" && w2.Kind == "robot-part" && Near(w2.UsedPercent!.Value, 29.08, 0.01), "robot provider D1: GPT window");
            Check(w2.Summary == "OpenAI の請求 $0.41 × 150 円 · 入力 310K ／ 出力 22K", "robot provider D1: GPT window summary");
            Check(fake.Requests.Count == 2 && fake.Requests.All(r => r.Authorization == "Bearer test-admin-key") && fake.Requests.All(r => r.Uri.Query.Contains("start_time=1796083200")),
                "robot provider D1: two requests with the key and the start of the month");
            // D8 通信しない更新
            store.Apply(Pk("A", 165), T0);
            var again = provider.Current(T0);
            Check(again.Summary == "今月 ¥227 / 上限 ¥3,000" && fake.Requests.Count == 2, "robot provider D8: Current does not call OpenAI");
        });

        // D2 鍵が無い
        WithOpenAIConfig(null, locator =>
        {
            var fake = new FakeOpenAI();
            using var http = new HttpClient(fake);
            var s = new RobotUsageProvider(locator, http, GeminiStore(), () => T0).FetchAsync(default).GetAwaiter().GetResult();
            Check(fake.Requests.Count == 0 && s.Status == ProviderStatus.Available, "robot provider D2: no key means no request");
            Check(s.Summary == "今月 ¥150 / 上限 ¥3,000", "robot provider D2: summary");
            Check(s.Details == "ロボット 今月 ¥150（概算）" + Dot + "Gemini ¥150" + Dot + "GPT 未設定" + Dot + "今日 ¥30（2往復）", "robot provider D2: details");
            Check(Near(s.Windows[1].UsedPercent!.Value, 100) && s.Windows[2].Value == "—" && s.Windows[2].UsedPercent is null
                  && s.Windows[2].Summary == "管理用の鍵（OPENAI_ADMIN_KEY）が未設定", "robot provider D2: GPT window is not configured");
            Check(s.Windows[0].Summary == "今日 ¥30 · 2 往復\u3000／\u3000上限まで ¥2,850", "robot provider D2: total window summary");
        });

        // D3 機体の数字が無い
        WithOpenAIConfig("test-admin-key", locator =>
        {
            using var http = new HttpClient(new FakeOpenAI());
            var s = new RobotUsageProvider(locator, http, new RobotUsageStore(null), () => T0).FetchAsync(default).GetAwaiter().GetResult();
            Check(s.Status == ProviderStatus.Available && s.Summary == "今月 ¥62 / 上限 ¥3,000", "robot provider D3: GPT only summary");
            Check(s.Details == "ロボット 今月 ¥62（概算）" + Dot + "Gemini 未受信" + Dot + "GPT ¥62" + Dot + "今日 ¥17", "robot provider D3: details");
            Check(s.Windows[0].Summary == "今日 ¥17\u3000／\u3000上限まで ¥2,938", "robot provider D3: total window summary");
            Check(s.Windows[1].Value == "—" && s.Windows[1].UsedPercent is null && s.Windows[1].Summary == "機体からの数字をまだ受け取っていません" && Near(s.Windows[2].UsedPercent!.Value, 100),
                "robot provider D3: Gemini window is not received");
        });

        // D4 どちらも無い
        WithOpenAIConfig(null, locator =>
        {
            var fake = new FakeOpenAI();
            using var http = new HttpClient(fake);
            var s = new RobotUsageProvider(locator, http, new RobotUsageStore(null), () => T0).FetchAsync(default).GetAwaiter().GetResult();
            Check(s.Status == ProviderStatus.Unavailable && s.Summary == "機体の数字も OpenAI の鍵もありません" && s.Windows.Count == 0 && fake.Requests.Count == 0, "robot provider D4: nothing to show");
        });

        // D5 額が 401
        WithOpenAIConfig("test-admin-key", locator =>
        {
            using var http = new HttpClient(new FakeOpenAI { CostsStatus = 401 });
            var s = new RobotUsageProvider(locator, http, GeminiStore(), () => T0).FetchAsync(default).GetAwaiter().GetResult();
            Check(s.Status == ProviderStatus.Warning && s.Summary == "今月 ¥150 / 上限 ¥3,000" && s.Windows[2].Value == "—", "robot provider D5: costs failure is a warning");
            Check(s.Windows[2].Summary.StartsWith("OpenAI の取得に失敗: ") && !s.Windows[2].Summary.Contains("test-admin-key"), "robot provider D5: failure text has no key");
            Check(s.Details == "ロボット 今月 ¥150（概算）" + Dot + "Gemini ¥150" + Dot + "GPT 取得失敗" + Dot + "今日 ¥30（2往復）", "robot provider D5: details");
        });

        // D6 トークンだけ 500
        WithOpenAIConfig("test-admin-key", locator =>
        {
            using var http = new HttpClient(new FakeOpenAI { UsageStatus = 500 });
            var s = new RobotUsageProvider(locator, http, GeminiStore(), () => T0).FetchAsync(default).GetAwaiter().GetResult();
            Check(s.Status == ProviderStatus.Available && s.Windows[2].Value == "¥62" && s.Windows[2].Summary == "OpenAI の請求 $0.41 × 150 円", "robot provider D6: token failure keeps the cost");
        });

        // D7 上限の境目
        foreach (var (yen, percent, tail) in new[] { (2999.0, 99.9667, "上限まで ¥1"), (3000.0, 100.0, "上限まで ¥0"), (3100.0, 103.3333, "上限を ¥100 超過") })
            WithOpenAIConfig(null, locator =>
            {
                using var http = new HttpClient(new FakeOpenAI());
                var store = new RobotUsageStore(null);
                store.Apply(Pk("A", yen), T0);
                var s = new RobotUsageProvider(locator, http, store, () => T0).FetchAsync(default).GetAwaiter().GetResult();
                Check(Near(s.Windows[0].UsedPercent!.Value, percent, 0.001) && s.Windows[0].Summary.EndsWith("／\u3000" + tail), $"robot provider D7: {yen} yen against the limit");
            });

        // D9 プロジェクト
        WithOpenAIConfig("test-admin-key", locator =>
        {
            var fake = new FakeOpenAI();
            using var http = new HttpClient(fake);
            new RobotUsageProvider(locator, http, GeminiStore(), () => T0).FetchAsync(default).GetAwaiter().GetResult();
            Check(Req(fake, 0).Contains("project_ids=proj_test"), "robot provider D9: project id is sent");
        }, projectId: "proj_test");

        // D11 時間切れ
        WithOpenAIConfig("test-admin-key", locator =>
        {
            using var http = new HttpClient(new FakeOpenAI { CostsTimeout = true });
            var s = new RobotUsageProvider(locator, http, GeminiStore(), () => T0).FetchAsync(default).GetAwaiter().GetResult();
            Check(s.Status == ProviderStatus.Warning && s.Summary == "今月 ¥150 / 上限 ¥3,000" && s.Windows[1].Value == "¥150" && s.Windows[2].Value == "—", "robot provider D11: a cost timeout does not hide the robot");
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            var threw = false;
            try { new RobotUsageProvider(locator, http, GeminiStore(), () => T0).FetchAsync(cancelled.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { threw = true; }
            Check(threw, "robot provider D11: a cancelled token is rethrown");
            using var http2 = new HttpClient(new FakeOpenAI { UsageTimeout = true });
            s = new RobotUsageProvider(locator, http2, GeminiStore(), () => T0).FetchAsync(default).GetAwaiter().GetResult();
            Check(s.Status == ProviderStatus.Available && s.Windows[2].Value == "¥62" && s.Windows[2].Summary == "OpenAI の請求 $0.41 × 150 円", "robot provider D11: a token timeout keeps the cost");
        });

        // D12 FetchAsync の前
        WithOpenAIConfig("test-admin-key", locator =>
        {
            var fake = new FakeOpenAI();
            using var http = new HttpClient(fake);
            var s = new RobotUsageProvider(locator, http, GeminiStore(), () => T0).Current(T0);
            Check(s.Status == ProviderStatus.Available && s.Windows[2].Value == "—" && s.Windows[2].Summary == "確認中", "robot provider D12: before the first fetch GPT is pending");
            Check(s.Details == "ロボット 今月 ¥150（概算）" + Dot + "Gemini ¥150" + Dot + "GPT 確認中" + Dot + "今日 ¥30（2往復）", "robot provider D12: details before the first fetch");
            var e = new RobotUsageProvider(locator, http, new RobotUsageStore(null), () => T0).Current(T0);
            Check(e.Status == ProviderStatus.Pending && e.Summary == "確認中" && e.Windows.Count == 0 && fake.Requests.Count == 0, "robot provider D12: nothing known yet is pending");
        });

        // D13 トークンの書式
        foreach (var (tin, tout, tail) in new (long?, long?, string)[]
                 { (999, 1000, " · 入力 999 ／ 出力 1K"), (999499, 999500, " · 入力 999K ／ 出力 1M"), (1240000, 1600, " · 入力 1.2M ／ 出力 2K"), (null, null, ""), (5000, null, "") })
            WithOpenAIConfig(null, locator =>
            {
                using var http = new HttpClient(new FakeOpenAI());
                var s = new RobotUsageProvider(locator, http, GeminiStore(150, tin, tout), () => T0).FetchAsync(default).GetAwaiter().GetResult();
                Check(s.Windows[1].Summary == "機体が数えたトークン × 単価" + tail, $"robot provider D13: token format {tin}/{tout}");
            });

        // 13: 円の丸めは 0.5 を切り上げる（偶数丸めにしない）
        WithOpenAIConfig(null, locator =>
        {
            using var http = new HttpClient(new FakeOpenAI());
            var store = new RobotUsageStore(null);
            store.Apply(Pk("A", 2998.5), T0);
            var s = new RobotUsageProvider(locator, http, store, () => T0).FetchAsync(default).GetAwaiter().GetResult();
            Check(s.Windows[0].Summary == "今日 ¥0 · 0 往復\u3000／\u3000上限まで ¥1" && s.Windows[0].Value == "¥2,999", "robot provider 13: 2998.5 yen rounds up and leaves ¥1");
            var store2 = new RobotUsageStore(null);
            store2.Apply(Pk("A", 100.5), T0);
            var s2 = new RobotUsageProvider(locator, http, store2, () => T0).FetchAsync(default).GetAwaiter().GetResult();
            Check(s2.Windows[0].Value == "¥101", "robot provider 13: 100.5 yen shows as ¥101");
        });

        // 14: usage の途中の取り消しは外へ出す
        WithOpenAIConfig("test-admin-key", locator =>
        {
            using var cts = new CancellationTokenSource();
            using var http = new HttpClient(new FakeOpenAI { CancelOnUsage = cts });
            var threw = false;
            try { new RobotUsageProvider(locator, http, GeminiStore(), () => T0).FetchAsync(cts.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { threw = true; }
            Check(threw, "robot provider 14: a cancel during the usage request is rethrown");
        });

        // 15: 機体なし＋額の失敗
        WithOpenAIConfig("test-admin-key", locator =>
        {
            using var http = new HttpClient(new FakeOpenAI { CostsStatus = 401 });
            var s = new RobotUsageProvider(locator, http, new RobotUsageStore(null), () => T0).FetchAsync(default).GetAwaiter().GetResult();
            Check(s.Status == ProviderStatus.Warning && s.Summary == "今月 ¥0 / 上限 ¥3,000", "robot provider 15: no robot and a costs failure is a warning with zero");
        });

        // 16: 鍵を文に出さない
        WithOpenAIConfig("test-admin-key", locator =>
        {
            using var http = new HttpClient(new FakeOpenAI { CostsThrows = new HttpRequestException("bad key test-admin-key or sk-other-12345678") });
            var s = new RobotUsageProvider(locator, http, GeminiStore(), () => T0).FetchAsync(default).GetAwaiter().GetResult();
            Check(s.Windows[2].Summary == "OpenAI の取得に失敗: bad key [redacted] or [redacted]", "robot provider 16: the failure is shown without the keys");
            Check(!s.Summary.Contains("test-admin-key") && s.Windows.All(w => !w.Summary.Contains("test-admin-key")), "robot provider 16: the configured key is in no summary");
            Check(s.Windows.All(w => !w.Summary.Contains("sk-other-12345678")), "robot provider 16: a key-shaped text is in no summary");
        });

        // 17: 合計が 0 円のときの割合は 0
        WithOpenAIConfig(null, locator =>
        {
            using var http = new HttpClient(new FakeOpenAI());
            var store = new RobotUsageStore(null);
            store.Apply(Pk("A", 0), T0);
            var s = new RobotUsageProvider(locator, http, store, () => T0).FetchAsync(default).GetAwaiter().GetResult();
            Check(s.Windows[1].UsedPercent == 0, "robot provider 17: zero yen gives a zero share");
        });

        // D14 月の始まりは UTC
        WithOpenAIConfig("test-admin-key", locator =>
        {
            var fake = new FakeOpenAI();
            using var http = new HttpClient(fake);
            var jan = new DateTimeOffset(2027, 1, 1, 8, 0, 0, TimeSpan.FromHours(9));
            new RobotUsageProvider(locator, http, new RobotUsageStore(null), () => jan).FetchAsync(default).GetAwaiter().GetResult();
            Check(Req(fake, 0).Contains("start_time=1796083200"), "robot provider D14: month start is decided in UTC");
        });
    }

    // ---- 偽の OpenAI と設定（D の共通部品） ----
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

    // 一時フォルダに設定ファイルを作り、OpenAI の鍵と CODEXBAR_CONFIG を差し替えて body を回す
    private static void WithOpenAIConfig(string? apiKey, Action<ConfigLocator> body, string? projectId = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "aiusagetray-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "config.json");
            var key = apiKey is null ? "null" : "\"" + apiKey + "\"";
            File.WriteAllText(path, "{\"version\":1,\"providers\":[{\"id\":\"openai\",\"enabled\":false,\"apiKey\":" + key + "}]}");
            WithEnv([("CODEXBAR_CONFIG", path), ("OPENAI_ADMIN_KEY", null), ("OPENAI_PROJECT_ID", projectId)], () => body(new ConfigLocator()));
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

        // 21: 要求の URI（D1 と同じ start_time 1796083200）
        WithOpenAIConfig("test-admin-key", locator =>
        {
            var fake = new FakeOpenAI();
            using var http = new HttpClient(fake);
            new RobotUsageProvider(locator, http, GeminiStore(), () => T0).FetchAsync(default).GetAwaiter().GetResult();
            Check(fake.Requests[0].Uri.PathAndQuery == "/v1/organization/costs?start_time=1796083200&bucket_width=1d&limit=31&group_by=line_item", "openai request 21: costs URI");
            Check(fake.Requests[1].Uri.PathAndQuery == "/v1/organization/usage/completions?start_time=1796083200&bucket_width=1d&limit=31&group_by=model", "openai request 21: usage URI");
        });
        WithOpenAIConfig("test-admin-key", locator =>
        {
            var fake = new FakeOpenAI();
            using var http = new HttpClient(fake);
            new RobotUsageProvider(locator, http, GeminiStore(), () => T0).FetchAsync(default).GetAwaiter().GetResult();
            Check(fake.Requests[0].Uri.Query.EndsWith("&project_ids=proj_test") && fake.Requests[1].Uri.Query.EndsWith("&project_ids=proj_test"), "openai request 21: both requests carry the project");
        }, projectId: "proj_test");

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

    // ---- C. 受け口（RobotUsageListener） ----
    private static void SendUdp(int port, string text)
    {
        using var client = new System.Net.Sockets.UdpClient();
        var bytes = Encoding.UTF8.GetBytes(text);
        client.Send(bytes, bytes.Length, "127.0.0.1", port);
    }

    private static void RobotListenerChecks()
    {
        var store = new RobotUsageStore(null);
        var changed = 0;
        using var signal = new ManualResetEventSlim(false);
        var listener = new RobotUsageListener(store, 0, () => T0);
        listener.Changed += () => { Interlocked.Increment(ref changed); signal.Set(); };
        Check(listener.IsListening && listener.BoundPort > 0, "robot listener: opens a port");
        SendUdp(listener.BoundPort, PacketB);
        Check(signal.Wait(TimeSpan.FromSeconds(3)), "robot listener: a packet raises Changed");
        Check(Volatile.Read(ref changed) == 1 && store.Summarize(T0, "gemini").MonthYen == 150.25, "robot listener: Changed once and the store has the total");
        signal.Reset();
        SendUdp(listener.BoundPort, "hello");
        SendUdp(listener.BoundPort, PacketB.Replace("150.25", "151"));
        Check(signal.Wait(TimeSpan.FromSeconds(3)), "robot listener: keeps listening after a broken packet");
        Check(store.Summarize(T0, "gemini").MonthYen == 151, "robot listener: the packet after a broken one is applied");
        using (var second = new RobotUsageListener(new RobotUsageStore(null), listener.BoundPort, () => T0))
            Check(!second.IsListening && second.BoundPort == 0, "robot listener: a second listener on the same port fails quietly");
        var port = listener.BoundPort;
        listener.Dispose();
        signal.Reset();
        var before = Volatile.Read(ref changed);
        SendUdp(port, PacketB.Replace("150.25", "152"));
        Check(!signal.Wait(TimeSpan.FromMilliseconds(500)) && Volatile.Read(ref changed) == before, "robot listener: nothing after Dispose");

        // 10: 同じ電文を続けて受けても Changed は 1 回
        var dupStore = new RobotUsageStore(null);
        var dupChanged = 0;
        using var dupSignal = new ManualResetEventSlim(false);
        using (var dup = new RobotUsageListener(dupStore, 0, () => T0))
        {
            dup.Changed += () => { Interlocked.Increment(ref dupChanged); dupSignal.Set(); };
            SendUdp(dup.BoundPort, PacketB);
            Check(dupSignal.Wait(TimeSpan.FromSeconds(3)), "robot listener 10: the first packet raises Changed");
            SendUdp(dup.BoundPort, PacketB);
            Thread.Sleep(500);
            Check(Volatile.Read(ref dupChanged) == 1 && dupStore.Summarize(T0, "gemini").MonthYen == 150.25, "robot listener 10: the same packet again does not raise Changed");
        }

        // 11: 購読が例外を投げても受け続ける
        var throwStore = new RobotUsageStore(null);
        using (var thrower = new RobotUsageListener(throwStore, 0, () => T0))
        {
            thrower.Changed += () => throw new InvalidOperationException("subscriber failed");
            SendUdp(thrower.BoundPort, PacketB.Replace("150.25", "151"));
            Thread.Sleep(300);
            SendUdp(thrower.BoundPort, PacketB.Replace("150.25", "152"));
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (throwStore.Summarize(T0, "gemini").MonthYen != 152 && DateTime.UtcNow < deadline) Thread.Sleep(20);
            Check(throwStore.Summarize(T0, "gemini").MonthYen == 152, "robot listener 11: keeps receiving after a subscriber throws");
        }

        // 12: Dispose はポートを放す
        var releaseFirst = new RobotUsageListener(new RobotUsageStore(null), 0, () => T0);
        var releasedPort = releaseFirst.BoundPort;
        releaseFirst.Dispose();
        using (var releaseSecond = new RobotUsageListener(new RobotUsageStore(null), releasedPort, () => T0))
            Check(releaseSecond.IsListening && releaseSecond.BoundPort == releasedPort, "robot listener 12: Dispose releases the port");

        // 26: 自分だけ（127.0.0.1）ではなく、LAN の宛先でも受ける。機体は LAN から送ってくる。
        // LAN のアドレスが無い PC（網につながっていない）では確かめられないので飛ばす
        var lan = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up
                && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a));
        if (lan is null)
        {
            Console.WriteLine("SKIP robot listener 26: no LAN address on this PC");
        }
        else
        {
            var lanStore = new RobotUsageStore(null);
            using var lanSignal = new ManualResetEventSlim();
            using var lanListener = new RobotUsageListener(lanStore, 0, () => T0);
            lanListener.Changed += () => lanSignal.Set();
            using (var client = new System.Net.Sockets.UdpClient())
            {
                var bytes = Encoding.UTF8.GetBytes(PacketB);
                client.Send(bytes, bytes.Length, new System.Net.IPEndPoint(lan, lanListener.BoundPort));
            }
            Check(lanSignal.Wait(TimeSpan.FromSeconds(3)) && lanStore.Summarize(T0, "gemini").MonthYen == 150.25, "robot listener 26: a packet to the LAN address arrives");
        }
    }

    // ---- B. 合計の持ち方（RobotUsageStore） ----
    private static readonly DateTimeOffset T0 = new(2026, 12, 23, 10, 0, 0, TimeSpan.FromHours(9));

    private static RobotUsagePacket Pk(string id, double yen, string provider = "gemini", int month = 202612, long? tokensIn = null, long? tokensOut = null) =>
        new(id, provider, month, yen, tokensIn, tokensOut);

    private static bool Near(double actual, double expected, double tolerance = 1e-9) => Math.Abs(actual - expected) < tolerance;

    private static void RobotStoreChecks()
    {
        var s = new RobotUsageStore(null);
        var empty = s.Summarize(T0, "gemini");
        Check(empty is { HasData: false, MonthYen: 0, TodayYen: 0, TurnsToday: 0, MonthInputTokens: null, MonthOutputTokens: null, LastSeen: null }, "robot store: empty store has no data");
        Check(s.Apply(Pk("A", 100), T0), "robot store: first packet is applied");
        var r = s.Summarize(T0, "gemini");
        Check(r is { HasData: true, MonthYen: 100, TodayYen: 0, TurnsToday: 0 }, "robot store: first sight is not counted as today");
        Check(s.Apply(Pk("A", 112.5), T0.AddMinutes(5)), "robot store: a larger total is applied");
        r = s.Summarize(T0.AddMinutes(5), "gemini");
        Check(r.MonthYen == 112.5 && r.TodayYen == 12.5 && r.TurnsToday == 1 && r.LastSeen == T0.AddMinutes(5), "robot store: today and turns grow with the total");
        Check(!s.Apply(Pk("A", 112.5), T0.AddMinutes(6)), "robot store: the same total again changes nothing");
        Check(s.Summarize(T0.AddMinutes(6), "gemini").TurnsToday == 1, "robot store: the same total again does not add a turn");
        var nextMorning = T0.AddDays(1).AddHours(-1);
        r = s.Summarize(nextMorning, "gemini");
        Check(r.MonthYen == 112.5 && r.TodayYen == 0 && r.TurnsToday == 0, "robot store: a new day starts from zero when summarized");
        Check(s.Apply(Pk("A", 120), nextMorning), "robot store: next day packet is applied");
        r = s.Summarize(nextMorning, "gemini");
        Check(r.MonthYen == 120 && r.TodayYen == 7.5 && r.TurnsToday == 1, "robot store: next day counts from the previous total");
        Check(!s.Apply(Pk("A", 999, month: 202611), nextMorning), "robot store: an older month is ignored");
        Check(s.Summarize(nextMorning, "gemini").MonthYen == 120, "robot store: an older month leaves the total");
        var jan1 = new DateTimeOffset(2027, 1, 1, 8, 0, 0, TimeSpan.FromHours(9));
        r = s.Summarize(jan1, "gemini");
        Check(r.HasData && r.MonthYen == 0 && r.TodayYen == 0, "robot store: a new month shows zero before its first packet");
        Check(s.Apply(Pk("A", 3, month: 202701), jan1), "robot store: first packet of the new month is applied");
        r = s.Summarize(jan1, "gemini");
        Check(r.MonthYen == 3 && r.TodayYen == 3 && r.TurnsToday == 1, "robot store: new month counts its first packet as today");

        s = new RobotUsageStore(null);
        s.Apply(Pk("A", 50), T0);
        s.Apply(Pk("A", 0, month: 202701), jan1);
        r = s.Summarize(jan1, "gemini");
        Check(r.MonthYen == 0 && r.TurnsToday == 0, "robot store: a new month starting at zero has no turns");

        s = new RobotUsageStore(null);
        s.Apply(Pk("A", 100), T0);
        s.Apply(Pk("A", 112.5), T0);
        Check(s.Apply(Pk("A", 5), T0), "robot store: a total that vanished is applied");
        r = s.Summarize(T0, "gemini");
        Check(r.MonthYen == 5 && r.TodayYen == 0 && r.TurnsToday == 1, "robot store: a vanished total gives zero today");
        s.Apply(Pk("A", 8), T0);
        r = s.Summarize(T0, "gemini");
        Check(r.MonthYen == 8 && r.TodayYen == 3 && r.TurnsToday == 2, "robot store: counting continues after the total vanished");

        s = new RobotUsageStore(null);
        s.Apply(Pk("A", 100), T0);
        s.Apply(Pk("A", 110), T0);
        s.Apply(Pk("B", 50), T0);
        r = s.Summarize(T0, "gemini");
        Check(r.MonthYen == 160 && r.TodayYen == 10 && r.TurnsToday == 1, "robot store: robots are summed");
        s.Apply(Pk("A", 70, "openai"), T0);
        Check(s.Summarize(T0, "gemini").MonthYen == 160 && s.Summarize(T0, "openai").MonthYen == 70, "robot store: providers are kept apart");

        s = new RobotUsageStore(null);
        s.Apply(Pk("A", 10), T0);
        Check(s.Summarize(T0, "gemini") is { MonthInputTokens: null, MonthOutputTokens: null }, "robot store: no tokens stays null");
        s.Apply(Pk("A", 12, tokensIn: 1000, tokensOut: 200), T0);
        s.Apply(Pk("B", 5, tokensIn: 30, tokensOut: 4), T0);
        r = s.Summarize(T0, "gemini");
        Check(r.MonthInputTokens == 1030 && r.MonthOutputTokens == 204, "robot store: tokens are summed over robots");
        var turnsBefore = r.TurnsToday;
        Check(s.Apply(Pk("A", 12, tokensIn: 1500, tokensOut: 200), T0), "robot store: a token-only change is applied");
        r = s.Summarize(T0, "gemini");
        Check(r.MonthInputTokens == 1530 && r.MonthOutputTokens == 204 && r.TurnsToday == turnsBefore, "robot store: a token-only change adds no turn");

        // PC の今月より先の月は受けない。受けると、偽の月の 1 通で本物の今月の分が月末まで捨てられ続ける
        s = new RobotUsageStore(null);
        Check(!s.Apply(Pk("A", 5, month: 202701), T0) && !s.Summarize(T0, "gemini").HasData, "robot store: next month is dropped");
        s.Apply(Pk("A", 100), T0);
        Check(!s.Apply(Pk("A", 5, month: 202701), T0), "robot store: next month does not replace this month's total");
        Check(s.Apply(Pk("A", 101), T0) && s.Summarize(T0, "gemini").MonthYen == 101, "robot store: this month still updates after a next-month packet");
        // 年をまたがない月（11 月に 12 月の電文）でも捨てる
        s = new RobotUsageStore(null);
        var nov = new DateTimeOffset(2026, 11, 15, 10, 0, 0, TimeSpan.FromHours(9));
        Check(!s.Apply(Pk("A", 5, month: 202612), nov) && !s.Summarize(nov, "gemini").HasData, "robot store: next month within the same year is dropped");
        Check(s.Apply(Pk("A", 6, month: 202611), nov) && s.Summarize(nov, "gemini").MonthYen == 6, "robot store: the current month in November is applied");
        s = new RobotUsageStore(null);
        Check(!s.Apply(Pk("A", 5, month: 209912), T0), "robot store: a far future month is dropped");
        Check(s.Apply(Pk("A", 100), T0) && s.Summarize(T0, "gemini").MonthYen == 100, "robot store: a real packet still works after a far future one");
        s = new RobotUsageStore(null);
        Check(s.Apply(Pk("A", 9, month: 202611), T0), "robot store: a past month from a new robot is kept");
        Check(s.Summarize(T0, "gemini") is { HasData: true, MonthYen: 0 }, "robot store: a past month is not counted in this month");

        s = new RobotUsageStore(null);
        var all64 = Enumerable.Range(0, 64).All(i => s.Apply(Pk($"D{i:00}", 1), T0));
        Check(all64 && s.Summarize(T0, "gemini").MonthYen == 64, "robot store: 64 robots are kept");
        Check(!s.Apply(Pk("D64", 1), T0) && s.Summarize(T0, "gemini").MonthYen == 64, "robot store: the 65th robot is dropped");
        Check(s.Apply(Pk("D00", 2), T0) && s.Summarize(T0, "gemini").MonthYen == 65, "robot store: a known robot still updates at the limit");
        // 一杯のときは、過ぎた月の分から捨てて枠を空ける。今月の分は残す
        Check(s.Apply(Pk("D00", 3, month: 202701), jan1), "robot store: a known robot moves to the new month at the limit");
        Check(s.Apply(Pk("NEW", 7, month: 202701), jan1), "robot store: a full store drops past months to make room");
        Check(s.Summarize(jan1, "gemini").MonthYen == 10, "robot store: making room keeps this month's robots");
        Check(s.Apply(Pk("D01", 1, month: 202701), jan1) && s.Summarize(jan1, "gemini").MonthYen == 11, "robot store: a dropped robot can come back");

        // 4: 出力トークンだけの変化も表示の変化として受ける
        s = new RobotUsageStore(null);
        s.Apply(Pk("A", 100, tokensIn: 1500, tokensOut: 200), T0);
        Check(s.Apply(Pk("A", 100, tokensIn: 1500, tokensOut: 300), T0) && s.Summarize(T0, "gemini").MonthOutputTokens == 300, "robot store 4: an output-token-only change is applied");

        // 8: LastSeen は機体の中で一番新しいもの
        s = new RobotUsageStore(null);
        s.Apply(Pk("A", 1), T0);
        s.Apply(Pk("B", 2), T0.AddMinutes(10));
        Check(s.Summarize(T0.AddMinutes(10), "gemini").LastSeen == T0.AddMinutes(10), "robot store 8: LastSeen is the latest over robots");

        var dir = Path.Combine(Path.GetTempPath(), "aiusagetray-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            // 5: 月が替わった電文も保存する
            var monthPath = Path.Combine(dir, "month", "robot-usage.json");
            var monthStore = new RobotUsageStore(monthPath);
            monthStore.Apply(Pk("A", 100), T0);
            var newYear = new DateTimeOffset(2027, 1, 1, 8, 0, 0, TimeSpan.FromHours(9));
            monthStore.Apply(Pk("A", 5, month: 202701), newYear);
            Check(new RobotUsageStore(monthPath).Summarize(newYear, "gemini").MonthYen == 5, "robot store 5: a month change is saved");

            // 6: 複数の機体の保存と読み直し
            var twoPath = Path.Combine(dir, "two", "robot-usage.json");
            var two = new RobotUsageStore(twoPath);
            two.Apply(Pk("A", 1), T0);
            two.Apply(Pk("B", 2), T0.AddSeconds(11));
            Check(new RobotUsageStore(twoPath).Summarize(T0, "gemini").MonthYen == 3, "robot store 6: two robots are saved and reloaded");

            // 7: 65 件の保存ファイルは 64 件まで読む
            string EntryJson(string id, double monthYen, double dayStartYen) =>
                "{\"Provider\":\"gemini\",\"DeviceId\":\"" + id + "\",\"Month\":202612,\"MonthYen\":" + monthYen.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + ",\"MonthInputTokens\":null,\"MonthOutputTokens\":null,\"LastSeen\":\"2026-12-23T10:00:00+09:00\",\"Day\":20261223,\"DayStartYen\":"
                + dayStartYen.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"DayTurns\":0}";
            Directory.CreateDirectory(Path.Combine(dir, "hand"));
            var bigPath = Path.Combine(dir, "hand", "big.json");
            File.WriteAllText(bigPath, "[" + string.Join(",", Enumerable.Range(0, 65).Select(i => EntryJson($"D{i:00}", 1, 1))) + "]");
            Check(new RobotUsageStore(bigPath).Summarize(T0, "gemini").MonthYen == 64, "robot store 7: a file with 65 entries loads 64");

            // 9: 今日の分は負にならない
            var negPath = Path.Combine(dir, "hand", "negative.json");
            File.WriteAllText(negPath, "[" + EntryJson("A", 5, 10) + "]");
            var neg = new RobotUsageStore(negPath).Summarize(T0, "gemini");
            Check(neg.MonthYen == 5 && neg.TodayYen == 0, "robot store 9: today never goes below zero");
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }

        dir = Path.Combine(Path.GetTempPath(), "aiusagetray-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(dir, "sub", "robot-usage.json");
            var first = new RobotUsageStore(path);
            first.Apply(Pk("A", 100), T0);
            Check(Directory.Exists(Path.Combine(dir, "sub")) && File.Exists(path), "robot store: saving creates the folder and file");
            first.Apply(Pk("A", 112.5, tokensIn: 1000, tokensOut: 200), T0.AddMinutes(5));
            r = new RobotUsageStore(path).Summarize(T0.AddMinutes(5), "gemini");
            Check(r.MonthYen == 112.5 && r.TodayYen == 12.5 && r.TurnsToday == 1 && r.MonthInputTokens == 1000 && r.MonthOutputTokens == 200,
                "robot store: state survives a restart");
            File.WriteAllText(path, "{{{");
            Check(!new RobotUsageStore(path).Summarize(T0, "gemini").HasData, "robot store: a broken file starts empty");

            // 保存は 10 秒に 1 回まで（電文が続けて来ても書き込みを増やさない）。間の分は、次の保存か Flush で書く
            var throttled = Path.Combine(dir, "throttle", "robot-usage.json");
            var t = new RobotUsageStore(throttled);
            t.Apply(Pk("A", 1), T0);
            t.Apply(Pk("A", 2), T0.AddSeconds(9.999));
            Check(new RobotUsageStore(throttled).Summarize(T0, "gemini").MonthYen == 1, "robot store: a save within 10 seconds is held back");
            Check(t.Summarize(T0, "gemini").MonthYen == 2, "robot store: a held-back save still shows the new total");
            t.Apply(Pk("A", 3), T0.AddSeconds(10));
            Check(new RobotUsageStore(throttled).Summarize(T0, "gemini").MonthYen == 3, "robot store: a save at 10 seconds is written");
            t.Apply(Pk("A", 4), T0.AddSeconds(11));
            t.Flush();
            Check(new RobotUsageStore(throttled).Summarize(T0, "gemini").MonthYen == 4, "robot store: Flush writes what was held back");
            // PC の時計が戻っても、書き込みを止めたままにしない
            t.Apply(Pk("A", 5), T0.AddSeconds(30));
            t.Apply(Pk("A", 6), T0.AddSeconds(5));
            Check(new RobotUsageStore(throttled).Summarize(T0, "gemini").MonthYen == 6, "robot store: a save after the clock went back is written");
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    // ---- A. 電文（RobotUsagePacket.TryParse） ----
    private const string PacketB = """{"v":1,"kind":"robot-usage","id":"4F39DC","provider":"gemini","month":202612,"month_yen":150.25,"month_in":1200000,"month_out":86000}""";

    private static bool Parse(string json, out RobotUsagePacket? packet) =>
        RobotUsagePacket.TryParse(Encoding.UTF8.GetBytes(json), out packet);

    private static bool Accepts(string json) => Parse(json, out var p) && p is not null;

    private static bool Rejects(string json) => !Parse(json, out var p) && p is null;

    private static void RobotPacketChecks()
    {
        Check(Parse(PacketB, out var b) && b is { DeviceId: "4F39DC", Provider: "gemini", Month: 202612, MonthYen: 150.25, MonthInputTokens: 1200000, MonthOutputTokens: 86000 },
            "robot packet: base packet parses with every field");
        Check(Parse("""{"v":1,"kind":"robot-usage","id":"4F39DC","provider":"gemini","month":202612,"month_yen":150.25}""", out var noTokens)
              && noTokens is { MonthInputTokens: null, MonthOutputTokens: null },
            "robot packet: tokens are optional");
        Check(Rejects(PacketB.Replace("\"v\":1", "\"v\":2")), "robot packet: v=2 is rejected");
        Check(Rejects(PacketB.Replace("\"robot-usage\"", "\"other\"")), "robot packet: other kind is rejected");
        Check(Parse(PacketB.Replace("\"gemini\"", "\"openai\""), out var openai) && openai!.Provider == "openai", "robot packet: openai provider is accepted");
        Check(Rejects(PacketB.Replace("\"gemini\"", "\"claude\"")), "robot packet: claude provider is rejected");
        Check(Rejects(PacketB.Replace("\"gemini\"", "\"Gemini\"")), "robot packet: provider is case sensitive");
        Check(Accepts(PacketB.Replace("202612", "202001")), "robot packet: month 202001 is accepted");
        Check(Accepts(PacketB.Replace("202612", "200001")), "robot packet: month 200001 is accepted");
        Check(Accepts(PacketB.Replace("202612", "209912")), "robot packet: month 209912 is accepted");
        foreach (var bad in new[] { "199912", "209913", "202600", "202613", "202612.5" })
            Check(Rejects(PacketB.Replace("202612", bad)), $"robot packet: month {bad} is rejected");
        Check(Accepts(PacketB.Replace("150.25", "0")), "robot packet: month_yen 0 is accepted");
        Check(Accepts(PacketB.Replace("150.25", "1000000")), "robot packet: month_yen 1000000 is accepted");
        Check(Rejects(PacketB.Replace("150.25", "-0.01")), "robot packet: negative month_yen is rejected");
        Check(Rejects(PacketB.Replace("150.25", "1000000.01")), "robot packet: month_yen above the limit is rejected");
        Check(Rejects(PacketB.Replace("150.25", "\"150\"")), "robot packet: month_yen as a string is rejected");
        Check(Accepts(PacketB.Replace("4F39DC", "ABCDEFGHIJKLMNOP")), "robot packet: 16 character id is accepted");
        Check(Rejects(PacketB.Replace("4F39DC", "ABCDEFGHIJKLMNOPQ")), "robot packet: 17 character id is rejected");
        Check(Rejects(PacketB.Replace("4F39DC", "")), "robot packet: empty id is rejected");
        Check(Rejects(PacketB.Replace("4F39DC", "a b")), "robot packet: id with a space is rejected");
        Check(Accepts(PacketB.Replace("4F39DC", "a_B-9")), "robot packet: id with underscore and hyphen is accepted");
        Check(Rejects(PacketB.Replace("4F39DC", "\uFF21")), "robot packet: full-width id is rejected");
        Check(Accepts(PacketB.Replace("1200000", "1000000000000")), "robot packet: month_in at the limit is accepted");
        Check(Rejects(PacketB.Replace("1200000", "1000000000001")), "robot packet: month_in above the limit is rejected");
        Check(Rejects(PacketB.Replace("1200000", "-1")), "robot packet: negative month_in is rejected");
        Check(Rejects(PacketB.Replace("1200000", "1.5")), "robot packet: fractional month_in is rejected");
        // 1〜3: v の下限、id の記号、month_out の範囲
        Check(Rejects(PacketB.Replace("\"v\":1", "\"v\":0")), "robot packet 1: v=0 is rejected");
        Check(Rejects(PacketB.Replace("\"v\":1", "\"v\":-1")), "robot packet 1: v=-1 is rejected");
        Check(Accepts(PacketB.Replace("4F39DC", "Zz09")), "robot packet 2: id Zz09 is accepted");
        foreach (var symbol in new[] { "[", "{", "@", "`", ":", "/" })
            Check(Rejects(PacketB.Replace("4F39DC", "A" + symbol + "B")), $"robot packet 2: id with '{symbol}' is rejected");
        Check(Accepts(PacketB.Replace("86000", "1000000000000")), "robot packet 3: month_out at the limit is accepted");
        Check(Rejects(PacketB.Replace("86000", "1000000000001")), "robot packet 3: month_out above the limit is rejected");
        Check(Rejects(PacketB.Replace("86000", "-1")), "robot packet 3: negative month_out is rejected");
        Check(Rejects(PacketB.Replace("86000", "1.5")), "robot packet 3: fractional month_out is rejected");
        var padded = PacketB + new string(' ', 512 - Encoding.UTF8.GetByteCount(PacketB));
        Check(Encoding.UTF8.GetByteCount(padded) == 512 && Accepts(padded), "robot packet: exactly 512 bytes is accepted");
        Check(Rejects(padded + " "), "robot packet: 513 bytes is rejected");
        Check(Rejects(""), "robot packet: empty data is rejected");
        Check(Rejects("hello"), "robot packet: plain text is rejected");
        Check(Rejects("[1,2]"), "robot packet: a JSON array is rejected");
        Check(Rejects(PacketB.Replace("\"v\":1,", "")), "robot packet: missing v is rejected");
        Check(Rejects(PacketB.Replace("\"kind\":\"robot-usage\",", "")), "robot packet: missing kind is rejected");
        Check(Rejects(PacketB.Replace("\"id\":\"4F39DC\",", "")), "robot packet: missing id is rejected");
        Check(Rejects(PacketB.Replace("\"provider\":\"gemini\",", "")), "robot packet: missing provider is rejected");
        Check(Rejects(PacketB.Replace("\"month\":202612,", "")), "robot packet: missing month is rejected");
        Check(Rejects(PacketB.Replace("\"month_yen\":150.25,", "")), "robot packet: missing month_yen is rejected");
        Check(Rejects(PacketB.Replace("\"v\":1", "\"v\":\"1\"")), "robot packet: v as a string is rejected");
        Check(Rejects(PacketB.Replace("\"v\":1", "\"v\":1.5")), "robot packet: fractional v is rejected");
    }
}
