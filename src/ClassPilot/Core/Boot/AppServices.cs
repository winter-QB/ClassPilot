using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Ai;
using ClassPilot.Core.Duty;
using ClassPilot.Core.Audio;
using ClassPilot.Core.Backup;
using ClassPilot.Core.BigScreen;
using ClassPilot.Core.Celebrations;
using ClassPilot.Core.ClassSite;
using ClassPilot.Core.Community;
using ClassPilot.Core.Grouping;
using ClassPilot.Core.Growth;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;
using ClassPilot.Core.Notices;
using ClassPilot.Core.Picker;
using ClassPilot.Core.Rosters;
using ClassPilot.Core.Schedule;
using ClassPilot.Core.Settings;
using ClassPilot.Core.Timers;
using ClassPilot.Core.Timetable;
using ClassPilot.Core.Tray;
using ClassPilot.Core.Updates;
using ClassPilot.Core.Remote;
using ClassPilot.Core.WeekParityEngine;
using ClassPilot.Views;

namespace ClassPilot.Core.Boot;

/// <summary>
/// 应用服务容器 + 窗口注册表。所有窗口/服务通过 AppServices.Current 取用。
/// 本文件由 Lead 维护；队友通过接口调用服务，不要直接 new 服务。
/// </summary>
public sealed class AppServices
{
    private static AppServices? _current;
    public static AppServices Current => _current ?? throw new InvalidOperationException("AppServices 尚未初始化");
    public static bool IsInitialized => _current is not null;

    /// <summary>
    /// 恢复备份成功、但新进程尚未接管时置位：此后禁止任何退出/重启路径把旧内存数据写回磁盘，
    /// 否则会覆盖刚恢复的 settings/rosters/timetable 等文件。
    /// </summary>
    public static bool RestorePending { get; private set; }

    public static void MarkRestorePending() => RestorePending = true;

    public ISettingsService Settings { get; }
    public IRosterService Rosters { get; }
    public IPickService Picker { get; }
    public ITimetableService Timetable { get; }
    public IScheduleService Schedule { get; }
    public IClassClock Clock { get; }
    public ITimerService Timers { get; }
    public IAudioService Audio { get; }
    public INotificationService Notices { get; }
    // 第二轮新增
    public IGroupingService Grouping { get; }
    public IPetGrowthService Growth { get; }
    public IBackupService Backup { get; }
    // v1.2.0：端侧生成式 AI
    public IAiService Ai { get; }
    // v1.4.0：单双周 / 值周·值日
    public IWeekParityService WeekParity { get; }
    public IDutyService Duty { get; }
    // v1.16：班级老师/纪念日/今日生日（dev-classstation、dev-bigscreen 直接读取）
    public CommunityService Community { get; }
    /// <summary>v1.16：学期徽章/奖状服务（GetStudentBadges / ExportAllHtml 等）。</summary>
    public SemesterAwardService Awards { get; }
    /// <summary>v1.16：教室大屏（仪表盘 Pro Max）——自动进入时段调度 + 手动打开/关闭。</summary>
    public BigScreenService BigScreen { get; }
    /// <summary>v1.16：离线班级小站服务（大屏「打开班级小站」入口）。</summary>
    public ClassSiteService ClassSite { get; }
    /// <summary>v1.16：午间生日庆祝调度服务（启动后可用）。</summary>
    public BirthdayCelebrationService? Celebrations { get; private set; }

    public PetWindow? PetWindow { get; private set; }

    /// <summary>v1.7.0：托盘图标（屏幕比例变化后把窗口拉回屏幕的入口）。</summary>
    public TrayService? TrayIcon { get; private set; }

    /// <summary>v1.6.0 班级私有版：每天 12:50 全屏强提醒（默认关闭）。</summary>
    public NapReminderService? NapReminder { get; private set; }

    /// <summary>v1.8.0：手机遥控（校园局域网，默认关闭）。</summary>
    public RemoteControlService? RemoteControl { get; private set; }

    /// <summary>v1.16：定时传旨 + 消息模板服务（Start 中创建并启动轻量定时器；Shutdown 时释放）。</summary>
    public ScheduledDecreeService? ScheduledDecrees { get; private set; }

    /// <summary>v1.8.0：自动更新检查（强制开启，不可关闭）。</summary>
    public AutoUpdateService? AutoUpdate { get; private set; }

    private readonly List<Window> _windows = new();
    private readonly Dictionary<Window, DateTime> _shownAt = new();
    private readonly Queue<RemoteMessage> _remoteAlertQueue = new();
    private bool _remoteAlertShowing;

    private AppServices(
        ISettingsService settings,
        IRosterService rosters,
        IPickService picker,
        ITimetableService timetable,
        IScheduleService schedule,
        IClassClock clock,
        ITimerService timers,
        IAudioService audio,
        INotificationService notices,
        IGroupingService grouping,
        IPetGrowthService growth,
        IBackupService backup,
        IAiService ai,
        IWeekParityService weekParity,
        IDutyService duty,
        CommunityService community,
        SemesterAwardService awards,
        BigScreenService bigScreen)
    {
        Settings = settings;
        Rosters = rosters;
        Picker = picker;
        Timetable = timetable;
        Schedule = schedule;
        Clock = clock;
        Timers = timers;
        Audio = audio;
        Notices = notices;
        Grouping = grouping;
        Growth = growth;
        Backup = backup;
        Ai = ai;
        WeekParity = weekParity;
        Duty = duty;
        Community = community;
        Awards = awards;
        BigScreen = bigScreen;
        ClassSite = new ClassSiteService(this);
        Wire();
    }

    public static AppServices Create()
    {
        if (_current is not null) return _current;
        var settings = new SettingsService();
        var weekParity = new WeekParityService(settings);
        var timetable = new TimetableService();
        var schedule = new ScheduleService(timetable, settings, weekParity);
        var clock = new ClassClock(schedule);
        var rosters = new RosterService();
        var duty = new DutyService(settings, rosters);
        var picker = new PickService(rosters, settings);
        var timers = new TimerService();
        var audio = new AudioService();
        var notices = new NotificationService();
        var grouping = new GroupingService(rosters);
        var growth = new PetGrowthService();
        var backup = new BackupService();
        var ai = new AiService(settings);
        var community = new CommunityService(null, () => rosters.Rosters, () => rosters.Active?.Id);
        var awards = new SemesterAwardService();
        var bigScreen = new BigScreenService();
        _current = new AppServices(settings, rosters, picker, timetable, schedule, clock, timers, audio, notices, grouping, growth, backup, ai, weekParity, duty, community, awards, bigScreen);
        return _current;
    }

    private void Wire()
    {
        // 计时器归零 -> 全屏模糊超时提醒
        Timers.Expired += (_, _) =>
        {
            try { Notices.ShowTimerTimeout(); }
            catch (Exception ex) { Log.Error("计时器超时提醒失败", ex); }
        };

        // 上下课/放学/大课间边界
        Clock.Transition += OnClassTransition;
        // v1.16：值日检查清单自动弹出（仅放学后 AfterSchool 阶段；每日一次）
        Clock.Tick += OnDutyChecklistTick;

        // 课表/设置变化 -> 时钟立即重算
        Timetable.Changed += (_, _) => Clock.Refresh();
        Settings.Changed += (_, _) => Clock.Refresh();

        // 花名册变化 -> 若当前激活花名册已被删除，回退到第一份
        Rosters.Changed += (_, _) =>
        {
            try
            {
                if (Rosters.Rosters.Count > 0 && Rosters.Active is null)
                    Rosters.SetActive(Rosters.Rosters[0].Id);
            }
            catch (Exception ex) { Log.Error("花名册回退失败", ex); }
        };

        // 养成统计：抽签计数
        Picker.Picked += (_, _) =>
        {
            try { if (Settings.Current.EnableGrowth) Growth.RecordPick(); }
            catch (Exception ex) { Log.Error("养成统计记录抽签失败", ex); }
        };
    }

    private void OnClassTransition(object? sender, ClassTransitionEventArgs e)
    {
        try
        {
            switch (e.Kind)
            {
                case ClassTransitionKind.ClassStarted:
                    if (Settings.Current.ResetPickSessionOnClassStart)
                        Picker.ResetSession();
                    if (Settings.Current.ShowClassStartNotice)
                    {
                        Notices.ShowClassStart(e);
                        if (Settings.Current.EnableGrowth) Growth.RecordNotice();
                    }
                    break;
                case ClassTransitionKind.ClassEnded:
                    if (Settings.Current.ShowClassEndNotice)
                    {
                        Notices.ShowClassEnd(e);
                        if (Settings.Current.EnableGrowth) Growth.RecordNotice();
                    }
                    break;
                case ClassTransitionKind.SchoolEnded:
                    // 放学暂不弹全屏提示（文档只要求课堂上下课提示）
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error("处理上下课转换失败", ex);
        }
    }

    // =========================================================================
    // 生命周期
    // =========================================================================

    public void Start()
    {
        try
        {
            if (Settings.Current.EnableGrowth) Growth.RecordSessionStart();
        }
        catch (Exception ex) { Log.Error("养成统计记录启动失败", ex); }

        PetWindow = new PetWindow();
        Register(PetWindow);
        PetWindow.Show();
        try
        {
            TrayIcon = new TrayService();
        }
        catch (Exception ex)
        {
            Log.Error("创建托盘图标失败", ex);
        }
        Clock.Start();
        // v1.16：应用在放学后才启动时，也在这里补一次“今日值日清单”自动弹出判定。
        TryBeginDutyChecklistAutoShow();
        try
        {
            NapReminder = new NapReminderService();
            NapReminder.Start();
        }
        catch (Exception ex) { Log.Error("启动午间强提醒服务失败", ex); }
        // v1.16：午间生日庆祝（当天有学生/老师过生日时，午间随机触发一次；一天一次）
        try
        {
            Celebrations = new BirthdayCelebrationService(Community, () => Settings.Current, ShowBirthdayCelebration);
            Celebrations.Start();
        }
        catch (Exception ex) { Log.Error("启动午间生日庆祝服务失败", ex); }
        // v1.16：教室大屏自动进入时段（每 5 秒检查；应用启动时已在时段内则自动进入）
        try
        {
            BigScreen.Start();
        }
        catch (Exception ex) { Log.Error("启动教室大屏服务失败", ex); }
        try
        {
            RemoteControl = new RemoteControlService();
            // v1.16：班级小站 —— 在线版由现有本地 HTTP 服务实时生成（GET /site），传旨走 POST /api/site/decree。
            RemoteControl.SiteHtmlProvider = () => ClassSite.BuildHtml(online: true);
            // v1.16 安全加固 H2：在线小站 / 小站传旨开关（默认关闭，存于 class-site-settings.json）；路由每次请求实时读取，设置里切换立即生效。
            RemoteControl.SiteOnlineEnabledProvider = () => ClassSite.Store.Current.OnlineSiteEnabled;
            RemoteControl.SiteDecreeEnabledProvider = () => ClassSite.Store.Current.SiteDecreeEnabled;
            RemoteControl.Messages.SetHistoryLimit(Settings.Current.RemoteMessageHistoryLimit);
            RemoteControl.Messages.MessageAdded += (_, m) =>
            {
                // v1.16 安全加固 H2：待审核 / 已忽略的小站传旨只进消息列表（持久化），不弹全屏、不响铃、不朗读；
                // 老师审核通过后由 ApprovePendingDecree 放进同一个全屏传旨队列（ShowNextRemoteAlert）。
                if (!RemoteMessageStore.ShouldRaiseDecreeAlert(m)) return;
                try
                {
                    RunOnUi(() =>
                    {
                        _remoteAlertQueue.Enqueue(m);
                        ShowNextRemoteAlert();
                    });
                }
                catch { /* ignore */ }
            };
            if (Settings.Current.RemoteControlEnabled)
            {
                RemoteControl.Start(Settings.Current.RemoteControlPort);
                if (Settings.Current.RemoteRelayEnabled)
                {
                    var relay = Settings.Current;
                    if (RelayUrls.IsValidRoom(relay.RemoteRelayRoom)
                        && !string.IsNullOrWhiteSpace(relay.RemoteRelaySecret))
                    {
                        RemoteControl.StartRelay(
                            RelayUrls.RoomAgentUrl(relay.RemoteRelayUrl, relay.RemoteRelayRoom),
                            relay.RemoteRelaySecret,
                            "secret",
                            relay.RemoteRelayAgentKey);
                    }
                    else if (!string.IsNullOrWhiteSpace(relay.RemoteRelayToken))
                    {
                        RemoteControl.StartRelay(relay.RemoteRelayUrl, relay.RemoteRelayToken, "token", relay.RemoteRelayAgentKey);
                    }
                }
            }
        }
        catch (Exception ex) { Log.Error("启动手机遥控服务失败", ex); }
        // v1.16：定时传旨 + 消息模板（独立于手机遥控开关；到点发送时若 RemoteControl 未启动会记录失败，不补发、不刷屏）。
        try
        {
            ScheduledDecrees = new ScheduledDecreeService(classNameProvider: () => Rosters.Active?.Name);
            ScheduledDecrees.Start();
        }
        catch (Exception ex) { Log.Error("启动定时传旨服务失败", ex); }
        try { Ai.TryAutoLoad(); }
        catch (Exception ex) { Log.Error("AI 自动加载失败", ex); }

        try
        {
            AutoUpdate = new AutoUpdateService();
            if (Environment.GetEnvironmentVariable("CLASSPILOT_NO_UPDATE_CHECK") != "1")
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(6));
                        var info = await AutoUpdate.CheckAsync();
                        if (info is null) return;
                        if (!AutoUpdateService.ShouldPrompt(info, Settings.Current, DateOnly.FromDateTime(DateTime.Now))) return;
                        Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            try { new UpdateWindow(info).ShowDialog(); }
                            catch (Exception ex) { Log.Error("显示更新窗口失败", ex); }
                        }));
                    }
                    catch (Exception ex)
                    {
                        Log.Warn($"自动更新检查失败：{ex.Message}");
                    }
                });
            }
        }
        catch (Exception ex) { Log.Error("初始化自动更新失败", ex); }

        Log.Info("ClassPilot已启动");
    }

    /// <summary>重启应用（恢复备份 / 应用需要重启的设置后使用）。</summary>
    public void RestartApplication()
    {
        try
        {
            Clock.Stop();
            if (!RestorePending)
            {
                Settings.Save();
                Rosters.Save();
                Timetable.Save();
            }
            // 先释放单实例互斥量：否则新进程可能在旧进程退出前抢跑，误判已有实例而把自己关掉。
            try { (Application.Current as ClassPilot.App)?.ReleaseSingleInstance(); } catch { /* ignore */ }
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe))
                Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("重启应用失败", ex);
        }
        Shutdown();
    }

    /// <summary>
    /// 重启应用。恢复备份后请用 <c>RestartApplication(saveBeforeRestart: false)</c>，
    /// 否则内存里的旧数据会在退出时覆盖刚恢复的备份文件。
    /// </summary>
    public void RestartApplication(bool saveBeforeRestart = true)
    {
        try
        {
            Clock.Stop();
            if (saveBeforeRestart && !RestorePending)
            {
                Settings.Save();
                Rosters.Save();
                Timetable.Save();
            }
            try { (Application.Current as ClassPilot.App)?.ReleaseSingleInstance(); } catch { /* ignore */ }
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe))
                Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("重启应用失败", ex);
        }
        Shutdown(saveBeforeRestart);
    }

    public void Shutdown(bool saveData = true)
    {
        try
        {
            TrayIcon?.Dispose();
            TrayIcon = null;
            NapReminder?.Dispose();
            NapReminder = null;
            // v1.16：先停定时传旨调度，再释放远端消息服务，避免发送时撞上已释放的 RemoteControl。
            ScheduledDecrees?.Dispose();
            ScheduledDecrees = null;
            RemoteControl?.Dispose();
            RemoteControl = null;
            // v1.16：释放班级小站（停止自动刷新计时器并取消数据变化订阅）
            ClassSite.Dispose();
            AutoUpdate?.Dispose();
            AutoUpdate = null;
            Celebrations?.Dispose();
            Celebrations = null;
            try { _celebrationWindow?.Close(); } catch { /* ignore */ }
            _celebrationWindow = null;
            BigScreen.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warn($"释放托盘图标失败：{ex.Message}");
        }

        try
        {
            Clock.Stop();
            if (saveData && !RestorePending)
            {
                Settings.Save();
                Rosters.Save();
                Timetable.Save();
            }
        }
        catch (Exception ex)
        {
            Log.Error("退出保存失败", ex);
        }

        foreach (var w in _windows.ToArray())
        {
            try { w.Close(); } catch { /* ignore */ }
        }
        _windows.Clear();
        // v1.15（S6）：保存与窗口关闭都完成后，再释放设置服务（停止防抖计时器，不再触发保存），放在关进程前最后一步。
        try { (Settings as SettingsService)?.Dispose(); }
        catch (Exception ex) { Log.Warn($"释放设置服务失败：{ex.Message}"); }
        Log.Info("ClassPilot已退出");
        Application.Current?.Shutdown();
    }

    // =========================================================================
    // 窗口管理
    // =========================================================================

    public T ShowWindow<T>(Func<T> factory) where T : Window
    {
        var existing = _windows.OfType<T>().FirstOrDefault(w => w.IsVisible);
        if (existing is not null)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return existing;
        }
        var window = factory();
        Register(window);
        window.Show();
        // 打开辅助窗口时聚焦一次（用户点击体验更好；宠物窗不经过这里）
        try { window.Activate(); } catch { /* ignore */ }
        return window;
    }

    private void Register(Window window)
    {
        _windows.Add(window);
        _shownAt[window] = DateTime.Now;
        window.Closed += (_, _) =>
        {
            _windows.Remove(window);
            _shownAt.Remove(window);
        };
    }

    public void CloseAuxiliaryWindows()
    {
        foreach (var w in _windows.Where(w => w is not ClassPilot.Views.PetWindow).ToArray())
        {
            try { w.Close(); } catch { /* ignore */ }
        }
    }

    // =========================================================================
    // 打开各窗口（UI 线程调用）
    // =========================================================================

    public SettingsWindow ShowSettings()
    {
        var w = ShowWindow(() => new SettingsWindow());
        w.ShowInTaskbar = true;
        return w;
    }

    public DashboardWindow ShowDashboard() => ShowWindow(() => new DashboardWindow());

    public RosterWindow ShowRosterManager() => ShowWindow(() => new RosterWindow());

    public TimetableWindow ShowTimetableEditor() => ShowWindow(() => new TimetableWindow());

    public PeriodSettingsWindow ShowPeriodSettings() => ShowWindow(() => new PeriodSettingsWindow());

    public RosterPickerFlyout ShowRosterPicker() => ShowWindow(() => new RosterPickerFlyout());

    public MenuFlyout ShowMenuFlyout() => ShowWindow(() => new MenuFlyout());

    // ---- 第二轮新增窗口 ----
    public GroupingWindow ShowGroupingWindow()
    {
        var w = ShowWindow(() => new GroupingWindow());
        w.ShowInTaskbar = true;
        return w;
    }

    public RingCalibrationWindow ShowRingCalibrationWindow()
    {
        var w = ShowWindow(() => new RingCalibrationWindow());
        w.ShowInTaskbar = true;
        return w;
    }

    // ---- v1.2.0 端侧 AI 窗口 ----
    public ChatWindow ShowChatWindow()
    {
        var w = ShowWindow(() => new ChatWindow());
        w.ShowInTaskbar = true;
        return w;
    }

    public AiCommandWindow ShowAiCommandWindow()
    {
        var w = ShowWindow(() => new AiCommandWindow());
        w.ShowInTaskbar = true;
        return w;
    }

    public DutyWindow ShowDutyWindow() => ShowWindow(() => new DutyWindow());

    /// <summary>v1.10.0：座位表窗口。</summary>
    public SeatChartWindow ShowSeatChartWindow()
    {
        var w = ShowWindow(() => new SeatChartWindow());
        w.ShowInTaskbar = true;
        return w;
    }

    public BigPickWindow ShowBigPickWindow()
    {
        var w = ShowWindow(() => new BigPickWindow());
        w.ShowInTaskbar = true;
        return w;
    }

    public GroupScoreWindow ShowGroupScoreWindow()
    {
        var w = ShowWindow(() => new GroupScoreWindow());
        w.ShowInTaskbar = true;
        return w;
    }

    public EndOfDayWindow ShowEndOfDayWindow() => ShowWindow(() => new EndOfDayWindow());

    /// <summary>v1.8.0：手机遥控管理窗口。</summary>
    public RemoteControlWindow ShowRemoteControlWindow() => ShowWindow(() => new RemoteControlWindow());
    public RemoteMessagesWindow ShowRemoteMessagesWindow() => ShowWindow(() => new RemoteMessagesWindow());
    /// <summary>v1.16：定时传旨 + 消息模板管理窗口。</summary>
    public ScheduledDecreeWindow ShowScheduledDecreeWindow() => ShowWindow(() => new ScheduledDecreeWindow());

    // ---- v1.16：教室大屏（仪表盘 Pro Max） ----
    /// <summary>手动进入教室大屏（已打开时聚焦/置顶）。可在菜单/托盘/IPC 等 UI 线程入口调用。</summary>
    public void ShowBigScreen() => BigScreen.ShowBigScreen();
    /// <summary>关闭教室大屏（不退出应用；时段内会记录“本轮已手动退出”，本轮不再自动弹出）。</summary>
    public void HideBigScreen() => BigScreen.HideBigScreen();
    /// <summary>切换教室大屏：已打开则关闭，未打开则手动进入（IPC --cmd bigscreen 使用）。</summary>
    public void ToggleBigScreen() => BigScreen.ToggleBigScreen();
    /// <summary>教室大屏当前是否打开。</summary>
    public bool IsBigScreenOpen => BigScreen.IsOpen;

    /// <summary>v1.13.0：收到学生/远端来信时按“传旨”规格全屏强提醒；多个提醒排队，不覆盖。</summary>
    private void ShowNextRemoteAlert()
    {
        if (_remoteAlertShowing || _remoteAlertQueue.Count == 0) return;
        _remoteAlertShowing = true;
        var msg = _remoteAlertQueue.Dequeue();
        try
        {
            Func<string?>? confirm = string.IsNullOrEmpty(msg.AttachmentId)
                ? null
                : () => SaveIncomingRemoteAttachment(msg);
            var window = new RemoteDecreeWindow(msg.Text, 15, msg.Sender, msg.AttachmentName, msg.AttachmentSize, confirm);
            window.Closed += (_, _) =>
            {
                _remoteAlertShowing = false;
                ShowNextRemoteAlert();
            };
            window.Show();
        }
        catch (Exception ex)
        {
            _remoteAlertShowing = false;
            Log.Warn("显示远端传旨提醒失败：" + ex.Message);
        }
    }

    private string? SaveIncomingRemoteAttachment(RemoteMessage msg)
    {
        var store = RemoteControl?.Messages;
        if (store is null) return null;
        var name = string.IsNullOrWhiteSpace(msg.AttachmentName) ? "attachment.bin" : Path.GetFileName(msg.AttachmentName);
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        if (name.Length == 0) name = "attachment.bin";
        var dlg = new SaveFileDialog
        {
            Title = "确认接收文件 - ClassPilot",
            FileName = name,
            Filter = "所有文件|*.*",
            OverwritePrompt = true
        };
        if (dlg.ShowDialog() != true) return null;
        try
        {
            if (!store.TryCopyAttachmentTo(msg.AttachmentId, dlg.FileName))
            {
                MessageBox.Show("接收失败：附件可能已被清理或不存在。", "确认接收文件", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }
            return dlg.FileName;
        }
        catch (Exception ex)
        {
            MessageBox.Show("接收失败：" + ex.Message, "确认接收文件", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    // =========================================================================
    // v1.16 安全加固 H2：小站待审核传旨（老师审核）
    // =========================================================================

    /// <summary>
    /// 审核通过一条待审核的小站传旨：清除待审核标记（落盘、之后长期保留），并把它放进现有全屏传旨队列（ShowNextRemoteAlert）。
    /// 发件人（Sender=登录会话显示名）与收件人（正文首行“致：…”、Recipients）原样显示。消息不存在/已处理返回 false。
    /// </summary>
    public bool ApprovePendingDecree(long messageId)
    {
        var store = RemoteControl?.Messages;
        if (store is null) return false;
        var msg = store.ApprovePendingReview(messageId);
        if (msg is null) return false;
        try
        {
            RunOnUi(() =>
            {
                _remoteAlertQueue.Enqueue(msg);
                ShowNextRemoteAlert();
            });
            return true;
        }
        catch (Exception ex)
        {
            // 审核状态已落盘：全屏显示失败不回滚审核，只记日志。
            Log.Warn("审核通过小站传旨后显示全屏提醒失败：" + ex.Message);
            return true;
        }
    }

    /// <summary>忽略一条待审核的小站传旨：标记已忽略（列表显示“已忽略”），不弹全屏、不响铃、不朗读。</summary>
    public bool IgnorePendingDecree(long messageId)
    {
        try { return RemoteControl?.Messages.IgnorePendingReview(messageId) ?? false; }
        catch (Exception ex) { Log.Warn("忽略小站传旨失败：" + ex.Message); return false; }
    }
    /// <summary>v1.9.5：自愿捐赠页（不主动弹窗）。</summary>
    public DonateWindow ShowDonateWindow() => ShowWindow(() => new DonateWindow());

    /// <summary>v1.16：学期奖状与徽章窗口（设置 → 生日与纪念日 入口）。</summary>
    public SemesterAwardWindow ShowSemesterAwardWindow()
    {
        var w = ShowWindow(() => new SemesterAwardWindow());
        w.ShowInTaskbar = true;
        return w;
    }

    /// <summary>v1.7.0：临时修改当天时间表（提前放学 / 缩短课时）。</summary>
    public DayPeriodsWindow ShowDayPeriodsWindow() => ShowWindow(() => new DayPeriodsWindow());

    public AiModelDialog ShowAiModelManager()
    {
        var w = ShowWindow(() => new AiModelDialog());
        w.ShowInTaskbar = true;
        return w;
    }

    public TimerDialog ShowTimerDialog(TimerKind kind)
    {
        var existing = _windows.OfType<TimerDialog>().FirstOrDefault(w => w.IsVisible);
        if (existing is not null)
        {
            existing.InitialKind = kind;
            existing.Activate();
            return existing;
        }
        var dialog = new TimerDialog { InitialKind = kind };
        Register(dialog);
        dialog.Show();
        return dialog;
    }

    public RosterImportWindow ShowRosterImport(string? filePath = null)
    {
        var w = ShowWindow(() => new RosterImportWindow());
        if (!string.IsNullOrWhiteSpace(filePath)) w.InitialFilePath = filePath;
        return w;
    }

    public TimetableImportWindow ShowTimetableImport(string? filePath = null)
    {
        var w = ShowWindow(() => new TimetableImportWindow());
        if (!string.IsNullOrWhiteSpace(filePath)) w.InitialFilePath = filePath;
        return w;
    }

    public ManualRosterDialog ShowManualRosterDialog() => ShowWindow(() => new ManualRosterDialog());

    // =========================================================================
    // 预览（设置窗口/QA 使用）
    // =========================================================================

    public void PreviewClassStartNotice()
    {
        var snapshot = Clock.Current;
        var target = snapshot.Next ?? snapshot.Current;
        Notices.ShowClassStart(new ClassTransitionEventArgs
        {
            Kind = ClassTransitionKind.ClassStarted,
            Time = DateTime.Now,
            Current = target,
            Next = target,
            Snapshot = snapshot
        });
    }

    public void PreviewClassEndNotice()
    {
        var snapshot = Clock.Current;
        Notices.ShowClassEnd(new ClassTransitionEventArgs
        {
            Kind = ClassTransitionKind.ClassEnded,
            Time = DateTime.Now,
            Current = snapshot.Current,
            Next = snapshot.Next,
            Snapshot = snapshot
        });
    }

    public void PreviewTimerTimeout() => Notices.ShowTimerTimeout();

    // =========================================================================
    // v1.16：午间生日庆祝
    // =========================================================================

    private BirthdayCelebrationWindow? _celebrationWindow;

    /// <summary>显示午间生日庆祝窗口（由 BirthdayCelebrationService 到点调用）。置顶、不抢焦点、Esc/点击/自动关闭。</summary>
    private void ShowBirthdayCelebration(IReadOnlyList<BirthdayPerson> people, int durationSeconds)
    {
        try
        {
            if (_celebrationWindow is { IsVisible: true }) return;
            var sound = false;
            try { sound = Settings.Current.BirthdayCelebrationSoundEnabled; } catch { /* 默认静音 */ }
            var window = new BirthdayCelebrationWindow(people, durationSeconds, sound);
            _celebrationWindow = window;
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_celebrationWindow, window)) _celebrationWindow = null;
            };
            window.Show();
        }
        catch (Exception ex)
        {
            Log.Error("显示午间生日庆祝窗口失败", ex);
        }
    }

    /// <summary>设置页“预览午间庆祝效果”：用今天真实的寿星；今天没有寿星时用示例名字预览。不影响当天“一天一次”的调度。</summary>
    public void PreviewBirthdayCelebration()
    {
        IReadOnlyList<BirthdayPerson> people;
        try { people = Community.GetTodayBirthdayPeople(); }
        catch { people = Array.Empty<BirthdayPerson>(); }
        if (people.Count == 0)
        {
            people = new[]
            {
                new BirthdayPerson { Name = "示例同学", IsTeacher = false, Role = "学生", Detail = "示例预览" }
            };
        }
        ShowBirthdayCelebration(people, 15);
    }

    // =========================================================================
    // v1.16：值日检查清单（放学后自动弹出，每天一次；零点自动隐藏）
    // =========================================================================

    /// <summary>打开今日值日清单窗口（值日窗口 / 设置区 / 自动弹出共用）。已在显示时激活现有窗口。</summary>
    public DutyChecklistWindow ShowDutyChecklistWindow()
    {
        var w = ShowWindow(() => new DutyChecklistWindow());
        w.ShowInTaskbar = true;
        return w;
    }

    private void OnDutyChecklistTick(object? sender, ScheduleSnapshot snapshot)
    {
        try
        {
            if (!IsInitialized || snapshot.Phase != SchedulePhase.AfterSchool) return;
            TryBeginDutyChecklistAutoShow();
        }
        catch (Exception ex) { Log.Error("值日清单自动弹出判定失败", ex); }
    }

    /// <summary>
    /// 放学后自动弹出今日值日清单：仅当 ClassClock 处于 AfterSchool（放学后至零点；应用在放学后才启动也会处于该阶段）时，
    /// 由 DutyService 判定当天尚未自动弹过且有有效值日安排，然后弹出；每日最多自动弹一次，用户手动关闭后不再反复弹。
    /// 返回是否本次弹出了窗口。
    /// </summary>
    public bool TryBeginDutyChecklistAutoShow()
    {
        try
        {
            if (!IsInitialized) return false;
            if (Clock.Current.Phase != SchedulePhase.AfterSchool) return false;
            var today = DateOnly.FromDateTime(DateTime.Now);
            if (!Duty.TryBeginChecklistAutoShow(today)) return false;
            ShowDutyChecklistWindow();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("自动弹出值日清单失败", ex);
            return false;
        }
    }

    // =========================================================================
    // 线程辅助
    // =========================================================================

    public static void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            action();
        else
            dispatcher.BeginInvoke(action, DispatcherPriority.Normal);
    }
}
