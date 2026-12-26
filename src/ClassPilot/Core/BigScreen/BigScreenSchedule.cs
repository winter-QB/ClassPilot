namespace ClassPilot.Core.BigScreen;

/// <summary>
/// 一个解析后的“大屏进入时段”。Start == End 的无效时段不会出现在解析结果里；
/// End &lt; Start 表示跨午夜（如 23:00–00:30）。
/// </summary>
public readonly record struct BigScreenInterval(string Key, string Name, TimeSpan Start, TimeSpan End, bool IsLunch, int Order)
{
    public bool WrapsMidnight => End < Start;

    /// <summary>包含 <paramref name="now"/> 的那一次时段的真实起止时刻（跨午夜时正确归属到开始日）。</summary>
    public (DateTime Start, DateTime End) Occurrence(DateTime now)
    {
        var day = now.Date;
        if (!WrapsMidnight)
            return (day + Start, day + End);
        if (now.TimeOfDay >= Start)
            return (day + Start, day.AddDays(1) + End);
        return (day.AddDays(-1) + Start, day + End);
    }

    public bool IsActiveAt(DateTime now)
    {
        var (start, end) = Occurrence(now);
        return now >= start && now < end;
    }

    /// <summary>“本轮”的唯一标识：时段键 + 开始日期（跨午夜时前后半夜得到同一个键，手动退出可贯穿整轮）。</summary>
    public string InstanceKey(DateTime now) => $"{Key}@{Occurrence(now).Start:yyyyMMddHHmm}";
}

public enum BigScreenTickAction
{
    None = 0,
    /// <summary>自动打开大屏。</summary>
    Enter = 1,
    /// <summary>自动关闭大屏（时段结束或总开关被关闭）。</summary>
    Exit = 2
}

public sealed class BigScreenTickResult
{
    public BigScreenTickAction Action { get; init; } = BigScreenTickAction.None;
    public BigScreenInterval? Window { get; init; }
    public string Reason { get; init; } = "";

    public static BigScreenTickResult None(string reason = "") => new() { Action = BigScreenTickAction.None, Reason = reason };
}

/// <summary>
/// 大屏时段解析/重叠检测（纯函数，便于单测）。
/// </summary>
public static class BigScreenSchedule
{
    public const string LunchKey = "lunch";

    /// <summary>
    /// 把大屏设置 + 午间起止（来自 AppSettings.LunchStartTime / LunchEndTime）解析为生效时段列表。
    /// 不检查总开关 <see cref="BigScreenSettings.Enabled"/>（由调度逻辑决定是否自动进入）。
    /// 午间排在最前；自定义时段按列表顺序。名称为空时给“自定义时段 N”的默认名（N 为条目序号，从 1 开始）。
    /// </summary>
    public static List<BigScreenInterval> ResolveWindows(BigScreenSettings? settings, string? lunchStart, string? lunchEnd)
    {
        var list = new List<BigScreenInterval>();
        if (settings is null) return list;

        if (settings.LunchAuto
            && BigScreenTime.TryParse(lunchStart, out var ls)
            && BigScreenTime.TryParse(lunchEnd, out var le)
            && ls != le)
        {
            list.Add(new BigScreenInterval(LunchKey, "午间时段", ls, le, IsLunch: true, Order: 0));
        }

        var slots = settings.Slots;
        if (slots is null) return list;
        for (var i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            if (slot is null || !slot.Enabled) continue;
            if (!BigScreenTime.TryParse(slot.Start, out var s) || !BigScreenTime.TryParse(slot.End, out var e) || s == e) continue;
            var key = string.IsNullOrWhiteSpace(slot.Id) ? $"slot-{i + 1}" : slot.Id.Trim();
            var name = string.IsNullOrWhiteSpace(slot.Name) ? $"自定义时段 {i + 1}" : slot.Name.Trim();
            list.Add(new BigScreenInterval(key, name, s, e, IsLunch: false, Order: 100 + i));
        }
        return list;
    }

    /// <summary>
    /// 当前生效的时段：多个时段重叠时只选一个——优先“本轮开始得最早”的（更稳定的边界），
    /// 同时开始的午间优先。没有生效时段返回 null。
    /// </summary>
    public static BigScreenInterval? ChooseActive(IReadOnlyList<BigScreenInterval>? windows, DateTime now)
    {
        if (windows is null || windows.Count == 0) return null;
        BigScreenInterval? best = null;
        DateTime bestStart = default;
        foreach (var w in windows)
        {
            if (!w.IsActiveAt(now)) continue;
            var start = w.Occurrence(now).Start;
            if (best is null
                || start < bestStart
                || (start == bestStart && w.IsLunch && !best.Value.IsLunch)
                || (start == bestStart && w.IsLunch == best.Value.IsLunch && w.Order < best.Value.Order))
            {
                best = w;
                bestStart = start;
            }
        }
        return best;
    }

    /// <summary>返回相互重叠的时段下标对（用于设置界面提示；重叠时调度器仍只会打开一个大屏）。</summary>
    public static IReadOnlyList<(int A, int B)> FindOverlaps(IReadOnlyList<BigScreenInterval>? windows)
    {
        var result = new List<(int, int)>();
        if (windows is null) return result;
        for (var i = 0; i < windows.Count; i++)
            for (var j = i + 1; j < windows.Count; j++)
                if (Overlaps(windows[i], windows[j])) result.Add((i, j));
        return result;
    }

    /// <summary>两个时段在一天 24 小时圆环上是否有交集（支持跨午夜）。相邻（一个的结束正好是另一个的开始）不算重叠。</summary>
    public static bool Overlaps(BigScreenInterval a, BigScreenInterval b)
    {
        foreach (var x in Segments(a))
            foreach (var y in Segments(b))
                if (x.Start < y.End && y.Start < x.End) return true;
        return false;
    }

    private static IEnumerable<(TimeSpan Start, TimeSpan End)> Segments(BigScreenInterval w)
    {
        var day = TimeSpan.FromHours(24);
        if (w.Start < w.End)
        {
            yield return (w.Start, w.End);
        }
        else
        {
            yield return (w.Start, day);
            yield return (TimeSpan.Zero, w.End);
        }
    }
}

/// <summary>
/// 大屏自动进入/退出状态机（纯逻辑，不依赖 WPF/时间，可注入时钟单测）。
/// <para>
/// 规则：
/// 1. 总开关关闭：仅自动打开的大屏会被关闭；手动打开的大屏保持打开。
/// 2. 未打开且当前处于某个时段 → Enter；重叠时段只进入一次，继续停留到所有重叠时段都结束（或直到用户手动退出）。
/// 3. 自动打开的大屏在生效时段全部结束（或总开关关闭）后 → Exit。
/// 4. 用户手动关闭（Esc/退出按钮）→ 记录“本轮已退出”：抑制到关闭时刻所有生效时段中最晚的结束时刻，
///    期间 Tick 不会重新自动弹出；手动再次打开仍然可以（打开后 Tick 不会强制关闭手动大屏）。
///    下一个（不重叠的）时段开始后自然恢复自动进入；跨午夜的同一次时段视为同一轮。
/// 5. 新会话（新的状态机实例）没有抑制记录，启动时若在时段内会自动进入。
/// </para>
/// </summary>
public sealed class BigScreenAutoLogic
{
    private bool _open;
    private bool _autoOpened;
    private string? _activeInstance;
    private DateTime _suppressUntil = DateTime.MinValue;

    /// <summary>状态机认为大屏当前是否打开。</summary>
    public bool IsOpen => _open;
    /// <summary>当前打开是否由自动调度发起（false = 手动打开）。</summary>
    public bool AutoOpened => _autoOpened;
    /// <summary>抑制自动进入的截止时刻（不含）；在此之前用户手动退出过当前这一轮。</summary>
    public DateTime SuppressedUntil => _suppressUntil;
    public string? ActiveInstanceKey => _activeInstance;
    public string LastReason { get; private set; } = "";

    /// <summary>计算一次调度动作（不产生副作用以外的东西：Enter/Exit 会同步更新状态）。</summary>
    public BigScreenTickResult Tick(DateTime now, IReadOnlyList<BigScreenInterval>? windows, bool enabled)
    {
        if (!enabled)
        {
            if (_open && _autoOpened)
            {
                ResetOpenState();
                LastReason = "自动进入总开关已关闭，关闭大屏";
                return new BigScreenTickResult { Action = BigScreenTickAction.Exit, Reason = LastReason };
            }
            // 手动打开的大屏不因总开关而关闭；清掉自动标记，避免之后误判。
            _autoOpened = false;
            LastReason = "";
            return BigScreenTickResult.None();
        }

        var active = BigScreenSchedule.ChooseActive(windows, now);
        if (_open)
        {
            if (_autoOpened)
            {
                if (active is null)
                {
                    ResetOpenState();
                    LastReason = "时段结束，关闭大屏";
                    return new BigScreenTickResult { Action = BigScreenTickAction.Exit, Reason = LastReason };
                }
                _activeInstance = active.Value.InstanceKey(now);
            }
            LastReason = "";
            return BigScreenTickResult.None();
        }

        if (now < _suppressUntil)
        {
            LastReason = $"本轮时段已手动退出，{_suppressUntil:HH:mm} 前不再自动进入";
            return BigScreenTickResult.None(LastReason);
        }
        if (active is null)
        {
            LastReason = "";
            return BigScreenTickResult.None();
        }

        _open = true;
        _autoOpened = true;
        _activeInstance = active.Value.InstanceKey(now);
        LastReason = "进入时段：" + active.Value.Name;
        return new BigScreenTickResult { Action = BigScreenTickAction.Enter, Window = active, Reason = LastReason };
    }

    /// <summary>用户（或入口按钮/IPC）手动打开大屏：标记为手动状态，不改变已有的“本轮已退出”抑制截止时刻。</summary>
    public void NotifyManualOpen()
    {
        _open = true;
        _autoOpened = false;
        _activeInstance = null;
        LastReason = "手动打开";
    }

    /// <summary>
    /// 大屏窗口被关闭（用户按 Esc / 点退出 / Alt+F4，或任何外部关闭）。
    /// 若状态机认为它正处于打开状态，则记录“本轮已退出”；若早已由自动 Exit 清理过状态，这里是空操作。
    /// </summary>
    public BigScreenTickResult NotifyClosed(DateTime now, IReadOnlyList<BigScreenInterval>? windows)
    {
        if (!_open) return BigScreenTickResult.None();
        ResetOpenState();

        DateTime? latestEnd = null;
        if (windows is not null)
        {
            foreach (var w in windows)
            {
                if (!w.IsActiveAt(now)) continue;
                var end = w.Occurrence(now).End;
                if (latestEnd is null || end > latestEnd.Value) latestEnd = end;
            }
        }

        if (latestEnd is { } until && until > _suppressUntil)
        {
            _suppressUntil = until;
            LastReason = $"手动退出本轮，{until:HH:mm} 前不再自动进入";
        }
        else
        {
            LastReason = "已关闭";
        }
        return BigScreenTickResult.None(LastReason);
    }

    /// <summary>清空抑制记录（例如测试或设置里显式“恢复本轮自动进入”）。</summary>
    public void ClearSuppression()
    {
        _suppressUntil = DateTime.MinValue;
    }

    private void ResetOpenState()
    {
        _open = false;
        _autoOpened = false;
        _activeInstance = null;
    }
}
