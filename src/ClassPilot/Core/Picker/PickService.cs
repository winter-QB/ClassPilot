using System.Security.Cryptography;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.IO;
using ClassPilot.Core.Models;

namespace ClassPilot.Core.Picker;

/// <summary>
/// 公平抽签引擎（开发文档第 1 章 + ARCHITECTURE.md“抽签规则”）。
///
/// 规则：
/// 1. 用 <see cref="RandomNumberGenerator"/>（CSPRNG）在合法候选集中<b>等概率</b>抽取，不使用伪随机玩具算法；
/// 2. 滚动窗口（默认=当前课时长；课表不可用时用 <c>ClassDurationMinutes</c>）内，每人最多被抽 2 次，
///    除非窗口内全员都已至少被抽过 1 次（此时放开 2 次上限，由“次数最少优先”保证公平）；
/// 3. 同一个人两次被抽之间至少间隔 4 次其他人的抽取（即最近 4 次抽取涉及的人暂不可抽）；
/// 4. 约束不可满足时按“窗口内次数最少 → 间隔最久”兜底，<b>绝不死锁</b>；
/// 5. 每节课开始 <see cref="ResetSession"/> 重置“本节课窗口”计数；滚动窗口仍按时间戳判断；
/// 6. 抽签历史持久化到 <c>pick-history.json</c>，只保留最近 30 天。
/// 7. v1.16「不重复轮转池」：设置 <c>PickRotationPoolEnabled</c>（默认开）时，改为对当前激活花名册维护
///    “本轮剩余池”——每抽 1 人移除 1 人（CSPRNG 等概率），本轮每人恰好一次；抽完后的下一次抽签自动开启新一轮。
///    池状态持久化到 <c>pick-cycle.json</c>，重启续池；花名册增删或切换名单时重置该名单的池。
///    关闭开关时回到上面的旧算法（保留原测试行为）。
///
/// 所有时间通过 <c>Func&lt;DateTime&gt;</c> 注入，便于测试；窗口时长通过快照提供器注入。
/// </summary>
public sealed class PickService : IPickService
{
    /// <summary>滚动窗口内每人最多被抽次数（全员都抽过之前生效）。</summary>
    public const int MaxPicksPerWindow = 2;

    /// <summary>同一人两次被抽之间至少间隔的“其他人抽取”次数。</summary>
    public const int MinGapBetweenSameStudent = 4;

    /// <summary>抽签历史保留天数。</summary>
    public const int HistoryRetentionDays = 30;

    private static readonly TimeSpan HistoryRetention = TimeSpan.FromDays(HistoryRetentionDays);

    private readonly object _gate = new();
    private readonly IRosterService _rosters;
    private readonly ISettingsService _settings;
    private readonly Func<DateTime> _now;
    private readonly Func<ScheduleSnapshot?> _snapshotProvider;
    private readonly string _historyPath;
    private readonly string _cyclePath;
    private readonly bool _persistHistory;

    /// <summary>按时间升序的抽签历史（内存中只保留最近 30 天）。</summary>
    private List<PickRecord> _history = new();

    /// <summary>v1.16：不重复轮转池状态（null 表示尚未建立/已失效，按“全员在池、第 1 轮”处理）。</summary>
    private PickCycleState? _cycle;

    /// <summary>本节课开始时刻；<see cref="DateTime.MinValue"/> 表示尚未重置过会话（按滚动时间窗口判断）。</summary>
    private DateTime _sessionStart = DateTime.MinValue;

    /// <summary>本节课内已抽签次数（SessionPickIndex 用）。</summary>
    private int _sessionPickCount;

    /// <summary>宿主（AppServices）使用的构造函数。</summary>
    public PickService(IRosterService rosters, ISettingsService settings)
        : this(rosters, settings, null, null, null)
    {
    }

    /// <summary>可测试构造函数：注入时间、课表快照、历史文件路径。</summary>
    public PickService(
        IRosterService rosters,
        ISettingsService settings,
        Func<DateTime>? now = null,
        Func<ScheduleSnapshot?>? snapshotProvider = null,
        string? historyFilePath = null,
        bool persistHistory = true,
        string? cycleFilePath = null)
    {
        _rosters = rosters ?? throw new ArgumentNullException(nameof(rosters));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _now = now ?? (() => DateTime.Now);
        _snapshotProvider = snapshotProvider ?? DefaultSnapshot;
        _historyPath = historyFilePath ?? AppPaths.PickHistoryFile;
        // 轮转池默认与抽签历史放在同一目录（测试传入临时历史路径时不会写到真实用户数据目录）。
        _cyclePath = cycleFilePath
                     ?? (historyFilePath is not null
                         ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(historyFilePath)) ?? ".", "pick-cycle.json")
                         : AppPaths.PickCycleFile);
        _persistHistory = persistHistory;
        LoadHistory();
        LoadCycle();
    }

    // =========================================================================
    // 公开契约
    // =========================================================================

    public IReadOnlyList<PickRecord> RecentPicks
    {
        get
        {
            lock (_gate)
            {
                return _history.OrderByDescending(r => r.PickedAt).Take(50).ToList();
            }
        }
    }

    public event EventHandler<PickResult>? Picked;

    /// <summary>当前抽签窗口时长：优先使用“当前这节课”的真实时长（精确到秒），否则用设置的课时长。</summary>
    public TimeSpan CurrentWindow => CurrentWindowCore();

    /// <summary>v1.16：不重复轮转池——当前花名册本轮还剩多少人可抽。</summary>
    public int CycleRemainingCount => GetCycleInfo().RemainingCount;

    /// <summary>v1.16：不重复轮转池——当前花名册当前轮次（从 1 开始）。</summary>
    public int CycleNumber => GetCycleInfo().CycleNumber;

    /// <summary>v1.16：读取某份花名册（默认当前激活）当前的轮转池快照；不修改/不持久化状态。无名单时返回 <see cref="PickCycleInfo.Empty"/>。</summary>
    public PickCycleInfo GetCycleInfo(string? rosterId = null)
    {
        lock (_gate)
        {
            Roster roster;
            try { roster = ResolveRoster(rosterId); }
            catch { return PickCycleInfo.Empty; }
            var students = roster.Students.Where(s => s.IsValid).ToList();
            if (students.Count == 0) return new PickCycleInfo(roster.Id, 0, 0, 0);
            var keys = DistinctKeys(students);
            var (cycleNumber, remaining) = EffectiveCycle(roster, students, keys);
            return new PickCycleInfo(roster.Id, cycleNumber, remaining.Count, keys.Count);
        }
    }

    public PickResult Pick(string? rosterId = null, bool announce = true)
    {
        PickResult result;
        lock (_gate)
        {
            result = PickCore(rosterId);
            if (_persistHistory)
            {
                SaveHistory();
                SaveCycle();
            }
        }

        if (announce)
        {
            try
            {
                Picked?.Invoke(this, result);
            }
            catch (Exception ex)
            {
                Log.Error("抽签结果事件处理失败", ex);
            }
        }
        return result;
    }

    public void ResetSession()
    {
        lock (_gate)
        {
            _sessionPickCount = 0;
            _sessionStart = _now();
        }
        Log.Info("抽签会话已重置（每节课开始）");
    }

    // =========================================================================
    // 核心算法
    // =========================================================================

    private PickResult PickCore(string? rosterId)
    {
        var roster = ResolveRoster(rosterId);
        var students = roster.Students.Where(s => s.IsValid).ToList();
        if (students.Count == 0)
            throw new InvalidOperationException("当前花名册还没有学生，请先导入或手动录入花名册。");

        var now = _now();
        // v1.16：默认走“全班不重复轮转池”；设置关闭时走下面的旧算法（保持旧测试/旧行为）。
        if (_settings.Current.PickRotationPoolEnabled)
            return PickFromCycle(roster, students, now);

        return PickLegacy(roster, students, now);
    }

    // ---------------------------------------------------------------------
    // v1.16：全班不重复轮转池
    // ---------------------------------------------------------------------

    private PickResult PickFromCycle(Roster roster, List<Student> students, DateTime now)
    {
        var keys = DistinctKeys(students);
        int cycleNumber;
        List<string> remaining;
        if (_cycle is not null && MatchesRoster(_cycle, roster, keys))
        {
            cycleNumber = _cycle.CycleNumber;
            remaining = _cycle.RemainingKeys.Distinct(StringComparer.Ordinal).ToList();
        }
        else
        {
            // 首次使用 / 换了花名册 / 花名册增删：为这份名单建立第 1 轮池。
            cycleNumber = 1;
            remaining = new List<string>(keys);
        }

        if (remaining.Count == 0)
        {
            // 上一轮已经全部抽完：现在开启新一轮（轮次 +1，全员重新入池）。
            cycleNumber++;
            remaining = new List<string>(keys);
        }
        if (remaining.Count == 0)
            throw new InvalidOperationException("当前花名册还没有学生，请先导入或手动录入花名册。");

        // CSPRNG 等概率从“本轮剩余池”里抽 1 人：一轮内每人恰好被抽到一次。
        var index = RandomNumberGenerator.GetInt32(remaining.Count);
        var chosenKey = remaining[index];
        remaining.RemoveAt(index);

        var chosen = students.First(st => string.Equals(st.Key, chosenKey, StringComparison.Ordinal));
        _cycle = new PickCycleState
        {
            RosterId = roster.Id,
            CycleNumber = cycleNumber,
            AllKeys = keys,
            RemainingKeys = remaining,
            UpdatedAt = now
        };
        _sessionPickCount++;

        _history.Add(new PickRecord
        {
            RosterId = roster.Id,
            StudentKey = chosen.Key,
            StudentId = chosen.DisplayId,
            StudentName = chosen.DisplayName,
            PickedAt = now
        });
        TrimHistory(now);

        return new PickResult
        {
            Roster = roster,
            Student = chosen,
            DisplayMode = roster.DisplayModeOverride ?? _settings.Current.PickDisplay,
            PickedAt = now,
            SessionPickIndex = _sessionPickCount
        };
    }

    /// <summary>旧算法（窗口内最多 2 次 + 间隔 4 人 + 兜底）。仅当 <c>PickRotationPoolEnabled=false</c> 时使用。</summary>
    private PickResult PickLegacy(Roster roster, List<Student> students, DateTime now)
    {
        var windowStart = now - CurrentWindowCore();
        if (_sessionStart != DateTime.MinValue && _sessionStart > windowStart)
            windowStart = _sessionStart; // 本节课开始后重新计数；滚动窗口仍按时间戳/会话起点判断

        // 只统计当前花名册的抽签历史（不同花名册互不影响）
        var rosterPicks = _history
            .Where(r => string.Equals(r.RosterId, roster.Id, StringComparison.Ordinal))
            .ToList();

        var counts = CountInWindow(rosterPicks, windowStart);
        var allCovered = students.All(st => counts.GetValueOrDefault(st.Key) > 0);

        // 间隔约束：最近 MinGap 次抽取涉及的人暂不可抽（同一人两次之间至少隔 4 次其他人）
        var recentKeys = RecentStudentKeys(rosterPicks);
        var gapOk = students.Where(st => !recentKeys.Contains(st.Key)).ToList();
        var gapSatisfiable = gapOk.Count > 0;
        if (!gapSatisfiable) gapOk = students; // 花名册人数 ≤4 时该约束本身不可满足，交给兜底

        List<Student> candidates;
        if (allCovered)
        {
            // 窗口内全员至少抽过 1 次：放开“最多 2 次”的上限，只保留间隔约束
            candidates = gapOk;
        }
        else
        {
            var underLimit = gapOk.Where(st => counts.GetValueOrDefault(st.Key) < MaxPicksPerWindow).ToList();
            if (underLimit.Count > 0)
            {
                candidates = underLimit;
            }
            else if (gapSatisfiable)
            {
                // 兜底 A：间隔满足但窗口内都达到上限（规则本身不可满足）→ 选窗口内次数最少的一档
                candidates = MinCountTier(gapOk, counts);
            }
            else
            {
                // 兜底 B：间隔与窗口上限都无法满足（花名册太小）→ 间隔最久优先，再取次数最少
                var oldest = MinLastPickTier(students, rosterPicks);
                candidates = MinCountTier(oldest, counts);
            }
        }

        if (candidates.Count == 0) candidates = students; // 理论上不会走到，保证绝不死锁

        var chosen = candidates[RandomNumberGenerator.GetInt32(candidates.Count)];
        _sessionPickCount++;

        _history.Add(new PickRecord
        {
            RosterId = roster.Id,
            StudentKey = chosen.Key,
            StudentId = chosen.DisplayId,
            StudentName = chosen.DisplayName,
            PickedAt = now
        });
        TrimHistory(now);

        return new PickResult
        {
            Roster = roster,
            Student = chosen,
            DisplayMode = roster.DisplayModeOverride ?? _settings.Current.PickDisplay,
            PickedAt = now,
            SessionPickIndex = _sessionPickCount
        };
    }

    /// <summary>当前花名册全部有效学生的去重键（保持花名册顺序）。</summary>
    private static List<string> DistinctKeys(IReadOnlyList<Student> students)
    {
        var keys = new List<string>(students.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var student in students)
        {
            var key = student.Key;
            if (key.Length == 0) continue;
            if (seen.Add(key)) keys.Add(key);
        }
        return keys;
    }

    /// <summary>持久化状态是否仍适用于这份花名册：同一名单 Id、学生集合没变、剩余键都属于当前名单。</summary>
    private static bool MatchesRoster(PickCycleState state, Roster roster, IReadOnlyList<string> keys)
    {
        if (state.CycleNumber < 1) return false;
        if (!string.Equals(state.RosterId, roster.Id, StringComparison.Ordinal)) return false;
        if (state.AllKeys is null || state.RemainingKeys is null) return false;
        if (state.AllKeys.Count != keys.Count) return false;
        var all = new HashSet<string>(state.AllKeys, StringComparer.Ordinal);
        var current = new HashSet<string>(keys, StringComparer.Ordinal);
        if (all.Count != current.Count) return false;
        foreach (var key in keys)
            if (!all.Contains(key)) return false;
        var remainingSeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in state.RemainingKeys)
        {
            if (!current.Contains(key)) return false;
            if (!remainingSeen.Add(key)) return false;
        }
        return true;
    }

    /// <summary>不改动状态地得出“当前生效的轮次与剩余池”：状态失效时视为第 1 轮、全员在池。</summary>
    private (int CycleNumber, List<string> RemainingKeys) EffectiveCycle(Roster roster, IReadOnlyList<Student> students, IReadOnlyList<string> keys)
    {
        if (_cycle is not null && MatchesRoster(_cycle, roster, keys))
            return (_cycle.CycleNumber, _cycle.RemainingKeys.Distinct(StringComparer.Ordinal).ToList());
        return (1, keys.ToList());
    }

    private static Dictionary<string, int> CountInWindow(IEnumerable<PickRecord> records, DateTime windowStart)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var rec in records)
        {
            if (rec.PickedAt <= windowStart) continue;
            counts[rec.StudentKey] = counts.GetValueOrDefault(rec.StudentKey) + 1;
        }
        return counts;
    }

    private static HashSet<string> RecentStudentKeys(IReadOnlyList<PickRecord> records)
    {
        // 规则是“最近 4 次抽取涉及的人”，不是最近 4 个不同学生：
        // 取最近 4 条记录的学生键；被排除者上次被抽必定在这 4 次之内，因此两次之间至少隔着 4 次其他人的抽取。
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var start = Math.Max(0, records.Count - MinGapBetweenSameStudent);
        for (var i = start; i < records.Count; i++)
            keys.Add(records[i].StudentKey);
        return keys;
    }

    private static List<Student> MinCountTier(IEnumerable<Student> pool, IReadOnlyDictionary<string, int> counts)
    {
        var list = pool.ToList();
        if (list.Count == 0) return list;
        var min = list.Min(st => counts.GetValueOrDefault(st.Key));
        return list.Where(st => counts.GetValueOrDefault(st.Key) == min).ToList();
    }

    private static List<Student> MinLastPickTier(IReadOnlyList<Student> students, IReadOnlyList<PickRecord> rosterPicks)
    {
        var lastAt = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        foreach (var rec in rosterPicks)
            lastAt[rec.StudentKey] = rec.PickedAt; // 升序，最后一次覆盖

        var list = students.ToList();
        if (list.Count == 0) return list;
        var oldest = list.Min(st => lastAt.TryGetValue(st.Key, out var t) ? t : DateTime.MinValue);
        return list.Where(st => (lastAt.TryGetValue(st.Key, out var t) ? t : DateTime.MinValue) == oldest).ToList();
    }

    private TimeSpan CurrentWindowCore()
    {
        var settings = _settings.Current;
        var fallback = TimeSpan.FromMinutes(Math.Max(1, settings.ClassDurationMinutes));
        if (!settings.PickWindowFollowsCurrentPeriod) return fallback;

        try
        {
            var snapshot = _snapshotProvider();
            if (snapshot?.Current is { } current && current.Duration > TimeSpan.Zero)
                return current.Duration; // 当天课表当前节真实时长，精确到秒
        }
        catch (Exception ex)
        {
            Log.Error("读取当前课时长失败，回退到设置课时长", ex);
        }
        return fallback;
    }

    private Roster ResolveRoster(string? rosterId)
    {
        var roster = string.IsNullOrWhiteSpace(rosterId) ? _rosters.Active : _rosters.Get(rosterId);
        if (roster is null)
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(rosterId)
                ? "还没有可抽签的花名册，请先在“花名册管理”中导入或新建一份花名册。"
                : "找不到指定的花名册，请重新选择一份。");
        }
        return roster;
    }

    // =========================================================================
    // 历史持久化
    // =========================================================================

    private void LoadHistory()
    {
        try
        {
            var loaded = SafeJsonStore.Load(_historyPath, () => new List<PickRecord>());
            var cutoff = _now() - HistoryRetention;
            _history = loaded
                .Where(r => !string.IsNullOrWhiteSpace(r.RosterId) && r.PickedAt > cutoff)
                .OrderBy(r => r.PickedAt)
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Error("读取抽签历史失败，已从空历史开始", ex);
            _history = new List<PickRecord>();
        }
    }

    private void TrimHistory(DateTime now)
    {
        var cutoff = now - HistoryRetention;
        _history.RemoveAll(r => r.PickedAt <= cutoff);
    }

    private void SaveHistory()
    {
        try
        {
            SafeJsonStore.Save(_historyPath, _history);
        }
        catch (Exception ex)
        {
            Log.Error("保存抽签历史失败", ex);
        }
    }

    // -------------------------------------------------------------------------
    // v1.16：轮转池持久化（pick-cycle.json；原子写由 SafeJsonStore 保证）
    // -------------------------------------------------------------------------

    private void LoadCycle()
    {
        try
        {
            var loaded = SafeJsonStore.Load<PickCycleState?>(_cyclePath, () => null);
            if (loaded is null || string.IsNullOrWhiteSpace(loaded.RosterId) || loaded.CycleNumber < 1)
            {
                _cycle = null;
                return;
            }
            loaded.AllKeys ??= new List<string>();
            loaded.RemainingKeys ??= new List<string>();
            _cycle = loaded;
        }
        catch (Exception ex)
        {
            Log.Error("读取抽签轮转池失败，将从新一轮开始", ex);
            _cycle = null;
        }
    }

    private void SaveCycle()
    {
        if (_cycle is null) return;
        try
        {
            SafeJsonStore.Save(_cyclePath, _cycle);
        }
        catch (Exception ex)
        {
            Log.Error("保存抽签轮转池失败", ex);
        }
    }

    private static ScheduleSnapshot? DefaultSnapshot()
    {
        try
        {
            return AppServices.IsInitialized ? AppServices.Current.Clock.Current : null;
        }
        catch
        {
            return null;
        }
    }
}
