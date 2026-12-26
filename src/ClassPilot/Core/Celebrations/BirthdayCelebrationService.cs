using System.Windows.Threading;
using ClassPilot.Core.Community;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.IO;
using ClassPilot.Core.Settings;

namespace ClassPilot.Core.Celebrations;

/// <summary>
/// 午间生日庆祝服务：定时（每 3 秒）检查“今天是否有学生/老师过生日 + 是否在午间时段 + 今天是否已庆祝”。
/// 具体随机时刻/一天一次/过点立即/过午不补的逻辑在 <see cref="BirthdayCelebrationEngine"/>；
/// 本服务负责读取设置与 CommunityService、持久化当天计划、到点调用 show 回调显示庆祝窗口。
/// 数据文件：%APPDATA%\ClassPilot\celebrations.json（只记录当天计划，不含隐私内容）。
/// </summary>
public sealed class BirthdayCelebrationService : IDisposable
{
    private readonly CommunityService _community;
    private readonly Func<AppSettings> _settings;
    private readonly Action<IReadOnlyList<BirthdayPerson>, int> _show;
    private readonly Func<DateTime> _now;
    private readonly string _statePath;
    private readonly DispatcherTimer _timer;
    private readonly BirthdayCelebrationEngine _engine;
    private bool _disposed;

    public BirthdayCelebrationService(
        CommunityService community,
        Func<AppSettings> settings,
        Action<IReadOnlyList<BirthdayPerson>, int> show,
        string? statePath = null,
        Func<DateTime>? now = null,
        Func<double>? rng = null)
    {
        _community = community ?? throw new ArgumentNullException(nameof(community));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _show = show ?? throw new ArgumentNullException(nameof(show));
        _now = now ?? (() => DateTime.Now);
        _statePath = statePath ?? Path.Combine(AppPaths.Root, "celebrations.json");

        BirthdayCelebrationState initial;
        try { initial = SafeJsonStore.Load(_statePath, () => new BirthdayCelebrationState()) ?? new BirthdayCelebrationState(); }
        catch { initial = new BirthdayCelebrationState(); }

        _engine = new BirthdayCelebrationEngine(_now, rng, initial, Persist);
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
        _timer.Tick += (_, _) => Tick();
    }

    /// <summary>当前调度器（测试/诊断用）。</summary>
    public BirthdayCelebrationEngine Engine => _engine;

    /// <summary>启动定时检查并立即检查一次（应用启动时已经过了随机点且午间未结束则立即庆祝）。</summary>
    public void Start()
    {
        if (_disposed) return;
        try
        {
            _timer.Start();
        }
        catch (Exception ex)
        {
            Log.Warn("启动午间生日庆祝定时器失败：" + ex.Message);
        }
        Tick();
    }

    public void Stop()
    {
        try { _timer.Stop(); } catch { /* ignore */ }
    }

    /// <summary>检查一次（UI 线程调用）。</summary>
    public void Tick()
    {
        if (_disposed) return;
        try
        {
            AppSettings settings;
            try { settings = _settings(); }
            catch { return; }
            if (settings is null || !settings.BirthdayCelebrationEnabled) return;
            if (!LunchTime.TryParseRange(settings.LunchStartTime, settings.LunchEndTime, out var lunchStart, out var lunchEnd)) return;

            var now = _now();
            var today = DateOnly.FromDateTime(now);
            IReadOnlyList<BirthdayPerson> people;
            try { people = _community.GetTodayBirthdayPeople(today); }
            catch (Exception ex) { Log.Warn("读取今日生日名单失败：" + ex.Message); return; }
            if (people.Count == 0) return;

            var decision = _engine.Tick(lunchStart, lunchEnd, true, people.Count);
            if (!decision.ShouldShow) return;
            Log.Info($"午间生日庆祝触发：{people.Count} 位寿星，展示 {decision.DurationSeconds} 秒");
            _show(people, decision.DurationSeconds);
        }
        catch (Exception ex)
        {
            Log.Error("午间生日庆祝检查失败", ex);
        }
    }

    private void Persist(BirthdayCelebrationState state)
    {
        try { SafeJsonStore.Save(_statePath, state); }
        catch (Exception ex) { Log.Warn("保存生日庆祝计划失败：" + ex.Message); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _timer.Stop();
        }
        catch { /* ignore */ }
    }
}
