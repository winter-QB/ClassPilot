using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ClassPilot.Core.BigScreen;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;

namespace ClassPilot.Views;

/// <summary>
/// v1.16.0 设置窗口「大屏模式」分区（独立 partial 文件，避免改动大型的 SettingsWindow.Sections.cs）。
/// 内容：自动进入总开关、午间自动开关（午间起止时间来自课堂时段设置）、自定义时段列表（名称/开始/结束/启用/删除/添加）、
/// 手动进入大屏按钮与退出说明。设置由 BigScreenService 自己持久化到 board-settings.json。
/// </summary>
public partial class SettingsWindow
{
    private List<BigScreenSlot> _bigScreenDraft = new();
    private StackPanel? _bigScreenListHost;
    private TextBlock? _bigScreenHint;
    private string? _bigScreenHintNote;

    // =========================================================================
    // 分区构建
    // =========================================================================

    private FrameworkElement BuildBigScreenSection()
    {
        if (!AppServices.IsInitialized)
            return SectionFrame("大屏模式", "服务尚未初始化，无法读取大屏设置。");

        var svc = AppServices.Current.BigScreen;
        var s = svc.Settings;
        _bigScreenDraft = s.Slots.Select(x => x.Clone()).ToList();
        _bigScreenHintNote = null;
        _bigScreenListHost = new StackPanel();
        _bigScreenHint = new TextBlock
        {
            FontFamily = FontRegular,
            FontSize = 12,
            Foreground = TextSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            LineHeight = 19,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight
        };
        var listEditor = new StackPanel();
        listEditor.Children.Add(_bigScreenListHost);
        var addButton = new Button
        {
            Content = "+ 添加时段",
            Style = StyleRes("SettingGhostButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 0)
        };
        addButton.Click += (_, _) => AddBigScreenSlot();
        listEditor.Children.Add(addButton);
        listEditor.Children.Add(_bigScreenHint);
        RebuildBigScreenSlotList();

        var (lunchStart, lunchEnd) = svc.GetLunchTimes();
        var lunchInfo = $"当前午间时段：{lunchStart}–{lunchEnd}（来自「课堂时段设置」，与生日庆祝共用）。" +
                        $"午间自动开启时，在此时段内会自动进入大屏；若该时段不是你们学校的午休时间，请到「课堂时段设置」修改。";

        return SectionFrame("大屏模式",
            "把教室一体机 / 投影变成实时班级看板：全屏显示班级名、时钟、当前状态、今日课表、值日值周、重要倒计时、今日生日与班级纪念日、最近抽签、小组积分榜和最近传旨，并可一键进入传旨、班级小站或其它功能。",
            Card(
                Row("自动进入大屏", "总开关：允许大屏在午间和下方自定义时段自动打开；关闭后只是不再自动弹出，仍可随时手动进入。",
                    Toggle(s.Enabled, v => svc.UpdateSettings(x => x.Enabled = v))),
                Divider(),
                Row("午间自动进入", "午间时段内自动显示大屏；关闭后午间不再自动进入（如只想在自定义时段显示，可关掉这里再添加自己的时段）。",
                    Toggle(s.LunchAuto, v => svc.UpdateSettings(x => x.LunchAuto = v))),
                Divider(),
                FullRow("午间时段（只读）", lunchInfo,
                    ButtonRow(ActionButton("打开课堂时段设置…", () => AppServices.Current.ShowPeriodSettings())))
            ),
            Card(
                FullRow("自定义进入时段",
                    "每天生效。开始/结束用 24 小时制 HH:mm（如 07:20）；结束早于开始表示跨午夜（如 23:00–00:30）；开始与结束相同则不会自动进入。名称可不填（显示为“自定义时段 N”）。多个时段重叠时也只会打开一个大屏。",
                    listEditor)
            ),
            Card(
                Row("立即进入大屏", "手动进入不受上方开关与时段限制；大屏打开时再次从菜单/托盘/IPC 触发会退出。",
                    ActionButton("进入大屏", () => AppServices.Current.ShowBigScreen(), primary: true)),
                Divider(),
                FullRow("退出与自动弹出规则",
                    "• 退出方式：右上角「退出大屏」按钮、Esc、Ctrl+Shift+B、Alt+F4；关闭大屏只关闭看板窗口，不会退出 ClassPilot。\n" +
                    "• 时段内手动退出后，本轮时段内不会立刻重新弹出；时段结束、下一个时段开始或手动再次进入即可。\n" +
                    "• 其它入口：托盘菜单「教室大屏」、主菜单「教室大屏」、命令行 --cmd bigscreen。",
                    null)
            ));
    }

    // =========================================================================
    // 列表编辑
    // =========================================================================

    private void RebuildBigScreenSlotList()
    {
        if (_bigScreenListHost is null) return;
        _bigScreenListHost.Children.Clear();

        var header = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        AddBigScreenHeaderCell(header, "名称（可选）", 0);
        AddBigScreenHeaderCell(header, "开始 HH:mm", 1);
        AddBigScreenHeaderCell(header, "结束 HH:mm", 2);
        AddBigScreenHeaderCell(header, "启用", 3);
        AddBigScreenHeaderCell(header, "", 4);
        _bigScreenListHost.Children.Add(header);

        if (_bigScreenDraft.Count == 0)
        {
            _bigScreenListHost.Children.Add(new TextBlock
            {
                Text = "还没有自定义时段。点击下方「+ 添加时段」，例如：早读看板 07:20–07:40、午间 12:05–12:50、放学前总结 17:25–17:35。",
                FontFamily = FontRegular,
                FontSize = 12.5,
                Foreground = TextTertiary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 6)
            });
        }
        else
        {
            foreach (var slot in _bigScreenDraft)
                _bigScreenListHost.Children.Add(BuildBigScreenSlotRow(slot));
        }
        UpdateBigScreenHint();
    }

    private static void AddBigScreenHeaderCell(Grid header, string text, int column)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = 11.5,
            Foreground = Brushes.Gray,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        Grid.SetColumn(block, column);
        header.Children.Add(block);
    }

    private FrameworkElement BuildBigScreenSlotRow(BigScreenSlot slot)
    {
        var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 名称（可空；失焦或 Enter 提交）
        var nameBox = new TextBox
        {
            Text = slot.Name,
            Style = StyleRes("Input.TextBox"),
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = "时段名称，可不填（留空显示为“自定义时段 N”）"
        };
        nameBox.LostFocus += (_, _) => CommitBigScreenName(slot, nameBox);
        nameBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            CommitBigScreenName(slot, nameBox);
            e.Handled = true;
        };
        Grid.SetColumn(nameBox, 0);
        row.Children.Add(nameBox);

        // 开始时间
        var startBox = BuildBigScreenTimeBox(slot.Start, "开始时间 HH:mm（例如 07:20）", (box) => CommitBigScreenTime(slot, box, isStart: true));
        Grid.SetColumn(startBox, 1);
        row.Children.Add(startBox);

        // 结束时间
        var endBox = BuildBigScreenTimeBox(slot.End, "结束时间 HH:mm（早于开始表示跨午夜）", (box) => CommitBigScreenTime(slot, box, isStart: false));
        Grid.SetColumn(endBox, 2);
        row.Children.Add(endBox);

        // 启用
        var enabled = new CheckBox
        {
            IsChecked = slot.Enabled,
            Content = "启用",
            Style = StyleRes("ToggleSwitch"),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        enabled.Checked += (_, _) => SetBigScreenSlotEnabled(slot, true);
        enabled.Unchecked += (_, _) => SetBigScreenSlotEnabled(slot, false);
        Grid.SetColumn(enabled, 3);
        row.Children.Add(enabled);

        // 删除
        var delete = new Button
        {
            Content = "删除",
            Style = StyleRes("SettingGhostButton"),
            Padding = new Thickness(12, 4, 12, 4),
            Margin = new Thickness(6, 0, 0, 0)
        };
        delete.Click += (_, _) => DeleteBigScreenSlot(slot);
        Grid.SetColumn(delete, 4);
        row.Children.Add(delete);

        return row;
    }

    private TextBox BuildBigScreenTimeBox(string text, string toolTip, Action<TextBox> commit)
    {
        var box = new TextBox
        {
            Text = text,
            Style = StyleRes("Input.TextBox"),
            VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            MaxLength = 5,
            ToolTip = toolTip,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        box.LostFocus += (_, _) => commit(box);
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            commit(box);
            e.Handled = true;
        };
        return box;
    }

    private void CommitBigScreenName(BigScreenSlot slot, TextBox box)
    {
        var name = (box.Text ?? "").Trim();
        if (name.Length > 40) name = name[..40];
        if (string.Equals(box.Text, name, StringComparison.Ordinal) && name == slot.Name) return;
        box.Text = name;
        if (name == slot.Name) return;
        slot.Name = name;
        _bigScreenHintNote = null;
        SaveBigScreenDraft(rebuildList: false);
    }

    private void CommitBigScreenTime(BigScreenSlot slot, TextBox box, bool isStart)
    {
        var previous = isStart ? slot.Start : slot.End;
        if (!BigScreenTime.TryParse(box.Text, out var parsed))
        {
            box.Text = previous;
            _bigScreenHintNote = "时间格式应为 HH:mm（00:00–23:59），已恢复为原值。";
            UpdateBigScreenHint();
            return;
        }
        var normalized = BigScreenTime.Format(parsed);
        box.Text = normalized;
        if (normalized == previous) return;
        if (isStart) slot.Start = normalized; else slot.End = normalized;
        _bigScreenHintNote = null;
        SaveBigScreenDraft(rebuildList: false);
    }

    private void SetBigScreenSlotEnabled(BigScreenSlot slot, bool value)
    {
        if (slot.Enabled == value) return;
        slot.Enabled = value;
        _bigScreenHintNote = null;
        SaveBigScreenDraft(rebuildList: false);
    }

    private void AddBigScreenSlot()
    {
        Guard("添加大屏时段", () =>
        {
            if (!AppServices.IsInitialized) return;
            if (_bigScreenDraft.Count >= BigScreenSettings.MaxSlots)
            {
                Info($"最多添加 {BigScreenSettings.MaxSlots} 个自定义时段。");
                return;
            }
            _bigScreenDraft.Add(new BigScreenSlot { Name = "", Start = "08:00", End = "08:40", Enabled = true });
            _bigScreenHintNote = null;
            SaveBigScreenDraft(rebuildList: true);
        });
    }

    private void DeleteBigScreenSlot(BigScreenSlot slot)
    {
        var display = string.IsNullOrWhiteSpace(slot.Name) ? "未命名时段" : slot.Name;
        var confirm = MessageBox.Show($"确定删除时段“{display}”（{slot.Start}–{slot.End}）吗？", "删除大屏时段",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;
        _bigScreenDraft.Remove(slot);
        _bigScreenHintNote = null;
        SaveBigScreenDraft(rebuildList: true);
    }

    /// <summary>把草稿写回 BigScreenService（立即持久化到 board-settings.json，并触发一次调度检查）。</summary>
    private void SaveBigScreenDraft(bool rebuildList)
    {
        Guard("保存大屏设置", () =>
        {
            if (!AppServices.IsInitialized) return;
            var svc = AppServices.Current.BigScreen;
            var slots = _bigScreenDraft.Select(x => x.Clone()).ToList();
            svc.UpdateSettings(x => x.Slots = slots);
            // Normalize 可能补了 Id / 规范了名称时间：用保存后的结果同步草稿
            _bigScreenDraft = svc.Settings.Slots.Select(x => x.Clone()).ToList();
            if (rebuildList) RebuildBigScreenSlotList();
            else UpdateBigScreenHint();
        });
    }

    /// <summary>刷新列表下方的提示：时间相同不会进入、与午间/其它时段重叠只会打开一个大屏。</summary>
    private void UpdateBigScreenHint()
    {
        if (_bigScreenHint is null) return;
        var lines = new List<string>();
        if (!string.IsNullOrEmpty(_bigScreenHintNote)) lines.Add(_bigScreenHintNote!);

        foreach (var slot in _bigScreenDraft)
        {
            if (BigScreenTime.TryParse(slot.Start, out var s) && BigScreenTime.TryParse(slot.End, out var e) && s == e)
            {
                var name = string.IsNullOrWhiteSpace(slot.Name) ? "未命名时段" : slot.Name;
                lines.Add($"提示：「{name}」的开始与结束时间相同（{slot.Start}），不会自动进入。");
            }
        }

        if (AppServices.IsInitialized)
        {
            try
            {
                var svc = AppServices.Current.BigScreen;
                var (lunchStart, lunchEnd) = svc.GetLunchTimes();
                var probe = new BigScreenSettings { Enabled = true, LunchAuto = svc.Settings.LunchAuto, Slots = _bigScreenDraft.Select(x => x.Clone()).ToList() };
                var windows = BigScreenSchedule.ResolveWindows(probe, lunchStart, lunchEnd);
                var overlaps = BigScreenSchedule.FindOverlaps(windows);
                foreach (var (a, b) in overlaps)
                    lines.Add($"提示：「{windows[a].Name}」（{BigScreenTime.Format(windows[a].Start)}–{BigScreenTime.Format(windows[a].End)}）与「{windows[b].Name}」（{BigScreenTime.Format(windows[b].Start)}–{BigScreenTime.Format(windows[b].End)}）时间重叠，重叠期间只会打开一个大屏。");
                if (overlaps.Count > 0) lines.Add("      重叠时段内手动退出后，会等到其中最晚结束的那一轮结束后才恢复自动进入。");
            }
            catch (Exception ex)
            {
                Log.Warn($"计算大屏时段重叠提示失败：{ex.Message}");
            }
        }

        if (_bigScreenDraft.Count == 0)
            lines.Add("当前只使用午间自动进入（若「午间自动进入」已关闭，则没有任何自动进入时段，只能手动进入大屏）。");

        _bigScreenHint.Foreground = _bigScreenHintNote is not null && lines.Count == 1 ? Brushes.OrangeRed : TextSecondary;
        _bigScreenHint.Text = string.Join("\n", lines);
    }
}
