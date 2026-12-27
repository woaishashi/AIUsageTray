using System.Globalization;
using CodexBarWindows.Providers;

namespace CodexBarWindows.Services;

/// <summary>
/// 丸型LCDの残量計（device/firmware）へ送る1行を作る。
/// 形式（値は 10 個）:
/// U,Claude5時間%,Claudeリセットまでの分,Claude週%,GPT5時間%,GPTリセットまでの分,GPT週%,Fable週%,ロボット今月の円,Geminiの円,OpenAI APIの円
/// 割合はアプリの表示と同じく「使った割合」を送る（2026-12-19 本人の指定。以前は残りを送っていた）。
/// GPT は ChatGPT と Codex の共用枠。分からない値は -1。
/// 1 行は最大 51 字（U,100,20000,100,100,20000,100,100,99999,99999,99999）。
/// </summary>
internal static class GaugeLine
{
    private const int Unknown = -1;
    private const int MaxResetMinutes = 20000;
    private const int MaxYen = 99999;

    public static string Build(IReadOnlyList<ProviderSnapshot> snapshots, DateTimeOffset now)
    {
        var claudeSnapshot = snapshots.FirstOrDefault(snapshot => snapshot.ProviderId == "claude");
        var claude = Fields(claudeSnapshot, now);
        var gpt = Fields(snapshots.FirstOrDefault(snapshot => snapshot.ProviderId == ChatGptUsageProvider.ProviderId), now);
        var fable = UsedPercent(claudeSnapshot?.Windows.FirstOrDefault(window =>
            window.Kind == WindowKind.ModelWeekly && window.Name.Contains("Fable", StringComparison.OrdinalIgnoreCase)), now);
        var robot = snapshots.FirstOrDefault(snapshot => snapshot.ProviderId == RobotUsageProvider.ProviderId);
        var total = Yen(robot?.Windows.FirstOrDefault(window => window.Kind == WindowKind.RobotTotal));
        var gemini = Yen(RobotPart(robot, "Gemini"));
        var openAi = Yen(RobotPart(robot, "GPT"));
        return string.Create(
            CultureInfo.InvariantCulture,
            $"U,{claude.Used5},{claude.ResetMinutes},{claude.Used7},{gpt.Used5},{gpt.ResetMinutes},{gpt.Used7},{fable},{total},{gemini},{openAi}");
    }

    private static UsageWindow? RobotPart(ProviderSnapshot? robot, string namePrefix) =>
        robot?.Windows.FirstOrDefault(window =>
            window.Kind == WindowKind.RobotPart && window.Name.StartsWith(namePrefix, StringComparison.Ordinal));

    private static int Yen(UsageWindow? window) =>
        window?.Amount is double amount
            ? (int)Math.Clamp(Math.Round(amount, MidpointRounding.AwayFromZero), 0, MaxYen)
            : Unknown;

    private static (int Used5, int ResetMinutes, int Used7) Fields(ProviderSnapshot? snapshot, DateTimeOffset now)
    {
        if (snapshot is null)
        {
            return (Unknown, Unknown, Unknown);
        }

        var session = snapshot.Windows.FirstOrDefault(window => window.Kind == WindowKind.Session);
        var weekly = snapshot.Windows.FirstOrDefault(window => window.Kind == WindowKind.Weekly);
        return (UsedPercent(session, now), ResetMinutes(session, now), UsedPercent(weekly, now));
    }

    private static int UsedPercent(UsageWindow? window, DateTimeOffset now)
    {
        if (window?.UsedPercent is not double used)
        {
            return Unknown;
        }

        // リセット時刻を過ぎた値は、次の取得までの間も枠が戻ったものとして扱う
        if (window.ResetsAt is DateTimeOffset resetsAt && resetsAt <= now)
        {
            return 0;
        }

        // アプリの「{0:0}%」と同じ丸め方にする
        return (int)Math.Round(Math.Clamp(used, 0, 100), MidpointRounding.AwayFromZero);
    }

    private static int ResetMinutes(UsageWindow? window, DateTimeOffset now)
    {
        if (window?.UsedPercent is null || window.ResetsAt is not DateTimeOffset resetsAt || resetsAt <= now)
        {
            return Unknown;
        }

        return (int)Math.Min(Math.Ceiling((resetsAt - now).TotalMinutes), MaxResetMinutes);
    }
}
