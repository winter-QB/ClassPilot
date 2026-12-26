using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;

namespace ClassPilot.Views;

/// <summary>v1.10.0：全屏大字抽签，仍复用公平抽签服务；可给本次结果 +1 分。
/// v1.16：开启“不重复轮转池”时，顶部显示当前轮次与“本轮还剩 N 人”，抽完提示下一次开启新一轮。</summary>
public partial class BigPickWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(55) };
    private Roster? _roster;
    private PickResult? _result;
    private int _ticksLeft;

    public BigPickWindow()
    {
        InitializeComponent();
        _timer.Tick += OnTick;
        Loaded += OnLoaded;
        Closed += (_, _) => _timer.Stop();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _roster = AppServices.Current.Rosters.Get(AppServices.Current.Settings.Current.ActiveRosterId)
                  ?? AppServices.Current.Rosters.Active
                  ?? AppServices.Current.Rosters.Rosters.FirstOrDefault();
        RosterLabel.Text = _roster is null
            ? "还没有可用的花名册"
            : $"{_roster.Name} · 大屏抽签";
        StartButton.IsEnabled = _roster is not null;
        UpdateCycleLabel();
    }

    private void OnStartClick(object sender, RoutedEventArgs e) => StartRoll();
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    /// <summary>v1.16：刷新“第 K 轮 · 本轮还剩 N 人”提示（关闭轮转池时说明走旧算法）。</summary>
    private void UpdateCycleLabel()
    {
        try
        {
            if (!AppServices.IsInitialized) return;
            var svc = AppServices.Current;
            if (!svc.Settings.Current.PickRotationPoolEnabled)
            {
                CycleLabel.Text = "当前：旧版间隔抽签（不重复轮转池已关闭）";
                return;
            }
            var cycle = svc.Picker.CycleNumber;
            var remaining = svc.Picker.CycleRemainingCount;
            if (cycle <= 0) { CycleLabel.Text = ""; return; }
            CycleLabel.Text = remaining <= 0
                ? $"不重复轮转池 · 第 {cycle} 轮已抽完，下次抽签开启第 {cycle + 1} 轮"
                : $"不重复轮转池 · 第 {cycle} 轮 · 本轮还剩 {remaining} 人";
        }
        catch (Exception ex)
        {
            Log.Error("刷新大屏抽签轮次提示失败", ex);
        }
    }

    private void StartRoll()
    {
        if (_roster is null || _roster.Students.Count == 0)
        {
            MessageBox.Show(this, "还没有可抽签的学生，请先导入花名册。", "大屏抽签", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        // 滚动期间不抽签、不广播，避免平时的小气泡抢在大屏结果前冒出来。
        _result = null;
        PointButton.Visibility = Visibility.Collapsed;
        PointButton.IsEnabled = true;
        HintText.Text = "正在抽取…";
        StartButton.IsEnabled = false;
        _ticksLeft = 34;
        _timer.Start();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        _roster = _roster ?? AppServices.Current.Rosters.Active;
        var list = _roster?.SortedStudents();
        if (list is null || list.Count == 0)
        {
            _timer.Stop();
            // v1.15 U10：滚动期间名单被清空也要恢复开始按钮，避免永久禁用。
            HintText.Text = "还没有可抽签的学生，请先导入花名册。";
            StartButton.IsEnabled = true;
            return;
        }
        if (_ticksLeft > 0)
        {
            var s = list[Random.Shared.Next(list.Count)];
            NameText.Text = s.DisplayName;
            IdText.Text = s.DisplayId == "—" ? "" : s.DisplayId;
            _ticksLeft--;
            return;
        }

        _timer.Stop();
        try
        {
            // 动画结束才真正抽签，并且不广播小气泡；结果由大屏自己展示。
            _result = AppServices.Current.Picker.Pick(_roster?.Id, announce: false);
        }
        catch (Exception ex)
        {
            Log.Error("大屏抽签失败", ex);
            HintText.Text = ex.Message;
            StartButton.IsEnabled = true;
            return;
        }
        if (_result is null)
        {
            // v1.15 U10：Pick 返回 null（如名单为空/抽签被跳过）时恢复开始按钮并提示，不能永久禁用。
            HintText.Text = "抽签没有结果，请重试";
            StartButton.IsEnabled = true;
            return;
        }
        NameText.Text = _result.Student.DisplayName;
        IdText.Text = _result.Student.HasId ? _result.Student.DisplayId : "";
        HintText.Text = "抽中的是";
        try
        {
            var picker = AppServices.Current.Picker;
            if (AppServices.Current.Settings.Current.PickRotationPoolEnabled && picker.CycleNumber > 0)
            {
                var left = picker.CycleRemainingCount;
                HintText.Text = left <= 0
                    ? $"抽中的是 · 第 {picker.CycleNumber} 轮已抽完，下次抽签开启第 {picker.CycleNumber + 1} 轮"
                    : $"抽中的是 · 第 {picker.CycleNumber} 轮 · 本轮还剩 {left} 人";
            }
        }
        catch (Exception ex) { Log.Error("刷新大屏抽签剩余人数失败", ex); }
        UpdateCycleLabel();
        StartButton.IsEnabled = true;
        SetButtonText(StartButton, "再抽一次");
        PointButton.Visibility = _result.Student.IsValid ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnPointClick(object sender, RoutedEventArgs e)
    {
        if (_result is null || PointButton.IsEnabled == false) return;
        try
        {
            var roster = AppServices.Current.Rosters.Get(_result.Roster.Id) ?? _roster;
            var s = roster?.Students.FirstOrDefault(x => x.Key == _result.Student.Key);
            if (roster is null || s is null) return;
            s.Points += 1;
            AppServices.Current.Rosters.Update(roster);
            PointButton.IsEnabled = false;
            SetButtonText(PointButton, "已 +1 分");
        }
        catch (Exception ex)
        {
            Log.Error("大屏抽签加分失败", ex);
        }
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        else if (e.Key == Key.Space && StartButton.IsEnabled) { StartRoll(); e.Handled = true; }
    }

    private static void SetButtonText(System.Windows.Controls.Button button, string text)
    {
        if (button.Content is System.Windows.Controls.TextBlock tb) tb.Text = text;
        else button.Content = text;
    }
}
