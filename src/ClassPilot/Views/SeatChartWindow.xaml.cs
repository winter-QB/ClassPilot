using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;
using ClassPilot.Core.Seating;
using Microsoft.Win32;

namespace ClassPilot.Views;

public partial class SeatChartWindow : Window
{
    private SeatChartSettings _cfg = new();
    private Roster? _roster;
    private string? _selectedTag;
    // 撤销快照只记录“座位安排”相关字段；提醒设置、讲台方向、护法开关等偏好不进撤销栈。
    private readonly Stack<SeatArrangementSnapshot> _undo = new();
    private bool _loading;
    private bool _ready;

    private static readonly SolidColorBrush Brand = new(Color.FromRgb(0x31, 0x7F, 0xFF));
    private static readonly SolidColorBrush Ink = new(Color.FromRgb(0x1F, 0x23, 0x29));
    private static readonly SolidColorBrush Muted = new(Color.FromRgb(0x8A, 0x93, 0xA3));
    private static readonly SolidColorBrush Line = new(Color.FromRgb(0xD9, 0xE2, 0xF0));

    public SeatChartWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private static AppServices Svc => AppServices.Current;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_ready) return;
        _ready = true;
        try
        {
            _loading = true;
            _cfg = Svc.Settings.Current.SeatChart.Clone();
            _cfg.Normalize();
            RosterCombo.ItemsSource = Svc.Rosters.Rosters.ToList();
            _roster = ResolveRoster(_cfg.RosterId);
            RosterCombo.SelectedItem = _roster;
            if (_roster is not null) _cfg.RosterId = _roster.Id;
            var anchor = _cfg.ReminderAnchorDate ?? Svc.Settings.Current.SemesterFirstWeekMonday ?? SeatChartLogic.WeekMonday(DateOnly.FromDateTime(DateTime.Today));
            _cfg.ReminderAnchorDate = anchor;

            LayoutBox.Text = _cfg.LayoutPattern;
            RowsBox.Text = _cfg.RowCount.ToString();
            SetComboTag(ColumnDirectionCombo, _cfg.ColumnDirection.ToString());
            SetComboTag(RowModeCombo, _cfg.RowMode.ToString());
            SetComboTag(RowDirectionCombo, _cfg.RowDirection.ToString());
            SetComboTag(ReminderModeCombo, _cfg.ReminderMode.ToString());
            SetComboTag(ReminderDayCombo, _cfg.ReminderDay.ToString());
            ReminderCheck.IsChecked = _cfg.ReminderEnabled;
            ReminderIntervalBox.Text = _cfg.ReminderIntervalWeeks.ToString();
            ReminderAnchorDate.SelectedDate = anchor.ToDateTime(TimeOnly.MinValue);
            SetComboTag(LeftGuardianCountCombo, (_cfg.LeftGuardianEnabled ? _cfg.LeftGuardianCount : 0).ToString());
            SetComboTag(RightGuardianCountCombo, (_cfg.RightGuardianEnabled ? _cfg.RightGuardianCount : 0).ToString());
            LeftGuardianCheck.IsChecked = _cfg.LeftGuardianEnabled;
            RightGuardianCheck.IsChecked = _cfg.RightGuardianEnabled;
            PodiumBottomCheck.IsChecked = _cfg.PodiumAtBottom;
            _loading = false;

            RefreshStudentCombo();
            if (_cfg.Seats.Count == 0 && _roster is not null)
            {
                FillRoster();
            }
            RefreshPreview();
            RefreshReminderStatus();
        }
        catch (Exception ex)
        {
            _loading = false;
            Log.Error("加载座位表窗口失败", ex);
            FooterStatus.Text = "加载失败：" + ex.Message;
        }
    }

    private void FillRoster()
    {
        if (_roster is null) return;
        var students = _roster.SortedStudents().Select(s => (s.Key, s.DisplayName)).ToList();
        SeatChartLogic.FillFromRoster(_cfg, students);
    }

    /// <summary>在下拉框现有项里按 Id 找花名册（RosterService 返回克隆，不能用引用相等）。</summary>
    private Roster? ResolveRoster(string? rosterId)
    {
        var items = RosterCombo.Items.OfType<Roster>().ToList();
        return items.FirstOrDefault(r => string.Equals(r.Id, rosterId, StringComparison.Ordinal))
               ?? items.FirstOrDefault(r => string.Equals(r.Id, Svc.Rosters.Active?.Id, StringComparison.Ordinal))
               ?? items.FirstOrDefault();
    }

    /// <summary>把 _cfg 的当前值同步回所有相关控件（撤销后调用，保证界面与配置一致）。</summary>
    private void SyncControlsFromConfig()
    {
        _loading = true;
        try
        {
            RosterCombo.SelectedItem = _roster;
            LayoutBox.Text = _cfg.LayoutPattern;
            RowsBox.Text = _cfg.RowCount.ToString();
            SetComboTag(ColumnDirectionCombo, _cfg.ColumnDirection.ToString());
            SetComboTag(RowModeCombo, _cfg.RowMode.ToString());
            SetComboTag(RowDirectionCombo, _cfg.RowDirection.ToString());
            SetComboTag(ReminderModeCombo, _cfg.ReminderMode.ToString());
            SetComboTag(ReminderDayCombo, _cfg.ReminderDay.ToString());
            ReminderCheck.IsChecked = _cfg.ReminderEnabled;
            ReminderIntervalBox.Text = _cfg.ReminderIntervalWeeks.ToString();
            ReminderAnchorDate.SelectedDate = _cfg.ReminderAnchorDate?.ToDateTime(TimeOnly.MinValue);
            SetComboTag(LeftGuardianCountCombo, (_cfg.LeftGuardianEnabled ? _cfg.LeftGuardianCount : 0).ToString());
            SetComboTag(RightGuardianCountCombo, (_cfg.RightGuardianEnabled ? _cfg.RightGuardianCount : 0).ToString());
            LeftGuardianCheck.IsChecked = _cfg.LeftGuardianEnabled;
            RightGuardianCheck.IsChecked = _cfg.RightGuardianEnabled;
            PodiumBottomCheck.IsChecked = _cfg.PodiumAtBottom;
        }
        finally
        {
            _loading = false;
        }
    }

    private void RefreshStudentCombo()
    {
        StudentCombo.ItemsSource = _roster?.SortedStudents().ToList();
    }

    private void SetComboTag(ComboBox cb, string tag)
    {
        foreach (var item in cb.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                cb.SelectedItem = item;
                return;
            }
        }
        cb.SelectedIndex = 0;
    }

    private string? ComboTag(ComboBox cb) => (cb.SelectedItem as ComboBoxItem)?.Tag as string;

    private void Persist()
    {
        if (_loading) return;
        try
        {
            var snapshot = _cfg.Clone();
            Svc.Settings.Update(s => s.SeatChart = snapshot);
            Svc.Settings.Save();
        }
        catch (Exception ex)
        {
            Log.Error("保存座位表设置失败", ex);
        }
    }

    private void OnRosterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        var previousRosterId = _cfg.RosterId;
        _roster = RosterCombo.SelectedItem as Roster;
        var newRosterId = _roster?.Id ?? "";
        if (!string.Equals(previousRosterId, newRosterId, StringComparison.Ordinal) &&
            (_cfg.Seats.Count > 0 || _cfg.GuardianSeats.Count > 0))
        {
            // 旧座位记录的是旧花名册学生的 Key/姓名；换名单后必须重填或清空，不能继续显示旧名单的人。
            // 先 PushUndo 再改 RosterId：撤销时恢复到旧花名册 + 旧座位，而不是新名单配旧座位。
            PushUndo();
            var refill = _roster is not null && MessageBox.Show(
                "已切换花名册。是否用新花名册的学生重新填入座位？\n\n选“是”按新名单重排（可撤销）；选“否”清空现有座位，改为手动安排。",
                "切换花名册", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) == MessageBoxResult.Yes;
            _cfg.GuardianSeats.Clear();
            _cfg.Seats.Clear();
            _selectedTag = null;
            if (refill && _roster is not null) FillRoster();
        }
        _cfg.RosterId = newRosterId;
        _cfg.Normalize();
        RefreshStudentCombo();
        Persist();
        RefreshPreview();
    }

    private void OnApplyLayoutClick(object sender, RoutedEventArgs e)
    {
        var pattern = LayoutBox.Text?.Trim() ?? "";
        var cols = SeatChartLogic.ParseColumns(pattern);
        if (cols.Count == 0)
        {
            MessageBox.Show("布局里至少要有一个 1–9 的列号，例如 6|54|32|1。", "座位表", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!int.TryParse(RowsBox.Text?.Trim(), out var rows) || rows < 1 || rows > 16)
        {
            MessageBox.Show("排数请在 1–16 之间。", "座位表", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        PushUndo();
        _cfg.LayoutPattern = SeatChartLogic.NormalizePattern(pattern);
        _cfg.RowCount = rows;
        _cfg.Normalize();
        LayoutBox.Text = _cfg.LayoutPattern;
        Persist();
        RefreshPreview();
        FooterStatus.Text = $"已应用布局：{cols.Count} 列、{rows} 排";
    }

    private void OnFillFromRosterClick(object sender, RoutedEventArgs e)
    {
        if (_roster is null)
        {
            MessageBox.Show("请先选择花名册。", "座位表", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        PushUndo();
        _cfg.GuardianSeats.Clear();
        FillRoster();
        Persist();
        _selectedTag = null;
        RefreshPreview();
        FooterStatus.Text = "已按花名册顺序填入；可以用轮换或手动交换继续调整。";
    }

    private void OnRotationOptionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _cfg.ColumnDirection = Enum.TryParse<SeatOverallDirection>(ComboTag(ColumnDirectionCombo), true, out var cd) ? cd : SeatOverallDirection.None;
        _cfg.RowMode = Enum.TryParse<SeatRowMode>(ComboTag(RowModeCombo), true, out var rm) ? rm : SeatRowMode.None;
        _cfg.RowDirection = Enum.TryParse<SeatRowDirection>(ComboTag(RowDirectionCombo), true, out var rd) ? rd : SeatRowDirection.Backward;
        Persist();
    }

    private void OnRotateClick(object sender, RoutedEventArgs e)
    {
        _cfg.ColumnDirection = Enum.TryParse<SeatOverallDirection>(ComboTag(ColumnDirectionCombo), true, out var cd) ? cd : SeatOverallDirection.None;
        _cfg.RowMode = Enum.TryParse<SeatRowMode>(ComboTag(RowModeCombo), true, out var rm) ? rm : SeatRowMode.None;
        _cfg.RowDirection = Enum.TryParse<SeatRowDirection>(ComboTag(RowDirectionCombo), true, out var rd) ? rd : SeatRowDirection.Backward;
        if (_cfg.ColumnDirection == SeatOverallDirection.None && _cfg.RowMode == SeatRowMode.None)
        {
            MessageBox.Show("请至少选择一种轮换规则；不轮换时可直接点两个座位交换。", "座位表", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        PushUndo();
        SeatChartLogic.ApplyRotation(_cfg);
        _cfg.LastRotationDate = DateOnly.FromDateTime(DateTime.Today);
        Persist();
        RefreshPreview();
        RefreshReminderStatus();
        FooterStatus.Text = "已执行轮换，今天剩下的时间不再提示换座位。";
    }

    private void OnUndoClick(object sender, RoutedEventArgs e)
    {
        if (_undo.Count == 0)
        {
            FooterStatus.Text = "没有可撤销的操作。";
            return;
        }
        try
        {
            // 只恢复座位安排；提醒设置、讲台方向、护法开关保持当前值
            var snap = _undo.Pop();
            snap.RestoreTo(_cfg);
            _roster = ResolveRoster(_cfg.RosterId);
            if (_roster is not null) _cfg.RosterId = _roster.Id;
            _cfg.Normalize();
            SyncControlsFromConfig();
            RefreshStudentCombo();
            Persist();
            _selectedTag = null;
            RefreshPreview();
            RefreshReminderStatus();
            FooterStatus.Text = "已撤销上一次修改。";
        }
        catch (Exception ex)
        {
            Log.Warn("撤销座位表失败：" + ex.Message);
        }
    }

    private void PushUndo()
    {
        try
        {
            _undo.Push(SeatArrangementSnapshot.Capture(_cfg));
            while (_undo.Count > 20) _undo.Pop();
        }
        catch { }
    }

    private void OnReminderUiChanged(object sender, RoutedEventArgs e) => ReadReminderUi();

    private void OnReminderDateChanged(object sender, SelectionChangedEventArgs e) => ReadReminderUi();

    private void ReadReminderUi()
    {
        if (_loading) return;
        _cfg.ReminderEnabled = ReminderCheck.IsChecked == true;
        _cfg.ReminderMode = Enum.TryParse<SeatReminderMode>(ComboTag(ReminderModeCombo), true, out var rm) ? rm : SeatReminderMode.Off;
        _cfg.ReminderDay = Enum.TryParse<DayOfWeek>(ComboTag(ReminderDayCombo), true, out var day) ? day : DayOfWeek.Monday;
        if (int.TryParse(ReminderIntervalBox.Text?.Trim(), out var interval)) _cfg.ReminderIntervalWeeks = Math.Clamp(interval, 1, 26);
        if (ReminderAnchorDate.SelectedDate is { } dt)
            _cfg.ReminderAnchorDate = DateOnly.FromDateTime(dt);
        if (_cfg.ReminderMode == SeatReminderMode.Off) _cfg.ReminderEnabled = false;
        Persist();
        RefreshReminderStatus();
    }

    private void OnMarkDoneClick(object sender, RoutedEventArgs e)
    {
        _cfg.LastRotationDate = DateOnly.FromDateTime(DateTime.Today);
        Persist();
        RefreshReminderStatus();
        FooterStatus.Text = "已标记今天换完座位。";
    }

    private void OnLayoutOptionChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _cfg.PodiumAtBottom = PodiumBottomCheck.IsChecked == true;
        _cfg.LeftGuardianEnabled = LeftGuardianCheck.IsChecked == true;
        _cfg.RightGuardianEnabled = RightGuardianCheck.IsChecked == true;
        if (int.TryParse(ComboTag(LeftGuardianCountCombo), out var lc)) _cfg.LeftGuardianCount = lc;
        if (int.TryParse(ComboTag(RightGuardianCountCombo), out var rc)) _cfg.RightGuardianCount = rc;
        _cfg.Normalize();
        Persist();
        RefreshPreview();
    }

    private void RefreshReminderStatus()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var anchor = _cfg.ReminderAnchorDate ?? Svc.Settings.Current.SemesterFirstWeekMonday;
        var desc = SeatChartLogic.DescribeReminder(_cfg);
        var due = SeatChartLogic.ShouldShowReminder(_cfg, today, anchor);
        ReminderStatusText.Text = due
            ? $"今天需要换座位（{today:MM-dd}）。完成轮换后点“执行一次轮换”或“标记今天已换”。"
            : $"当前规则：{desc}；起算周一：{(anchor?.ToString("yyyy-MM-dd") ?? "未设置")}";
    }

    private void RefreshPreview()
    {
        _cfg.Normalize();
        var cols = SeatChartLogic.ParseColumns(_cfg.LayoutPattern);
        var leftCount = _cfg.LeftGuardianEnabled ? _cfg.LeftGuardianCount : 0;
        var rightCount = _cfg.RightGuardianEnabled ? _cfg.RightGuardianCount : 0;
        var maxGuard = Math.Max(leftCount, rightCount);
        var hasGuard = leftCount > 0 || rightCount > 0;
        var podiumRows = Math.Max(1, maxGuard);
        var bodyRows = _cfg.RowCount;
        var totalRows = podiumRows + bodyRows;

        var leftOffset = hasGuard ? leftCount : 0;
        var matrixCols = new List<int>();
        var matrixCol = leftOffset;
        var lastGroup = -1;
        foreach (var c in cols)
        {
            if (lastGroup >= 0 && c.GroupIndex != lastGroup) matrixCol++;
            matrixCols.Add(matrixCol);
            lastGroup = c.GroupIndex;
            matrixCol++;
        }
        var centerFirst = leftOffset;
        var centerLast = matrixCol - 1;
        var rightOffset = matrixCol;
        var totalCols = matrixCol + rightCount;
        // v1.16：「讲台在纸张下方」= 整表旋转 180°（行、列同时镜像，与导出 SeatChartExporter 及用户示例 Sheet2 一致），
        // 讲台与学生的相对位置不变，所有文字保持正向可读。
        var flip = _cfg.PodiumAtBottom;
        int MapRow(int normalRow) => SeatChartLogic.MapDisplayRow(normalRow, totalRows, flip);
        int MapCol(int normalCol) => SeatChartLogic.MapDisplayCol(normalCol, totalCols, flip);

        SeatGrid.Children.Clear();
        SeatGrid.RowDefinitions.Clear();
        SeatGrid.ColumnDefinitions.Clear();
        for (var r = 0; r < totalRows; r++)
            // 行高也随整表镜像：正常坐标系里讲台行 52、学生行 64；倒转后讲台行在底部仍保持 52。
            SeatGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(MapRow(r) < podiumRows ? 52 : 64) });
        // 列宽先在“讲台在上”的坐标系里按角色（护法列 78 / 过道 18 / 主座位 92）算好，倒转时随整列镜像。
        var normalWidths = new double[totalCols];
        for (var c = 0; c < totalCols; c++)
        {
            var isGuardianCol = hasGuard && (c < leftOffset || c >= rightOffset);
            var isAisle = !matrixCols.Contains(c) && !isGuardianCol;
            normalWidths[c] = isAisle ? 18 : (isGuardianCol ? 78 : 92);
        }
        for (var c = 0; c < totalCols; c++)
        {
            SeatGrid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(normalWidths[MapCol(c)])
            });
        }

        if (totalCols <= 0) return;
        // Podium spanning.
        var podiumText = new TextBlock
        {
            Text = "讲 台", Foreground = Brushes.White, FontSize = 18, FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        var podiumBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x1F, 0x3A, 0x64)),
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(4, 4, 4, 4),
            Child = podiumText
        };
        // 讲台块：正常坐标系行 [0, podiumRows-1] → 映射后最上面一行是 MapRow(podiumRows-1)，占据 [bodyRows, totalRows-1]；
        // 列范围 centerFirst..centerLast 映射为 MapCol(centerLast)..MapCol(centerFirst)（倒转时左右两端互换）。
        Grid.SetRow(podiumBorder, MapRow(podiumRows - 1));
        Grid.SetRowSpan(podiumBorder, podiumRows);
        Grid.SetColumn(podiumBorder, Math.Min(MapCol(centerFirst), MapCol(centerLast)));
        Grid.SetColumnSpan(podiumBorder, Math.Max(1, centerLast - centerFirst + 1));
        SeatGrid.Children.Add(podiumBorder);

        // Guardian seats（护法位随整表旋转：讲台在下时原右护法列镜到纸张左侧、原左护法列镜到右侧，槽位行同步镜像）。
        for (var s = 0; s < maxGuard; s++)
        {
            var row = MapRow(s);
            if (s < leftCount) AddSeatBorder(row, MapCol(s), $"guard:left:{s}", SeatName(SeatChartLogic.FindGuardian(_cfg, "left", s)), true);
            if (s < rightCount) AddSeatBorder(row, MapCol(rightOffset + s), $"guard:right:{s}", SeatName(SeatChartLogic.FindGuardian(_cfg, "right", s)), true);
        }

        // Main seats：正常坐标系里第 row 排（0=靠讲台）在第 podiumRows+row 行；倒转后整表旋转 180°，列也镜像。
        for (var row = 0; row < bodyRows; row++)
        {
            var gridRow = MapRow(podiumRows + row);
            for (var col = 0; col < cols.Count; col++)
            {
                var seat = SeatChartLogic.FindSeat(_cfg, col, row);
                AddSeatBorder(gridRow, MapCol(matrixCols[col]), $"main:{col}:{row}", SeatName(seat), false);
            }
        }

        LayoutSummary.Text = $"从窗到门：{_cfg.LayoutPattern} · {cols.Count} 列 × {bodyRows} 排";
        UpdateSelectedText();
    }

    private void AddSeatBorder(int row, int col, string tag, string text, bool guardian)
    {
        var selected = tag == _selectedTag;
        var tb = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(text) ? (guardian ? "护法" : "空位") : text,
            FontSize = guardian ? 12 : 14,
            FontWeight = string.IsNullOrWhiteSpace(text) ? FontWeights.Normal : FontWeights.Medium,
            Foreground = string.IsNullOrWhiteSpace(text) ? Muted : Ink,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center,
            MaxWidth = 82
        };
        // v1.16：倒转时不再旋转文字（原来这里的 RotateTransform(180) 会让姓名倒过来），只改变座位排列。
        var border = new Border
        {
            Tag = tag,
            Child = tb,
            Margin = new Thickness(3),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(selected ? 2 : 1),
            BorderBrush = selected ? Brand : Line,
            Background = selected ? new SolidColorBrush(Color.FromRgb(0xEE, 0xF4, 0xFF)) : new SolidColorBrush(Color.FromRgb(0xFC, 0xFD, 0xFF)),
            Cursor = Cursors.Hand,
            ToolTip = guardian ? "点击选择护法位；再点另一个座位可交换" : "点击选中；再点另一个座位交换"
        };
        border.MouseLeftButtonDown += OnSeatClicked;
        Grid.SetRow(border, row);
        Grid.SetColumn(border, col);
        SeatGrid.Children.Add(border);
    }

    private static string SeatName(SeatAssignment? s) => string.IsNullOrWhiteSpace(s?.StudentName) ? "" : s!.StudentName;
    private static string SeatName(GuardianSeatAssignment? s) => string.IsNullOrWhiteSpace(s?.StudentName) ? "" : s!.StudentName;

    private void OnSeatClicked(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border border || border.Tag is not string tag) return;
        e.Handled = true;
        if (_selectedTag is null)
        {
            _selectedTag = tag;
            RefreshPreview();
            return;
        }
        if (_selectedTag == tag)
        {
            _selectedTag = null;
            RefreshPreview();
            return;
        }
        var a = _selectedTag;
        var b = tag;
        var va = GetSlot(a);
        var vb = GetSlot(b);
        if (va == vb && string.IsNullOrEmpty(va.Key))
        {
            _selectedTag = null;
            RefreshPreview();
            return;
        }
        PushUndo();
        SetSlot(a, vb);
        SetSlot(b, va);
        _selectedTag = null;
        Persist();
        RefreshPreview();
        FooterStatus.Text = "已交换两个座位。";
    }

    private (string Key, string Name) GetSlot(string tag)
    {
        var parts = tag.Split(':');
        if (parts[0] == "main" && parts.Length == 3 && int.TryParse(parts[1], out var c) && int.TryParse(parts[2], out var r))
        {
            var s = SeatChartLogic.FindSeat(_cfg, c, r);
            return (s?.StudentKey ?? "", s?.StudentName ?? "");
        }
        if (parts[0] == "guard" && parts.Length == 3 && int.TryParse(parts[2], out var slot))
        {
            var g = SeatChartLogic.FindGuardian(_cfg, parts[1], slot);
            return (g?.StudentKey ?? "", g?.StudentName ?? "");
        }
        return ("", "");
    }

    private void SetSlot(string tag, (string Key, string Name) value)
    {
        var parts = tag.Split(':');
        if (parts[0] == "main" && parts.Length == 3 && int.TryParse(parts[1], out var c) && int.TryParse(parts[2], out var r))
        {
            SeatChartLogic.SetSeat(_cfg, c, r, value.Key, value.Name);
        }
        else if (parts[0] == "guard" && parts.Length == 3 && int.TryParse(parts[2], out var slot))
        {
            _cfg.GuardianSeats.RemoveAll(g => g.Side == parts[1] && g.Slot == slot);
            if (!string.IsNullOrWhiteSpace(value.Key))
                _cfg.GuardianSeats.Add(new GuardianSeatAssignment { Side = parts[1], Slot = slot, StudentKey = value.Key, StudentName = value.Name });
        }
    }

    private void UpdateSelectedText()
    {
        if (_selectedTag is null)
        {
            SelectedSeatText.Text = "还没有选中座位";
            return;
        }
        var parts = _selectedTag.Split(':');
        if (parts[0] == "main" && parts.Length == 3 && int.TryParse(parts[1], out var c) && int.TryParse(parts[2], out var r))
        {
            var cols = SeatChartLogic.ParseColumns(_cfg.LayoutPattern);
            var num = c >= 0 && c < cols.Count ? cols[c].Number : c + 1;
            SelectedSeatText.Text = $"第 {r + 1} 排 · {num} 号列";
        }
        else if (parts[0] == "guard" && parts.Length == 3)
        {
            SelectedSeatText.Text = $"{(parts[1] == "left" ? "左" : "右")}护法位 {int.Parse(parts[2]) + 1}";
        }
    }

    private void OnAssignStudentClick(object sender, RoutedEventArgs e)
    {
        if (_selectedTag is null)
        {
            MessageBox.Show("请先在左边点一个座位。", "座位表", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (StudentCombo.SelectedItem is not Student st)
        {
            MessageBox.Show("请选择一名学生。", "座位表", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        PushUndo();
        SetSlot(_selectedTag, (st.Key, st.DisplayName));
        _selectedTag = null;
        Persist();
        RefreshPreview();
    }

    private void OnClearSeatClick(object sender, RoutedEventArgs e)
    {
        if (_selectedTag is null) return;
        PushUndo();
        SetSlot(_selectedTag, ("", ""));
        _selectedTag = null;
        Persist();
        RefreshPreview();
    }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new SaveFileDialog
            {
                Title = "导出座位表",
                Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
                FileName = $"ClassPilot-座位表-{DateTime.Now:yyyyMMdd}.xlsx",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop)
            };
            if (dlg.ShowDialog(this) != true) return;
            _cfg.Normalize();
            SeatChartExporter.Export(_cfg, dlg.FileName);
            FooterStatus.Text = "已导出：" + dlg.FileName;
            MessageBox.Show("座位表已导出。A4 横向，可在 Excel 中直接打印。", "座位表", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            Log.Error("导出座位表失败", ex);
            MessageBox.Show("导出失败：" + ex.Message, "座位表", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

}
