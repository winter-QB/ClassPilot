using System.Windows;
using System.Windows.Threading;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Views;

namespace ClassPilot.Core.BigScreen;

/// <summary>
/// v1.16.0 教室大屏服务：负责自动进入/退出调度（每 5 秒检查一次）、手动打开/关闭与窗口生命周期。
/// 纯逻辑部分在 <see cref="BigScreenAutoLogic"/> / <see cref="BigScreenSchedule"/>，本类只做接线与窗口管理。
/// <para>
/// 所有公开方法都应在 UI 线程调用（AppServices 的入口与 IPC 调度均已切到 UI 线程）；
/// 构造函数与 <see cref="Start"/> 也由 AppServices 在 UI 线程调用。
/// </para>
/// </summary>
public sealed class BigScreenService : IDisposable
{
    /// <summary>调度检查间隔（5–10 秒；默认 5 秒）。</summary>
    public static readonly TimeSpan DefaultCheckInterval = TimeSpan.FromSeconds(5);

    private readonly BigScreenSettingsStore _store;
    private readonly BigScreenAutoLogic _logic = new();
    private readonly Func<DateTime> _now;
    private readonly Func<(string? Start, string? End)> _lunchProvider;
    private readonly TimeSpan _interval;

    private DispatcherTimer? _timer;
    private BigScreenWindow? _window;
    private bool _disposed;

    public BigScreenService(
        BigScreenSettingsStore? store = null,
        Func<DateTime>? now = null,
        Func<(string? Start, string? End)>? lunchProvider = null,
        TimeSpan? interval = null)
    {
        _store = store ?? new BigScreenSettingsStore();
        _now = now ?? (() => DateTime.Now);
        _lunchProvider = lunchProvider ?? DefaultLunch;
        _interval = interval ?? DefaultCheckInterval;
        _store.Changed += OnStoreChanged;
    }

    // =========================================================================
    // 状态
    // =========================================================================

    public BigScreenSettingsStore Store => _store;
    public BigScreenSettings Settings => _store.Current;

    /// <summary>大屏窗口当前是否打开。</summary>
    public bool IsOpen => _window is not null;

    /// <summary>当前打开是否由自动调度发起（false = 手动打开，或未打开）。</summary>
    public bool IsAutoOpened => _logic.AutoOpened;

    /// <summary>当前（或最近一次）生效的时段。</summary>
    public BigScreenInterval? ActiveWindow { get; private set; }

    /// <summary>本轮被手动退出后，抑制自动进入的截止时刻（不含）。</summary>
    public DateTime SuppressedUntil => _logic.SuppressedUntil;

    /// <summary>最近一次调度/关闭的原因说明（用于设置界面提示与日志）。</summary>
    public string LastReason => _logic.LastReason;

    /// <summary>设置被修改后触发（可能不在 UI 线程）。</summary>
    public event EventHandler? SettingsChanged;

    /// <summary>大屏打开/关闭状态变化后触发（UI 线程）。</summary>
    public event EventHandler? StateChanged;

    private static (string? Start, string? End) DefaultLunch()
    {
        if (!AppServices.IsInitialized) return (null, null);
        var s = AppServices.Current.Settings.Current;
        return (s.LunchStartTime, s.LunchEndTime);
    }

    // =========================================================================
    // 生命周期
    // =========================================================================

    /// <summary>开始定时调度，并立即检查一次（应用启动时已在时段内则自动进入；新会话没有“本轮已退出”记录）。</summary>
    public void Start()
    {
        if (_disposed || _timer is not null) return;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = _interval };
        _timer.Tick += (_, _) =>
        {
            try { CheckNow(); }
            catch (Exception ex) { Log.Error("教室大屏调度检查失败", ex); }
        };
        _timer.Start();
        try { CheckNow(); }
        catch (Exception ex) { Log.Error("教室大屏启动检查失败", ex); }
    }

    public void Stop()
    {
        _timer?.Stop();
        _timer = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer?.Stop();
        _timer = null;
        _store.Changed -= OnStoreChanged;
        try
        {
            var w = _window;
            _window = null;
            if (w is not null)
            {
                w.Closed -= OnWindowClosed;
                w.Close();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"释放教室大屏窗口失败：{ex.Message}");
        }
    }

    // =========================================================================
    // 调度
    // =========================================================================

    private IReadOnlyList<BigScreenInterval> ResolveWindows()
    {
        var (lunchStart, lunchEnd) = _lunchProvider();
        return BigScreenSchedule.ResolveWindows(_store.Current, lunchStart, lunchEnd);
    }

    /// <summary>
    /// 立即执行一次调度检查（每 5 秒的计时器与设置变化时调用；也供 QA/测试直接驱动）。
    /// 进入/退出去重：已打开时不会重复打开，已关闭时不会重复关闭。
    /// </summary>
    public BigScreenTickResult CheckNow()
    {
        if (_disposed) return BigScreenTickResult.None();
        var now = _now();
        var windows = ResolveWindows();
        var result = _logic.Tick(now, windows, _store.Current.Enabled);

        switch (result.Action)
        {
            case BigScreenTickAction.Enter:
                ActiveWindow = result.Window;
                if (!TryOpenWindow(auto: true))
                {
                    // 打开失败：回滚状态并抑制本轮（避免每 5 秒反复失败/弹错）。
                    _logic.NotifyClosed(now, windows);
                    ActiveWindow = null;
                }
                else
                {
                    Log.Info($"教室大屏自动打开：{result.Reason}（{now:HH:mm:ss}）");
                }
                StateChanged?.Invoke(this, EventArgs.Empty);
                break;

            case BigScreenTickAction.Exit:
                ActiveWindow = null;
                CloseWindowInternal();
                Log.Info($"教室大屏自动关闭：{result.Reason}（{now:HH:mm:ss}）");
                StateChanged?.Invoke(this, EventArgs.Empty);
                break;

            default:
                if (_logic.IsOpen)
                    ActiveWindow = _logic.AutoOpened ? BigScreenSchedule.ChooseActive(windows, now) : ActiveWindow;
                break;
        }
        return result;
    }

    private void OnStoreChanged(object? sender, EventArgs e)
    {
        SettingsChanged?.Invoke(this, EventArgs.Empty);
        if (_disposed) return;
        try
        {
            AppServices.RunOnUi(() =>
            {
                if (_disposed) return;
                try { CheckNow(); }
                catch (Exception ex) { Log.Error("教室大屏应用设置变化失败", ex); }
            });
        }
        catch { /* 测试/无 Application 环境忽略 */ }
    }

    // =========================================================================
    // 手动打开 / 关闭
    // =========================================================================

    /// <summary>
    /// 手动进入大屏。已打开时只把窗口重新激活并置顶（不重复创建）。
    /// </summary>
    public void ShowBigScreen()
    {
        if (_disposed) return;
        if (_window is not null)
        {
            try
            {
                if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
                _window.Activate();
                _window.ReassertTopmost();
            }
            catch (Exception ex) { Log.Warn($"聚焦教室大屏失败：{ex.Message}"); }
            return;
        }

        var now = _now();
        var windows = ResolveWindows();
        if (_logic.IsOpen)
        {
            // 防御：状态机认为还开着但窗口已不在（例如被系统销毁且没走到 Closed），先同步关闭状态。
            _logic.NotifyClosed(now, windows);
        }
        _logic.NotifyManualOpen();
        ActiveWindow = BigScreenSchedule.ChooseActive(windows, now);
        if (!TryOpenWindow(auto: false))
        {
            _logic.NotifyClosed(now, windows);
            ActiveWindow = null;
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 关闭大屏（右上角按钮 / Esc / 菜单再次触发 / 快捷入口跳转前调用）。
    /// 若此刻正处于某个生效时段，本次关闭记为“手动退出本轮”，该轮（重叠时段取最晚结束时刻）内不再自动弹出。
    /// </summary>
    public void HideBigScreen()
    {
        if (_window is null)
        {
            // 窗口已经不在：确保状态机不残留“打开”状态。
            if (_logic.IsOpen) _logic.NotifyClosed(_now(), ResolveWindows());
            return;
        }
        var now = _now();
        var windows = ResolveWindows();
        var result = _logic.NotifyClosed(now, windows);
        if (!string.IsNullOrEmpty(result.Reason)) Log.Info("教室大屏已关闭：" + result.Reason);
        ActiveWindow = null;
        CloseWindowInternal();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>切换：已打开则关闭，未打开则手动进入（IPC --cmd bigscreen / 菜单再次触发）。</summary>
    public void ToggleBigScreen()
    {
        if (IsOpen) HideBigScreen();
        else ShowBigScreen();
    }

    /// <summary>修改并保存大屏设置（会自动触发一次调度检查）。</summary>
    public void UpdateSettings(Action<BigScreenSettings> mutate) => _store.Update(mutate);

    /// <summary>当前午间时段（来自课堂时段设置 AppSettings.LunchStartTime / LunchEndTime）。</summary>
    public (string Start, string End) GetLunchTimes()
    {
        var (start, end) = _lunchProvider();
        return (BigScreenTime.Normalize(start, BigScreenTime.DefaultLunchStart),
                BigScreenTime.Normalize(end, BigScreenTime.DefaultLunchEnd));
    }

    // =========================================================================
    // 窗口管理
    // =========================================================================

    private bool TryOpenWindow(bool auto)
    {
        if (_window is not null)
        {
            if (!auto)
            {
                try { _window.Activate(); _window.ReassertTopmost(); } catch { /* ignore */ }
            }
            return true;
        }
        try
        {
            var w = new BigScreenWindow();
            w.Closed += OnWindowClosed;
            _window = w;
            w.Show();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("打开教室大屏失败", ex);
            _window = null;
            return false;
        }
    }

    /// <summary>内部关闭（自动退出 / HideBigScreen 已处理完状态机）：先解绑 Closed，避免再次记录“手动退出”。</summary>
    private void CloseWindowInternal()
    {
        var w = _window;
        if (w is null) return;
        _window = null;
        try
        {
            w.Closed -= OnWindowClosed;
            w.Close();
        }
        catch (Exception ex)
        {
            Log.Warn($"关闭教室大屏失败：{ex.Message}");
        }
    }

    /// <summary>用户关闭了窗口（Esc / 退出大屏按钮 / Alt+F4 / 系统关闭）：记录本轮已退出并更新状态。</summary>
    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (sender is Window w) w.Closed -= OnWindowClosed;
        if (!ReferenceEquals(sender, _window)) return;
        _window = null;
        ActiveWindow = null;
        if (!_disposed)
        {
            try
            {
                var result = _logic.NotifyClosed(_now(), ResolveWindows());
                if (!string.IsNullOrEmpty(result.Reason)) Log.Info("教室大屏已关闭：" + result.Reason);
            }
            catch (Exception ex)
            {
                Log.Error("记录教室大屏关闭状态失败", ex);
            }
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
