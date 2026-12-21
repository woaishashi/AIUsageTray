using System.Globalization;
using CodexBarWindows.Providers;

namespace CodexBarWindows.Services;

/// <summary>
/// 丸型LCDの残量計（device/firmware）へ送る1行を作る。
/// 形式: U,Claude5時間枠の使用%,リセットまでの分,Claude週枠の使用%,-1,-1,-1（後ろの 3 つは旧 Codex の欄）
/// アプリの表示と同じく「使った割合」を送る（2026-12-19 本人の指定。以前は残りを送っていた）。
/// 分からない値は -1。Codex は 2026-12-21 に外した（ChatGPT と枠が統合され、ローカルの記録では正しく取れない）。
/// 古い残量計でも崩れないよう 1 行の形は変えず、Codex の 3 つは常に -1 を送る。
/// </summary>
internal static class GaugeLine
{
    private const int Unknown = -1;
    private const int MaxResetMinutes = 20000;

    public static string Build(IReadOnlyList<ProviderSnapshot> snapshots, DateTimeOffset now)
    {
        var claude = Fields(snapshots.FirstOrDefault(snapshot => snapshot.ProviderId == "claude"), now);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"U,{claude.Used5},{claude.ResetMinutes},{claude.Used7},{Unknown},{Unknown},{Unknown}");
    }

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
