using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ClassPilot.Core.BigScreen;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Community;
using ClassPilot.Core.Grouping;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;
using ClassPilot.Core.Remote;

namespace ClassPilot.Views;

/// <summary>
/// v1.16.0 教室大屏（“仪表盘 Pro Max”）：
/// 主屏全屏置顶、抓屏模糊蓝底白字；实时显示班级名/时钟/状态、今日课表（含单双周/临时时间表/临时换课）、
/// 值日值周、重要倒计时、今日生日与班级纪念日、最近抽签、小组积分榜、最近传旨消息，并提供传旨/班级小站入口和快捷入口。
/// <para>
/// 退出：右上角「退出大屏」按钮、Esc（窗口级 + 大屏打开期间注册的全局热键，焦点被切走时也能退出）、Ctrl+Shift+B、Alt+F4。
/// 关闭只关闭大屏窗口，不退出应用；自动调度与“本轮已手动退出”记录由 <see cref="BigScreenService"/> 负责。
/// </para>
/// </summary>
public partial class BigScreenWindow : Window
{
    // ---- 全局热键（仅在大屏打开期间生效，关闭时注销） ----
    private const int HotkeyEscId = 0xB150;
    private const int HotkeyExitId = 0xB151;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint VK_ESCAPE = 0x1B;
    private const uint VK_B = 0x42;
    private const int WM_HOTKEY = 0x0312;
    private const uint SWP_SHOWWINDOW = 0x0040;

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly DispatcherTimer _timer;
    private HwndSource? _source;
    private IntPtr _hwnd;
    private bool _hotkeyEsc;
    private bool _hotkeyExit;
    private bool _subscribed;
    private bool _closed;
    private int _ticks;

    // 动态区域缓存签名：只有内容变化才重建，避免每 0.5 秒闪烁
    private string _todaySig = "";
    private string _dutySig = "";
    private string _pointsSig = "";
    private string _countdownSig = "";
    private string _pickSig = "";
    private string _messageSig = "";
    private string _rosterSig = "";
    private string _heroSig = "";
    private string _statSig = "";
    private string _statusSig = "";

    public BigScreenWindow()
    {
        InitializeComponent();

        // 必须在窗口显示前抓取物理主屏：此时大屏还没显示，不会把自己截进背景。
        try
        {
            var shot = BigScreenBackdrop.CapturePrimaryScreen();
            if (shot is not null)
            {
                BackdropImage.Source = shot;
                BackdropImage.Effect = BigScreenBackdrop.CreateBlur();
                BackdropImage.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"教室大屏背景初始化失败（使用深色渐变回退）：{ex.Message}");
        }

        // 初始铺满主屏（DIP）；OnSourceInitialized 里再按物理像素 + HWND_TOPMOST 精确覆盖任务栏。
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = 0;
        Top = 0;
        Width = Math.Max(1, SystemParameters.PrimaryScreenWidth);
        Height = Math.Max(1, SystemParameters.PrimaryScreenHeight);

        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => SafeRefreshAll();
        Loaded += OnLoaded;
        Closed += OnClosed;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    // =========================================================================
    // 窗口生命周期 / 全屏置顶 / 退出
    // =========================================================================

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            _source = HwndSource.FromHwnd(_hwnd);
            _source?.AddHook(WndProc);
            ReassertTopmost();
            try { _hotkeyEsc = RegisterHotKey(_hwnd, HotkeyEscId, 0, VK_ESCAPE); } catch { _hotkeyEsc = false; }
            try { _hotkeyExit = RegisterHotKey(_hwnd, HotkeyExitId, MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT, VK_B); } catch { _hotkeyExit = false; }
        }
        catch (Exception ex)
        {
            Log.Warn($"教室大屏初始化全屏/热键失败：{ex.Message}");
        }
    }

    /// <summary>把大屏窗口按物理主屏尺寸铺满并置于最顶层（覆盖任务栏）。服务在重复触发入口时也会调用。</summary>
    public void ReassertTopmost()
    {
        try
        {
            var hwnd = _hwnd != IntPtr.Zero ? _hwnd : new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            var (w, h) = BigScreenBackdrop.PrimaryPhysicalSize();
            if (w <= 0 || h <= 0)
            {
                w = (int)Math.Round(SystemParameters.PrimaryScreenWidth);
                h = (int)Math.Round(SystemParameters.PrimaryScreenHeight);
            }
            if (w <= 0 || h <= 0) return;
            NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, 0, 0, w, h, SWP_SHOWWINDOW);
        }
        catch (Exception ex)
        {
            Log.Warn($"教室大屏置顶失败：{ex.Message}");
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        try { ReassertTopmost(); } catch { /* ignore */ }
        // 显示后再补一次置顶：宠物窗/课表窗的置顶计时器可能恰好在窗口显示前把宠物压回最顶层。
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            try { ReassertTopmost(); } catch { /* ignore */ }
        }));
        SafeRefreshAll();
        if (_subscribed || !AppServices.IsInitialized) return;
        _subscribed = true;
        try { AppServices.Current.Picker.Picked += OnPicked; }
        catch (Exception ex) { Log.Warn($"教室大屏订阅抽签失败：{ex.Message}"); }
        try
        {
            var messages = AppServices.Current.RemoteControl?.Messages;
            if (messages is not null) messages.MessageAdded += OnMessageAdded;
        }
        catch (Exception ex) { Log.Warn($"教室大屏订阅远端消息失败：{ex.Message}"); }
        _timer.Start();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;
        _timer.Stop();
        if (_subscribed)
        {
            _subscribed = false;
            try
            {
                if (AppServices.IsInitialized)
                {
                    AppServices.Current.Picker.Picked -= OnPicked;
                    var messages = AppServices.Current.RemoteControl?.Messages;
                    if (messages is not null) messages.MessageAdded -= OnMessageAdded;
                }
            }
            catch (Exception ex) { Log.Warn($"教室大屏取消订阅失败：{ex.Message}"); }
        }
        try
        {
            if (_hwnd != IntPtr.Zero)
            {
                if (_hotkeyEsc) UnregisterHotKey(_hwnd, HotkeyEscId);
                if (_hotkeyExit) UnregisterHotKey(_hwnd, HotkeyExitId);
            }
            _hotkeyEsc = false;
            _hotkeyExit = false;
            _source?.RemoveHook(WndProc);
            _source = null;
        }
        catch (Exception ex) { Log.Warn($"教室大屏释放热键失败：{ex.Message}"); }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            var id = wParam.ToInt32();
            if (id == HotkeyEscId || id == HotkeyExitId)
            {
                handled = true;
                RequestExit();
            }
        }
        return IntPtr.Zero;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            RequestExit();
            return;
        }
        if (e.Key == Key.B
            && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control
            && (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
        {
            e.Handled = true;
            RequestExit();
        }
    }

    private void OnExitClick(object sender, RoutedEventArgs e) => RequestExit();

    /// <summary>退出大屏：关闭窗口 → 服务收到 Closed → 记录“本轮已手动退出”（若在时段内）并回到正常桌面。</summary>
    private void RequestExit()
    {
        if (_closed) return;
        try { Close(); }
        catch (Exception ex) { Log.Warn($"关闭教室大屏失败：{ex.Message}"); }
    }

    // =========================================================================
    // 事件 → 定向刷新
    // =========================================================================

    private void OnPicked(object? sender, PickResult e) => RunOnUi(UpdatePickCardOnly);

    private void OnMessageAdded(object? sender, RemoteMessage e) => RunOnUi(() =>
    {
        try
        {
            if (AppServices.IsInitialized) UpdateMessageCard(AppServices.Current, DateTime.Now);
        }
        catch (Exception ex) { Log.Warn($"教室大屏刷新远端消息失败：{ex.Message}"); }
    });

    private void RunOnUi(Action action)
    {
        if (_closed) return;
        try { AppServices.RunOnUi(action); }
        catch (Exception ex) { Log.Warn($"教室大屏刷新失败：{ex.Message}"); }
    }

    private void SafeRefreshAll()
    {
        if (_closed || !AppServices.IsInitialized) return;
        _ticks++;
        // 打开后的前 6 秒内每次刷新都把大屏压回最顶层（不激活、不抢焦点），压过宠物/课表窗的置顶竞争；
        // 之后不再强抢，避免盖住计时器超时提醒、传旨全屏提醒等需要显示在大屏之上的窗口。
        if (_ticks <= 12 && _hwnd != IntPtr.Zero)
        {
            try { NativeMethods.ReassertTopmost(_hwnd); } catch { /* ignore */ }
        }
        try { RefreshAll(); }
        catch (Exception ex) { Log.Error("教室大屏刷新失败", ex); }
    }

    private void RefreshAll()
    {
        var svc = AppServices.Current;
        var now = DateTime.Now;
        var snapshot = svc.Clock.Current;

        UpdateClockAndStatus(now, snapshot);
        UpdateRosterAndTimer(svc);
        UpdateHero(now, snapshot);
        UpdateTimetable(now, snapshot);
        UpdateDuty(svc, now);
        UpdatePoints(svc);
        UpdateCountdownAndBirthday(svc, now);
        UpdatePickCard(svc, now);
        UpdateMessageCard(svc, now);
        UpdateClassSiteButton(svc);
    }

    // =========================================================================
    // 顶部：时钟 / 状态
    // =========================================================================

    private void UpdateClockAndStatus(DateTime now, ScheduleSnapshot snapshot)
    {
        ClockText.Text = now.ToString("HH:mm");
        SecondText.Text = now.ToString(":ss");
        DateText.Text = $"{now:yyyy年M月d日} {BigScreenData.WeekdayText(now.DayOfWeek)}";

        var status = StatusOf(snapshot);
        var strong = snapshot.Phase == SchedulePhase.InClass;
        var sig = $"{status}|{strong}";
        if (sig == _statusSig) return;
        _statusSig = sig;
        StatusText.Text = status;
        StatusPill.Background = White(strong ? (byte)0x55 : (byte)0x26);
        StatusPill.BorderBrush = White(strong ? (byte)0x99 : (byte)0x40);
    }

    private static string StatusOf(ScheduleSnapshot s) => s.Phase switch
    {
        SchedulePhase.InClass when s.Current is not null => $"正在上课 · {s.Current.CourseDisplay}",
        SchedulePhase.InClass => "正在上课",
        SchedulePhase.Break => s.Next is not null ? $"课间休息 · 下节 {s.Next.CourseDisplay}" : "课间休息",
        SchedulePhase.LunchBreak => "午休",
        SchedulePhase.BeforeSchool => s.FirstStart is { } first ? $"还未上课 · {first:HH:mm} 开始" : "还未上课",
        SchedulePhase.AfterSchool => "已放学",
        _ => "今天暂无课表"
    };

    // =========================================================================
    // 班级名 / 人数 / 计时器
    // =========================================================================

    private void UpdateRosterAndTimer(AppServices svc)
    {
        var active = svc.Rosters.Active;
        string name, sub;
        if (active is null)
        {
            name = "ClassPilot 班级大屏";
            sub = svc.Rosters.Rosters.Count == 0
                ? "还没有花名册 · 点击底部「花名册」导入或手动录入"
                : "尚未激活花名册 · 点击底部「花名册」选择";
        }
        else
        {
            name = string.IsNullOrWhiteSpace(active.Name) ? "未命名班级" : active.Name.Trim();
            sub = $"{active.Students.Count} 名学生";
            if (!string.IsNullOrWhiteSpace(active.Subject)) sub += " · " + active.Subject!.Trim();
        }

        // 计时器（倒计时/正计时）状态：显示在底部提示旁
        var timer = svc.Timers.Current;
        var timerText = "";
        if (timer is { IsRunning: true })
            timerText = $"{(timer.IsCountdown ? "倒计时" : "正计时")} {timer.DisplayText}";

        var sig = $"{name}|{sub}|{timerText}";
        if (sig == _rosterSig) return;
        _rosterSig = sig;

        ClassNameText.Text = name;
        ClassSubText.Text = sub;
        if (timerText.Length > 0)
        {
            TimerChipText.Text = timerText;
            TimerChip.Visibility = Visibility.Visible;
        }
        else
        {
            TimerChip.Visibility = Visibility.Collapsed;
        }
    }

    // =========================================================================
    // 此刻（当前/下一节/倒计时/进度/四项统计/单双周）
    // =========================================================================

    private void UpdateHero(DateTime now, ScheduleSnapshot snapshot)
    {
        string phase, course, detail, cdLabel, cdText;
        double progress = 0;

        switch (snapshot.Phase)
        {
            case SchedulePhase.InClass when snapshot.Current is { } cur:
                phase = "正在上课";
                course = cur.CourseDisplay;
                detail = $"{cur.PeriodName} · {cur.TimeText}";
                cdLabel = "距下课";
                cdText = ScheduleSnapshot.FormatCountdown(snapshot.UntilCurrentEnd ?? (cur.End - now));
                var total = (cur.End - cur.Start).TotalSeconds;
                if (total > 0) progress = Math.Clamp((now - cur.Start).TotalSeconds / total, 0, 1);
                break;

            case SchedulePhase.Break:
            case SchedulePhase.LunchBreak:
            case SchedulePhase.BeforeSchool:
                phase = snapshot.Phase switch
                {
                    SchedulePhase.Break => "课间休息",
                    SchedulePhase.LunchBreak => "午休时间",
                    _ => snapshot.HasTimetable ? "准备上课" : "今天暂无课表"
                };
                if (snapshot.Next is { } next)
                {
                    course = next.CourseDisplay;
                    detail = $"下一节 · {next.PeriodName} · {next.TimeText}";
                    cdLabel = "距上课";
                    cdText = ScheduleSnapshot.FormatCountdown(snapshot.UntilNextStart ?? (next.Start - now));
                }
                else
                {
                    course = snapshot.Phase == SchedulePhase.BeforeSchool ? "今天没有课程安排" : "今天没有更多课程";
                    detail = "";
                    cdLabel = "";
                    cdText = "";
                }
                break;

            case SchedulePhase.AfterSchool:
                phase = "今天已放学";
                course = "辛苦了，明天见";
                detail = snapshot.SchoolEnd is { } end
                    ? $"{end:HH:mm} 放学 · 今日共 {snapshot.Today.Count} 节课"
                    : $"今日共 {snapshot.Today.Count} 节课";
                cdLabel = "";
                cdText = "";
                break;

            default:
                phase = "今天暂无课表";
                course = "等待课表";
                detail = "在「课表管理」导入课表，或临时调整今天时间表";
                cdLabel = "";
                cdText = "";
                break;
        }

        var sig = $"{phase}|{course}|{detail}|{cdLabel}|{cdText}";
        if (sig != _heroSig)
        {
            _heroSig = sig;
            HeroPhaseText.Text = phase;
            HeroCourseText.Text = course;
            HeroDetailText.Text = detail;
            HeroCountdownLabel.Text = cdLabel;
            HeroCountdownText.Text = cdText;
            HeroCountdownLabel.Visibility = cdLabel.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            HeroCountdownText.Visibility = cdText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            // 长课程名/长倒计时自动缩小，避免撑出卡片
            HeroCourseText.FontSize = course.Length <= 7 ? 46 : course.Length <= 10 ? 38 : 32;
            HeroCountdownText.FontSize = cdText.Length <= 5 ? 48 : 40;
        }

        // 进度条：上课中显示本节课进度；否则清空
        var trackWidth = ProgressTrack.ActualWidth > 0 ? ProgressTrack.ActualWidth : 548;
        ProgressFill.Width = progress <= 0 ? 0 : Math.Max(8, trackWidth * progress);
        ProgressFill.Opacity = progress > 0 ? 1.0 : 0.0;

        // 单双周徽标
        var parity = "";
        try
        {
            var svc = AppServices.Current;
            if (svc.WeekParity.Enabled)
            {
                var today = DateOnly.FromDateTime(now);
                var p = svc.WeekParity.GetParity(today);
                var week = svc.WeekParity.GetWeekNumber(today);
                var pText = p == WeekParity.Odd ? "单周" : "双周";
                parity = week > 0 ? $"第 {week} 周 · {pText}" : pText;
            }
        }
        catch { /* 单双周不可用时显示默认 */ }
        if (parity.Length == 0) parity = "今日看板";
        if (!Equals(WeekParityText.Text, parity)) WeekParityText.Text = parity;

        // 四项统计
        var untilEnd = snapshot.Phase == SchedulePhase.InClass && snapshot.UntilCurrentEnd is { } ue
            ? ScheduleSnapshot.FormatCountdown(ue) : "—";
        var untilNext = snapshot.UntilNextStart is { } un ? ScheduleSnapshot.FormatCountdown(un) : "—";
        var untilSchool = snapshot.UntilSchoolEnd is { } us ? ScheduleSnapshot.FormatCountdown(us) : "—";
        var remaining = snapshot.HasTimetable ? $"{snapshot.PeriodsRemaining} 节" : "—";
        var statSig = $"{untilEnd}|{untilNext}|{untilSchool}|{remaining}";
        if (statSig != _statSig)
        {
            _statSig = statSig;
            StatUntilEndText.Text = untilEnd;
            StatUntilNextText.Text = untilNext;
            StatUntilSchoolEndText.Text = untilSchool;
            StatPeriodsLeftText.Text = remaining;
        }
    }

    // =========================================================================
    // 今日课表
    // =========================================================================

    private void UpdateTimetable(DateTime now, ScheduleSnapshot snapshot)
    {
        var today = snapshot.Today;
        var sig = $"{now:yyyyMMdd}|{snapshot.Phase}|" + string.Join(";",
            today.Select(c => $"{c.PeriodIndex}:{c.PeriodName}:{c.CourseDisplay}:{c.Start:HHmm}:{c.End:HHmm}:{c.Status}"));
        if (sig == _todaySig) return;
        _todaySig = sig;

        TimetablePanel.Children.Clear();
        TimetableCountText.Text = today.Count > 0 ? $"共 {today.Count} 节" : "";
        var empty = today.Count == 0;
        TimetableEmptyPanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        TimetableMoreText.Visibility = Visibility.Collapsed;
        if (empty) return;

        const int maxRows = 11;
        var shown = Math.Min(today.Count, maxRows);
        for (var i = 0; i < shown; i++)
            TimetablePanel.Children.Add(BuildCourseRow(today[i]));

        if (today.Count > shown)
        {
            TimetableMoreText.Text = $"还有 {today.Count - shown} 节未显示";
            TimetableMoreText.Visibility = Visibility.Visible;
        }
    }

    private FrameworkElement BuildCourseRow(CourseOccurrence c)
    {
        var isActive = c.Status == CourseStatus.Active;
        var isNext = c.Status == CourseStatus.Next;
        var isPast = c.Status == CourseStatus.Past;

        var row = new Grid { Height = 36, Margin = new Thickness(0, 0, 0, 3) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(94) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 节次圆标：进行中 = 白色 30% 底 + 白描边；过去 = 淡化
        var badge = new Border
        {
            Width = 27,
            Height = 27,
            CornerRadius = new CornerRadius(13.5),
            Background = isActive ? White(0x4D) : White(0x1F),
            BorderBrush = isActive ? White(0xB3) : White(0x33),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock
            {
                Text = c.PeriodIndex.ToString(),
                FontSize = 13,
                FontWeight = isActive ? FontWeights.Bold : FontWeights.Normal,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetColumn(badge, 0);
        row.Children.Add(badge);

        var time = new TextBlock
        {
            Text = c.TimeText,
            FontFamily = FontRes("Font.Regular"),
            FontSize = 12.5,
            Foreground = White(0xCC),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(time, 1);
        row.Children.Add(time);

        var name = new TextBlock
        {
            Text = c.CourseDisplay,
            FontFamily = FontRes(isActive || isNext ? "Font.Bold" : "Font.Medium"),
            FontWeight = isActive || isNext ? FontWeights.Bold : FontWeights.Normal,
            FontSize = 18.5,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(2, 0, 6, 0)
        };
        Grid.SetColumn(name, 2);
        row.Children.Add(name);

        FrameworkElement? status = null;
        if (isActive)
        {
            status = new Border
            {
                Background = White(0x40),
                BorderBrush = White(0x80),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(9, 2, 9, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "进行中", FontSize = 12.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White }
            };
        }
        else if (isNext)
        {
            status = new Border
            {
                Background = White(0x1A),
                BorderBrush = White(0x4D),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(9, 2, 9, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "下一节", FontSize = 12.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White }
            };
        }
        else if (isPast)
        {
            status = new TextBlock
            {
                Text = "已结束",
                FontSize = 12,
                Foreground = White(0xCC),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 2, 0)
            };
        }
        if (status is not null)
        {
            Grid.SetColumn(status, 3);
            row.Children.Add(status);
        }

        return new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(6, 0, 8, 0),
            Height = 36,
            Margin = new Thickness(0, 0, 0, 3),
            Background = isActive ? White(0x40) : isNext ? White(0x1A) : Brushes.Transparent,
            BorderBrush = isActive ? White(0x99) : isNext ? White(0x4D) : Brushes.Transparent,
            BorderThickness = new Thickness(isActive ? 1.2 : isNext ? 1 : 0),
            Opacity = isPast ? 0.45 : 1.0,
            Child = row
        };
    }

    // =========================================================================
    // 值日 · 值周
    // =========================================================================

    private void UpdateDuty(AppServices svc, DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        var needsSetup = false;
        DutyScheduleView? schedule = null;
        try
        {
            needsSetup = svc.Duty.NeedsFirstTimeSetup;
            if (!needsSetup) schedule = svc.Duty.GetSchedule(today);
        }
        catch (Exception ex)
        {
            Log.Warn($"教室大屏读取值日安排失败：{ex.Message}");
        }

        var tasks = schedule?.Tasks ?? Array.Empty<DutyTaskView>();
        var sig = $"{today}|{needsSetup}|{schedule?.IsPaused}|{schedule?.GroupName}|{schedule?.Mode}|" +
                  string.Join(";", tasks.Select(t => $"{t.TaskName}:{t.MembersText}"));
        if (sig == _dutySig) return;
        _dutySig = sig;

        DutyTasksPanel.Children.Clear();
        if (needsSetup)
        {
            DutyModeText.Text = "未配置";
            DutyGroupText.Text = "尚未配置值日轮值";
            DutyTasksPanel.Children.Add(PlaceholderLine("点击底部「值日」完成首次配置，这里会显示今日值日安排。"));
            return;
        }
        if (schedule is null)
        {
            DutyModeText.Text = "";
            DutyGroupText.Text = "未配置";
            DutyTasksPanel.Children.Add(PlaceholderLine("暂时无法读取值日安排。"));
            return;
        }

        DutyModeText.Text = schedule.IsPaused ? "本周暂停" : schedule.Mode == DutyMode.Weekly ? "值周制" : "值日制";
        DutyGroupText.Text = schedule.IsPaused
            ? "本周暂停"
            : string.IsNullOrWhiteSpace(schedule.GroupName) ? "未配置分组" : schedule.GroupName!;

        if (schedule.IsPaused)
        {
            DutyTasksPanel.Children.Add(PlaceholderLine("本周值日值周已暂停。"));
            return;
        }
        if (tasks.Count == 0)
        {
            DutyTasksPanel.Children.Add(PlaceholderLine("今天没有岗位安排。"));
            return;
        }

        const int maxTasks = 3;
        var shown = 0;
        foreach (var task in tasks.Take(maxTasks))
        {
            var line = new Grid { Height = 26, Margin = new Thickness(0, 0, 0, 1) };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(106) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var taskName = new TextBlock
            {
                Text = (task.IsTopTask ? "★ " : "") + task.TaskName,
                FontFamily = FontRes("Font.Medium"),
                FontSize = 15,
                Foreground = White(0xCC),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(taskName, 0);
            line.Children.Add(taskName);

            var members = new TextBlock
            {
                Text = task.MembersText,
                FontFamily = FontRes(task.IsTopTask ? "Font.Bold" : "Font.Medium"),
                FontWeight = task.IsTopTask ? FontWeights.Bold : FontWeights.Normal,
                FontSize = 16,
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(members, 1);
            line.Children.Add(members);

            DutyTasksPanel.Children.Add(line);
            shown++;
        }
        if (tasks.Count > shown)
            DutyTasksPanel.Children.Add(PlaceholderLine($"另有 {tasks.Count - shown} 项岗位，点击底部「值日」查看全部"));
    }

    private TextBlock PlaceholderLine(string text) => new()
    {
        Text = text,
        FontFamily = FontRes("Font.Regular"),
        FontSize = 14,
        Foreground = White(0xB8),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 4, 0, 2),
        LineHeight = 21,
        LineStackingStrategy = LineStackingStrategy.BlockLineHeight
    };

    // =========================================================================
    // 小组积分榜
    // =========================================================================

    private void UpdatePoints(AppServices svc)
    {
        var groupScore = svc.Settings.Current.GroupScore;
        var groups = (groupScore?.Groups ?? new List<GroupScoreItem>()).Where(g => g is not null).ToList();
        var sig = $"{svc.Rosters.Active?.Id}|{groupScore?.RosterId}|" +
                  string.Join(";", groups.Select(g => $"{g.Name}:{g.Score}"));
        if (sig == _pointsSig) return;
        _pointsSig = sig;

        PointsPanel.Children.Clear();
        PointsSummaryText.Text = groups.Count > 0 ? $"共 {groups.Count} 组" : "";
        PointsMoreText.Visibility = Visibility.Collapsed;
        if (groups.Count == 0)
        {
            PointsEmptyPanel.Visibility = Visibility.Visible;
            return;
        }
        PointsEmptyPanel.Visibility = Visibility.Collapsed;

        var ordered = groups
            .OrderByDescending(g => g.Score)
            .ThenBy(g => string.IsNullOrWhiteSpace(g.Name) ? "小组" : g.Name, StringComparer.Ordinal)
            .ToList();
        var maxScore = Math.Max(1, ordered.Max(g => Math.Max(0, g.Score)));

        const int maxRows = 11;
        var shown = Math.Min(ordered.Count, maxRows);
        var rowHeight = shown <= 5 ? 58.0 : shown <= 8 ? 44.0 : 34.0;
        for (var i = 0; i < shown; i++)
            PointsPanel.Children.Add(BuildPointRow(i, ordered[i], maxScore, rowHeight));

        if (ordered.Count > shown)
        {
            PointsMoreText.Text = $"还有 {ordered.Count - shown} 组未显示";
            PointsMoreText.Visibility = Visibility.Visible;
        }
    }

    private FrameworkElement BuildPointRow(int index, GroupScoreItem group, int maxScore, double rowHeight)
    {
        var rank = index + 1;
        var compact = rowHeight < 42;
        var medium = rowHeight >= 42 && rowHeight < 56;
        var badgeSize = compact ? 24.0 : medium ? 28.0 : 32.0;
        var nameSize = compact ? 16.5 : medium ? 19 : 22;
        var scoreSize = compact ? 18 : medium ? 22 : 27;

        var row = new Grid { Height = rowHeight - 4, Margin = new Thickness(0, 2, 0, 2), VerticalAlignment = VerticalAlignment.Center };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var rankBadge = new Border
        {
            Width = badgeSize,
            Height = badgeSize,
            CornerRadius = new CornerRadius(badgeSize / 2),
            Background = rank <= 3 ? White(0x4D) : White(0x1F),
            BorderBrush = White((byte)(rank == 1 ? 0xB3 : 0x40)),
            BorderThickness = new Thickness(rank == 1 ? 1.5 : 1),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock
            {
                Text = rank.ToString(),
                FontFamily = FontRes("Font.Bold"),
                FontWeight = FontWeights.Bold,
                FontSize = compact ? 12.5 : 14,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetColumn(rankBadge, 0);
        row.Children.Add(rankBadge);

        var name = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(group.Name) ? "小组" : group.Name.Trim(),
            FontFamily = FontRes(rank <= 3 ? "Font.Bold" : "Font.Medium"),
            FontWeight = rank <= 3 ? FontWeights.Bold : FontWeights.Normal,
            FontSize = nameSize,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 10, 0),
            ToolTip = group.Members.Count > 0 ? string.Join("、", group.Members) : null
        };
        Grid.SetColumn(name, 1);
        row.Children.Add(name);

        // 进度条：按最高分等比；负分/0 分不显示填充
        const double barMax = 236;
        var track = new Border
        {
            Height = compact ? 6 : 8,
            CornerRadius = new CornerRadius(4),
            Background = White(0x26),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
            ClipToBounds = true,
            Child = new Border
            {
                Height = compact ? 6 : 8,
                CornerRadius = new CornerRadius(4),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = group.Score <= 0 ? 0 : Math.Max(6, barMax * Math.Min(1.0, (double)group.Score / maxScore)),
                Background = new LinearGradientBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), Color.FromArgb(0xFF, 0x9C, 0xD8, 0xFF), new Point(0, 0), new Point(1, 0))
            }
        };
        Grid.SetColumn(track, 2);
        row.Children.Add(track);

        var score = new TextBlock
        {
            Text = group.Score > 0 ? $"+{group.Score} 分" : $"{group.Score} 分",
            FontFamily = FontRes("Font.Bold"),
            FontWeight = FontWeights.Bold,
            FontSize = scoreSize,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            MinWidth = 70,
            TextAlignment = TextAlignment.Right
        };
        Grid.SetColumn(score, 3);
        row.Children.Add(score);

        return new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(8, 0, 10, 0),
            Margin = new Thickness(-4, 0, -4, 0),
            Background = rank == 1 ? White(0x1F) : Brushes.Transparent,
            BorderBrush = rank == 1 ? White(0x40) : Brushes.Transparent,
            BorderThickness = new Thickness(rank == 1 ? 1 : 0),
            Child = row
        };
    }

    // =========================================================================
    // 重要倒计时 / 今日生日 / 班级纪念日
    // =========================================================================

    private void UpdateCountdownAndBirthday(AppServices svc, DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        var events = svc.Settings.Current.CountdownEvents ?? new List<CountdownEventItem>();

        IReadOnlyList<BirthdayPerson> people = Array.Empty<BirthdayPerson>();
        try { people = svc.Community.GetTodayBirthdayPeople() ?? Array.Empty<BirthdayPerson>(); }
        catch (Exception ex) { Log.Warn($"教室大屏读取今日生日失败：{ex.Message}"); }

        UpcomingAnniversary? anniversary = null;
        try { anniversary = svc.Community.GetNearestAnniversary(today); }
        catch (Exception ex) { Log.Warn($"教室大屏读取班级纪念日失败：{ex.Message}"); }

        var next = DashboardWindow.NextCountdownEvent(events, today);
        var upcoming = events
            .Where(e => e is { Enabled: true } && !string.IsNullOrWhiteSpace(e.Name) && e.DaysLeft(today) >= 0)
            .OrderBy(e => e.DaysLeft(today))
            .ThenBy(e => e.Name, StringComparer.Ordinal)
            .ToList();

        var sig = $"{today}|{(next is null ? "-" : $"{next.Id}:{next.Name}:{next.Date}:{next.DaysLeft(today)}")}|" +
                  string.Join(";", upcoming.Take(4).Select(e => $"{e.Id}:{e.Name}:{e.DaysLeft(today)}")) + "|" +
                  string.Join("、", people.Select(p => p.Name + (p.IsTeacher ? "(师)" : ""))) + "|" +
                  (anniversary is null ? "-" : $"{anniversary.Name}:{anniversary.DaysUntil}:{anniversary.IsToday}:{anniversary.Date}");
        if (sig == _countdownSig) return;
        _countdownSig = sig;

        // 最近的重要日子
        if (next is null)
        {
            NextEventNameText.Text = "还没有倒计时事件";
            NextEventNameText.FontSize = 25;
            NextEventDaysText.Text = "—";
            NextEventDaysText.FontSize = 40;
            NextEventDateText.Text = "在「设置 → 考试倒计时」里添加";
        }
        else
        {
            var days = next.DaysLeft(today);
            NextEventNameText.Text = next.Name;
            NextEventNameText.FontSize = next.Name.Length <= 6 ? 25 : next.Name.Length <= 10 ? 21 : 18;
            NextEventDaysText.Text = days == 0 ? "就是今天！" : days > 0 ? $"还有 {days} 天" : $"已过去 {-days} 天";
            NextEventDaysText.FontSize = days == 0 ? 36 : 44;
            NextEventDateText.Text = $"{next.Date:yyyy年M月d日} {BigScreenData.WeekdayText(next.Date.DayOfWeek)}";
        }

        // 其余即将到来的倒计时（最多 3 条）
        CountdownMorePanel.Children.Clear();
        var nextId = next?.Id;
        foreach (var item in upcoming.Where(e => e.Id != nextId).Take(3))
        {
            var d = item.DaysLeft(today);
            var line = new Grid { Height = 25 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new TextBlock
            {
                Text = item.Name,
                FontFamily = FontRes("Font.Medium"),
                FontSize = 15,
                Foreground = White(0xCC),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(left, 0);
            line.Children.Add(left);
            var right = new TextBlock
            {
                Text = d == 0 ? "就是今天" : $"还有 {d} 天",
                FontFamily = FontRes("Font.Medium"),
                FontSize = 15,
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(10, 0, 0, 0)
            };
            Grid.SetColumn(right, 1);
            line.Children.Add(right);
            CountdownMorePanel.Children.Add(line);
        }

        // 今日生日
        if (people.Count == 0)
        {
            BirthdayNamesText.Text = "今天没有同学过生日";
            BirthdayNamesText.FontSize = 20;
            BirthdaySubText.Text = "愿每一天都被温柔以待";
        }
        else
        {
            var names = string.Join("、", people.Select(p => string.IsNullOrWhiteSpace(p.Name) ? "同学" : p.Name.Trim()));
            if (names.Length > 16) names = names[..16] + "…";
            BirthdayNamesText.Text = names;
            BirthdayNamesText.FontSize = people.Count == 1 && names.Length <= 6 ? 24 : 21;
            var studentCount = people.Count(p => !p.IsTeacher);
            var teacherCount = people.Count - studentCount;
            var parts = new List<string>();
            if (studentCount > 0) parts.Add($"{studentCount} 位同学");
            if (teacherCount > 0) parts.Add($"{teacherCount} 位老师");
            BirthdaySubText.Text = $"今天有 {string.Join("、", parts)}过生日 · 生日快乐！";
        }

        // 班级纪念日
        if (anniversary is null)
        {
            AnniversaryText.Text = "还没有设置班级纪念日";
            AnniversaryText.FontSize = 19;
            AnniversarySubText.Text = "可在「设置 → 生日与纪念日」添加";
        }
        else
        {
            var anName = string.IsNullOrWhiteSpace(anniversary.Name) ? (anniversary.Anniversary?.Name ?? "班级纪念日") : anniversary.Name;
            AnniversaryText.Text = anName;
            AnniversaryText.FontSize = anName.Length <= 10 ? 19 : 16;
            AnniversarySubText.Text = anniversary.IsToday || anniversary.DaysUntil == 0
                ? "就是今天！"
                : $"还有 {anniversary.DaysUntil} 天 · {anniversary.Date:M月d日}";
        }
    }

    // =========================================================================
    // 最近抽签
    // =========================================================================

    private void UpdatePickCard(AppServices svc, DateTime now)
    {
        IReadOnlyList<PickRecord> picks;
        try { picks = svc.Picker.RecentPicks ?? Array.Empty<PickRecord>(); }
        catch (Exception ex)
        {
            Log.Warn($"教室大屏读取抽签记录失败：{ex.Message}");
            return;
        }
        var last = picks.Where(p => p is not null).OrderBy(p => p.PickedAt).LastOrDefault();
        var todayCount = picks.Count(p => p is not null && p.PickedAt.Date == now.Date);
        ApplyPickCard(last, todayCount);
    }

    private void UpdatePickCardOnly()
    {
        if (!AppServices.IsInitialized) return;
        UpdatePickCard(AppServices.Current, DateTime.Now);
    }

    private void ApplyPickCard(PickRecord? last, int todayCount)
    {
        var sig = last is null
            ? $"none|{todayCount}"
            : $"{last.StudentKey}|{last.StudentName}|{last.StudentId}|{last.PickedAt:yyyyMMddHHmmss}|{todayCount}";
        if (sig == _pickSig) return;
        _pickSig = sig;

        if (last is null)
        {
            LastPickText.Text = "还没有抽签记录";
            LastPickText.FontSize = 25;
            PickSubText.Text = "点击底部「抽签」打开大屏抽签";
            return;
        }
        var display = BigScreenData.PickDisplayName(last);
        if (display.Length == 0) display = "（未知同学）";
        LastPickText.Text = $"最近抽签：{display}";
        LastPickText.FontSize = display.Length <= 10 ? 25 : display.Length <= 16 ? 21 : 18;
        PickSubText.Text = $"{last.PickedAt:M月d日 HH:mm} · 今天已抽 {todayCount} 次";
    }

    // =========================================================================
    // 传旨 / 班级小站
    // =========================================================================

    private void UpdateMessageCard(AppServices svc, DateTime now)
    {
        RemoteMessage? latest = null;
        try { latest = BigScreenData.FindLatestMessage(svc.RemoteControl?.Messages); }
        catch (Exception ex) { Log.Warn($"教室大屏读取最近传旨失败：{ex.Message}"); }

        var sig = latest is null
            ? "none"
            : $"{latest.Id}|{latest.Direction}|{latest.Sender}|{latest.Text}|{latest.AttachmentName}|{latest.Time:yyyyMMddHHmm}";
        if (sig == _messageSig) return;
        _messageSig = sig;

        var (text, meta) = BigScreenData.SummarizeMessage(latest);
        LastMessageText.Text = text;
        MessageMetaText.Text = meta;
    }

    private void UpdateClassSiteButton(AppServices svc)
    {
        try
        {
            var url = svc.ClassSite.GetSiteUrl();
            ClassSiteButton.ToolTip = string.IsNullOrWhiteSpace(url)
                ? "生成离线班级小站并用默认浏览器打开"
                : $"打开班级小站（在线版服务运行中：{url}）";
        }
        catch
        {
            ClassSiteButton.ToolTip = "打开班级小站";
        }
    }

    /// <summary>
    /// 大屏上的入口按钮：先退出大屏（视为手动退出本轮，避免自动弹回挡住目标窗口），再执行打开动作。
    /// </summary>
    private void ExitThen(Action action)
    {
        try
        {
            if (AppServices.IsInitialized) AppServices.Current.HideBigScreen();
            else RequestExit();
        }
        catch (Exception ex)
        {
            Log.Warn($"关闭教室大屏失败：{ex.Message}");
            RequestExit();
        }
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Log.Error("教室大屏快捷入口执行失败", ex);
            try
            {
                MessageBox.Show("操作失败：" + ex.Message, "ClassPilot", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch { /* ignore */ }
        }
    }

    private void OnDecreeClick(object sender, RoutedEventArgs e) => ExitThen(() =>
    {
        if (AppServices.IsInitialized) AppServices.Current.ShowRemoteMessagesWindow();
    });

    private void OnClassSiteClick(object sender, RoutedEventArgs e) => ExitThen(() =>
    {
        if (!AppServices.IsInitialized) return;
        var path = AppServices.Current.ClassSite.OpenSite();
        Log.Info("教室大屏：已打开班级小站 " + path);
    });

    // ---- 底部快捷入口：全部用 AppServices.Show* 方法（先退出大屏再打开目标窗口） ----

    private void OnDashboardClick(object sender, RoutedEventArgs e) => ExitThen(() =>
    {
        if (AppServices.IsInitialized) AppServices.Current.ShowDashboard();
    });

    private void OnRosterClick(object sender, RoutedEventArgs e) => ExitThen(() =>
    {
        if (AppServices.IsInitialized) AppServices.Current.ShowRosterManager();
    });

    private void OnSeatChartClick(object sender, RoutedEventArgs e) => ExitThen(() =>
    {
        if (AppServices.IsInitialized) AppServices.Current.ShowSeatChartWindow();
    });

    private void OnBigPickClick(object sender, RoutedEventArgs e) => ExitThen(() =>
    {
        if (AppServices.IsInitialized) AppServices.Current.ShowBigPickWindow();
    });

    private void OnTimerClick(object sender, RoutedEventArgs e) => ExitThen(() =>
    {
        if (AppServices.IsInitialized) AppServices.Current.ShowTimerDialog(TimerKind.Countdown);
    });

    private void OnDutyClick(object sender, RoutedEventArgs e) => ExitThen(() =>
    {
        if (AppServices.IsInitialized) AppServices.Current.ShowDutyWindow();
    });

    private void OnSettingsClick(object sender, RoutedEventArgs e) => ExitThen(() =>
    {
        if (AppServices.IsInitialized) AppServices.Current.ShowSettings();
    });

    // =========================================================================
    // 资源辅助
    // =========================================================================

    private FontFamily FontRes(string key) => TryFindResource(key) as FontFamily ?? new FontFamily("Segoe UI");

    private static SolidColorBrush White(byte alpha)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, 255, 255, 255));
        brush.Freeze();
        return brush;
    }
}
