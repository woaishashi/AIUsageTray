using System.Diagnostics;
using System.Drawing.Drawing2D;
using CodexBarWindows.Providers;
using CodexBarWindows.Services;

namespace CodexBarWindows;

internal sealed class PopoverView : Control
{
    private readonly Action _refresh, _settings, _exit;
    private readonly List<(Rectangle Bounds, Action Action)> _targets = new();
    private IReadOnlyList<ProviderSnapshot> _snapshots = Array.Empty<ProviderSnapshot>();
    private string _message = "";
    private readonly ToolTip _tooltip = new();
    private readonly List<(Rectangle Bounds, string Text)> _tips = new();
    public bool Compact { get; private set; } = true;
    public event Action? LayoutChanged;

    // 「使用状況 ↗」で開く処理。テストでブラウザを開かないため差し替えられる
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Action<string> UrlOpener { get; set; } = OpenUrl;
    public int PreferredLogicalWidth => Compact ? ColumnX(CompactColumns().Count + (RobotSnapshot() is null ? 0 : 1)) - (CompactColumnStep - CompactColumnWidth) + 9 : DetailWidth;

    // 縮小表示の寸法（論理ピクセル）。列は「5時間・週間・モデル別の週間枠」。
    private const int CompactNameWidth = 54, CompactColumnWidth = 78, CompactColumnStep = 88, CompactRowHeight = 27, CompactRowsTop = 24;

    // 詳細表示の幅。Claude のカード 1 枚分（2026-12-21 に Codex を外し、820 から縮めた）。
    private const int DetailWidth = 420;
    private static readonly Color ClaudeAccent = Color.FromArgb(236, 177, 143);
    private static readonly Color RobotAccent = Color.FromArgb(159, 184, 245);
    private static readonly Color GptAccent = Color.FromArgb(126, 214, 190);

    public PopoverView(Action refresh, Action settings, Action exit)
    {
        _refresh = refresh; _settings = settings; _exit = exit;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
        var layoutItem = new ToolStripMenuItem("", null, (_, _) => ToggleLayout());
        ContextMenuStrip = new ContextMenuStrip();
        ContextMenuStrip.Items.AddRange(new ToolStripItem[]
        {
            layoutItem, new ToolStripSeparator(),
            new ToolStripMenuItem(UiText.Refresh, null, (_, _) => _refresh()),
            new ToolStripMenuItem(UiText.OpenConfigFolder, null, (_, _) => _settings()),
            new ToolStripMenuItem(UiText.Exit, null, (_, _) => _exit()),
        });
        ContextMenuStrip.Opening += (_, _) =>
        {
            layoutItem.Text = Compact ? "詳細表示" : "縮小表示";
        };
    }

    public void SetSnapshots(IReadOnlyList<ProviderSnapshot> snapshots, string message)
    {
        _snapshots = snapshots; _message = message; Invalidate();
    }

    public int PreferredLogicalHeight
    {
        get
        {
            if (Compact) return CompactRowsTop + CompactRowHeight * CompactProviders().Count + 4;
            var (cards, current) = DetailState();
            return 157 + cards[current].Height + (cards.Count >= 2 ? 16 : 0);
        }
    }

    private const int DotSize = 7, DotGap = 7;

    private sealed record DetailCard(ProviderSnapshot Snapshot, int Height, Color Accent);

    private int _detailIndex;

    // 詳細表示のカードの並びと、出しているカードの番号。
    // 並びは Claude、GPT、ほかの提供元（codex・claude・chatgpt・robot 以外）、最後にロボット。番号は、提供元が減っても範囲に収める
    private (List<DetailCard> Cards, int Current) DetailState()
    {
        var cards = new List<DetailCard>();
        var claude = ClaudeSnapshot();
        cards.Add(new DetailCard(claude, CardHeight(claude), ClaudeAccent));
        if (GptSnapshot() is { } gpt)
            cards.Add(new DetailCard(gpt, 155 + 77 * Meters(gpt).Count, GptAccent));
        foreach (var snapshot in _snapshots.Where(s => s.ProviderId is not "codex" and not "claude" and not ChatGptUsageProvider.ProviderId and not RobotUsageProvider.ProviderId))
            cards.Add(new DetailCard(snapshot, CardHeight(snapshot), Color.FromArgb(159, 184, 245)));
        if (RobotSnapshot() is { } robot)
            cards.Add(new DetailCard(robot, 155 + 77 * robot.Windows.Count, RobotAccent));
        return (cards, Math.Clamp(_detailIndex, 0, cards.Count - 1));
    }

    private static Rectangle DetailCardBounds(int w, DetailCard card) => new(20, 91, w - 40, card.Height);

    // 縮小表示の i 番目の列の左端
    private static int ColumnX(int i) => 9 + CompactNameWidth + 8 + i * CompactColumnStep;

    // Codex は 2026-12-21 に外した。データが届いても表示しない。
    private ProviderSnapshot ClaudeSnapshot() => _snapshots.FirstOrDefault(s => s.ProviderId == "claude")
        ?? new ProviderSnapshot("claude", "Claude", ProviderStatus.Pending, UiText.Checking, "", Array.Empty<UsageWindow>(), DateTimeOffset.Now);

    // ChatGPT と Codex の共用枠。設定で外してあれば届かないので、行もカードも出さない
    private ProviderSnapshot? GptSnapshot() => _snapshots.FirstOrDefault(s => s.ProviderId == ChatGptUsageProvider.ProviderId);

    private ProviderSnapshot? RobotSnapshot() => _snapshots.FirstOrDefault(s => s.ProviderId == RobotUsageProvider.ProviderId);

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tooltip.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        // All geometry is in logical pixels, including hit testing on high-DPI displays.
        var scale = DeviceDpi / 96f;
        g.ScaleTransform(scale, scale);
        var w = (int)(Width / scale); var h = (int)(Height / scale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        _targets.Clear(); _tips.Clear();
        using (var bg = new LinearGradientBrush(new Rectangle(0, 0, w, h), Color.FromArgb(30, 48, 65), Color.FromArgb(20, 23, 42), 45f))
            g.FillRectangle(bg, 0, 0, w, h);
        Glow(g, new Rectangle(-100, -180, 700, 660), Color.FromArgb(50, 48, 206, 181));
        Glow(g, new Rectangle(w - 440, 80, 620, 620), Color.FromArgb(40, 146, 108, 225));
        using (var edge = new Pen(Color.FromArgb(95, 214, 234, 247)))
            g.DrawRoundedRectangle(edge, new Rectangle(1, 1, w - 3, h - 3), Compact ? 11 : 18);

        if (Compact)
        {
            DrawCompact(g, w, h);
            return;
        }

        TextAt(g, "AIUsageTray", 22, 16, 240, 30, 15, true);
        Button(g, new Rectangle(210, 23, 78, 30), "縮小表示", ToggleLayout);
        Button(g, new Rectangle(w - 122, 24, 40, 34), "↻", _refresh, Color.FromArgb(52, 120, 155));
        Button(g, new Rectangle(w - 74, 24, 30, 34), "−", () => { if (FindForm() is { } f) f.WindowState = FormWindowState.Minimized; });
        Button(g, new Rectangle(w - 38, 24, 30, 34), "×", () => FindForm()?.Hide());

        // カードは 1 枚だけ。複数あるときは、枠をクリックすると次のカードへ替わり、下に点を並べる。
        var (cards, current) = DetailState();
        var card = DetailCardBounds(w, cards[current]);
        if (cards[current].Snapshot.ProviderId == RobotUsageProvider.ProviderId) DrawRobotCard(g, cards[current].Snapshot, card);
        else DrawCard(g, cards[current].Snapshot, card, cards[current].Accent);
        if (cards.Count >= 2)
        {
            var left = (w - (cards.Count * DotSize + (cards.Count - 1) * DotGap)) / 2;
            for (var i = 0; i < cards.Count; i++)
            {
                using var dot = new SolidBrush(i == current ? cards[i].Accent : Color.FromArgb(72, 225, 237, 249));
                g.FillEllipse(dot, left + i * (DotSize + DotGap), card.Bottom + 5, DotSize, DotSize);
            }
        }
        TextAt(g, _message, 23, h - 48, w - 210, 27, 8, false, CodexColors.MutedText);
        Button(g, new Rectangle(w - 177, h - 52, 70, 32), "設定", _settings);
        Button(g, new Rectangle(w - 97, h - 52, 70, 32), "終了", _exit);
    }

    public void ToggleLayout()
    {
        Compact = !Compact;
        LayoutChanged?.Invoke();
        Invalidate();
    }

    private List<ProviderSnapshot> CompactProviders() =>
        GptSnapshot() is { } gpt ? [ClaudeSnapshot(), gpt] : [ClaudeSnapshot()];

    /// <summary>列の見出しと、その列に入る枠を選ぶ条件。モデル別の枠は届いた名前のまま列にする。</summary>
    private List<(string Label, Func<UsageWindow, bool> Match)> CompactColumns()
    {
        var columns = new List<(string, Func<UsageWindow, bool>)>
        {
            ("5時間", m => m.Kind == WindowKind.Session),
            ("週間", m => m.Kind == WindowKind.Weekly),
        };
        foreach (var name in CompactProviders().SelectMany(p => p.Windows)
                     .Where(m => m.Kind == WindowKind.ModelWeekly).Select(m => m.Name).Distinct().Take(3))
            columns.Add((ShortModelName(name), m => m.Kind == WindowKind.ModelWeekly && m.Name == name));
        return columns;
    }

    private static string ShortModelName(string name) =>
        name.StartsWith("週間 (", StringComparison.Ordinal) && name.EndsWith(')') ? name[4..^1] : name;

    private void DrawCompact(Graphics g, int w, int h)
    {
        Button(g, new Rectangle(w - 23, 4, 18, 18), "×", () => FindForm()?.Hide(), compact: true);
        var columns = CompactColumns();
        var robot = RobotSnapshot();
        // × のボタンを避けて、全体の最後の列だけ幅を狭める。ロボットの列があるときは、ロボットの列が最後
        for (var i = 0; i < columns.Count; i++)
            TextAt(g, columns[i].Label, ColumnX(i), 5, CompactColumnWidth - (i == columns.Count - 1 && robot is null ? 14 : 0), 16, 7.5f, false, CodexColors.MutedText);
        if (robot is not null)
            TextAt(g, "ロボット今月", ColumnX(columns.Count), 5, CompactColumnWidth - 14, 16, 7.5f, false, CodexColors.MutedText);

        var y = CompactRowsTop;
        foreach (var s in CompactProviders())
        {
            var isGpt = s.ProviderId == ChatGptUsageProvider.ProviderId;
            var accent = isGpt ? GptAccent : ClaudeAccent;
            TextAt(g, s.DisplayName, 9, y, CompactNameWidth, 19, 9.5f, true, accent);
            _tips[^1] = (_tips[^1].Bounds, $"{s.DisplayName} {s.Plan}  ·  {s.Summary}  ·  取得 {s.RefreshedAt.LocalDateTime:M/d HH:mm}");
            // GPT の行は、値が取れていないあいだ「—」を出さず、理由の文だけを行いっぱいに出す
            if (isGpt && s.Status != ProviderStatus.Available && s.Windows.Count == 0)
            {
                TextAt(g, s.Status == ProviderStatus.Pending ? UiText.Checking : s.Summary, ColumnX(0), y, w - ColumnX(0) - 9, 19, 8, false, CodexColors.MutedText);
                y += CompactRowHeight;
                continue;
            }
            var anyMeter = false;
            for (var i = 0; i < columns.Count; i++)
            {
                var meter = s.Windows.FirstOrDefault(columns[i].Match);
                if (meter is null)
                {
                    // 5時間・週間の欄が無いときだけ「—」を出す。モデル別の欄は、その社に枠が無ければ空ける。
                    if (i < 2) TextAt(g, "—", ColumnX(i), y, CompactColumnWidth, 19, 10, true, CodexColors.MutedText);
                    continue;
                }
                anyMeter = true;
                var x = ColumnX(i);
                var expired = meter.ResetsAt <= DateTimeOffset.Now;
                TextAt(g, meter.UsedPercent is double used ? $"{used:0}%" : "—", x, y, 38, 19, 10, true,
                    expired ? CodexColors.MutedText : accent);
                TextAt(g, meter.ResetsAt is { } reset ? (expired ? "済" : ShortRemaining(reset)) : "", x + 36, y + 1, CompactColumnWidth - 36, 18, 7.5f, false,
                    CodexColors.MutedText, true);
                _tips[^1] = (new Rectangle(x, y, CompactColumnWidth, 23), meter.ResetsAt is { } r
                    ? $"{meter.Name}  {meter.UsedPercent:0.#}% 使用  ·  リセット {r.LocalDateTime:M/d HH:mm}{(expired ? "（済み・次の記録を待機）" : "")}"
                    : meter.Summary);
                Glass(g, new Rectangle(x, y + 20, CompactColumnWidth, 3), 1, Color.FromArgb(28, 225, 237, 249));
                if (meter.UsedPercent is double value && value > 0)
                {
                    using var fill = new SolidBrush(expired ? CodexColors.Offline : value >= 90 ? CodexColors.Error : accent);
                    g.FillRectangle(fill, x, y + 20, Math.Max(2, CompactColumnWidth * (float)Math.Clamp(value / 100, 0, 1)), 3);
                }
            }
            // ロボットの列があるときは、Claude の最後の列の右端までで止める（ロボットの列に重ねない）
            if (!anyMeter && s.Status != ProviderStatus.Available)
                TextAt(g, s.Summary, ColumnX(0) + 22, y, robot is null ? w - ColumnX(0) - 30 : ColumnX(columns.Count - 1) + CompactColumnWidth - (ColumnX(0) + 22), 19, 8, false, CodexColors.MutedText);
            y += CompactRowHeight;
        }

        if (robot is not null) DrawCompactRobot(g, robot, ColumnX(columns.Count), CompactRowsTop);
    }

    private void DrawCompactRobot(Graphics g, ProviderSnapshot robot, int x, int y)
    {
        var total = robot.Windows.FirstOrDefault(m => m.Kind == WindowKind.RobotTotal);
        var value = total?.Value ?? "—";
        var hasValue = value != "—";
        var tip = robot.Details.Length > 0 ? robot.Details : robot.Summary;
        // 列のどこでも同じ文が出るよう、値と小さい字のそれぞれの直後に範囲ごと置き換える
        TextAt(g, value, x, y, 46, 19, 10, true, hasValue ? RobotAccent : CodexColors.MutedText);
        _tips[^1] = (new Rectangle(x, y, CompactColumnWidth, 23), tip);
        if (hasValue)
        {
            TextAt(g, "/" + RobotUsageProvider.MonthlyLimitYen.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), x + 44, y + 1, 34, 18, 7.5f, false, CodexColors.MutedText, true);
            _tips[^1] = (new Rectangle(x, y, CompactColumnWidth, 23), tip);
        }
        Glass(g, new Rectangle(x, y + 20, CompactColumnWidth, 3), 1, Color.FromArgb(28, 225, 237, 249));
        if (total?.UsedPercent is double percent && percent > 0)
        {
            using var fill = new SolidBrush(percent >= 90 ? CodexColors.Error : RobotAccent);
            g.FillRectangle(fill, x, y + 20, Math.Max(2, CompactColumnWidth * (float)Math.Clamp(percent / 100, 0, 1)), 3);
        }
    }

    private static string ShortRemaining(DateTimeOffset reset)
    {
        var span = reset - DateTimeOffset.Now;
        return span.TotalDays >= 1 ? $"{(int)span.TotalDays}日{span.Hours}h" : $"{(int)span.TotalHours}:{span.Minutes:00}";
    }

    private static int CardHeight(ProviderSnapshot s) => 266 + Meters(s).Count * 77;

    private static List<UsageWindow> Meters(ProviderSnapshot s)
    {
        var meters = s.Windows.Where(w => w.Kind != WindowKind.Extra).ToList();
        if (!meters.Any(w => w.Kind == WindowKind.Session))
            meters.Insert(0, new UsageWindow("セッション · 5時間", s.Status == ProviderStatus.Pending ? "確認中" : s.Summary, Kind: WindowKind.Session));
        if (!meters.Any(w => w.Kind == WindowKind.Weekly))
            meters.Insert(Math.Min(1, meters.Count), new UsageWindow("週間", "週間枠は未取得", Kind: WindowKind.Weekly));
        return meters;
    }

    private void DrawCard(Graphics g, ProviderSnapshot s, Rectangle card, Color accent)
    {
        Glass(g, card, 18, Color.FromArgb(25, 228, 242, 255));
        var x = card.Left + 20; var y = card.Top + 19; var width = card.Width - 40;
        using (var dot = new SolidBrush(accent)) g.FillEllipse(dot, x, y + 11, 9, 9);
        TextAt(g, s.DisplayName, x + 20, y, width - 102, 34, 17, true);
        TextAt(g, s.Plan ?? "—", card.Right - 110, y + 7, 88, 25, 9, true, accent, true);
        y += 43;
        TextAt(g, StatusText(s.Status) + "  ·  " + s.Summary, x, y, width, 25, 8, false, CodexColors.MutedText);
        y += 33;
        foreach (var meter in Meters(s))
        {
            var expired = meter.ResetsAt <= DateTimeOffset.Now;
            TextAt(g, meter.Name, x, y, width - 105, 24, 10, true);
            TextAt(g, meter.UsedPercent is double used ? $"{used:0.#}% 使用" : "—", x + width - 105, y, 105, 25, 10, true,
                expired ? CodexColors.MutedText : accent, true);
            Glass(g, new Rectangle(x, y + 31, width, 6), 3, Color.FromArgb(28, 225, 237, 249));
            if (meter.UsedPercent is double value && value > 0)
            {
                var color = expired ? CodexColors.Offline : value >= 90 ? CodexColors.Error : accent;
                using var brush = new SolidBrush(color);
                g.FillRectangle(brush, x + 1, y + 32, Math.Max(2, (width - 2) * (float)Math.Clamp(value / 100, 0, 1)), 4);
            }
            var detail = meter.ResetsAt is { } reset
                ? (expired ? "リセット済み · 次の記録を待機" : $"リセット {reset.LocalDateTime:M/d HH:mm} · {Remaining(reset)}")
                : meter.Summary;
            TextAt(g, detail, x, y + 44, width, 23, 8, false, CodexColors.MutedText);
            y += 77;
        }
        using (var line = new Pen(Color.FromArgb(30, Color.White))) g.DrawLine(line, x, y, x + width, y);
        y += 12;
        // GPT にはモデル別の枠が無いので、この欄を出さない（カードの高さもその分低い）
        if (s.ProviderId != ChatGptUsageProvider.ProviderId)
        {
            var modelLabel = "モデル別の週間枠";
            var model = s.Windows.Any(w => w.Kind == WindowKind.ModelWeekly) ? "上のメーターに表示"
                : s.Status == ProviderStatus.Available ? "取得元からの提供なし" : "接続後に取得";
            TextAt(g, modelLabel, x, y, width, 20, 8, false, CodexColors.MutedText);
            TextAt(g, model, x, y + 22, width, 26, 10, true);
            TextAt(g, s.CostLine ?? "追加の使用量情報なし", x, y + 53, width, 23, 8, false, CodexColors.MutedText);
            var extra = s.Windows.FirstOrDefault(w => w.Kind == WindowKind.Extra);
            if (extra is not null) TextAt(g, extra.Summary, x, y + 76, width, 22, 8, false, CodexColors.MutedText);
        }
        TextAt(g, $"取得 {s.RefreshedAt.LocalDateTime:M/d HH:mm}", x, card.Bottom - 39, width - 78, 23, 8, false, CodexColors.MutedText);
        var url = s.ProviderId switch
        {
            "claude" => "https://claude.ai/settings/usage",
            ChatGptUsageProvider.ProviderId => "https://chatgpt.com/codex/settings/usage",
            _ => "https://platform.openai.com/usage"
        };
        Button(g, new Rectangle(card.Right - 98, card.Bottom - 44, 78, 28), "使用状況 ↗", () => UrlOpener(url));
    }

    private static string StatusText(ProviderStatus status) => status switch
    {
        ProviderStatus.Available => "取得済み",
        ProviderStatus.Pending => "確認中",
        ProviderStatus.Error => "取得失敗",
        ProviderStatus.Warning => "要確認",
        _ => "未接続"
    };

    private void DrawRobotCard(Graphics g, ProviderSnapshot s, Rectangle card)
    {
        Glass(g, card, 18, Color.FromArgb(25, 228, 242, 255));
        var x = card.Left + 20; var y = card.Top + 19; var width = card.Width - 40;
        using (var dot = new SolidBrush(RobotAccent)) g.FillEllipse(dot, x, y + 11, 9, 9);
        TextAt(g, s.DisplayName, x + 20, y, width - 102, 34, 17, true);
        TextAt(g, s.Plan ?? "—", card.Right - 110, y + 7, 88, 25, 9, true, RobotAccent, true);
        y += 43;
        TextAt(g, StatusText(s.Status) + "  ·  " + s.Summary, x, y, width, 25, 8, false, CodexColors.MutedText);
        y += 33;
        foreach (var meter in s.Windows)
        {
            var isTotal = meter.Kind == WindowKind.RobotTotal;
            TextAt(g, meter.Name, x, y, width - 105, 24, 10, true);
            var value = isTotal && meter.UsedPercent is double used ? $"{meter.Value}（{used:0}%）" : meter.Value ?? "—";
            TextAt(g, value, x + width - 105, y, 105, 25, 10, true, RobotAccent, true);
            Glass(g, new Rectangle(x, y + 31, width, 6), 3, Color.FromArgb(28, 225, 237, 249));
            if (meter.UsedPercent is double percent && percent > 0)
            {
                using var brush = new SolidBrush(isTotal && percent >= 90 ? CodexColors.Error : RobotAccent);
                g.FillRectangle(brush, x + 1, y + 32, Math.Max(2, (width - 2) * (float)Math.Clamp(percent / 100, 0, 1)), 4);
            }
            TextAt(g, meter.Summary, x, y + 44, width, 23, 8, false, CodexColors.MutedText);
            y += 77;
        }
        using (var line = new Pen(Color.FromArgb(30, Color.White))) g.DrawLine(line, x, y, x + width, y);
        TextAt(g, $"取得 {s.RefreshedAt.LocalDateTime:M/d HH:mm}", x, card.Bottom - 39, width - 78, 23, 8, false, CodexColors.MutedText);
        Button(g, new Rectangle(card.Right - 98, card.Bottom - 44, 78, 28), "使用状況 ↗", () => UrlOpener("https://aistudio.google.com/usage"));
    }

    private static string Remaining(DateTimeOffset reset)
    {
        var span = reset - DateTimeOffset.Now;
        return span.TotalDays >= 1 ? $"あと{(int)span.TotalDays}日 {span.Hours}時間" : span.TotalHours >= 1 ? $"あと{(int)span.TotalHours}時間 {span.Minutes}分" : $"あと{Math.Max(1, (int)Math.Ceiling(span.TotalMinutes))}分";
    }

    private void TextAt(Graphics g, string text, int x, int y, int w, int h, float size, bool bold = false, Color? color = null, bool right = false)
    {
        using var font = UiFont(size, bold ? FontStyle.Bold : FontStyle.Regular);
        using var brush = new SolidBrush(color ?? CodexColors.Text);
        using var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap,
            Alignment = right ? StringAlignment.Far : StringAlignment.Near, LineAlignment = StringAlignment.Center };
        var rect = new Rectangle(x, y, w, Math.Max(h, (int)Math.Ceiling(font.GetHeight(g)) + 2));
        g.DrawString(text, font, brush, rect, format);
        _tips.Add((rect, text));
    }

    /// <summary>
    /// 文字の大きさを 96 DPI のポイントで受け取り、ピクセルで作る。描画先の Graphics の DPI はシステムの DPI
    /// （メイン画面の拡大率）になるため、ポイントのままだと ScaleTransform の拡大と二重にかかる。
    /// </summary>
    private static Font UiFont(float points, FontStyle style) => new("Yu Gothic UI", points * 96f / 72f, style, GraphicsUnit.Pixel);

    private void Button(Graphics g, Rectangle bounds, string label, Action action, Color? color = null, bool compact = false)
    {
        Glass(g, bounds, compact ? 4 : 8, color ?? Color.FromArgb(24, 225, 239, 255));
        if (compact)
        {
            using var font = UiFont(7.5f, FontStyle.Bold);
            using var brush = new SolidBrush(CodexColors.Text);
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(label, font, brush, bounds, format);
        }
        else TextAt(g, label, bounds.X + 6, bounds.Y, bounds.Width - 12, bounds.Height, 8, true);
        _targets.Add((bounds, action));
    }

    private static void Glass(Graphics g, Rectangle bounds, int radius, Color color)
    {
        using var path = new GraphicsPath();
        var d = radius * 2;
        path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90); path.CloseFigure();
        using var fill = new LinearGradientBrush(bounds, color, Color.FromArgb(Math.Max(5, color.A / 3), color), 100f);
        using var edge = new Pen(Color.FromArgb(48, 233, 246, 255));
        g.FillPath(fill, path); g.DrawPath(edge, path);
    }

    private static void Glow(Graphics g, Rectangle bounds, Color color)
    {
        using var path = new GraphicsPath(); path.AddEllipse(bounds);
        using var brush = new PathGradientBrush(path) { CenterColor = color, SurroundColors = new[] { Color.Transparent } };
        g.FillPath(brush, path);
    }

    // 詳細表示のカードの上か。カードが 2 枚以上あるときだけ、クリックで次のカードへ替わる
    private bool OnSwitchableCard(Point point)
    {
        if (Compact) return false;
        var (cards, current) = DetailState();
        return cards.Count >= 2 && DetailCardBounds((int)(Width / (DeviceDpi / 96f)), cards[current]).Contains(point);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        DragIfMoved(e);
        var point = new Point((int)(e.X / (DeviceDpi / 96f)), (int)(e.Y / (DeviceDpi / 96f)));
        Cursor = _targets.Any(t => t.Bounds.Contains(point)) || OnSwitchableCard(point) ? Cursors.Hand : Cursors.Default;
        var tip = TipAt(point);
        if (_tooltip.GetToolTip(this) != tip) _tooltip.SetToolTip(this, tip);
    }

    /// <summary>論理ピクセルの位置にあるポインタの下の文。直近に描いた絵の範囲で探す。</summary>
    internal string TipAt(Point logicalPoint) => _tips.FirstOrDefault(t => t.Bounds.Contains(logicalPoint)).Text ?? "";

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        var point = new Point((int)(e.X / (DeviceDpi / 96f)), (int)(e.Y / (DeviceDpi / 96f)));
        if (e.Clicks >= 2)
        {
            // 縮小表示のダブルクリックは、押した場所で開くカードを決める。GPT の行なら GPT、ロボットの列ならロボット、それ以外は Claude
            if (Compact)
                _detailIndex = GptSnapshot() is not null && point.Y >= CompactRowsTop + CompactRowHeight
                    ? 1
                    : RobotSnapshot() is not null && point.X >= ColumnX(CompactColumns().Count) - 5
                        ? DetailState().Cards.Count - 1
                        : 0;
            ToggleLayout();
            return;
        }
        foreach (var target in _targets) if (target.Bounds.Contains(point)) { target.Action(); return; }
        if (OnSwitchableCard(point))
        {
            var (cards, current) = DetailState();
            _detailIndex = (current + 1) % cards.Count;
            LayoutChanged?.Invoke();
            Invalidate();
            return;
        }
        // 動かし始めてから移動に入る。すぐ移動に入ると、ダブルクリックが届かない。
        if (Compact || point.Y < 85) _dragFrom = e.Location;
    }

    private Point? _dragFrom;

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _dragFrom = null;
    }

    private void DragIfMoved(MouseEventArgs e)
    {
        if (_dragFrom is not { } from || e.Button != MouseButtons.Left) return;
        if (Math.Abs(e.X - from.X) < SystemInformation.DragSize.Width && Math.Abs(e.Y - from.Y) < SystemInformation.DragSize.Height) return;
        _dragFrom = null;
        if (FindForm() is not { } form) return;
        NativeMethods.ReleaseCapture();
        NativeMethods.SendMessage(form.Handle, NativeMethods.WmNcLButtonDown, NativeMethods.HtCaption, IntPtr.Zero);
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }
}
