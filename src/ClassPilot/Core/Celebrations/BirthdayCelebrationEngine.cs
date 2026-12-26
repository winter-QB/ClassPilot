using System.Globalization;

namespace ClassPilot.Core.Celebrations;

/// <summary>当天生日庆祝计划（持久化到 celebrations.json，保证重启后仍是一天一次、随机点不变）。</summary>
public sealed class BirthdayCelebrationState
{
    /// <summary>计划所属日期 yyyy-MM-dd。</summary>
    public string Date { get; set; } = "";
    /// <summary>随机触发时刻 HH:mm:ss。</summary>
    public string TriggerAt { get; set; } = "";
    /// <summary>展示时长（15–30 秒）。</summary>
    public int DurationSeconds { get; set; } = 20;
    /// <summary>今天已经庆祝过（一天一次）。</summary>
    public bool Celebrated { get; set; }
    /// <summary>午间结束仍未触发，今天不再补庆祝。</summary>
    public bool Skipped { get; set; }

    public BirthdayCelebrationState Clone() => new()
    {
        Date = Date, TriggerAt = TriggerAt, DurationSeconds = DurationSeconds, Celebrated = Celebrated, Skipped = Skipped
    };
}

/// <summary>一次 Tick 的结果：是否应立即展示、展示多久、今天有几位寿星。</summary>
public readonly struct CelebrationDecision
{
    public bool ShouldShow { get; init; }
    public int DurationSeconds { get; init; }
    public int BirthdayCount { get; init; }
    public static CelebrationDecision None => default;
}

/// <summary>
/// 午间生日庆祝的纯逻辑调度器（不碰 UI/设置，便于单元测试）：
/// • 当天有生日人员时，在 [午间开始 + 时段长度×0.4, 午间结束 − 展示时长] 内均匀随机取触发时刻；
/// • 展示时长在 15–30 秒内随机；
/// • 一天只庆祝一次（Celebrated 持久化）；午间结束仍未触发则标记 Skipped，之后不补；
/// • 若当天启动/首次检测时已经过了随机点但午间尚未结束且未庆祝，则立即庆祝；
/// • 当天没有生日人员时不生成计划、不触发；
/// • 午间时段设置变化导致原随机点不再落在合法区间时，重新随机（仍受一天一次约束）。
/// </summary>
public sealed class BirthdayCelebrationEngine
{
    public const int MinDurationSeconds = 15;
    public const int MaxDurationSeconds = 30;
    public const double EarliestFraction = 0.4;

    private readonly Func<DateTime> _now;
    private readonly Func<double> _rng;
    private readonly Action<BirthdayCelebrationState>? _onChanged;

    public BirthdayCelebrationEngine(
        Func<DateTime>? now = null,
        Func<double>? rng = null,
        BirthdayCelebrationState? initialState = null,
        Action<BirthdayCelebrationState>? onChanged = null)
    {
        _now = now ?? (() => DateTime.Now);
        _rng = rng ?? (() => Random.Shared.NextDouble());
        _onChanged = onChanged;
        State = initialState?.Clone() ?? new BirthdayCelebrationState();
    }

    /// <summary>当前当天的计划（副本）。</summary>
    public BirthdayCelebrationState State { get; private set; }

    /// <summary>随机展示时长：15–30 秒（含两端）。</summary>
    public static int PickDurationSeconds(Func<double> rng)
    {
        var r = Unit(rng);
        return Math.Clamp(MinDurationSeconds + (int)Math.Floor(r * (MaxDurationSeconds - MinDurationSeconds + 1)), MinDurationSeconds, MaxDurationSeconds);
    }

    /// <summary>
    /// 在合法区间内均匀随机取触发时刻：earliest = start + (end-start)*0.4；latest = end - duration（不早于 earliest）。
    /// 结果保证落在 [start, end) 内。
    /// </summary>
    public static TimeSpan PickTrigger(TimeSpan lunchStart, TimeSpan lunchEnd, TimeSpan duration, Func<double> rng)
    {
        if (lunchEnd <= lunchStart) return lunchStart;
        var (earliest, latest) = TriggerWindow(lunchStart, lunchEnd, (int)Math.Round(duration.TotalSeconds));
        var lo = (long)earliest.TotalSeconds;
        var hi = (long)latest.TotalSeconds;
        var r = Unit(rng);
        var seconds = lo + (long)Math.Floor((hi - lo + 1) * r);
        if (seconds < lo) seconds = lo;
        if (seconds > hi) seconds = hi;
        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>推进一次调度判断；需要展示时返回 ShouldShow=true，并已把当天标记为已庆祝。</summary>
    public CelebrationDecision Tick(TimeSpan lunchStart, TimeSpan lunchEnd, bool hasBirthdayPeople, int birthdayCount)
    {
        if (!hasBirthdayPeople || birthdayCount <= 0) return CelebrationDecision.None;
        if (lunchEnd <= lunchStart) return CelebrationDecision.None;

        var now = _now();
        var todayKey = DateOnly.FromDateTime(now).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var nowTs = now.TimeOfDay;

        if (State.Date != todayKey)
            SetState(NewPlan(todayKey, lunchStart, lunchEnd));

        if (State.Celebrated || State.Skipped) return CelebrationDecision.None;

        // 午间时段被改窄/改早，原随机点不再合法：重排（仍是同一天、未庆祝）
        if (!IsPlanValid(State, lunchStart, lunchEnd))
            SetState(NewPlan(todayKey, lunchStart, lunchEnd));

        if (State.Celebrated || State.Skipped) return CelebrationDecision.None;

        if (nowTs >= lunchEnd)
        {
            // 午间已结束：不补
            var skipped = State.Clone();
            skipped.Skipped = true;
            SetState(skipped);
            return CelebrationDecision.None;
        }

        if (!TryParseTrigger(State.TriggerAt, out var trigger)) return CelebrationDecision.None;
        if (nowTs < trigger) return CelebrationDecision.None;

        // 已过随机点但午间未结束且未庆祝 → 立即庆祝；先标记已庆祝，确保一天一次
        var celebrated = State.Clone();
        celebrated.Celebrated = true;
        SetState(celebrated);
        return new CelebrationDecision
        {
            ShouldShow = true,
            DurationSeconds = Math.Clamp(State.DurationSeconds, MinDurationSeconds, MaxDurationSeconds),
            BirthdayCount = birthdayCount
        };
    }

    /// <summary>当天的随机触发区间（earliest, latest），供测试/调试。</summary>
    public static (TimeSpan Earliest, TimeSpan Latest) TriggerWindow(TimeSpan lunchStart, TimeSpan lunchEnd, int durationSeconds)
    {
        if (lunchEnd <= lunchStart) return (lunchStart, lunchStart);
        var clampedDuration = Math.Clamp(durationSeconds, MinDurationSeconds, MaxDurationSeconds);
        var length = lunchEnd - lunchStart;
        var rawEarliest = lunchStart + TimeSpan.FromTicks((long)(length.Ticks * EarliestFraction));
        var rawLatest = lunchEnd - TimeSpan.FromSeconds(clampedDuration);
        // 统一取整到秒：最早不早于“开始 + 时长×0.4”，最晚不晚于“结束 − 展示时长/结束前 1 秒”
        var minSec = Math.Ceiling(lunchStart.TotalSeconds);
        var maxSec = Math.Floor((lunchEnd - TimeSpan.FromSeconds(1)).TotalSeconds);
        if (maxSec < minSec) maxSec = minSec;
        var earliestSec = Math.Ceiling(rawEarliest.TotalSeconds);
        var latestSec = Math.Floor(rawLatest.TotalSeconds);
        if (earliestSec > maxSec) earliestSec = maxSec;
        if (earliestSec < minSec) earliestSec = minSec;
        if (latestSec > maxSec) latestSec = maxSec;
        if (latestSec < earliestSec) latestSec = earliestSec;
        return (TimeSpan.FromSeconds(earliestSec), TimeSpan.FromSeconds(latestSec));
    }

    private BirthdayCelebrationState NewPlan(string dateKey, TimeSpan lunchStart, TimeSpan lunchEnd)
    {
        var durationSeconds = PickDurationSeconds(_rng);
        var trigger = PickTrigger(lunchStart, lunchEnd, TimeSpan.FromSeconds(durationSeconds), _rng);
        return new BirthdayCelebrationState
        {
            Date = dateKey,
            TriggerAt = trigger.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture),
            DurationSeconds = durationSeconds,
            Celebrated = false,
            Skipped = false
        };
    }

    private static bool IsPlanValid(BirthdayCelebrationState plan, TimeSpan lunchStart, TimeSpan lunchEnd)
    {
        if (plan.DurationSeconds < MinDurationSeconds || plan.DurationSeconds > MaxDurationSeconds) return false;
        if (!TryParseTrigger(plan.TriggerAt, out var trigger)) return false;
        var (earliest, latest) = TriggerWindow(lunchStart, lunchEnd, plan.DurationSeconds);
        return trigger >= earliest && trigger <= latest;
    }

    private static bool TryParseTrigger(string? text, out TimeSpan time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        return TimeSpan.TryParseExact(text.Trim(), @"hh\:mm\:ss", CultureInfo.InvariantCulture, out time);
    }

    private void SetState(BirthdayCelebrationState state)
    {
        State = state;
        try { _onChanged?.Invoke(state.Clone()); }
        catch { /* 持久化失败不应影响调度 */ }
    }

    private static double Unit(Func<double> rng)
    {
        double r;
        try { r = rng(); }
        catch { r = 0; }
        if (double.IsNaN(r) || r < 0) return 0;
        if (r >= 1) return 0.999999999;
        return r;
    }
}
