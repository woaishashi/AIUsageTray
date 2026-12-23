using System.Text.Json;

namespace CodexBarWindows.Services;

internal sealed record RobotUsageSummary(bool HasData, double MonthYen, double TodayYen, int TurnsToday, long? MonthInputTokens, long? MonthOutputTokens, DateTimeOffset? LastSeen);

/// <summary>
/// 機体が送ってきた今月の合計を、機体の id と提供元ごとに 1 件ずつ持つ。
/// 受信のスレッドと画面のスレッドから呼ばれるので、全体を lock で守る。
/// </summary>
internal sealed class RobotUsageStore
{
    /// <summary>持てる機体の数（id と提供元の組）。これを超える新しい鍵は捨てる。</summary>
    public const int MaxEntries = 64;

    /// <summary>保存の間隔。これより短い間は書かずにおく。</summary>
    public static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(10);

    private readonly object _gate = new();
    private readonly string? _statePath;
    private DateTimeOffset? _lastSaved;
    private bool _unsaved;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    public RobotUsageStore(string? statePath)
    {
        _statePath = statePath;
        if (statePath is not null)
        {
            Load(statePath);
        }
    }

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIUsageTray", "robot-usage.json");

    /// <summary>電文を取り込む。表示の数字が変わったら true。</summary>
    public bool Apply(RobotUsagePacket packet, DateTimeOffset now)
    {
        lock (_gate)
        {
            var nowMonth = now.Year * 100 + now.Month;
            var today = nowMonth * 100 + now.Day;

            // PC の今月より先の月は受けない。1 度受けると、本物の今月の電文が「古い」として捨てられ続ける。
            // 月替わりの数秒のずれで捨てた分は、合計が累計なので次の電文で追いつく
            if (packet.Month > nowMonth)
            {
                return false;
            }

            var key = packet.Provider + "|" + packet.DeviceId;
            if (!_entries.TryGetValue(key, out var entry))
            {
                if (_entries.Count >= MaxEntries)
                {
                    // 一杯のときは、過ぎた月の分（表示に使わない）から捨てて枠を空ける
                    foreach (var past in _entries.Where(e => e.Value.Month < nowMonth).Select(e => e.Key).ToList())
                    {
                        _entries.Remove(past);
                    }

                    if (_entries.Count >= MaxEntries)
                    {
                        return false;
                    }
                }

                // 初めて見た分は今日の分に数えない
                _entries[key] = new Entry
                {
                    Provider = packet.Provider,
                    DeviceId = packet.DeviceId,
                    Month = packet.Month,
                    MonthYen = packet.MonthYen,
                    MonthInputTokens = packet.MonthInputTokens,
                    MonthOutputTokens = packet.MonthOutputTokens,
                    LastSeen = now,
                    Day = today,
                    DayStartYen = packet.MonthYen,
                    DayTurns = 0
                };
                Save(now);
                return true;
            }

            if (packet.Month < entry.Month)
            {
                return false;
            }

            if (packet.Month > entry.Month)
            {
                entry.Month = packet.Month;
                entry.MonthYen = packet.MonthYen;
                entry.MonthInputTokens = packet.MonthInputTokens;
                entry.MonthOutputTokens = packet.MonthOutputTokens;
                entry.LastSeen = now;
                entry.Day = today;
                entry.DayStartYen = 0;
                entry.DayTurns = packet.MonthYen > 0 ? 1 : 0;
                Save(now);
                return true;
            }

            if (entry.Day != today)
            {
                entry.Day = today;
                entry.DayStartYen = entry.MonthYen;
                entry.DayTurns = 0;
            }

            if (packet.MonthYen > entry.MonthYen)
            {
                entry.DayTurns++;
            }
            else if (packet.MonthYen < entry.MonthYen)
            {
                // 機体の合計が消えた。今日の分が負にならないよう、起点を下げる
                entry.DayStartYen = Math.Min(entry.DayStartYen, packet.MonthYen);
            }

            var changed = packet.MonthYen != entry.MonthYen
                || packet.MonthInputTokens != entry.MonthInputTokens
                || packet.MonthOutputTokens != entry.MonthOutputTokens;
            entry.MonthYen = packet.MonthYen;
            entry.MonthInputTokens = packet.MonthInputTokens;
            entry.MonthOutputTokens = packet.MonthOutputTokens;
            entry.LastSeen = now;
            if (changed)
            {
                Save(now);
            }

            return changed;
        }
    }

    public RobotUsageSummary Summarize(DateTimeOffset now, string provider)
    {
        lock (_gate)
        {
            var nowMonth = now.Year * 100 + now.Month;
            var today = nowMonth * 100 + now.Day;
            var ofProvider = _entries.Values.Where(e => e.Provider == provider).ToList();
            var current = ofProvider.Where(e => e.Month == nowMonth).ToList();
            var todays = current.Where(e => e.Day == today).ToList();
            var withIn = current.Where(e => e.MonthInputTokens is not null).ToList();
            var withOut = current.Where(e => e.MonthOutputTokens is not null).ToList();

            return new RobotUsageSummary(
                ofProvider.Count > 0,
                current.Sum(e => e.MonthYen),
                todays.Sum(e => Math.Max(0, e.MonthYen - e.DayStartYen)),
                todays.Sum(e => e.DayTurns),
                withIn.Count > 0 ? withIn.Sum(e => e.MonthInputTokens!.Value) : null,
                withOut.Count > 0 ? withOut.Sum(e => e.MonthOutputTokens!.Value) : null,
                current.Count > 0 ? current.Max(e => e.LastSeen) : null);
        }
    }

    /// <summary>間隔の内で書かずにおいた分を、いま書く（終了のとき）。</summary>
    public void Flush()
    {
        lock (_gate)
        {
            if (_unsaved)
            {
                Write();
            }
        }
    }

    // 呼び出し側が lock を持っている。電文が続けて来ても、書き込みは SaveInterval に 1 回まで。
    // 書かずにおいた分は、次の保存か Flush で書く（合計は累計なので、書き損ねても次の電文で追いつく）
    private void Save(DateTimeOffset now)
    {
        if (_lastSaved is { } last && now >= last && now - last < SaveInterval)
        {
            _unsaved = true;
            return;
        }

        _lastSaved = now;
        Write();
    }

    // 保存の失敗は表示に影響しないので握りつぶす
    private void Write()
    {
        _unsaved = false;
        if (_statePath is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            var temp = _statePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_entries.Values.ToList()));
            File.Move(temp, _statePath, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    // 壊れていたら空で始める
    private void Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return;
            }

            var loaded = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(path));
            foreach (var entry in (loaded ?? []).Where(e => e is not null && e.Provider is not null && e.DeviceId is not null).Take(MaxEntries))
            {
                _entries[entry.Provider + "|" + entry.DeviceId] = entry;
            }
        }
        catch (Exception)
        {
            _entries.Clear();
        }
    }

    private sealed class Entry
    {
        public string Provider { get; set; } = "";
        public string DeviceId { get; set; } = "";
        public int Month { get; set; }
        public double MonthYen { get; set; }
        public long? MonthInputTokens { get; set; }
        public long? MonthOutputTokens { get; set; }
        public DateTimeOffset LastSeen { get; set; }
        public int Day { get; set; }
        public double DayStartYen { get; set; }
        public int DayTurns { get; set; }
    }
}
