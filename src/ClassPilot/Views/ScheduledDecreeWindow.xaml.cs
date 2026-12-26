using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Remote;

namespace ClassPilot.Views;

/// <summary>
/// v1.16：定时传旨 + 消息模板管理窗口。
/// 左侧定时列表 / 右侧编辑表单（内容、发件人、收件对象、HH:mm、重复策略、启用、模板套用）；
/// 第二个页签管理消息模板（模板 CRUD）。蓝底白字主题，所有数据走 <see cref="ScheduledDecreeService"/>。
/// </summary>
public partial class ScheduledDecreeWindow : Window
{
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly HashSet<string> _checkedRecipientIds = new(StringComparer.Ordinal);
    private List<RemoteRecipientInfo> _recipients = new();
    private string _recipientSignature = "";
    private string _templateSignature = "";
    private string? _editingDecreeId;
    private string? _editingTemplateId;
    private bool _loading;            // 正在填充表单：忽略控件事件
    private bool _suppressListEvents; // 正在重建列表：忽略 SelectionChanged
    private bool _subscribed;

    private static ScheduledDecreeService? Service => AppServices.IsInitialized ? AppServices.Current.ScheduledDecrees : null;

    public ScheduledDecreeWindow()
    {
        InitializeComponent();
        for (var h = 0; h < 24; h++) HourBox.Items.Add(h.ToString("00"));
        for (var m = 0; m < 60; m++) MinuteBox.Items.Add(m.ToString("00"));
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    // =========================================================================
    // 生命周期
    // =========================================================================

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var svc = Service;
        if (svc is null)
        {
            DecreeStatusText.Text = "定时传旨服务尚未启动。";
            return;
        }
        svc.Changed += OnServiceChanged;
        _subscribed = true;
        _refreshTimer.Tick += OnRefreshTick;
        _refreshTimer.Start();

        RefreshRecipients();
        RefreshTemplateSelectors();
        var first = svc.Decrees.FirstOrDefault();
        RefreshDecreeList(first?.Id, loadForm: true);
        RefreshTemplateList(null, loadForm: true);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _refreshTimer.Stop();
        _refreshTimer.Tick -= OnRefreshTick;
        if (!_subscribed) return;
        _subscribed = false;
        try { var svc = Service; if (svc is not null) svc.Changed -= OnServiceChanged; } catch { /* ignore */ }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnRefreshTick(object? sender, EventArgs e)
    {
        try
        {
            RefreshRecipients();
            if (MainTabs.SelectedIndex == 1) RefreshTemplateList(_editingTemplateId, loadForm: false);
            UpdateNextFireHint();
        }
        catch (Exception ex) { Log.Error("定时传旨窗口定时刷新失败", ex); }
    }

    private void OnServiceChanged(object? sender, EventArgs e) => AppServices.RunOnUi(() =>
    {
        if (!IsLoaded) return;
        try
        {
            RefreshTemplateSelectors();
            if (MainTabs.SelectedIndex == 1) RefreshTemplateList(_editingTemplateId, loadForm: false);
            RefreshDecreeList(_editingDecreeId, loadForm: false);
            UpdateLastRunText();
            UpdateNextFireHint();
        }
        catch (Exception ex) { Log.Error("刷新定时传旨列表失败", ex); }
    });

    // =========================================================================
    // 定时传旨列表
    // =========================================================================

    private void RefreshDecreeList(string? selectId, bool loadForm)
    {
        var svc = Service;
        if (svc is null || DecreeList is null) return;
        List<DecreeListItem> items;
        try { items = svc.Decrees.Select(ToDecreeItem).ToList(); }
        catch (Exception ex) { Log.Error("读取定时传旨列表失败", ex); return; }

        _suppressListEvents = true;
        try
        {
            DecreeList.ItemsSource = items;
            DecreeList.SelectedItem = selectId is null ? null : items.FirstOrDefault(i => i.Id == selectId);
        }
        finally { _suppressListEvents = false; }

        if (!loadForm) return;
        var decree = selectId is null ? null : svc.GetDecree(selectId);
        if (decree is null) LoadDecreeIntoForm(null);
        else LoadDecreeIntoForm(decree);
    }

    private void OnDecreeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressListEvents) return;
        if (DecreeList.SelectedItem is not DecreeListItem item) return;
        var decree = Service?.GetDecree(item.Id);
        if (decree is not null) LoadDecreeIntoForm(decree);
    }

    private static string Shorten(string? text, int max)
    {
        var s = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        if (s.Length <= max) return s;
        return s[..max] + "…";
    }

    private static string RecipientLabel(ScheduledDecree d)
    {
        if (d.ToAll) return "所有人";
        if (d.RecipientIds.Count == 0) return "指定远端（未选择）";
        var names = new List<string>();
        for (var i = 0; i < d.RecipientIds.Count; i++)
            names.Add(i < d.RecipientNames.Count && !string.IsNullOrWhiteSpace(d.RecipientNames[i]) ? d.RecipientNames[i] : d.RecipientIds[i]);
        return "指定远端：" + string.Join("、", names);
    }

    private static DecreeListItem ToDecreeItem(ScheduledDecree d)
    {
        var title = string.IsNullOrWhiteSpace(d.Name) ? Shorten(d.Text, 20) : d.Name;
        if (string.IsNullOrWhiteSpace(title)) title = "（空内容）";
        var line1 = DecreeSchedule.DescribeRepeat(d) + " · " + RecipientLabel(d)
                    + (string.IsNullOrWhiteSpace(d.SenderName) ? "" : " · 发件人：" + d.SenderName);
        string status;
        if (d.IsOnceCompleted) status = "已发送（仅一次）";
        else if (!d.Enabled) status = "已停用";
        else status = "已启用";
        if (d.LastFiredAt is { } at) status += $" · 上次发送 {at:MM-dd HH:mm}";
        if (!string.IsNullOrWhiteSpace(d.LastError)) status += " · 上次失败：" + Shorten(d.LastError, 24);
        return new DecreeListItem(d.Id, title, line1, status);
    }

    // =========================================================================
    // 定时传旨表单
    // =========================================================================

    /// <summary>把一条定时传旨（null = 新建）载入表单。</summary>
    private void LoadDecreeIntoForm(ScheduledDecree? source)
    {
        _loading = true;
        try
        {
            if (source is null)
            {
                _editingDecreeId = null;
                EditorTitle.Text = "新建定时传旨";
                NameBox.Text = "";
                ContentBox.Text = "";
                SenderBox.Text = "";
                AllRadio.IsChecked = true;
                SelectedRadio.IsChecked = false;
                _checkedRecipientIds.Clear();
                HourBox.SelectedIndex = 8;
                MinuteBox.SelectedIndex = 0;
                RepeatBox.SelectedIndex = 1; // 每天
                OnceDatePicker.SelectedDate = DateTime.Today;
                SetWeekdays(Array.Empty<DayOfWeek>());
                EnabledBox.IsChecked = true;
                DecreeStatusText.Text = "";
                LastRunText.Text = "尚未保存：保存后才会出现在左侧列表并参与定时发送。";
            }
            else
            {
                _editingDecreeId = source.Id;
                EditorTitle.Text = "编辑定时传旨";
                NameBox.Text = source.Name ?? "";
                ContentBox.Text = source.Text ?? "";
                SenderBox.Text = source.SenderName ?? "";
                AllRadio.IsChecked = source.ToAll;
                SelectedRadio.IsChecked = !source.ToAll;
                _checkedRecipientIds.Clear();
                foreach (var id in source.RecipientIds ?? new List<string>())
                    if (!string.IsNullOrWhiteSpace(id)) _checkedRecipientIds.Add(id.Trim());
                var time = DecreeTime.TryParse(source.Time, out var tod) ? tod : new TimeSpan(8, 0, 0);
                HourBox.SelectedIndex = Math.Clamp(time.Hours, 0, 23);
                MinuteBox.SelectedIndex = Math.Clamp(time.Minutes, 0, 59);
                RepeatBox.SelectedIndex = Math.Clamp((int)source.Repeat, 0, 3);
                OnceDatePicker.SelectedDate = source.OnceDate is { } d ? d.ToDateTime(TimeOnly.MinValue) : DateTime.Today;
                SetWeekdays(source.DaysOfWeek ?? new List<DayOfWeek>());
                EnabledBox.IsChecked = source.Enabled;
                DecreeStatusText.Text = "";
            }
        }
        finally { _loading = false; }

        UpdateRepeatPanels();
        UpdateRecipientChecks();
        UpdateTargetState();
        UpdateLastRunText();
        UpdateNextFireHint();
    }

    private void ResetScheduleSelection()
    {
        _suppressListEvents = true;
        try { DecreeList.SelectedItem = null; } finally { _suppressListEvents = false; }
    }

    private void OnNewDecreeClick(object sender, RoutedEventArgs e)
    {
        ResetScheduleSelection();
        LoadDecreeIntoForm(null);
        try { ContentBox.Focus(); } catch { /* ignore */ }
    }

    private void OnDeleteDecreeClick(object sender, RoutedEventArgs e)
    {
        var svc = Service;
        if (svc is null) return;
        if (_editingDecreeId is null)
        {
            DecreeStatusText.Text = "当前是新建项，尚未保存，无需删除。";
            return;
        }
        var confirm = MessageBox.Show(this, "确定删除这条定时传旨吗？删除后不可恢复。", "定时传旨",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;
        try
        {
            svc.DeleteDecree(_editingDecreeId);
            var first = svc.Decrees.FirstOrDefault();
            RefreshDecreeList(first?.Id, loadForm: true);
        }
        catch (Exception ex)
        {
            Log.Error("删除定时传旨失败", ex);
            DecreeStatusText.Text = "删除失败：" + ex.Message;
        }
    }

    private void OnSaveDecreeClick(object sender, RoutedEventArgs e)
    {
        var svc = Service;
        if (svc is null) { DecreeStatusText.Text = "定时传旨服务尚未启动。"; return; }
        try
        {
            var saved = svc.SaveDecree(BuildDecreeFromForm());
            _editingDecreeId = saved.Id;
            RefreshDecreeList(saved.Id, loadForm: false);
            EditorTitle.Text = "编辑定时传旨";
            DecreeStatusText.Text = "已保存 ✓";
            UpdateLastRunText();
            UpdateNextFireHint();
        }
        catch (ArgumentException ex)
        {
            DecreeStatusText.Text = "保存失败：" + ex.Message;
        }
        catch (Exception ex)
        {
            Log.Error("保存定时传旨失败", ex);
            DecreeStatusText.Text = "保存失败：" + ex.Message;
        }
    }

    private void OnSendNowClick(object sender, RoutedEventArgs e)
    {
        var svc = Service;
        if (svc is null) return;
        if (_editingDecreeId is null)
        {
            DecreeStatusText.Text = "请先点击「保存」，再立即发送。";
            return;
        }
        try
        {
            var msg = svc.SendNow(_editingDecreeId);
            DecreeStatusText.Text = $"已立即发送 ✓（消息 #{msg.Id}；不影响定时计划）";
            UpdateLastRunText();
        }
        catch (Exception ex)
        {
            Log.Error("立即发送定时传旨失败", ex);
            DecreeStatusText.Text = "发送失败：" + ex.Message;
        }
    }

    private ScheduledDecree BuildDecreeFromForm()
    {
        var hour = Math.Clamp(HourBox.SelectedIndex < 0 ? 0 : HourBox.SelectedIndex, 0, 23);
        var minute = Math.Clamp(MinuteBox.SelectedIndex < 0 ? 0 : MinuteBox.SelectedIndex, 0, 59);
        var toAll = AllRadio.IsChecked == true;
        var ids = _checkedRecipientIds.ToList();
        var names = ids.Select(id => _recipients.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.Ordinal))?.Name ?? id).ToList();
        return new ScheduledDecree
        {
            Id = _editingDecreeId ?? "",
            Name = NameBox.Text.Trim(),
            Text = ContentBox.Text,
            SenderName = SenderBox.Text.Trim(),
            ToAll = toAll,
            RecipientIds = toAll ? new List<string>() : ids,
            RecipientNames = toAll ? new List<string>() : names,
            Time = $"{hour:00}:{minute:00}",
            Repeat = (DecreeRepeatMode)Math.Clamp(RepeatBox.SelectedIndex, 0, 3),
            OnceDate = RepeatBox.SelectedIndex == 0 && OnceDatePicker.SelectedDate is { } d ? DateOnly.FromDateTime(d) : null,
            DaysOfWeek = RepeatBox.SelectedIndex == 2 ? CollectWeekdays() : new List<DayOfWeek>(),
            Enabled = EnabledBox.IsChecked == true
        };
    }

    private void UpdateLastRunText()
    {
        if (LastRunText is null) return;
        if (_editingDecreeId is null)
        {
            if (string.IsNullOrEmpty(LastRunText.Text)) LastRunText.Text = "尚未保存。";
            return;
        }
        var d = Service?.GetDecree(_editingDecreeId);
        if (d is null) { LastRunText.Text = "尚未发送过。"; return; }
        var parts = new List<string>();
        if (d.LastFiredAt is { } at)
        {
            parts.Add("上次发送：" + at.ToString("yyyy-MM-dd HH:mm:ss") + (d.IsOnceCompleted ? "（一次性，已完成）" : ""));
        }
        else
        {
            parts.Add("尚未发送过。");
        }
        if (!string.IsNullOrWhiteSpace(d.LastError))
            parts.Add($"上次尝试 {(d.LastAttemptAt is { } att ? att.ToString("MM-dd HH:mm") : "")} 失败：{d.LastError}");
        if (d.LastAttemptAt is { } lastAttempt && d.LastFiredAt is { } fired && lastAttempt > fired && string.IsNullOrWhiteSpace(d.LastError))
            parts.Add("上次尝试：" + lastAttempt.ToString("MM-dd HH:mm:ss"));
        LastRunText.Text = string.Join("  ", parts);
    }

    // -------------------------------------------------------------------------
    // 重复策略 / 时间
    // -------------------------------------------------------------------------

    private void OnRepeatChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || RepeatBox is null || OncePanel is null || WeeklyPanel is null) return;
        UpdateRepeatPanels();
        UpdateNextFireHint();
    }

    private void UpdateRepeatPanels()
    {
        if (OncePanel is null || WeeklyPanel is null || RepeatBox is null) return;
        var index = RepeatBox.SelectedIndex;
        OncePanel.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        WeeklyPanel.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnFormDetailChanged(object sender, EventArgs e)
    {
        if (_loading) return;
        UpdateNextFireHint();
    }

    private void UpdateNextFireHint()
    {
        if (NextFireHint is null || HourBox is null || MinuteBox is null || RepeatBox is null) return;
        try
        {
            var item = BuildDecreeFromForm();
            if (!item.Enabled) { NextFireHint.Text = "（已停用：到点不会自动发送）"; return; }
            var now = DateTime.Now;
            var next = DecreeSchedule.NextOccurrence(item, now);
            if (next is null)
            {
                NextFireHint.Text = item.Repeat == DecreeRepeatMode.Once
                    ? "（该日期时间已过，不会再触发）"
                    : "（未选择星期，不会触发）";
                return;
            }
            var date = next.Value.Date;
            var day = date == now.Date ? "今天" : date == now.Date.AddDays(1) ? "明天" : next.Value.ToString("M月d日");
            NextFireHint.Text = $"下次触发：{day} {next.Value:HH:mm}";
        }
        catch
        {
            NextFireHint.Text = "";
        }
    }

    private static readonly DayOfWeek[] WeekdayOrder =
    {
        DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday
    };

    private CheckBox[] WeekdayBoxes => new[] { WdMon, WdTue, WdWed, WdThu, WdFri, WdSat, WdSun };

    private void SetWeekdays(IEnumerable<DayOfWeek> days)
    {
        var set = new HashSet<DayOfWeek>(days ?? Array.Empty<DayOfWeek>());
        var boxes = WeekdayBoxes;
        for (var i = 0; i < boxes.Length; i++) boxes[i].IsChecked = set.Contains(WeekdayOrder[i]);
    }

    private List<DayOfWeek> CollectWeekdays()
    {
        var boxes = WeekdayBoxes;
        var list = new List<DayOfWeek>();
        for (var i = 0; i < boxes.Length; i++)
            if (boxes[i].IsChecked == true) list.Add(WeekdayOrder[i]);
        return list;
    }

    // -------------------------------------------------------------------------
    // 收件对象（复用 RemoteControlService.GetRecipients()）
    // -------------------------------------------------------------------------

    private void OnRefreshRecipientsClick(object sender, RoutedEventArgs e)
    {
        RefreshRecipients(force: true);
        DecreeStatusText.Text = _recipients.Count == 0 ? "当前没有已配对的远端。" : $"已刷新：{_recipients.Count} 个已配对远端。";
    }

    private void RefreshRecipients(bool force = false)
    {
        if (RecipientsPanel is null || RecipientHint is null) return;
        var list = AppServices.IsInitialized
            ? (AppServices.Current.RemoteControl?.GetRecipients().ToList() ?? new List<RemoteRecipientInfo>())
            : new List<RemoteRecipientInfo>();
        var signature = string.Join("\u001f", list.Select(r => r.Id + "=" + r.Name + "=" + r.RoleName));
        if (force || signature != _recipientSignature)
        {
            _recipientSignature = signature;
            _recipients = list;
            _checkedRecipientIds.RemoveWhere(id => !_recipients.Any(r => string.Equals(r.Id, id, StringComparison.Ordinal)));
            RecipientsPanel.Children.Clear();
            if (_recipients.Count == 0)
            {
                RecipientsPanel.Children.Add(new TextBlock
                {
                    Text = "暂无已配对的远端：请先在「手机遥控」窗口启动服务并生成配对码。",
                    Foreground = Brushes.SlateGray,
                    FontSize = 12,
                    Margin = new Thickness(2, 3, 2, 4)
                });
            }
            else
            {
                foreach (var recipient in _recipients)
                {
                    var check = new CheckBox
                    {
                        Content = recipient.Name,
                        Tag = recipient.Id,
                        Margin = new Thickness(0, 3, 16, 3),
                        FontSize = 12.5,
                        VerticalAlignment = VerticalAlignment.Center,
                        ToolTip = $"{recipient.RoleName} · 最近活跃 {recipient.LastSeen:HH:mm:ss}"
                    };
                    check.Checked += OnRecipientChecked;
                    check.Unchecked += OnRecipientChecked;
                    RecipientsPanel.Children.Add(check);
                }
            }
        }
        UpdateRecipientChecks();
        UpdateTargetState();
    }

    private void OnRecipientChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not CheckBox { Tag: string id }) return;
        if (sender is CheckBox cb && cb.IsChecked == true) _checkedRecipientIds.Add(id);
        else _checkedRecipientIds.Remove(id);
        UpdateTargetState();
    }

    private void UpdateRecipientChecks()
    {
        if (RecipientsPanel is null) return;
        _loading = true;
        try
        {
            foreach (var cb in RecipientsPanel.Children.OfType<CheckBox>())
                cb.IsChecked = cb.Tag is string id && _checkedRecipientIds.Contains(id);
        }
        finally { _loading = false; }
    }

    private void OnTargetRadioChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || RecipientHint is null || AllRadio is null) return;
        UpdateTargetState();
    }

    private void UpdateTargetState()
    {
        if (RecipientHint is null || AllRadio is null || RecipientsPanel is null) return;
        var toAll = AllRadio.IsChecked == true;
        var hasAny = _recipients.Count > 0;
        foreach (var cb in RecipientsPanel.Children.OfType<CheckBox>())
        {
            cb.IsEnabled = !toAll;
            cb.Opacity = toAll ? 0.55 : 1.0;
        }
        if (toAll)
        {
            RecipientHint.Text = hasAny ? $"将发送给所有已配对的远端（当前 {_recipients.Count} 个）" : "将发送给所有远端（当前暂无已配对远端）";
            return;
        }
        var chosen = _recipients.Count(r => _checkedRecipientIds.Contains(r.Id));
        RecipientHint.Text = chosen == 0 ? "请至少勾选一个远端" : $"已选择 {chosen} / {_recipients.Count} 个远端";
    }

    // =========================================================================
    // 模板：定时编辑区快捷套用
    // =========================================================================

    private void RefreshTemplateSelectors()
    {
        var svc = Service;
        if (svc is null || TemplateBox is null) return;
        try
        {
            var templates = svc.Templates;
            var signature = string.Join("\u001f", templates.Select(t => t.Id + "=" + t.Title + "=" + t.Content));
            if (signature == _templateSignature) return;
            _templateSignature = signature;
            var previous = (TemplateBox.SelectedItem as DecreeTemplate)?.Id;
            TemplateBox.ItemsSource = templates;
            if (previous is not null)
                TemplateBox.SelectedItem = templates.FirstOrDefault(t => t.Id == previous);
            if (TemplateBox.SelectedItem is null && templates.Count > 0) TemplateBox.SelectedIndex = 0;
        }
        catch (Exception ex) { Log.Error("刷新消息模板下拉框失败", ex); }
    }

    private void OnApplyTemplateClick(object sender, RoutedEventArgs e) => ApplySelectedTemplate(replace: true);
    private void OnAppendTemplateClick(object sender, RoutedEventArgs e) => ApplySelectedTemplate(replace: false);

    private void ApplySelectedTemplate(bool replace)
    {
        var svc = Service;
        if (svc is null) return;
        if (TemplateBox.SelectedItem is not DecreeTemplate template)
        {
            DecreeStatusText.Text = "还没有可用的消息模板，请先到「消息模板」页签新建。";
            return;
        }
        var rendered = svc.RenderText(template.Content, SenderBox.Text.Trim());
        if (replace)
        {
            ContentBox.Text = rendered;
        }
        else
        {
            var current = ContentBox.Text ?? "";
            if (current.Length > 0 && !current.EndsWith('\n')) current += "\n";
            ContentBox.Text = current + rendered;
        }
        ContentBox.CaretIndex = ContentBox.Text.Length;
        DecreeStatusText.Text = (replace ? "已套用模板：" : "已追加模板：") + template.Title;
        UpdateNextFireHint();
    }

    // =========================================================================
    // 模板管理页签
    // =========================================================================

    private void RefreshTemplateList(string? selectId, bool loadForm)
    {
        var svc = Service;
        if (svc is null || TemplateList is null) return;
        List<TemplateListItem> items;
        try { items = svc.Templates.Select(t => new TemplateListItem(t.Id, t.Title, Shorten(t.Content, 34))).ToList(); }
        catch (Exception ex) { Log.Error("读取消息模板列表失败", ex); return; }

        _suppressListEvents = true;
        try
        {
            TemplateList.ItemsSource = items;
            TemplateList.SelectedItem = selectId is null ? null : items.FirstOrDefault(i => i.Id == selectId);
        }
        finally { _suppressListEvents = false; }

        if (!loadForm) return;
        var template = selectId is null ? null : svc.GetTemplate(selectId);
        LoadTemplateIntoForm(template);
    }

    private void OnTemplateSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressListEvents) return;
        if (TemplateList.SelectedItem is not TemplateListItem item) return;
        var template = Service?.GetTemplate(item.Id);
        if (template is not null) LoadTemplateIntoForm(template);
    }

    private void LoadTemplateIntoForm(DecreeTemplate? source)
    {
        _editingTemplateId = source?.Id;
        TemplateEditorTitle.Text = source is null ? "新建模板" : "编辑模板";
        TemplateTitleBox.Text = source?.Title ?? "";
        TemplateContentBox.Text = source?.Content ?? "";
        TemplateStatusText.Text = source is null ? "" : "";
    }

    private void OnNewTemplateClick(object sender, RoutedEventArgs e)
    {
        _suppressListEvents = true;
        try { TemplateList.SelectedItem = null; } finally { _suppressListEvents = false; }
        LoadTemplateIntoForm(null);
        try { TemplateTitleBox.Focus(); } catch { /* ignore */ }
    }

    private void OnSaveTemplateClick(object sender, RoutedEventArgs e)
    {
        var svc = Service;
        if (svc is null) return;
        try
        {
            var saved = svc.SaveTemplate(new DecreeTemplate
            {
                Id = _editingTemplateId ?? "",
                Title = TemplateTitleBox.Text,
                Content = TemplateContentBox.Text
            });
            _editingTemplateId = saved.Id;
            RefreshTemplateList(saved.Id, loadForm: false);
            TemplateEditorTitle.Text = "编辑模板";
            TemplateStatusText.Text = "已保存 ✓";
            RefreshTemplateSelectors();
        }
        catch (ArgumentException ex)
        {
            TemplateStatusText.Text = "保存失败：" + ex.Message;
        }
        catch (Exception ex)
        {
            Log.Error("保存消息模板失败", ex);
            TemplateStatusText.Text = "保存失败：" + ex.Message;
        }
    }

    private void OnDeleteTemplateClick(object sender, RoutedEventArgs e)
    {
        var svc = Service;
        if (svc is null) return;
        if (_editingTemplateId is null)
        {
            TemplateStatusText.Text = "当前是新建模板，尚未保存，无需删除。";
            return;
        }
        var confirm = MessageBox.Show(this, "确定删除这条消息模板吗？", "消息模板",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;
        try
        {
            svc.DeleteTemplate(_editingTemplateId);
            _templateSignature = "";
            RefreshTemplateSelectors();
            var first = svc.Templates.FirstOrDefault();
            RefreshTemplateList(first?.Id, loadForm: true);
        }
        catch (Exception ex)
        {
            Log.Error("删除消息模板失败", ex);
            TemplateStatusText.Text = "删除失败：" + ex.Message;
        }
    }
}

/// <summary>定时传旨列表项（绑定用）。</summary>
public sealed class DecreeListItem
{
    public DecreeListItem(string id, string title, string line1, string line2)
    {
        Id = id;
        Title = title;
        Line1 = line1;
        Line2 = line2;
    }

    public string Id { get; }
    public string Title { get; }
    public string Line1 { get; }
    public string Line2 { get; }
}

/// <summary>消息模板列表项（绑定用）。</summary>
public sealed class TemplateListItem
{
    public TemplateListItem(string id, string title, string preview)
    {
        Id = id;
        Title = title;
        Preview = preview;
    }

    public string Id { get; }
    public string Title { get; }
    public string Preview { get; }
}
