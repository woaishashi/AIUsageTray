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
        var root = Path.Combine(Path.GetTempPath(), "AIUsageTray-test-" + Guid.NewGuid());
        var sessions = Path.Combine(root, "sessions");
        Directory.CreateDirectory(sessions);
        try
        {
            var file = Path.Combine(sessions, "a.jsonl");
            string Event(string rate, string time = "2026-09-26T10:00:00Z") =>
                "{\"timestamp\":\"" + time + "\",\"payload\":{\"rate_limits\":" + rate + "}}";
            var reader = new CodexRateLimitReader();
            CodexRateLimits? Read(string content) { File.WriteAllText(file, content); return reader.ReadLatest(root, default); }
            Check(Read(Event("null")) is null, "null rate limits do not crash");
            Check(Read(Event("{}")) is null, "empty payload is not success");
            Check(Read(Event("{\"primary\":{\"resets_at\":123}}")) is null, "missing percentage is not zero");
            Check(Read(Event("{\"primary\":{\"used_percent\":\"bad\"}}")) is null, "invalid percentage is ignored");
            Check(Read(Event("{\"primary\":{\"used_percent\":0,\"window_minutes\":300}}"))?.Primary?.UsedPercent == 0, "explicit zero preserved");
            const string weekly = "{\"primary\":{\"used_percent\":32,\"window_minutes\":10080},\"secondary\":null}";
            var result = Read(Event(weekly));
            var windows = CodexUsageProvider.BuildWindows(result);
            Check(windows.Count == 1 && windows[0].Kind == WindowKind.Weekly, "primary weekly is never labeled session");
            var both = CodexUsageProvider.BuildWindows(new(new(12, 300, null), new(42, 10080, null), "pro", DateTimeOffset.Now));
            Check(both[0].Kind == WindowKind.Session && both[1].Kind == WindowKind.Weekly, "legacy two-window layout");
            Check(Read(Event(weekly) + "\n" + Event("null") + "\n{partial")?.Primary?.UsedPercent == 32, "partial tail and null retain last valid record");
            File.WriteAllText(Path.Combine(sessions, "b.jsonl"), Event("{\"primary\":{\"used_percent\":99,\"window_minutes\":10080}}", "2026-09-25T10:00:00Z"));
            File.SetLastWriteTimeUtc(Path.Combine(sessions, "b.jsonl"), DateTime.UtcNow.AddHours(1));
            Check(reader.ReadLatest(root, default)?.Primary?.UsedPercent == 32, "event timestamp beats file modification time");
            File.Delete(Path.Combine(sessions, "b.jsonl"));
            Check(Read(Event("{\"limit_id\":\"other\",\"primary\":{\"used_percent\":80}}")) is null, "other limit bucket is not the core quota");
            File.WriteAllText(file, "{\"type\":\"turn_context\",\"timestamp\":\"2026-09-26T10:00:00Z\",\"payload\":{\"model\":\"gpt-test\"}}\n{partial");
            Check(CodexModelReader.ReadLatest(root, default) == "gpt-test", "model read independently of quota events");
        }
        finally { Directory.Delete(root, true); }

        var now = DateTimeOffset.Now;
        ProviderSnapshot codex = new("codex", "Codex", ProviderStatus.Available, "ローカルログの使用量", "",
            [new("週間", "32% 使用", now.AddDays(2), 32, WindowKind.Weekly)], now, "Pro", "過去30日: 2.3M トークン", "gpt-test");
        ProviderSnapshot claude = new("claude", "Claude", ProviderStatus.Available, "セッション 24% 使用", "",
            [new("セッション", "", now.AddHours(3), 24, WindowKind.Session), new("週間", "", now.AddDays(4), 45, WindowKind.Weekly),
             new("週間 (Sonnet)", "", now.AddDays(4), 12, WindowKind.ModelWeekly), new("週間 (Opus)", "", now.AddDays(4), 67, WindowKind.ModelWeekly)],
            now, "Max", "過去30日: 4.5M トークン");

        // 残量計（丸型LCD）へ送る1行
        Check(GaugeLine.Build([codex, claude], now) == "U,24,180,45,-1,-1,32", "gauge line: used percent, reset minutes, missing window is -1");
        Check(GaugeLine.Build([], now) == "U,-1,-1,-1,-1,-1,-1", "gauge line: no providers is all unknown");
        Check(GaugeLine.Build([ProviderSnapshot.Error("claude", "Claude", new Exception("x"))], now) == "U,-1,-1,-1,-1,-1,-1", "gauge line: failed fetch is unknown, not zero");
        ProviderSnapshot codexPastReset = new("codex", "Codex", ProviderStatus.Warning, "", "",
            [new("セッション", "", now.AddMinutes(-10), 80, WindowKind.Session), new("週間", "", now.AddDays(2), 99.5, WindowKind.Weekly)], now);
        Check(GaugeLine.Build([codexPastReset], now) == "U,-1,-1,-1,0,-1,100", "gauge line: window past its reset counts as unused; used rounds like the app");
        ProviderSnapshot claudeSoon = new("claude", "Claude", ProviderStatus.Available, "", "",
            [new("セッション", "", now.AddSeconds(90), 150, WindowKind.Session)], now);
        Check(GaugeLine.Build([claudeSoon], now) == "U,100,2,-1,-1,-1,-1", "gauge line: over 100% used clamps to 100; reset minutes round up");

        if (args.Contains("--live"))
        {
            codex = new CodexUsageProvider().FetchAsync(default).GetAwaiter().GetResult();
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            claude = new ClaudeUsageProvider(http).FetchAsync(default).GetAwaiter().GetResult();
            foreach (var s in new[] { codex, claude })
                Console.WriteLine(JsonSerializer.Serialize(new { s.ProviderId, s.Status, s.Model, s.Plan, s.Windows }));
            Check(codex.Model is not null, "live Codex model metadata");
            Check(codex.Windows.Any(w => w.Kind == WindowKind.Weekly), "live Codex weekly quota");
        }
        Directory.CreateDirectory(".tmp");
        ViewPrefs.FilePath = Path.GetFullPath(".tmp/view-test.txt");
        File.Delete(ViewPrefs.FilePath);
        using var form = new PopoverView(() => { }, () => { }, () => { });
        Check(!form.ShowCodex, "compact view shows only Claude by default");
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
        form.ShowCodex = true;
        Check(form.PreferredLogicalHeight == 82 && ViewPrefs.LoadShowCodex(), "showing Codex adds a row and is remembered");
        form.Size = new Size(form.PreferredLogicalWidth, form.PreferredLogicalHeight);
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
        bitmap.Save(args.Contains("--live") ? ".tmp/overview-live.png" : ".tmp/overview-test.png");
        using var window = new StatusForm(() => { }, () => { }, () => { });
        window.SetSnapshots([codex, claude], "");
        var compactSize = window.Size;
        var view = window.Controls[0];
        var mouseDown = typeof(Control).GetMethod("OnMouseDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        mouseDown.Invoke(view, [new MouseEventArgs(MouseButtons.Left, 2, 100, 30, 0)]);
        Check(window.Width == 820, "double-click expands to details");
        using var expanded = new Bitmap(window.Width, window.Height);
        view.DrawToBitmap(expanded, new Rectangle(Point.Empty, view.Size));
        expanded.Save(".tmp/overview-expanded.png");
        mouseDown.Invoke(view, [new MouseEventArgs(MouseButtons.Left, 1, 240, 35, 0)]);
        Check(window.Size == compactSize, "compact button restores window");
        File.Delete(ViewPrefs.FilePath);
        Console.WriteLine($"{_checks} checks passed.");
    }
}
