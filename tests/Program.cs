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
        Console.WriteLine($"{_checks} checks passed.");
    }
}
