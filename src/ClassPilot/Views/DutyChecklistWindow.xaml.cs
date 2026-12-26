using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Duty;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;

namespace ClassPilot.Views;

/// <summary>
/// v1.16 今日值日检查清单窗口：
/// • 内容 = 当天实际值日安排（值日组 / 岗位 / 成员），每个岗位可勾选完成，勾选状态按日期持久化到 duty.json；
/// • 由 AppServices 在放学后（ClassClock 进入 AfterSchool / SchoolEnded）自动弹出，每天最多自动一次；手动关闭后当天不再自动弹；
/// • 一直显示到当天 24:00（次日零点自动关闭并重置）；次日放学后重新自动出现；
/// • 可随时从值日窗口 / 设置「值日与轮值」/ 仪表盘重新手动打开。
/// </summary>
public partial class DutyChecklistWindow : Window
{
    private readonly DateOnly _date;
    private readonly DispatcherTimer _midnightTimer;
    private bool _subscribed;
    private bool _building;

    public DutyChecklistWindow() : this(DateOnly.FromDateTime(DateTime.Now))
    {
    }

    public DutyChecklistWindow(DateOnly date)
    {
        _date = date;
        InitializeComponent();
        _midnightTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _midnightTimer.Tick += OnMidnightTick;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private static DutyService Duty => (DutyService)AppServices.Current.Duty;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 放在屏幕右下角（不抢屏幕中央）；只做一次。
        try
        {
            var work = SystemParameters.WorkArea;
            Left = Math.Max(work.Left + 8, work.Right - Width - 24);
            Top = Math.Max(work.Top + 8, work.Bottom - Height - 24);
        }
        catch { /* 位置失败用系统默认 */ }

        if (!AppServices.IsInitialized) return;
        if (!_subscribed)
        {
            _subscribed = true;
            try { Duty.Changed += OnDutyChanged; } catch (Exception ex) { Log.Error("清单窗口订阅值日变更失败", ex); }
        }
        _midnightTimer.Start();
        Rebuild();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        try { _midnightTimer.Stop(); } catch { /* ignore */ }
        if (!_subscribed) return;
        _subscribed = false;
        try { Duty.Changed -= OnDutyChanged; } catch { /* ignore */ }
    }

    private void OnDutyChanged(object? sender, EventArgs e)
    {
        try { AppServices.RunOnUi(() => Dispatcher.BeginInvoke(new Action(Rebuild), DispatcherPriority.Background)); }
        catch (Exception ex) { Log.Error("清单窗口刷新失败", ex); }
    }

    /// <summary>零点自动关闭：日期一变就关闭窗口（勾选状态本身按日期存储，新的一天从零开始）。</summary>
    private void OnMidnightTick(object? sender, EventArgs e)
    {
        if (DateOnly.FromDateTime(DateTime.Now) == _date) return;
        _midnightTimer.Stop();
        try { Close(); } catch { /* ignore */ }
    }

    private void Rebuild()
    {
        if (!AppServices.IsInitialized) return;
        _building = true;
        try
        {
            var view = Duty.GetChecklist(_date);
            DateText.Text = $"{_date:yyyy年M月d日} {WeekdayText(_date.DayOfWeek)} · 当天有效";
            GroupText.Text = view.IsPaused
                ? "今日值日暂停"
                : string.IsNullOrWhiteSpace(view.GroupName) ? "未配置值日安排" : view.GroupName;
            ProgressText.Text = view.IsEmpty
                ? "今天没有值日任务"
                : $"已完成 {view.DoneCount} / {view.TotalCount} 项" + (view.IsComplete ? " · 全部完成 ✓" : "");
            ProgressBar.Maximum = Math.Max(1, view.TotalCount);
            ProgressBar.Value = view.DoneCount;
            CheckAllButton.IsEnabled = view.TotalCount > 0 && view.DoneCount < view.TotalCount;
            UncheckAllButton.IsEnabled = view.TotalCount > 0 && view.DoneCount > 0;

            ItemsHost.Children.Clear();
            if (view.IsEmpty)
            {
                ItemsHost.Children.Add(new Border
                {
                    Style = FindResource("ChecklistItemCard") as Style,
                    Child = new TextBlock
                    {
                        Text = view.IsPaused
                            ? "今天值日已暂停（或今天没有值日安排）。"
                            : "今天没有可勾选的值日岗位：请先在「值日与轮值」里配置岗位与分组，或检查今天是否被暂停。",
                        FontFamily = FindResource("Font.Regular") as FontFamily,
                        FontSize = 13,
                        Foreground = FindResource("Brush.TextSecondary") as Brush ?? Brushes.Gray,
                        TextWrapping = TextWrapping.Wrap
                    }
                });
            }
            else
            {
                foreach (var task in view.Items)
                {
                    var border = new Border { Style = FindResource("ChecklistItemCard") as Style };
                    if (task.Done) border.Opacity = 0.72;
                    var panel = new StackPanel();

                    var check = new CheckBox
                    {
                        Style = FindResource("ChecklistCheckBox") as Style,
                        IsChecked = task.Done,
                        Content = task.TaskName + (task.Done ? "　✓ 已完成" : ""),
                        Tag = task.TaskId
                    };
                    var taskId = task.TaskId;
                    check.Checked += (_, _) => OnItemToggled(taskId, true);
                    check.Unchecked += (_, _) => OnItemToggled(taskId, false);
                    panel.Children.Add(check);

                    panel.Children.Add(new TextBlock
                    {
                        Text = "成员：" + task.MembersText,
                        FontFamily = FindResource("Font.Regular") as FontFamily,
                        FontSize = 12.5,
                        Foreground = FindResource("Brush.TextSecondary") as Brush ?? Brushes.Gray,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(24, 4, 0, 0)
                    });
                    border.Child = panel;
                    ItemsHost.Children.Add(border);
                }
            }

            HintText.Text = "全部勾选后，当天值日的每位同学计为“完成 1 次值日”（仪表盘「本学期值日统计」可查看）。\n" +
                            "清单每天 00:00 自动关闭并重置，次日放学后重新出现；关闭后当天不会自动再弹，可从值日窗口再次打开。";
        }
        catch (Exception ex)
        {
            Log.Error("构建今日值日清单失败", ex);
        }
        finally
        {
            _building = false;
        }
    }

    private void OnItemToggled(string taskId, bool done)
    {
        if (_building) return;
        try
        {
            _building = true;
            Duty.SetChecklistItem(_date, taskId, done);
        }
        catch (Exception ex)
        {
            Log.Error("保存值日清单勾选失败", ex);
        }
        finally
        {
            _building = false;
        }
        // 由 Changed 事件触发重建（Dispatcher 异步），这里不再直接重建，避免在 CheckBox 事件中清空自身。
        Dispatcher.BeginInvoke(new Action(Rebuild), DispatcherPriority.Background);
    }

    private void OnCheckAllClick(object sender, RoutedEventArgs e) => Guard("全部勾选", () => Duty.SetChecklistAll(_date, true));

    private void OnUncheckAllClick(object sender, RoutedEventArgs e) => Guard("全部撤销", () => Duty.SetChecklistAll(_date, false));

    private void OnOpenDutyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (AppServices.IsInitialized) AppServices.Current.ShowDutyWindow();
            Close();
        }
        catch (Exception ex)
        {
            Log.Error("从清单窗口打开值日窗口失败", ex);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private static void Guard(string action, Action body)
    {
        try
        {
            if (!AppServices.IsInitialized) return;
            body();
        }
        catch (Exception ex)
        {
            Log.Error($"值日清单「{action}」失败", ex);
            MessageBox.Show($"{action}失败：{ex.Message}", "ClassPilot", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string WeekdayText(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "星期一",
        DayOfWeek.Tuesday => "星期二",
        DayOfWeek.Wednesday => "星期三",
        DayOfWeek.Thursday => "星期四",
        DayOfWeek.Friday => "星期五",
        DayOfWeek.Saturday => "星期六",
        _ => "星期日"
    };
}
