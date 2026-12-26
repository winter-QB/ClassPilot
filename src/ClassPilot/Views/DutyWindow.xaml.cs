using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Duty;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;
using ClassPilot.Core.Settings;

namespace ClassPilot.Views;

/// <summary>
/// v1.4.0 值日与轮值窗口（4 页签）：
/// ① 本周安排 ② 岗位与分组 ③ 班委/课代表 ④ 历史与打卡。
/// 首次使用（Duty.NeedsFirstTimeSetup）时会强制弹出 <see cref="DutySetupWizard"/>，
/// 必填开学第一周且不可跳过；关闭向导视为未完成，下次打开继续强制引导。
/// v1.4 按用户要求不做打印/CSV，只提供复制文本。
/// </summary>
public partial class DutyWindow : Window
{
    private DutyConfig _draft = new();
    private bool _saving;
    private bool _subscribed;
    private bool _wizardRunning;
    // v1.16：换组面板（临时换组 / 永久轮换）
    private bool _swapPanelOpen;
    private string _swapGroupId = "";
    // v1.16：缺值日 / 替值记录表单状态
    private string _editingSubstitutionId = "";
    private DateOnly _recDate = Today;
    private string _recAbsentId = "";
    private string _recSubstituteId = "";
    private string _recNote = "";
    private HashSet<string>? _recTaskIds; // null = 默认勾选全部岗位

    private static DutyService Duty => (DutyService)AppServices.Current.Duty;
    private static ISettingsService SettingsSvc => AppServices.Current.Settings;
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
    private static DateOnly CurrentMonday => DutyPresetFactory.MondayOf(Today);
    private static DateOnly NextMonday => CurrentMonday.AddDays(7);

    public DutyWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    // =========================================================================
    // 生命周期
    // =========================================================================

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppServices.IsInitialized) return;
        Subscribe();
        if (Duty.NeedsFirstTimeSetup)
        {
            // 强制首次配置：窗口显示后再弹向导，避免模态在 Loaded 里阻塞
            Dispatcher.BeginInvoke(new Action(ForceFirstTimeSetup));
            return;
        }
        ReloadDraft();
        BuildAll();
    }

    private void ForceFirstTimeSetup()
    {
        var ok = ShowWizardDialog();
        Log.Info(ok ? "值日与轮值首次配置向导已完成" : "值日与轮值首次配置向导被取消（下次继续强制引导）");
        if (!ok)
        {
            Close();
            return;
        }
        ReloadDraft();
        BuildAll();
    }

    private bool ShowWizardDialog()
    {
        if (_wizardRunning || !AppServices.IsInitialized) return false;
        _wizardRunning = true;
        try
        {
            var wizard = new DutySetupWizard { Owner = this };
            return wizard.ShowDialog() == true;
        }
        catch (Exception ex)
        {
            Log.Error("打开值日配置向导失败", ex);
            Info("打开配置向导失败：" + ex.Message, MessageBoxImage.Warning);
            return false;
        }
        finally
        {
            _wizardRunning = false;
        }
    }

    private void Subscribe()
    {
        if (_subscribed) return;
        _subscribed = true;
        try { Duty.Changed += OnDutyChanged; } catch (Exception ex) { Log.Error("订阅值日变更失败", ex); }
        try { AppServices.Current.Rosters.Changed += OnRostersChanged; } catch (Exception ex) { Log.Error("订阅花名册变更失败", ex); }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (!_subscribed) return;
        _subscribed = false;
        try { Duty.Changed -= OnDutyChanged; } catch { /* ignore */ }
        try { AppServices.Current.Rosters.Changed -= OnRostersChanged; } catch { /* ignore */ }
    }

    private void OnDutyChanged(object? sender, EventArgs e) => RunOnUi(() =>
    {
        if (_saving) return;
        ReloadDraft();
        BuildAll();
    });

    private void OnRostersChanged(object? sender, EventArgs e) => RunOnUi(() =>
    {
        if (_saving) return;
        BuildAll();
    });

    private static void RunOnUi(Action action)
    {
        try { AppServices.RunOnUi(action); } catch (Exception ex) { Log.Error("值日窗口刷新失败", ex); }
    }

    private void ReloadDraft()
    {
        try
        {
            _draft = Duty.Config.Clone();
            // 兜底：保证 Order 覆盖所有组
            foreach (var group in _draft.Groups)
                if (!_draft.Order.Contains(group.Id)) _draft.Order.Add(group.Id);
        }
        catch (Exception ex)
        {
            Log.Error("读取值日配置失败", ex);
            _draft = new DutyConfig();
        }
    }

    private void SaveDraft()
    {
        if (!AppServices.IsInitialized) return;
        try
        {
            _saving = true;
            Duty.Save(_draft.Clone());
        }
        catch (Exception ex)
        {
            Log.Error("保存值日配置失败", ex);
            Info("保存值日配置失败：" + ex.Message, MessageBoxImage.Warning);
        }
        finally
        {
            _saving = false;
        }
        UpdateHeader();
    }

    private void BuildAll()
    {
        UpdateHeader();
        RebuildWeekTab();
        RebuildSetupTab();
        RebuildRolesTab();
        RebuildHistoryTab();
        RebuildRecordsTab();
    }

    private void UpdateHeader()
    {
        try
        {
            var mode = _draft.Mode == DutyMode.Weekly ? "值周制" : "值日制";
            var firstWeek = SettingsSvc.Current.SemesterFirstWeekMonday?.ToString("yyyy-MM-dd") ?? "未设置";
            var week = "—";
            try
            {
                var parity = AppServices.Current.WeekParity;
                var number = parity.GetWeekNumber(Today);
                week = number > 0 ? $"第 {number} 周" : number == 0 ? "开学前" : "未设置锚点";
            }
            catch { /* 仅展示 */ }
            HeaderSubText.Text = $"{mode} · 本周：{week} · 开学第一周：{firstWeek}" +
                                 (Duty.NeedsFirstTimeSetup ? " · ⚠ 首次配置未完成" : "");
        }
        catch (Exception ex)
        {
            HeaderSubText.Text = "";
            Log.Error("刷新值日窗口标题失败", ex);
        }
    }

    // =========================================================================
    // ① 本周安排
    // =========================================================================

    private void RebuildWeekTab()
    {
        var viewState = CaptureView(WeekScroll);
        WeekHost.Children.Clear();
        try
        {
            var view = Duty.GetSchedule(Today);
            var isDaily = _draft.Mode == DutyMode.Daily;
            var weekRange = $"{CurrentMonday:MM-dd} ~ {CurrentMonday.AddDays(6):MM-dd}";
            var statusStack = new StackPanel();
            statusStack.Children.Add(new DockPanel
            {
                LastChildFill = true,
                Children =
                {
                    new StackPanel
                    {
                        Children =
                        {
                            Text(isDaily ? "今日安排" : "本周安排", "DutyCardTitle"),
                            Text(view.IsPaused ? (isDaily ? "今日暂停" : "本周暂停") : (string.IsNullOrWhiteSpace(view.GroupName) ? "未配置" : view.GroupName!),
                                big: true),
                            Hint($"{(_draft.Mode == DutyMode.Weekly ? "值周制 · 每周换组" : "值日制 · 每天换组")} · " +
                                 $"{(isDaily ? $"今天 {Today:MM-dd}" : $"本周 {weekRange}")} · 今日任务 {view.Tasks.Count} 项" +
                                 (view.IsPaused ? (isDaily ? " · 今天已暂停，明天自动继续轮换" : " · 本周已暂停，下周自动继续轮换") : ""))
                        }
                    },
                    BuildWeekActions()
                }
            });
            // 点“换组…”后展开：两个明确按钮（临时换组 / 永久轮换）+ 取消 + 简短说明。
            var swapPanel = BuildSwapPanel(view);
            if (swapPanel is not null) statusStack.Children.Add(swapPanel);
            var statusCard = Card(statusStack);
            WeekHost.Children.Add(statusCard);

            // 今日任务表
            var tasksCard = Card(Text("今日任务", "DutyCardTitle"));
            if (view.Tasks.Count == 0)
            {
                ((StackPanel)tasksCard.Child).Children.Add(Hint("还没有可显示的岗位安排。请先在「岗位与分组」页配置岗位和分组，或重新运行配置向导。"));
                var go = Btn("打开配置向导", () => ShowWizardDialog(), primary: true);
                go.Margin = new Thickness(0, 10, 0, 0);
                go.HorizontalAlignment = HorizontalAlignment.Left;
                ((StackPanel)tasksCard.Child).Children.Add(go);
            }
            else
            {
                var table = new StackPanel();
                var header = NewGrid();
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
                AddCell(header, "岗位", 0, bold: true, secondary: true);
                AddCell(header, "成员", 1, bold: true, secondary: true);
                AddCell(header, "说明", 2, bold: true, secondary: true);
                table.Children.Add(header);
                foreach (var task in view.Tasks.OrderByDescending(t => t.IsTopTask))
                {
                    var row = NewGrid();
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
                    AddCell(row, (task.IsTopTask ? "★ " : "") + task.TaskName, 0);
                    AddCell(row, task.MembersText, 1);
                    AddCell(row, task.Category + (task.IsTopTask ? " · 置顶" : ""), 2, secondary: true);
                    table.Children.Add(row);
                }
                ((StackPanel)tasksCard.Child).Children.Add(table);
            }
            WeekHost.Children.Add(tasksCard);

            // 预告：值周看下周同一组，值日看明天
            var previewCard = Card(Text(isDaily ? "明日预告" : "下周预告", "DutyCardTitle"));
            var nextText = Hint("暂无下周轮换信息（需要先配置分组/岗位，且值周服务实现轮换预览）。");
            try
            {
                var preview = Duty.GetRotationPreview(Today, 2);
                if (isDaily)
                {
                    var tomorrow = preview?.Skip(1).FirstOrDefault();
                    if (tomorrow is not null)
                    {
                        nextText = Text(tomorrow.Paused
                            ? "明天：暂停值日"
                            : $"明天：{(string.IsNullOrWhiteSpace(tomorrow.GroupName) ? "未配置" : tomorrow.GroupName)}" +
                              (string.IsNullOrWhiteSpace(tomorrow.Note) ? "" : $"（{tomorrow.Note}）"), medium: true);
                    }
                }
                else
                {
                    var next = preview?.FirstOrDefault(w => w.WeekMonday == NextMonday);
                    if (next is not null)
                    {
                        nextText = Text(next.Paused
                            ? "下周：暂停值日 / 值周"
                            : $"下周：{(string.IsNullOrWhiteSpace(next.GroupName) ? "未配置" : next.GroupName)}" +
                              (string.IsNullOrWhiteSpace(next.Note) ? "" : $"（{next.Note}）"), medium: true);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("读取下周轮换预览失败", ex);
            }
            ((StackPanel)previewCard.Child).Children.Add(nextText);
            WeekHost.Children.Add(previewCard);
        }
        catch (Exception ex)
        {
            Log.Error("构建本周安排页失败", ex);
            WeekHost.Children.Add(Card(Hint("读取本周安排失败：" + ex.Message)));
        }
        RestoreView(WeekScroll, viewState);
    }

    private FrameworkElement BuildWeekActions()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        var isDaily = _draft.Mode == DutyMode.Daily;
        // 值日模式：覆盖/暂停以“今天”为键；值周模式：以“本周周一”为键
        DateOnly OverrideKey() => _draft.Mode == DutyMode.Daily ? Today : CurrentMonday;

        // v1.16：先选组，再点“换组…”展开两个明确操作：临时换组 / 永久轮换（下一次从这一组开始轮），可取消。
        var groupBox = new ComboBox { Width = 132, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (var group in _draft.Groups) groupBox.Items.Add(group.Name);
        var selectedIndex = _draft.Groups.FindIndex(g => string.Equals(g.Id, _swapGroupId, StringComparison.Ordinal));
        if (selectedIndex < 0) selectedIndex = 0;
        if (_draft.Groups.Count > 0)
        {
            _swapGroupId = _draft.Groups[selectedIndex].Id;
            groupBox.SelectedIndex = selectedIndex;
        }
        groupBox.SelectionChanged += (_, _) =>
        {
            if (groupBox.SelectedIndex < 0 || groupBox.SelectedIndex >= _draft.Groups.Count) return;
            _swapGroupId = _draft.Groups[groupBox.SelectedIndex].Id;
            if (!_swapPanelOpen) return;
            Dispatcher.BeginInvoke(new Action(() => { if (_swapPanelOpen) RebuildWeekTab(); }), DispatcherPriority.Background);
        };
        panel.Children.Add(groupBox);

        panel.Children.Add(Btn("换组…", () =>
        {
            if (_draft.Groups.Count == 0)
            {
                Info("还没有配置分组，请先在「岗位与分组」页添加分组。", MessageBoxImage.Warning);
                return;
            }
            _swapPanelOpen = !_swapPanelOpen;
            RebuildWeekTab();
        }));

        panel.Children.Add(Btn(isDaily ? "暂停今日" : "暂停本周", () =>
        {
            Duty.SetWeekOverride(OverrideKey(), null, true, isDaily ? "手动暂停（当天）" : "手动暂停");
            ReloadDraft();
            BuildAll();
        }));
        panel.Children.Add(Btn("恢复自动", () =>
        {
            Duty.SetWeekOverride(OverrideKey(), null, false, null);
            ReloadDraft();
            BuildAll();
        }));

        if (_draft.AwardPointsOnCheckIn)
        {
            panel.Children.Add(Btn("值日完成打卡", () =>
            {
                var confirm = MessageBox.Show("确定今天值日/值周已完成并打卡吗？\n\n若已在设置中开启“打卡加分”，会给参与学生加课堂积分。",
                    "值日打卡", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
                if (confirm != MessageBoxResult.Yes) return;
                try
                {
                    Duty.CheckIn(Today);
                    ReloadDraft();
                    BuildAll();
                    Info("已记录今天的值日打卡。");
                }
                catch (Exception ex)
                {
                    Log.Error("值日打卡失败", ex);
                    Info("值日打卡失败：" + ex.Message, MessageBoxImage.Warning);
                }
            }, primary: true));
        }
        else
        {
            var tip = Hint("打卡加分未开启");
            tip.VerticalAlignment = VerticalAlignment.Center;
            tip.Margin = new Thickness(6, 0, 0, 0);
            panel.Children.Add(tip);
        }

        // 今日已有打卡记录 → 提供撤销入口（加过积分的扣回，未加积分的只删记录）
        var todayCheckIn = _draft.CheckIns.FirstOrDefault(c => c.Date == Today);
        if (todayCheckIn is not null)
        {
            panel.Children.Add(Btn("撤销今日打卡", () =>
            {
                var effect = todayCheckIn.Points > 0
                    ? $"并扣回已加的 {todayCheckIn.Points} 分课堂积分"
                    : "（该次打卡未加积分，只删除记录）";
                var confirm = MessageBox.Show(
                    $"确定撤销今天的值日/值周打卡吗？\n\n将删除 {Today:yyyy-MM-dd} 的打卡记录，{effect}。",
                    "撤销今日打卡", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
                if (confirm != MessageBoxResult.Yes) return;
                var ok = Duty.UndoCheckIn(Today);
                ReloadDraft();
                BuildAll();
                Info(ok ? "已撤销今天的打卡" + (todayCheckIn.Points > 0 ? "，并已扣回对应积分。" : "。") : "今天没有可撤销的打卡记录。");
            }));
        }
        return panel;
    }

    /// <summary>v1.16 换组展开面板：仅本次/本周（临时换组，原基准不变）或永久把基准改为从所选组开始。返回 null 表示未展开。</summary>
    private FrameworkElement? BuildSwapPanel(DutyScheduleView view)
    {
        if (!_swapPanelOpen || _draft.Groups.Count == 0) return null;
        var isDaily = _draft.Mode == DutyMode.Daily;
        var group = _draft.Groups.FirstOrDefault(g => string.Equals(g.Id, _swapGroupId, StringComparison.Ordinal)) ?? _draft.Groups[0];
        var order = _draft.Order.Where(id => _draft.Groups.Any(g => g.Id == id)).Distinct(StringComparer.Ordinal).ToList();
        foreach (var g in _draft.Groups) if (!order.Contains(g.Id)) order.Add(g.Id);
        var idx = order.IndexOf(group.Id);
        var nextId = order.Count > 0 && idx >= 0 ? order[(idx + 1) % order.Count] : group.Id;
        var nextName = _draft.Groups.FirstOrDefault(g => string.Equals(g.Id, nextId, StringComparison.Ordinal))?.Name ?? "下一组";
        var cycleText = isDaily ? "今天" : "本周";
        var nextCycleText = isDaily ? "明天" : "下一周";
        const string permLabel = "永久轮换（下一次从这一组开始轮）";

        var border = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0xEE, 0xF4, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD2, 0xE2, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 12, 0, 0)
        };
        var stack = new StackPanel();
        stack.Children.Add(Text($"要把{cycleText}的值日组换成「{group.Name}」吗？", medium: true));
        stack.Children.Add(Hint($"当前{cycleText}：{(view.IsPaused ? "已暂停" : string.IsNullOrWhiteSpace(view.GroupName) ? "未配置" : view.GroupName)}。"));
        stack.Children.Add(Hint("• 临时换组：只改" + cycleText + "显示「" + group.Name + "」，原来的轮换基准不变（" + nextCycleText + "仍按原基准轮换）。可在「历史与打卡」页撤销。"));
        stack.Children.Add(Hint("• " + permLabel + "：把" + cycleText + "设为「" + group.Name + "」并永久作为新的轮换基准，" + nextCycleText + "起从「" + nextName + "」继续轮换" +
                                (isDaily ? "，之后每天顺延下一组。" : "，再下一周继续下一组。") + "若所选组不是当前值日组，本周期也会改为所选组。"));
        var baseText = DescribePermanentBase();
        if (baseText.Length > 0) stack.Children.Add(Hint("当前" + baseText));

        var buttons = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        var tempButton = Btn("临时换组", () =>
        {
            Duty.SetWeekOverride(isDaily ? Today : CurrentMonday, group.Id, false, isDaily ? "临时换组（当天）" : "临时换组");
            _swapPanelOpen = false;
            ReloadDraft();
            BuildAll();
            Info($"已临时换组：{(isDaily ? "今天" : "本周")}由「{group.Name}」值日/值周；后继轮换仍按原基准（不影响下周/明天）。");
        });
        var permButton = Btn(permLabel, () =>
        {
            var confirm = MessageBox.Show(
                $"确定永久轮换吗？\n\n将把{(isDaily ? "今天" : "本周")}设为「{group.Name}」，并永久以它为新的轮换基准：\n" +
                $"{(isDaily ? "明天" : "下一周")}从「{nextName}」开始，之后按轮换顺序继续。\n" +
                "之前的历史打卡、清单勾选、覆盖记录不受影响；本次周期已有的临时换组会被新基准取代。",
                "永久轮换", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes) return;
            Duty.SetPermanentRotation(isDaily ? Today : CurrentMonday, group.Id);
            _swapPanelOpen = false;
            ReloadDraft();
            BuildAll();
            Info($"已永久轮换：{(isDaily ? "今天" : "本周")}为「{group.Name}」，{(isDaily ? "明天" : "下一周")}起从「{nextName}」继续轮换。");
        }, primary: true);
        var cancelButton = Btn("取消", () =>
        {
            _swapPanelOpen = false;
            RebuildWeekTab();
        });
        buttons.Children.Add(tempButton);
        buttons.Children.Add(permButton);
        buttons.Children.Add(cancelButton);
        stack.Children.Add(buttons);
        border.Child = stack;
        return border;
    }

    /// <summary>当前永久轮换基准的说明文字（未设置返回空串）。</summary>
    private string DescribePermanentBase()
    {
        if (_draft.RotationBaseMonday is not { } baseDay || string.IsNullOrWhiteSpace(_draft.RotationBaseGroupId)) return "";
        var name = _draft.Groups.FirstOrDefault(g => string.Equals(g.Id, _draft.RotationBaseGroupId, StringComparison.Ordinal))?.Name ?? _draft.RotationBaseGroupId;
        return _draft.Mode == DutyMode.Weekly
            ? $"永久轮换基准：自 {baseDay:yyyy-MM-dd} 那周起从「{name}」开始轮换（替代开学第一周基准）。"
            : $"永久轮换基准：自 {baseDay:yyyy-MM-dd} 起从「{name}」开始轮换（替代开学第一周基准）。";
    }

    private void OnOpenChecklistClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (AppServices.IsInitialized) AppServices.Current.ShowDutyChecklistWindow();
        }
        catch (Exception ex)
        {
            Log.Error("打开今日值日清单失败", ex);
            Info("打开今日值日清单失败：" + ex.Message, MessageBoxImage.Warning);
        }
    }

    private void OnCopyWeekTextClick(object sender, RoutedEventArgs e) => Guard("复制本周文本", () =>
    {
        var text = Duty.BuildCopyText(Today);
        Clipboard.SetText(text);
        Info("已复制本周值日/值周安排到剪贴板，可以直接发班级群。");
    });

    private void OnOpenWizardClick(object sender, RoutedEventArgs e)
    {
        if (!ShowWizardDialog()) return;
        ReloadDraft();
        BuildAll();
    }

    // =========================================================================
    // ② 岗位与分组
    // =========================================================================

    private void RebuildSetupTab()
    {
        var viewState = CaptureView(SetupScroll);
        SetupHost.Children.Clear();
        SetupHost.Children.Add(BuildTasksCard());
        SetupHost.Children.Add(BuildGroupsCard());
        RestoreView(SetupScroll, viewState);
    }

    private FrameworkElement BuildTasksCard()
    {
        var card = Card(Text("岗位库（任务）", "DutyCardTitle"));
        var stack = (StackPanel)card.Child;
        stack.Children.Add(Hint("岗位完全自定义：名称、分类、每组需要几人（0=停用）。一个岗位可以安排多人（如力气活分给两名同学）。"));

        var add = Btn("+ 添加岗位", () =>
        {
            _draft.Tasks.Add(new DutyTask
            {
                Id = "t" + Guid.NewGuid().ToString("N")[..8],
                Name = "新岗位",
                Category = "卫生",
                RequiredCount = 1,
                Sort = _draft.Tasks.Count
            });
            SaveDraft();
            RebuildSetupTab();
        });
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new Thickness(0, 8, 0, 8);
        stack.Children.Add(add);

        foreach (var task in _draft.Tasks.OrderBy(t => t.Sort).ToList())
        {
            var row = NewGrid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameBox = Input(task.Name, 130);
            nameBox.Tag = $"task-name:{task.Id}";
            nameBox.LostFocus += (_, _) => CommitTask(task, nameBox, null, null, null);
            nameBox.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { CommitTask(task, nameBox, null, null, null); e.Handled = true; } };
            Grid.SetColumn(nameBox, 0);
            row.Children.Add(nameBox);

            var categoryBox = new ComboBox { Width = 88, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            categoryBox.Tag = $"task-cat:{task.Id}";
            foreach (var category in new[] { "卫生", "值周", "班委", "课代表", "其他" }) categoryBox.Items.Add(category);
            categoryBox.SelectedItem = string.IsNullOrWhiteSpace(task.Category) ? "其他" : task.Category;
            categoryBox.SelectionChanged += (_, _) => CommitTask(task, null, categoryBox, null, null);
            Grid.SetColumn(categoryBox, 1);
            row.Children.Add(categoryBox);

            var countBox = Input(task.RequiredCount.ToString(), 44);
            countBox.Tag = $"task-count:{task.Id}";
            countBox.ToolTip = "每组需要几人；0 = 停用";
            countBox.LostFocus += (_, _) => CommitTask(task, null, null, countBox, null);
            countBox.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { CommitTask(task, null, null, countBox, null); e.Handled = true; } };
            Grid.SetColumn(countBox, 2);
            row.Children.Add(countBox);

            var noteBox = Input(task.Note, 160);
            noteBox.Tag = $"task-note:{task.Id}";
            noteBox.Margin = new Thickness(8, 0, 8, 0);
            noteBox.ToolTip = "说明（可留空）";
            noteBox.LostFocus += (_, _) => CommitTask(task, null, null, null, noteBox);
            noteBox.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { CommitTask(task, null, null, null, noteBox); e.Handled = true; } };
            Grid.SetColumn(noteBox, 3);
            row.Children.Add(noteBox);

            var ops = new StackPanel { Orientation = Orientation.Horizontal };
            ops.Children.Add(SmallBtn("↑", () => MoveTask(task, -1)));
            ops.Children.Add(SmallBtn("↓", () => MoveTask(task, 1)));
            ops.Children.Add(SmallBtn("删除", () => DeleteTask(task)));
            Grid.SetColumn(ops, 4);
            row.Children.Add(ops);
            row.Margin = new Thickness(0, 3, 0, 3);
            stack.Children.Add(row);
        }

        if (_draft.Tasks.Count == 0)
            stack.Children.Add(Hint("还没有岗位。点“+ 添加岗位”或重新运行配置向导选择预设包。"));
        return card;
    }

    private void CommitTask(DutyTask task, TextBox? nameBox, ComboBox? categoryBox, TextBox? countBox, TextBox? noteBox)
    {
        if (nameBox is not null) task.Name = nameBox.Text.Trim();
        if (categoryBox is not null && categoryBox.SelectedItem is string category) task.Category = category;
        if (countBox is not null)
        {
            task.RequiredCount = int.TryParse(countBox.Text.Trim(), out var n) ? Math.Clamp(n, 0, 9) : task.RequiredCount;
            countBox.Text = task.RequiredCount.ToString();
        }
        if (noteBox is not null) task.Note = noteBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(task.Name)) task.Name = "未命名岗位";
        SaveDraft();
    }

    private void MoveTask(DutyTask task, int delta)
    {
        var ordered = _draft.Tasks.OrderBy(t => t.Sort).ToList();
        var index = ordered.IndexOf(task);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= ordered.Count) return;
        (ordered[index], ordered[target]) = (ordered[target], ordered[index]);
        for (var i = 0; i < ordered.Count; i++) ordered[i].Sort = i;
        SaveDraft();
        RebuildSetupTab();
    }

    private void DeleteTask(DutyTask task)
    {
        var confirm = MessageBox.Show($"确定删除岗位“{task.Name}”吗？组内相关分配也会被清除。", "删除岗位",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;
        _draft.Tasks.Remove(task);
        foreach (var group in _draft.Groups)
            group.Assignments.RemoveAll(a => a.TaskId == task.Id);
        RebuildSort();
        SaveDraft();
        RebuildSetupTab();
    }

    private void RebuildSort()
    {
        var ordered = _draft.Tasks.OrderBy(t => t.Sort).ToList();
        for (var i = 0; i < ordered.Count; i++) ordered[i].Sort = i;
    }

    private FrameworkElement BuildGroupsCard()
    {
        var card = Card(Text("轮值分组与组内任务", "DutyCardTitle"));
        var stack = (StackPanel)card.Child;
        stack.Children.Add(Hint("把同学分成若干组，每组人数可不同；组内每个岗位的成员固定。适合“值周制（每周换组）”和“值日制（每天换组）”。"));

        // 分配模式
        var modePanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 8) };
        var fixedRadio = new RadioButton
        {
            Content = "每组各自固定",
            GroupName = "DutyAssignModeWindow",
            IsChecked = _draft.AssignmentMode == DutyAssignmentMode.FixedPerGroup,
            FontFamily = FindResource("Font.Regular") as FontFamily,
            FontSize = 13,
            Foreground = FindResource("Brush.TextPrimary") as Brush ?? Brushes.Black,
            Margin = new Thickness(0, 0, 18, 0),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        var autoRadio = new RadioButton
        {
            Content = "所有组共用自动分配",
            GroupName = "DutyAssignModeWindow",
            IsChecked = _draft.AssignmentMode == DutyAssignmentMode.AutoByOrder,
            FontFamily = FindResource("Font.Regular") as FontFamily,
            FontSize = 13,
            Foreground = FindResource("Brush.TextPrimary") as Brush ?? Brushes.Black,
            Margin = new Thickness(0, 0, 18, 0),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        fixedRadio.Checked += (_, _) => { _draft.AssignmentMode = DutyAssignmentMode.FixedPerGroup; SaveDraft(); RebuildSetupTab(); };
        autoRadio.Checked += (_, _) =>
        {
            _draft.AssignmentMode = DutyAssignmentMode.AutoByOrder;
            SaveDraft();
            RebuildSetupTab();
        };
        modePanel.Children.Add(fixedRadio);
        modePanel.Children.Add(autoRadio);
        stack.Children.Add(modePanel);
        stack.Children.Add(Hint("“每组各自固定”：每个组单独维护岗位成员；“所有组共用自动分配”：同一套“任务顺序→组员顺序”规则套用到所有组。"));

        // 自动分组
        var autoPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 10) };
        autoPanel.Children.Add(new TextBlock
        {
            Text = "组数：",
            FontFamily = FindResource("Font.Medium") as FontFamily,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = FindResource("Brush.TextPrimary") as Brush ?? Brushes.Black
        });
        var countBox = Input(Math.Max(1, _draft.Groups.Count == 0 ? 4 : _draft.Groups.Count).ToString(), 56);
        countBox.Margin = new Thickness(0, 0, 10, 0);
        autoPanel.Children.Add(countBox);
        autoPanel.Children.Add(Btn("按学号顺序自动分组", () =>
        {
            var count = int.TryParse(countBox.Text.Trim(), out var n) ? Math.Clamp(n, 1, 20) : 4;
            AutoBuildGroups(count);
        }, primary: true));
        autoPanel.Children.Add(Btn("+ 添加一组", () =>
        {
            var group = new DutyGroup
            {
                Id = "g" + Guid.NewGuid().ToString("N")[..8],
                Name = $"第 {_draft.Groups.Count + 1} 组"
            };
            _draft.Groups.Add(group);
            _draft.Order.Add(group.Id);
            SaveDraft();
            RebuildSetupTab();
        }));
        // “同步复制第 1 组分配”只在“每组各自固定”模式有意义（自动分配模式下服务不使用组内分配）
        if (_draft.AssignmentMode == DutyAssignmentMode.FixedPerGroup && _draft.Groups.Count > 1)
        {
            autoPanel.Children.Add(Btn("用第 1 组分配同步所有组", () =>
            {
                var confirm = MessageBox.Show(
                    "将用第 1 组的岗位分配覆盖其它所有组的组内分配（不影响成员名单、不影响“所有组共用自动分配”模式）。\n\n确定继续吗？",
                    "同步分配", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
                if (confirm != MessageBoxResult.Yes) return;
                var first = _draft.Groups[0];
                foreach (var group in _draft.Groups.Skip(1))
                    group.Assignments = first.Assignments.Select(a => a.Clone()).ToList();
                SaveDraft();
                RebuildSetupTab();
                Info("已把第 1 组的分配同步到所有组。");
            }));
        }
        stack.Children.Add(autoPanel);

        var students = GetStudents();
        if (students.Count == 0)
            stack.Children.Add(Hint("当前没有启用中的花名册。请先在「花名册管理」导入/录入名单，再回来自动分组。"));

        foreach (var group in _draft.Groups.OrderBy(g => _draft.Order.IndexOf(g.Id)).ToList())
            stack.Children.Add(BuildGroupCard(group, students));

        if (_draft.Groups.Count == 0)
            stack.Children.Add(Hint("还没有分组。设置组数后点“按学号顺序自动分组”。"));
        return card;
    }

    private FrameworkElement BuildGroupCard(DutyGroup group, List<Student> students)
    {
        var card = Card();
        var stack = (StackPanel)card.Child;
        stack.Margin = new Thickness(0);

        var header = NewGrid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var nameBox = Input(group.Name, 108);
        nameBox.Tag = $"group-name:{group.Id}";
        nameBox.LostFocus += (_, _) =>
        {
            var name = nameBox.Text.Trim();
            if (name.Length == 0) { nameBox.Text = group.Name; return; }
            if (name == group.Name) return;
            group.Name = name;
            SaveDraft();
        };
        Grid.SetColumn(nameBox, 0);
        header.Children.Add(nameBox);

        var membersText = Text($"{group.MemberIds.Count} 人：" +
                                string.Join("、", group.MemberIds.Select(StudentName)), medium: true);
        membersText.Margin = new Thickness(10, 0, 10, 0);
        membersText.VerticalAlignment = VerticalAlignment.Center;
        membersText.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(membersText, 1);
        header.Children.Add(membersText);

        var ops = new StackPanel { Orientation = Orientation.Horizontal };
        ops.Children.Add(SmallBtn("选择成员", () =>
        {
            var options = students.Select(s => (s.Key, $"{s.DisplayId} {s.DisplayName}")).ToList();
            var result = MultiSelectDialog($"选择「{group.Name}」的成员", options, group.MemberIds);
            if (result is null) return;
            group.MemberIds = result;
            group.Assignments.RemoveAll(a => !group.MemberIds.Contains(a.StudentId));
            SaveDraft();
            RebuildSetupTab();
        }));
        ops.Children.Add(SmallBtn("↑", () => MoveGroup(group, -1)));
        ops.Children.Add(SmallBtn("↓", () => MoveGroup(group, 1)));
        ops.Children.Add(SmallBtn("删除组", () => DeleteGroup(group)));
        Grid.SetColumn(ops, 2);
        header.Children.Add(ops);
        stack.Children.Add(header);
        // “所有组共用自动分配”模式下不展示/编辑组内固定分配：服务按“任务顺序 → 组员顺序”自动计算
        var autoMode = _draft.AssignmentMode == DutyAssignmentMode.AutoByOrder;
        if (autoMode)
            stack.Children.Add(Warn("当前为“所有组共用自动分配”：按任务顺序 → 组员顺序自动排班（成员不足时一人多岗），不需要逐组手动分配。若要逐组指定岗位成员，请把上方切回“每组各自固定”。"));
        else
            stack.Children.Add(Hint("组内任务分配（一个岗位可安排多人；允许一人多岗）："));

        var tasks = _draft.Tasks.Where(t => t.RequiredCount > 0).OrderBy(t => t.Sort).ToList();
        foreach (var task in tasks)
        {
            var assigned = group.Assignments.Where(a => a.TaskId == task.Id).Select(a => a.StudentId).ToList();
            var row = NewGrid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = Text($"{task.Name}（需 {task.RequiredCount} 人）", medium: true);
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(0, 2, 8, 2);
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(label, 0);
            row.Children.Add(label);
            var assignedText = Text(assigned.Count == 0 ? "未安排" : string.Join("、", assigned.Select(StudentName)));
            assignedText.Foreground = assigned.Count == 0
                ? (FindResource("Brush.Accent") as Brush ?? Brushes.Red)
                : (FindResource("Brush.TextPrimary") as Brush ?? Brushes.Black);
            assignedText.VerticalAlignment = VerticalAlignment.Center;
            assignedText.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(assignedText, 1);
            row.Children.Add(assignedText);
            var pick = SmallBtn("分配…", () =>
            {
                var options = group.MemberIds.Select(id => (id, StudentName(id))).ToList();
                var result = MultiSelectDialog($"「{group.Name}」· {task.Name} 的成员", options,
                    group.Assignments.Where(a => a.TaskId == task.Id).Select(a => a.StudentId));
                if (result is null) return;
                group.Assignments.RemoveAll(a => a.TaskId == task.Id);
                foreach (var id in result)
                    group.Assignments.Add(new DutyAssignment { StudentId = id, TaskId = task.Id });
                SaveDraft();
                RebuildSetupTab();
            });
            Grid.SetColumn(pick, 2);
            row.Children.Add(pick);
            if (!autoMode) stack.Children.Add(row);
        }

        // 自动分配本组
        var auto = Btn("按任务顺序自动分配本组", () =>
        {
            group.Assignments = DutyPresetFactory.AutoAssign(group.MemberIds, _draft.Tasks);
            SaveDraft();
            RebuildSetupTab();
        });
        auto.HorizontalAlignment = HorizontalAlignment.Left;
        auto.Margin = new Thickness(0, 6, 0, 4);
        if (!autoMode) stack.Children.Add(auto);

        // 未分配提示：优先用 core-roster 的 DutyService.CheckAssignments（中文 Summary）
        try
        {
            var concrete = AppServices.Current.Duty as ClassPilot.Core.Duty.DutyService;
            var check = concrete?.CheckAssignments(group.Id);
            if (check is not null)
            {
                if (check.HasIssues)
                    stack.Children.Add(Warn("⚠ " + check.Summary));
            }
            else
            {
                var unassignedTasks = tasks.Where(t => group.Assignments.Count(a => a.TaskId == t.Id) < t.RequiredCount)
                    .Select(t => $"{t.Name}({group.Assignments.Count(a => a.TaskId == t.Id)}/{t.RequiredCount})").ToList();
                var unassignedMembers = group.MemberIds.Where(id => group.Assignments.All(a => a.StudentId != id))
                    .Select(StudentName).ToList();
                if (unassignedTasks.Count > 0)
                    stack.Children.Add(Warn("⚠ 未分配满的岗位：" + string.Join("、", unassignedTasks)));
                if (unassignedMembers.Count > 0)
                    stack.Children.Add(Warn("⚠ 未分配任务的同学：" + string.Join("、", unassignedMembers)));
            }
        }
        catch (Exception ex)
        {
            Log.Error("检查组内任务分配失败", ex);
        }
        return card;
    }

    private void AutoBuildGroups(int count)
    {
        var students = GetStudents()
            .OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (students.Count == 0)
        {
            Info("当前没有可用花名册，无法自动分组。请先导入或录入花名册。", MessageBoxImage.Warning);
            return;
        }
        var confirm = MessageBox.Show(
            $"将把当前花名册 {students.Count} 人按学号顺序分成 {count} 组，并覆盖现有分组与组内分配。确定继续吗？",
            "自动分组", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        _draft.Groups.Clear();
        _draft.Order.Clear();
        for (var g = 0; g < count; g++)
        {
            var group = new DutyGroup
            {
                Id = "g" + Guid.NewGuid().ToString("N")[..8],
                Name = $"第 {g + 1} 组"
            };
            for (var i = g; i < students.Count; i += count)
                group.MemberIds.Add(students[i].Key);
            group.Assignments = DutyPresetFactory.AutoAssign(group.MemberIds, _draft.Tasks);
            _draft.Groups.Add(group);
            _draft.Order.Add(group.Id);
        }
        SaveDraft();
        RebuildSetupTab();
        Info($"已按学号顺序分成 {count} 组。");
    }

    private void MoveGroup(DutyGroup group, int delta)
    {
        var index = _draft.Order.IndexOf(group.Id);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= _draft.Order.Count) return;
        (_draft.Order[index], _draft.Order[target]) = (_draft.Order[target], _draft.Order[index]);
        SaveDraft();
        RebuildSetupTab();
    }

    private void DeleteGroup(DutyGroup group)
    {
        var confirm = MessageBox.Show($"确定删除“{group.Name}”吗？", "删除组",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;
        _draft.Groups.Remove(group);
        _draft.Order.Remove(group.Id);
        SaveDraft();
        RebuildSetupTab();
    }

    // =========================================================================
    // ③ 班委 / 课代表
    // =========================================================================

    private void RebuildRolesTab()
    {
        var viewState = CaptureView(RolesScroll);
        RolesHost.Children.Clear();
        RolesHost.Children.Add(BuildCommitteeCard());
        RolesHost.Children.Add(BuildSubjectRepCard());
        RestoreView(RolesScroll, viewState);
    }

    private FrameworkElement BuildCommitteeCard()
    {
        var card = Card(Text("班委（固定任职，不参与轮换）", "DutyCardTitle"));
        var stack = (StackPanel)card.Child;
        stack.Children.Add(Hint("职位类型、人数、成员全部可自定义（人数 0~4）。班委不参与值周/值日轮换。"));

        var add = Btn("+ 添加职位", () =>
        {
            _draft.Committee.Add(new CommitteeRole { Type = "新职位", Count = 1 });
            SaveDraft();
            RebuildRolesTab();
        });
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new Thickness(0, 8, 0, 8);
        stack.Children.Add(add);
        stack.Children.Add(Btn("一键生成班委预设（12 个职位）", () =>
        {
            if (_draft.Committee.Count > 0)
            {
                var confirm = MessageBox.Show("当前已有班委配置，用预设替换吗？", "生成班委预设",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
                if (confirm != MessageBoxResult.Yes) return;
            }
            _draft.Committee = DutyPresetFactory.BuildCommitteePreset();
            SaveDraft();
            RebuildRolesTab();
        }));

        foreach (var role in _draft.Committee.ToList())
            stack.Children.Add(BuildRoleRow(role, isCommittee: true));
        if (_draft.Committee.Count == 0)
            stack.Children.Add(Hint("还没有班委配置。可点上方按钮生成预设或手动添加。"));
        return card;
    }

    private FrameworkElement BuildSubjectRepCard()
    {
        var card = Card(Text("课代表（固定任职，不参与轮换）", "DutyCardTitle"));
        var stack = (StackPanel)card.Child;
        stack.Children.Add(Hint("按科目维护，每科人数可设 0~4；课代表不参与值周/值日轮换。"));

        var add = Btn("+ 添加科目", () =>
        {
            _draft.SubjectReps.Add(new SubjectRepRole { Subject = "新科目", Count = 1 });
            SaveDraft();
            RebuildRolesTab();
        });
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new Thickness(0, 8, 0, 8);
        stack.Children.Add(add);
        stack.Children.Add(Btn("一键生成课代表预设（9 个科目）", () =>
        {
            if (_draft.SubjectReps.Count > 0)
            {
                var confirm = MessageBox.Show("当前已有课代表配置，用预设替换吗？", "生成课代表预设",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
                if (confirm != MessageBoxResult.Yes) return;
            }
            _draft.SubjectReps = DutyPresetFactory.BuildSubjectRepPreset();
            SaveDraft();
            RebuildRolesTab();
        }));

        foreach (var role in _draft.SubjectReps.ToList())
            stack.Children.Add(BuildRoleRow(role, isCommittee: false));
        if (_draft.SubjectReps.Count == 0)
            stack.Children.Add(Hint("还没有课代表配置。可点上方按钮生成预设或手动添加。"));
        return card;
    }

    private FrameworkElement BuildRoleRow(object role, bool isCommittee)
    {
        var committee = isCommittee ? role as CommitteeRole : null;
        var subject = isCommittee ? null : role as SubjectRepRole;
        if (committee is null && subject is null) return new StackPanel();

        var row = NewGrid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var typeBox = Input(isCommittee ? committee!.Type : subject!.Subject, 130);
        var roleTag = isCommittee ? "c:" + committee!.Type : "s:" + subject!.Subject;
        typeBox.Tag = $"role-type:{roleTag}";
        typeBox.LostFocus += (_, _) => CommitRole(committee, subject, typeBox, null);
        typeBox.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { CommitRole(committee, subject, typeBox, null); e.Handled = true; } };
        Grid.SetColumn(typeBox, 0);
        row.Children.Add(typeBox);

        var count = isCommittee ? committee!.Count : subject!.Count;
        var countBox = Input(count.ToString(), 44);
        countBox.Tag = $"role-count:{roleTag}";
        countBox.ToolTip = "人数 0~4";
        countBox.LostFocus += (_, _) => CommitRole(committee, subject, null, countBox);
        countBox.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { CommitRole(committee, subject, null, countBox); e.Handled = true; } };
        Grid.SetColumn(countBox, 1);
        row.Children.Add(countBox);

        var memberIds = isCommittee ? committee!.MemberIds : subject!.MemberIds;
        var memberText = Text(memberIds.Count == 0 ? "未指定成员" : string.Join("、", memberIds.Select(StudentName)));
        memberText.VerticalAlignment = VerticalAlignment.Center;
        memberText.Margin = new Thickness(10, 0, 10, 0);
        memberText.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(memberText, 2);
        row.Children.Add(memberText);

        var ops = new StackPanel { Orientation = Orientation.Horizontal };
        ops.Children.Add(SmallBtn("选择成员", () =>
        {
            var students = GetStudents();
            var options = students.Select(s => (s.Key, $"{s.DisplayId} {s.DisplayName}")).ToList();
            var result = MultiSelectDialog($"选择成员（{(isCommittee ? committee!.Type : subject!.Subject)}）", options, memberIds);
            if (result is null) return;
            memberIds.Clear();
            memberIds.AddRange(result);
            SaveDraft();
            RebuildRolesTab();
        }));
        ops.Children.Add(SmallBtn("删除", () =>
        {
            if (isCommittee) _draft.Committee.Remove(committee!);
            else _draft.SubjectReps.Remove(subject!);
            SaveDraft();
            RebuildRolesTab();
        }));
        Grid.SetColumn(ops, 3);
        row.Children.Add(ops);
        row.Margin = new Thickness(0, 3, 0, 3);
        return row;
    }

    private void CommitRole(CommitteeRole? committee, SubjectRepRole? subject, TextBox? typeBox, TextBox? countBox)
    {
        if (committee is not null)
        {
            if (typeBox is not null) committee.Type = typeBox.Text.Trim();
            if (countBox is not null)
            {
                committee.Count = int.TryParse(countBox.Text.Trim(), out var n) ? Math.Clamp(n, 0, 4) : committee.Count;
                countBox.Text = committee.Count.ToString();
            }
            if (string.IsNullOrWhiteSpace(committee.Type)) committee.Type = "未命名职位";
        }
        if (subject is not null)
        {
            if (typeBox is not null) subject.Subject = typeBox.Text.Trim();
            if (countBox is not null)
            {
                subject.Count = int.TryParse(countBox.Text.Trim(), out var n) ? Math.Clamp(n, 0, 4) : subject.Count;
                countBox.Text = subject.Count.ToString();
            }
            if (string.IsNullOrWhiteSpace(subject.Subject)) subject.Subject = "未命名科目";
        }
        SaveDraft();
    }

    // =========================================================================
    // ④ 历史与打卡
    // =========================================================================

    private void RebuildHistoryTab()
    {
        var viewState = CaptureView(HistoryScroll);
        HistoryHost.Children.Clear();

        var setupCard = Card(Text("首次配置", "DutyCardTitle"));
        var setupStack = (StackPanel)setupCard.Child;
        if (Duty.NeedsFirstTimeSetup)
        {
            setupStack.Children.Add(Warn("⚠ 还没有完成首次配置（开学第一周为必填项）。"));
            var go = Btn("打开配置向导", () => ShowWizardDialog(), primary: true);
            go.HorizontalAlignment = HorizontalAlignment.Left;
            go.Margin = new Thickness(0, 8, 0, 0);
            setupStack.Children.Add(go);
        }
        else
        {
            setupStack.Children.Add(Hint($"已完成首次配置 · 开学第一周：" +
                (SettingsSvc.Current.SemesterFirstWeekMonday?.ToString("yyyy-MM-dd") ?? "未设置")));
        }
        HistoryHost.Children.Add(setupCard);

        // 周覆盖
        var isDaily = _draft.Mode == DutyMode.Daily;
        var overrideCard = Card(Text(isDaily ? "每日覆盖记录（换组 / 暂停当天）" : "周覆盖记录（换组 / 暂停）", "DutyCardTitle"));
        var overrideStack = (StackPanel)overrideCard.Child;
        var overrides = _draft.WeekOverrides
            .Where(w => w.Paused || !string.IsNullOrWhiteSpace(w.GroupId))
            .OrderByDescending(w => w.WeekMonday)
            .ToList();
        if (overrides.Count == 0)
        {
            overrideStack.Children.Add(Hint("没有手动覆盖记录。在本周安排页可以“换组…”（临时换组 / 永久轮换）或“暂停本周/今日”。"));
        }
        else
        {
            foreach (var item in overrides)
            {
                var row = NewGrid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var date = Text(isDaily ? $"{item.WeekMonday:yyyy-MM-dd}（当天）" : $"{item.WeekMonday:yyyy-MM-dd} 起那周", medium: true);
                date.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(date, 0);
                row.Children.Add(date);
                var groupName = _draft.Groups.FirstOrDefault(g => g.Id == item.GroupId)?.Name;
                var desc = Text((item.Paused ? "已暂停" : $"换成 {(groupName ?? "未知组")}") +
                                (string.IsNullOrWhiteSpace(item.Note) ? "" : $" · {item.Note}"));
                desc.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(desc, 1);
                row.Children.Add(desc);
                var undo = SmallBtn("撤销覆盖", () =>
                {
                    Duty.SetWeekOverride(item.WeekMonday, null, false, null);
                    ReloadDraft();
                    BuildAll();
                });
                Grid.SetColumn(undo, 2);
                row.Children.Add(undo);
                row.Margin = new Thickness(0, 3, 0, 3);
                overrideStack.Children.Add(row);
            }
        }
        HistoryHost.Children.Add(overrideCard);

        // 永久轮换基准（v1.16）
        var permanentCard = Card(Text("永久轮换基准", "DutyCardTitle"));
        var permanentStack = (StackPanel)permanentCard.Child;
        if (_draft.RotationBaseMonday is null || string.IsNullOrWhiteSpace(_draft.RotationBaseGroupId))
        {
            permanentStack.Children.Add(Hint("当前未设置永久轮换基准：始终按开学第一周、从轮换顺序的第一组开始轮。需要调整时，在「本周安排」页选好小组后点「换组…」→「永久轮换（下一次从这一组开始轮）」。"));
        }
        else
        {
            permanentStack.Children.Add(Text(DescribePermanentBase(), medium: true));
            permanentStack.Children.Add(Hint("说明：永久轮换只影响基准周期及之后的轮换；之前的打卡、清单、临时覆盖记录都不变。"));
            var clearButton = SmallBtn("清除永久基准（恢复按开学第一周轮换）", () =>
            {
                var confirm = MessageBox.Show("确定清除永久轮换基准吗？\n\n清除后将恢复为按开学第一周从第一组开始轮换（已有的临时换组/暂停记录仍保留，可在上方撤销）。",
                    "清除永久基准", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
                if (confirm != MessageBoxResult.Yes) return;
                Duty.ClearPermanentRotation();
                ReloadDraft();
                BuildAll();
            });
            clearButton.HorizontalAlignment = HorizontalAlignment.Left;
            clearButton.Margin = new Thickness(0, 8, 0, 0);
            permanentStack.Children.Add(clearButton);
        }
        HistoryHost.Children.Add(permanentCard);

        // 打卡记录
        var checkCard = Card(Text("打卡记录", "DutyCardTitle"));
        var checkStack = (StackPanel)checkCard.Child;
        checkStack.Children.Add(Hint(_draft.AwardPointsOnCheckIn
            ? "打卡加分已开启（每次打卡给参与学生 +1 课堂积分）。"
            : "打卡加分未开启：可在「设置 → 值日与轮值」开启。"));
        if (_draft.CheckIns.Count == 0)
        {
            checkStack.Children.Add(Hint("还没有打卡记录。"));
        }
        else
        {
            foreach (var item in _draft.CheckIns.OrderByDescending(c => c.Date).ThenByDescending(c => c.At).Take(30))
            {
                var line = Text($"{item.Date:yyyy-MM-dd} · {string.Join("、", item.StudentIds.Select(StudentName))}" +
                                (item.Points > 0 ? $" · +{item.Points} 分" : "") +
                                $" · {item.At:HH:mm}");
                line.Margin = new Thickness(0, 2, 0, 2);
                checkStack.Children.Add(line);
            }
        }
        HistoryHost.Children.Add(checkCard);

        var noteCard = Card(Text("说明", "DutyCardTitle"));
        ((StackPanel)noteCard.Child).Children.Add(Hint(
            "v1.4 按用户要求不做打印 / CSV 导出；需要发班级群时使用顶部“复制本周文本”。\n" +
            "值日/值周提醒为可选功能（默认关闭），可在「设置 → 值日与轮值」开启。"));
        HistoryHost.Children.Add(noteCard);
        RestoreView(HistoryScroll, viewState);
    }

    // =========================================================================
    // ⑤ 缺值 · 替值与留档（v1.16）
    // =========================================================================

    private void RebuildRecordsTab()
    {
        var viewState = CaptureView(RecordsScroll);
        RecordsHost.Children.Clear();
        try
        {
            RecordsHost.Children.Add(BuildSubstitutionFormCard());
            RecordsHost.Children.Add(BuildSubstitutionListCard());
            RecordsHost.Children.Add(BuildPhotosCard());
        }
        catch (Exception ex)
        {
            Log.Error("构建缺值与留档页失败", ex);
            RecordsHost.Children.Add(Card(Hint("读取缺值与留档数据失败：" + ex.Message)));
        }
        RestoreView(RecordsScroll, viewState);
    }

    /// <summary>可选的“人”列表：当天值日名单排在最前（带岗位），其后是花名册其余学生。</summary>
    private List<(string Id, string Label)> BuildStudentOptions(DateOnly date)
    {
        var options = new List<(string Id, string Label)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var schedule = Duty.GetSchedule(date);
            foreach (var id in schedule.Tasks.SelectMany(t => t.StudentIds).Distinct(StringComparer.Ordinal))
            {
                if (!seen.Add(id)) continue;
                var tasks = schedule.Tasks.Where(t => t.StudentIds.Contains(id)).Select(t => t.TaskName);
                var dayText = date == Today ? "今日值日" : $"{date:MM-dd} 值日";
                var label = $"{StudentName(id)}（{dayText} · {string.Join("/", tasks)}）";
                if (schedule.GroupName is { Length: > 0 }) label = $"{StudentName(id)}（{dayText} {schedule.GroupName}）";
                options.Add((id, label));
            }
        }
        catch (Exception ex)
        {
            Log.Warn("读取值日名单失败：" + ex.Message);
        }
        foreach (var student in GetStudents())
        {
            if (!seen.Add(student.Key)) continue;
            options.Add((student.Key, $"{student.DisplayName}（花名册）"));
        }
        return options;
    }

    private FrameworkElement BuildSubstitutionFormCard()
    {
        var card = Card(Text(_editingSubstitutionId.Length > 0 ? "编辑缺值 / 替值记录" : "记缺值日 / 替值", "DutyCardTitle"));
        var stack = (StackPanel)card.Child;
        stack.Children.Add(Hint("哪一天谁缺值日了、有没有人替、谁替的，都在这里记录；第二天缺值同学替回原替值同学后，在下方记录里点「已还值」。"));

        var options = BuildStudentOptions(_recDate);
        if (_recAbsentId.Length > 0 && options.All(o => !string.Equals(o.Id, _recAbsentId, StringComparison.Ordinal)))
            options.Insert(0, (_recAbsentId, StudentName(_recAbsentId)));
        if (_recSubstituteId.Length > 0 && options.All(o => !string.Equals(o.Id, _recSubstituteId, StringComparison.Ordinal)))
            options.Add((_recSubstituteId, StudentName(_recSubstituteId)));

        // 日期
        var datePicker = new DatePicker
        {
            SelectedDate = _recDate.ToDateTime(TimeOnly.MinValue),
            Width = 170,
            FontFamily = FindResource("Font.Regular") as FontFamily,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        };
        datePicker.SelectedDateChanged += (_, _) =>
        {
            if (datePicker.SelectedDate is not { } picked) return;
            var next = DateOnly.FromDateTime(picked);
            if (next == _recDate) return;
            _recDate = next;
            _recTaskIds = null; // 换了日期，岗位恢复默认全选
            Dispatcher.BeginInvoke(new Action(RebuildRecordsTab), DispatcherPriority.Background);
        };
        var dateRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 4) };
        dateRow.Children.Add(new TextBlock
        {
            Text = "日期", Width = 86, VerticalAlignment = VerticalAlignment.Center, FontSize = 13,
            FontFamily = FindResource("Font.Medium") as FontFamily, Foreground = FindResource("Brush.TextPrimary") as Brush
        });
        dateRow.Children.Add(datePicker);
        dateRow.Children.Add(new TextBlock
        {
            Text = _recDate == Today ? "（默认今天）" : "", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0),
            FontSize = 11.5, FontFamily = FindResource("Font.Regular") as FontFamily, Foreground = FindResource("Brush.TextTertiary") as Brush
        });
        stack.Children.Add(dateRow);

        // 缺值学生
        var absentBox = new ComboBox { Width = 380, FontFamily = FindResource("Font.Regular") as FontFamily, FontSize = 13, MaxDropDownHeight = 320 };
        foreach (var option in options) absentBox.Items.Add(option.Label);
        var absentIndex = options.FindIndex(o => string.Equals(o.Id, _recAbsentId, StringComparison.Ordinal));
        if (absentIndex >= 0) absentBox.SelectedIndex = absentIndex;
        absentBox.SelectionChanged += (_, _) =>
        {
            if (absentBox.SelectedIndex >= 0 && absentBox.SelectedIndex < options.Count)
                _recAbsentId = options[absentBox.SelectedIndex].Id;
        };
        stack.Children.Add(LabeledRow("缺值学生", absentBox));

        // 谁替
        var subOptions = new List<(string Id, string Label)> { ("", "无人替（仅记录缺值）") };
        subOptions.AddRange(options.Where(o => !string.Equals(o.Id, _recAbsentId, StringComparison.Ordinal)));
        var subBox = new ComboBox { Width = 380, FontFamily = FindResource("Font.Regular") as FontFamily, FontSize = 13, MaxDropDownHeight = 320 };
        foreach (var option in subOptions) subBox.Items.Add(option.Label);
        var subIndex = subOptions.FindIndex(o => string.Equals(o.Id, _recSubstituteId, StringComparison.Ordinal));
        subBox.SelectedIndex = subIndex >= 0 ? subIndex : 0;
        subBox.SelectionChanged += (_, _) =>
        {
            if (subBox.SelectedIndex >= 0 && subBox.SelectedIndex < subOptions.Count)
                _recSubstituteId = subOptions[subBox.SelectedIndex].Id;
        };
        stack.Children.Add(LabeledRow("谁替 ta", subBox));

        // 岗位（可多选，默认全部）
        var enabledTasks = _draft.Tasks.Where(t => t.RequiredCount > 0).OrderBy(t => t.Sort).ToList();
        if (_recTaskIds is null) _recTaskIds = enabledTasks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var taskPanel = new WrapPanel { Width = 620, VerticalAlignment = VerticalAlignment.Center };
        foreach (var task in enabledTasks)
        {
            var taskId = task.Id;
            var box = new CheckBox
            {
                Content = task.Name,
                IsChecked = _recTaskIds.Contains(taskId),
                Tag = taskId,
                Margin = new Thickness(0, 2, 16, 2),
                FontFamily = FindResource("Font.Regular") as FontFamily,
                FontSize = 13,
                Foreground = FindResource("Brush.TextPrimary") as Brush,
                Cursor = Cursors.Hand
            };
            box.Checked += (_, _) => { if (_recTaskIds is not null) _recTaskIds.Add(taskId); };
            box.Unchecked += (_, _) => { if (_recTaskIds is not null) _recTaskIds.Remove(taskId); };
            taskPanel.Children.Add(box);
        }
        if (enabledTasks.Count == 0)
            taskPanel.Children.Add(Hint("还没有启用的岗位（请先在「岗位与分组」页配置）。"));
        stack.Children.Add(LabeledRow("缺值岗位", taskPanel));

        // 备注
        var noteBox = Input(_recNote, 380);
        noteBox.MaxLength = 200;
        noteBox.TextChanged += (_, _) => _recNote = noteBox.Text ?? "";
        stack.Children.Add(LabeledRow("备注", noteBox));

        void SaveRecord()
        {
            if (_recAbsentId.Length == 0)
            {
                Info("请先选择缺值日的学生。", MessageBoxImage.Warning);
                return;
            }
            var selectedTasks = enabledTasks.Where(t => _recTaskIds is not null && _recTaskIds.Contains(t.Id)).Select(t => t.Id).ToList();
            DutySubstitutionRecord record;
            if (_editingSubstitutionId.Length > 0)
            {
                var existing = Duty.GetSubstitutions().FirstOrDefault(r => string.Equals(r.Id, _editingSubstitutionId, StringComparison.Ordinal));
                if (existing is null)
                {
                    Info("要编辑的记录已不存在（可能已被删除），请刷新后重试。", MessageBoxImage.Warning);
                    ResetRecordForm();
                    ReloadDraft();
                    BuildAll();
                    return;
                }
                record = existing;
            }
            else
            {
                record = new DutySubstitutionRecord();
            }
            record.Date = _recDate;
            record.AbsentStudentId = _recAbsentId;
            record.AbsentStudentName = "";
            record.SubstituteStudentId = _recSubstituteId;
            record.SubstituteStudentName = "";
            record.TaskIds = selectedTasks;
            record.TaskNames = new List<string>();
            record.GroupId = "";
            record.GroupName = "";
            record.Note = _recNote;

            if (_editingSubstitutionId.Length > 0)
            {
                if (!Duty.UpdateSubstitution(record))
                {
                    Info("保存修改失败：记录不存在。", MessageBoxImage.Warning);
                    return;
                }
                Info("已保存修改。");
            }
            else
            {
                var saved = Duty.AddSubstitution(record);
                var subName = string.IsNullOrWhiteSpace(saved.SubstituteStudentName) ? "无人替" : saved.SubstituteStudentName + " 替";
                Info($"已记录：{saved.Date:yyyy-MM-dd} {saved.AbsentStudentName} 缺值日（{subName}）。");
            }
            ResetRecordForm();
            ReloadDraft();
            BuildAll();
        }

        var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(Btn(_editingSubstitutionId.Length > 0 ? "保存修改" : "保存记录", SaveRecord, primary: true));
        if (_editingSubstitutionId.Length > 0)
        {
            buttons.Children.Add(Btn("取消编辑", () =>
            {
                ResetRecordForm();
                RebuildRecordsTab();
            }));
        }
        else
        {
            buttons.Children.Add(Btn("清空表单", () =>
            {
                ResetRecordForm();
                RebuildRecordsTab();
            }));
        }
        stack.Children.Add(buttons);
        return card;
    }

    private StackPanel LabeledRow(string label, FrameworkElement control)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        row.Children.Add(new TextBlock
        {
            Text = label,
            Width = 86,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13,
            FontFamily = FindResource("Font.Medium") as FontFamily,
            Foreground = FindResource("Brush.TextPrimary") as Brush
        });
        row.Children.Add(control);
        return row;
    }

    private void ResetRecordForm()
    {
        _editingSubstitutionId = "";
        _recDate = Today;
        _recAbsentId = "";
        _recSubstituteId = "";
        _recNote = "";
        _recTaskIds = null;
    }

    private FrameworkElement BuildSubstitutionListCard()
    {
        var card = Card(Text("缺值 / 替值 / 还值记录", "DutyCardTitle"));
        var stack = (StackPanel)card.Child;
        stack.Children.Add(Hint("记录谁在哪天缺值日、有没有人替、谁替的；第二天缺值同学替回原替值同学后点「已还值」记录还值日期。支持编辑 / 删除纠错。"));
        IReadOnlyList<DutySubstitutionRecord> records;
        try { records = Duty.GetSubstitutions(); }
        catch (Exception ex)
        {
            Log.Error("读取缺值/替值记录失败", ex);
            records = Array.Empty<DutySubstitutionRecord>();
        }
        if (records.Count == 0)
        {
            stack.Children.Add(Hint("还没有缺值 / 替值记录。"));
            return card;
        }

        foreach (var record in records.Take(200))
        {
            var recordId = record.Id;
            var border = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xF7, 0xF9, 0xFD)),
                BorderBrush = FindResource("Brush.Divider") as Brush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 6, 0, 0)
            };
            var inner = new StackPanel();
            var groupText = string.IsNullOrWhiteSpace(record.GroupName) ? "" : $"（{record.GroupName}）";
            var taskText = record.TaskNames.Count > 0 ? string.Join("、", record.TaskNames) : "全部岗位";
            inner.Children.Add(Text($"{record.Date:yyyy-MM-dd} · {record.AbsentStudentName}{groupText} 缺值日 · 岗位：{taskText}", medium: true));

            string subText;
            if (string.IsNullOrWhiteSpace(record.SubstituteStudentId))
                subText = "替值：无人替（仅记录缺值）";
            else if (record.Repaid)
                subText = $"替值：{record.SubstituteStudentName} 替 {record.AbsentStudentName} 完成 · 已还值（{record.RepaidDate:yyyy-MM-dd}，{record.RepaidNote}）";
            else
                subText = $"替值：{record.SubstituteStudentName} 替 {record.AbsentStudentName} 完成 · 尚未还值";
            inner.Children.Add(Text(subText));
            if (!string.IsNullOrWhiteSpace(record.Note)) inner.Children.Add(Hint("备注：" + record.Note));
            inner.Children.Add(Hint($"记录时间：{record.RecordedAt:yyyy-MM-dd HH:mm}" + (record.UpdatedAt > record.RecordedAt ? $" · 更新：{record.UpdatedAt:yyyy-MM-dd HH:mm}" : "")));

            var ops = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            if (!string.IsNullOrWhiteSpace(record.SubstituteStudentId))
            {
                if (!record.Repaid)
                {
                    var repaid = SmallBtn("已还值", () =>
                    {
                        var confirm = MessageBox.Show(
                            $"确认 {record.AbsentStudentName} 已经替 {record.SubstituteStudentName} 值日（还值）吗？\n\n还值日期记为 {Today:yyyy-MM-dd}。",
                            "标记已还值", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
                        if (confirm != MessageBoxResult.Yes) return;
                        Duty.MarkSubstitutionRepaid(recordId, Today, "已还值");
                        ReloadDraft();
                        BuildAll();
                    });
                    repaid.Margin = new Thickness(0, 0, 6, 4);
                    repaid.FontWeight = FontWeights.SemiBold;
                    ops.Children.Add(repaid);
                }
                else
                {
                    var unrepaid = SmallBtn("改回未还值", () =>
                    {
                        Duty.MarkSubstitutionUnrepaid(recordId);
                        ReloadDraft();
                        BuildAll();
                    });
                    unrepaid.Margin = new Thickness(0, 0, 6, 4);
                    ops.Children.Add(unrepaid);
                }
            }
            var edit = SmallBtn("编辑", () =>
            {
                _editingSubstitutionId = recordId;
                _recDate = record.Date;
                _recAbsentId = record.AbsentStudentId;
                _recSubstituteId = record.SubstituteStudentId;
                _recNote = record.Note;
                _recTaskIds = record.TaskIds.Count > 0 ? new HashSet<string>(record.TaskIds, StringComparer.Ordinal) : null;
                RebuildRecordsTab();
                try { RecordsScroll.ScrollToTop(); } catch { /* ignore */ }
            });
            edit.Margin = new Thickness(0, 0, 6, 4);
            ops.Children.Add(edit);
            var delete = SmallBtn("删除", () =>
            {
                var confirm = MessageBox.Show(
                    $"确定删除这条记录吗？\n\n{record.Date:yyyy-MM-dd} · {record.AbsentStudentName} 缺值日 · 替值：{record.SubstituteStudentName}。删除后不可恢复。",
                    "删除记录", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
                if (confirm != MessageBoxResult.Yes) return;
                Duty.DeleteSubstitution(recordId);
                if (string.Equals(_editingSubstitutionId, recordId, StringComparison.Ordinal)) ResetRecordForm();
                ReloadDraft();
                BuildAll();
            });
            delete.Margin = new Thickness(0, 0, 6, 4);
            ops.Children.Add(delete);
            inner.Children.Add(ops);

            border.Child = inner;
            stack.Children.Add(border);
        }
        if (records.Count > 200) stack.Children.Add(Hint($"共 {records.Count} 条记录，这里只显示最近 200 条。"));
        return card;
    }

    private FrameworkElement BuildPhotosCard()
    {
        var root = DutyPhotoStore.ResolveDirectory(SettingsSvc.Current.DutyPhotoDirectory);
        var maxMB = DutyPhotoStore.NormalizeMaxTotalMB(SettingsSvc.Current.DutyPhotoMaxTotalMB);
        var usedBytes = DutyPhotoStore.GetDirectoryTotalBytes(root);
        var card = Card(Text("值日留档照片（手机网页上传）", "DutyCardTitle"));
        var stack = (StackPanel)card.Child;
        stack.Children.Add(Hint("学生/老师手机网页点「值日拍照留档」上传的照片保存在班级电脑：" + root));
        stack.Children.Add(Hint($"容量：已用 {usedBytes / 1024.0 / 1024.0:0.0} MB / 上限 {maxMB} MB（按留档目录全部文件总大小计）。达到上限后新上传会被拒绝并提示（不会自动删除已有照片）；可在「设置 → 值日与轮值」调大上限，或点「打开留档目录」手动清理旧照片。每个会话每分钟最多上传 10 张、每个网络每分钟最多 30 张。"));
        var ops = new WrapPanel { Margin = new Thickness(0, 6, 0, 2) };
        ops.Children.Add(Btn("打开留档目录", () => OpenInShell(root, createDirectory: true)));
        var refresh = Btn("刷新", () => RebuildRecordsTab());
        ops.Children.Add(refresh);
        stack.Children.Add(ops);

        IReadOnlyList<DutyPhotoInfo> photos;
        try { photos = DutyPhotoStore.ListPhotos(root, 30); }
        catch (Exception ex)
        {
            Log.Error("读取值日留档照片失败", ex);
            photos = Array.Empty<DutyPhotoInfo>();
        }
        if (photos.Count == 0)
        {
            stack.Children.Add(Hint("还没有留档照片。手机遥控网页（同学 / 班主任）拍照上传后，会在这里显示缩略图。"));
            return card;
        }
        stack.Children.Add(Hint($"最近 {photos.Count} 张（按上传时间倒序）：点击缩略图或「查看」用系统看图工具打开原图。"));
        var grid = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var photo in photos) grid.Children.Add(BuildPhotoTile(photo));
        stack.Children.Add(grid);
        return card;
    }

    private FrameworkElement BuildPhotoTile(DutyPhotoInfo photo)
    {
        var tile = new Border
        {
            Width = 196,
            Margin = new Thickness(0, 0, 10, 10),
            Background = Brushes.White,
            BorderBrush = FindResource("Brush.Divider") as Brush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8),
            Cursor = Cursors.Hand,
            ToolTip = photo.FullPath
        };
        var panel = new StackPanel();
        var image = new Image { Height = 104, Stretch = Stretch.UniformToFill };
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 320;
            bitmap.UriSource = new Uri(photo.FullPath, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            image.Source = bitmap;
        }
        catch
        {
            image.Source = null;
        }
        var frame = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0xE7, 0xEE, 0xFF)),
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            Child = image
        };
        panel.Children.Add(frame);
        var name = Text(photo.Date + " · " + photo.FileName, medium: false);
        name.FontSize = 11.5;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.TextWrapping = TextWrapping.NoWrap;
        name.Margin = new Thickness(0, 6, 0, 0);
        name.ToolTip = photo.FileName;
        panel.Children.Add(name);
        panel.Children.Add(Hint($"{photo.Size / 1024.0:0} KB · {photo.ModifiedAt:HH:mm:ss}"));
        tile.Child = panel;
        tile.MouseLeftButtonUp += (_, _) => OpenInShell(photo.FullPath, createDirectory: false);
        return tile;
    }

    /// <summary>用系统默认方式打开文件夹或文件（值日留档照片）。</summary>
    private void OpenInShell(string path, bool createDirectory)
    {
        try
        {
            if (createDirectory) Directory.CreateDirectory(path);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("打开留档路径失败", ex);
            Info("打开失败：" + ex.Message, MessageBoxImage.Warning);
        }
    }

    // =========================================================================
    // 重建页签时保留滚动位置与焦点
    // =========================================================================

    private sealed class ViewState
    {
        public double Offset { get; init; }
        public string? FocusTag { get; init; }
        public int Caret { get; init; }
    }

    /// <summary>在清空/重建页签内容之前，记录滚动位置与当前获得焦点的输入控件（按 Tag 识别）。</summary>
    private static ViewState CaptureView(ScrollViewer? scroll)
    {
        var focused = Keyboard.FocusedElement as FrameworkElement;
        return new ViewState
        {
            Offset = scroll?.VerticalOffset ?? 0,
            FocusTag = focused?.Tag as string,
            Caret = focused is TextBox textBox ? textBox.CaretIndex : 0
        };
    }

    /// <summary>重建后等布局完成再恢复滚动位置；若之前焦点在带 Tag 的输入框上，也重新聚焦并还原光标。</summary>
    private void RestoreView(ScrollViewer? scroll, ViewState state)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                if (scroll is not null && state.Offset > 0)
                    scroll.ScrollToVerticalOffset(state.Offset);
                if (!string.IsNullOrEmpty(state.FocusTag))
                {
                    var target = FindByTag(this, state.FocusTag!);
                    if (target is not null)
                    {
                        target.Focus();
                        if (target is TextBox textBox)
                            textBox.CaretIndex = Math.Min(state.Caret, textBox.Text.Length);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("恢复值日窗口滚动位置/焦点失败：" + ex.Message);
            }
        }), DispatcherPriority.Loaded);
    }

    private static FrameworkElement? FindByTag(DependencyObject root, string tag)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement element && string.Equals(element.Tag as string, tag, StringComparison.Ordinal))
                return element;
            var found = FindByTag(child, tag);
            if (found is not null) return found;
        }
        return null;
    }

    // =========================================================================
    // 选择成员对话框
    // =========================================================================

    private List<string>? MultiSelectDialog(string title, IReadOnlyList<(string Key, string Label)> options, IEnumerable<string> selected)
    {
        var window = new Window
        {
            Title = title,
            Width = 430,
            Height = 580,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ShowInTaskbar = false,
            Background = FindResource("Brush.SurfaceAlt") as Brush ?? Brushes.WhiteSmoke,
            ResizeMode = ResizeMode.CanResize
        };
        var selectedSet = new HashSet<string>(selected ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
        var boxesPanel = new StackPanel { Margin = new Thickness(16) };
        var boxList = new List<CheckBox>();
        foreach (var (key, label) in options)
        {
            var box = new CheckBox
            {
                Content = label,
                IsChecked = selectedSet.Contains(key),
                Tag = key,
                FontFamily = FindResource("Font.Regular") as FontFamily,
                FontSize = 13,
                Foreground = FindResource("Brush.TextPrimary") as Brush ?? Brushes.Black,
                Margin = new Thickness(0, 4, 0, 4),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            boxList.Add(box);
            boxesPanel.Children.Add(box);
        }
        if (boxList.Count == 0)
            boxesPanel.Children.Add(new TextBlock
            {
                Text = "没有可选的成员。",
                FontFamily = FindResource("Font.Regular") as FontFamily,
                FontSize = 13,
                Foreground = FindResource("Brush.TextTertiary") as Brush ?? Brushes.Gray
            });

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = boxesPanel
        };
        var ok = new Button { Content = "确定", Style = FindResource("Button.Form") as Style, Padding = new Thickness(18, 7, 18, 7), Margin = new Thickness(0, 0, 10, 0) };
        var cancel = new Button { Content = "取消", Style = FindResource("Button.FormGhost") as Style, Padding = new Thickness(18, 7, 18, 7) };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(16, 0, 16, 16)
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var root = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(scroll);
        window.Content = root;

        List<string>? result = null;
        ok.Click += (_, _) =>
        {
            result = boxList.Where(b => b.IsChecked == true).Select(b => (string)b.Tag!).ToList();
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        window.ShowDialog();
        return result;
    }

    // =========================================================================
    // 小工具
    // =========================================================================

    private static TextBlock Text(string text, string? styleKey = null, bool big = false, bool medium = false)
    {
        var block = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap
        };
        if (styleKey is not null && Application.Current.TryFindResource(styleKey) is Style style)
        {
            // 交给样式决定字体/字号/颜色（例如卡片小标题）
            block.Style = style;
            return block;
        }
        if (big)
        {
            block.FontFamily = (FontFamily)Application.Current.FindResource("Font.Bold");
            block.FontWeight = FontWeights.Bold;
            block.FontSize = 22;
            block.Foreground = (Brush)Application.Current.FindResource("Brush.TextPrimary");
            block.Margin = new Thickness(0, 2, 0, 4);
        }
        else if (medium)
        {
            block.FontFamily = (FontFamily)Application.Current.FindResource("Font.Medium");
            block.FontSize = 13.5;
            block.Foreground = (Brush)Application.Current.FindResource("Brush.TextPrimary");
        }
        else
        {
            block.FontFamily = (FontFamily)Application.Current.FindResource("Font.Regular");
            block.FontSize = 13;
            block.Foreground = (Brush)Application.Current.FindResource("Brush.TextPrimary");
        }
        return block;
    }

    private static TextBlock Hint(string text) => new()
    {
        Text = text,
        FontFamily = (FontFamily)Application.Current.FindResource("Font.Regular"),
        FontSize = 11.5,
        Foreground = (Brush)Application.Current.FindResource("Brush.TextTertiary"),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 2, 0, 2)
    };

    private static TextBlock Warn(string text) => new()
    {
        Text = text,
        FontFamily = (FontFamily)Application.Current.FindResource("Font.Medium"),
        FontSize = 12,
        Foreground = (Brush)Application.Current.FindResource("Brush.Accent"),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 4, 0, 2)
    };

    private Border Card(params UIElement[] children)
    {
        var stack = new StackPanel();
        foreach (var child in children) stack.Children.Add(child);
        return new Border { Style = FindResource("DutyCard") as Style, Child = stack };
    }

    private static Grid NewGrid() => new() { Margin = new Thickness(0, 2, 0, 2) };

    private void AddCell(Grid row, string text, int column, bool bold = false, bool secondary = false)
    {
        var block = new TextBlock
        {
            Text = text,
            FontFamily = (FontFamily)(Application.Current.FindResource(bold ? "Font.Medium" : "Font.Regular")),
            FontSize = 12.5,
            Foreground = (Brush)Application.Current.FindResource(secondary ? "Brush.TextTertiary" : "Brush.TextPrimary"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(block, column);
        row.Children.Add(block);
    }

    private TextBox Input(string text, double width) => new()
    {
        Text = text,
        Width = width,
        Style = FindResource("Input.TextBox") as Style,
        VerticalContentAlignment = VerticalAlignment.Center,
        FontSize = 12.5
    };

    private Button Btn(string text, Action onClick, bool primary = false)
    {
        var button = new Button
        {
            Content = text,
            Style = FindResource(primary ? "Button.Form" : "Button.FormGhost") as Style,
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(0, 0, 8, 0),
            FontSize = 12.5
        };
        button.Click += (_, _) => Guard(text, onClick);
        return button;
    }

    private Button SmallBtn(string text, Action onClick)
    {
        var button = new Button
        {
            Content = text,
            Style = FindResource("Button.FormGhost") as Style,
            Padding = new Thickness(9, 3, 9, 3),
            Margin = new Thickness(4, 0, 0, 0),
            FontSize = 11.5
        };
        button.Click += (_, _) => Guard(text, onClick);
        return button;
    }

    private static void Guard(string action, Action body)
    {
        try
        {
            if (!AppServices.IsInitialized) return;
            body();
        }
        catch (Exception ex)
        {
            Log.Error($"值日与轮值「{action}」失败", ex);
            MessageBox.Show($"{action}失败：{ex.Message}", "ClassPilot", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string StudentName(string studentKey)
    {
        try
        {
            if (!AppServices.IsInitialized) return studentKey;
            var rosters = AppServices.Current.Rosters.Rosters;
            foreach (var roster in rosters)
            {
                var student = roster.Students.FirstOrDefault(s => string.Equals(s.Key, studentKey, StringComparison.Ordinal));
                if (student is not null) return student.DisplayName;
            }
        }
        catch { /* ignore */ }
        return studentKey + "（已不在花名册）";
    }

    private static List<Student> GetStudents()
    {
        try
        {
            return AppServices.IsInitialized
                ? AppServices.Current.Rosters.Active?.Students.Where(s => s.IsValid).ToList() ?? new List<Student>()
                : new List<Student>();
        }
        catch
        {
            return new List<Student>();
        }
    }

    private static void Info(string message, MessageBoxImage image = MessageBoxImage.Information)
        => MessageBox.Show(message, "ClassPilot", MessageBoxButton.OK, image);
}
