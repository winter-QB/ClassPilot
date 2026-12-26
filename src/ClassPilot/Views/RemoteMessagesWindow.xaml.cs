using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Remote;
using Microsoft.Win32;

namespace ClassPilot.Views;

public partial class RemoteMessagesWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(800) };
    private readonly HashSet<string> _selectedIds = new(StringComparer.Ordinal);
    private List<RemoteRecipientInfo> _recipients = new();
    private string _recipientSignature = "";
    private bool _allSelected = true;
    private bool _updatingRecipientChecks;
    private bool _retentionReady;
    private long _lastId;

    public RemoteMessagesWindow()
    {
        InitializeComponent();
        var options = new List<int> { 50, 100, 200, 500, 1000, 2000, 5000 };
        var currentLimit = AppServices.Current.Settings.Current.RemoteMessageHistoryLimit;
        if (!options.Contains(currentLimit)) { options.Add(currentLimit); options.Sort(); }
        RetentionBox.ItemsSource = options;
        RetentionBox.SelectedItem = currentLimit;
        _retentionReady = true;
        _timer.Tick += (_, _) => RefreshAll();
        Loaded += (_, _) => { RefreshAll(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
        MessageList.SelectionChanged += (_, _) => { UpdateReceiveButton(); UpdatePendingReviewBar(); };
    }

    private void UpdateReceiveButton()
    {
        if (ReceiveAttachmentButton is null) return;
        var msg = (MessageList.SelectedItem as TextBlock)?.Tag as RemoteMessage;
        ReceiveAttachmentButton.IsEnabled = msg is not null && !string.IsNullOrEmpty(msg.AttachmentId);
    }

    private RemoteMessageStore? Store => AppServices.Current.RemoteControl?.Messages;

    private void RefreshAll()
    {
        RefreshRecipients();
        RefreshTemplateQuickBox();
        RefreshMessages();
    }

    // ---- v1.16：消息模板快捷插入 / 定时传旨入口 ----

    private string _templateSignature = "";

    /// <summary>刷新发送框旁的模板下拉框（模板在定时传旨窗口增删改后 800ms 内自动反映）。</summary>
    private void RefreshTemplateQuickBox()
    {
        if (TemplateQuickBox is null) return;
        try
        {
            var svc = AppServices.IsInitialized ? AppServices.Current.ScheduledDecrees : null;
            var templates = svc?.Templates ?? (IReadOnlyList<DecreeTemplate>)Array.Empty<DecreeTemplate>();
            var signature = string.Join("\u001f", templates.Select(t => t.Id + "=" + t.Title + "=" + t.Content));
            if (signature == _templateSignature) return;
            _templateSignature = signature;
            var previous = (TemplateQuickBox.SelectedItem as DecreeTemplate)?.Id;
            TemplateQuickBox.ItemsSource = templates;
            if (previous is not null) TemplateQuickBox.SelectedItem = templates.FirstOrDefault(t => t.Id == previous);
            if (TemplateQuickBox.SelectedItem is null && templates.Count > 0) TemplateQuickBox.SelectedIndex = 0;
            InsertTemplateButton.IsEnabled = templates.Count > 0;
        }
        catch (Exception ex) { Log.Error("刷新消息模板快捷下拉框失败", ex); }
    }

    private void OnOpenScheduledClick(object sender, RoutedEventArgs e)
    {
        try { AppServices.Current.ShowScheduledDecreeWindow(); }
        catch (Exception ex)
        {
            Log.Error("打开定时传旨窗口失败", ex);
            MessageBox.Show(this, "打开定时传旨窗口失败：" + ex.Message, "远端消息");
        }
    }

    private void OnInsertTemplateClick(object sender, RoutedEventArgs e)
    {
        if (TemplateQuickBox.SelectedItem is not DecreeTemplate template)
        {
            MessageBox.Show(this, "还没有可用的消息模板。点击「管理模板 / 定时传旨…」新建一条吧。", "消息模板");
            return;
        }
        try
        {
            var svc = AppServices.Current.ScheduledDecrees;
            var rendered = svc is not null ? svc.RenderText(template.Content) : template.Content;
            var current = InputBox.Text ?? "";
            if (current.Length > 0 && !current.EndsWith('\n')) current += "\n";
            InputBox.Text = current + rendered;
            InputBox.CaretIndex = InputBox.Text.Length;
            InputBox.Focus();
        }
        catch (Exception ex)
        {
            Log.Error("插入消息模板失败", ex);
            MessageBox.Show(this, "插入模板失败：" + ex.Message, "消息模板");
        }
    }

    private void RefreshRecipients()
    {
        var list = AppServices.Current.RemoteControl?.GetRecipients().ToList() ?? new List<RemoteRecipientInfo>();
        var signature = string.Join("\u001f", list.Select(r => r.Id + "=" + r.Name));
        _selectedIds.RemoveWhere(id => !list.Any(r => string.Equals(r.Id, id, StringComparison.Ordinal)));
        if (signature != _recipientSignature)
        {
            _recipientSignature = signature;
            _recipients = list;
            RecipientPanel.Children.Clear();
            if (_recipients.Count == 0)
            {
                RecipientPanel.Children.Add(new TextBlock
                {
                    Text = "暂无已配对的远端，请先在「手机遥控」窗口启动服务并生成配对码。",
                    Foreground = System.Windows.Media.Brushes.SlateGray,
                    FontSize = 12,
                    Margin = new Thickness(2, 3, 2, 3)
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
                        Margin = new Thickness(0, 2, 18, 2),
                        VerticalAlignment = VerticalAlignment.Center,
                        ToolTip = $"{recipient.RoleName} · 最近活跃 {recipient.LastSeen:HH:mm:ss}"
                    };
                    check.Checked += OnRecipientCheckChanged;
                    check.Unchecked += OnRecipientCheckChanged;
                    RecipientPanel.Children.Add(check);
                }
            }
        }
        UpdateRecipientState();
    }

    private void UpdateRecipientState()
    {
        AllCheck.IsChecked = _allSelected;
        AllCheck.IsEnabled = _recipients.Count > 0;
        _updatingRecipientChecks = true;
        try
        {
            foreach (var check in RecipientPanel.Children.OfType<CheckBox>())
            {
                var id = check.Tag as string ?? "";
                check.IsEnabled = !_allSelected;
                check.IsChecked = _allSelected || _selectedIds.Contains(id);
            }
        }
        finally { _updatingRecipientChecks = false; }

        if (_recipients.Count == 0)
        {
            RecipientHint.Text = "暂无已配对远端";
            return;
        }
        if (_allSelected)
        {
            RecipientHint.Text = $"将发送给全部 {_recipients.Count} 个远端";
            return;
        }
        var chosen = _recipients.Count(r => _selectedIds.Contains(r.Id));
        RecipientHint.Text = chosen == 0 ? "请勾选至少一个远端" : $"已选择 {chosen} / {_recipients.Count} 个远端";
    }

    private void OnAllCheckChanged(object sender, RoutedEventArgs e)
    {
        // XAML 里的初始 IsChecked="True" 会在 InitializeComponent 期间触发一次，此时后面控件尚未创建。
        if (RecipientPanel is null || RecipientHint is null || AllCheck is null) return;
        _allSelected = AllCheck.IsChecked == true;
        if (!_allSelected) _selectedIds.Clear();
        UpdateRecipientState();
    }

    private void OnRecipientCheckChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingRecipientChecks || _allSelected || sender is not CheckBox check || check.Tag is not string id) return;
        if (check.IsChecked == true) _selectedIds.Add(id);
        else _selectedIds.Remove(id);
        UpdateRecipientState();
    }

    private void OnRefreshRecipientsClick(object sender, RoutedEventArgs e) => RefreshRecipients();

    private void OnRetentionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_retentionReady || RetentionBox.SelectedItem is not int limit) return;
        AppServices.Current.Settings.Update(s => s.RemoteMessageHistoryLimit = limit);
        var service = AppServices.Current.RemoteControl;
        if (service is not null) service.Messages.SetHistoryLimit(limit);
        _lastId = 0;
        MessageList.Items.Clear();
        RefreshMessages();
    }

    private void RefreshMessages()
    {
        var store = Store;
        if (store is null) return;
        var list = store.GetAfter(_lastId);
        foreach (var m in list)
        {
            _lastId = Math.Max(_lastId, m.Id);
            var attach = string.IsNullOrEmpty(m.AttachmentId) ? "" : $"\n📎 {m.AttachmentName}（{m.AttachmentSize / 1024.0:0.0} KB）";
            string head;
            if (m.Direction == "out")
                head = $"[{m.Time:HH:mm:ss}] {SenderLabel(m)} → {TargetLabel(m)}";
            else if (string.Equals(m.Source, RemoteMessageStore.SourceClassSite, StringComparison.Ordinal))
            {
                // v1.16 安全加固 H2：小站传旨的审核状态显著标记（待审核不会弹全屏；忽略的不提醒；通过的长期保留）
                var state = m.PendingReview ? "⏳ 小站传旨 · 待审核" : m.Ignored ? "🚫 小站传旨 · 已忽略" : "✅ 小站传旨 · 已通过";
                head = $"[{m.Time:HH:mm:ss}] {state}｜{m.Sender} → {SiteRecipientLabel(m)}";
            }
            else
                head = $"[{m.Time:HH:mm:ss}] {m.Sender} · 远端 → 主端";
            MessageList.Items.Add(new TextBlock
            {
                Text = head + "\n" + m.Text + attach,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2),
                Tag = m
            });
        }
        // v1.15（R16）：与网页端一致——主端窗口也把本地列表裁剪到 HistoryLimit（从头部移除最早的项）。
        // 服务端裁剪后主端刷新只取新消息；重开窗口时 _lastId=0，GetAfter 按每批 200 条分批补齐到最新。
        var limit = store.HistoryLimit;
        while (MessageList.Items.Count > limit)
        {
            // v1.16：审核通过的小站传旨长期保留，不在窗口列表里被顶掉；其余消息仍按原规则从最早的开始移除。
            var removed = false;
            for (var i = 0; i < MessageList.Items.Count; i++)
            {
                if (MessageList.Items[i] is TextBlock tb && tb.Tag is RemoteMessage rm && RemoteMessageStore.IsPinnedForRetention(rm)) continue;
                MessageList.Items.RemoveAt(i);
                removed = true;
                break;
            }
            if (!removed) break;
        }
        if (list.Count > 0 && MessageList.Items.Count > 0) MessageList.ScrollIntoView(MessageList.Items[^1]);
        UpdateReceiveButton();
        UpdatePendingReviewBar();
    }

    // ================= v1.16 安全加固 H2：小站传旨待审核（通过并全屏传旨 / 忽略） =================

    private static string SiteRecipientLabel(RemoteMessage m)
        => m.Recipients is { Count: > 0 } ? string.Join("、", m.Recipients) : "未注明";

    private static string SitePreview(RemoteMessage m)
    {
        var text = (m.Text ?? "").Replace("\r\n", "\n").Trim();
        var index = text.IndexOf('\n');
        var body = index >= 0 ? text[(index + 1)..].Trim() : text;
        body = body.Replace("\n", " ");
        return body.Length > 42 ? body[..42] + "…" : body;
    }

    /// <summary>当前选中的待审核消息；没有选中待审核消息时取最早一条待审核。</summary>
    private RemoteMessage? SelectedPendingMessage(RemoteMessageStore store)
    {
        var pending = store.GetPendingReview();
        if (pending.Count == 0) return null;
        var selected = (MessageList.SelectedItem as TextBlock)?.Tag as RemoteMessage;
        if (selected is not null)
        {
            var match = pending.FirstOrDefault(p => p.Id == selected.Id);
            if (match is not null) return match;
        }
        return pending[0];
    }

    /// <summary>刷新“待审核小站传旨”条：有待审核消息时显示，提示当前选中的审核对象与操作说明。</summary>
    private void UpdatePendingReviewBar()
    {
        if (PendingReviewBar is null || PendingReviewHint is null || ApprovePendingButton is null || IgnorePendingButton is null) return;
        var store = Store;
        var pending = store?.GetPendingReview() ?? (IReadOnlyList<RemoteMessage>)Array.Empty<RemoteMessage>();
        if (pending.Count == 0 || store is null)
        {
            PendingReviewBar.Visibility = Visibility.Collapsed;
            return;
        }
        PendingReviewBar.Visibility = Visibility.Visible;
        var target = SelectedPendingMessage(store);
        if (target is null) return;
        var index = 0;
        for (var i = 0; i < pending.Count; i++) { if (pending[i].Id == target.Id) { index = i; break; } }
        var position = pending.Count > 1 ? $"（选中第 {index + 1} 条 / 共 {pending.Count} 条待审核）" : "";
        PendingReviewHint.Text = $"⏳ 待审核小站传旨 {pending.Count} 条：{target.Sender} 致 {SiteRecipientLabel(target)} —— {SitePreview(target)} {position}\n" +
                                 "待审核消息不会弹出全屏、不响铃、不朗读。选中的这条请点右侧「通过并全屏传旨」或「忽略」。";
        ApprovePendingButton.IsEnabled = true;
        IgnorePendingButton.IsEnabled = true;
    }

    private RemoteMessage? PickPendingForAction()
    {
        var store = Store;
        if (store is null)
        {
            MessageBox.Show(this, "手机遥控服务尚未启动。", "小站传旨待审核");
            return null;
        }
        var target = SelectedPendingMessage(store);
        if (target is null) MessageBox.Show(this, "当前没有待审核的小站传旨。", "小站传旨待审核");
        return target;
    }

    private void ReloadMessageList()
    {
        _lastId = 0;
        MessageList.Items.Clear();
        RefreshMessages();
    }

    private void OnApprovePendingClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var target = PickPendingForAction();
            if (target is null) return;
            var ok = AppServices.Current.ApprovePendingDecree(target.Id);
            ReloadMessageList();
            if (!ok) MessageBox.Show(this, "这条小站传旨已被处理或已不存在。", "小站传旨待审核");
        }
        catch (Exception ex)
        {
            Log.Error("通过小站传旨失败", ex);
            MessageBox.Show(this, "通过小站传旨失败：" + ex.Message, "小站传旨待审核");
        }
    }

    private void OnIgnorePendingClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var target = PickPendingForAction();
            if (target is null) return;
            var ok = AppServices.Current.IgnorePendingDecree(target.Id);
            ReloadMessageList();
            if (!ok) MessageBox.Show(this, "这条小站传旨已被处理或已不存在。", "小站传旨待审核");
        }
        catch (Exception ex)
        {
            Log.Error("忽略小站传旨失败", ex);
            MessageBox.Show(this, "忽略小站传旨失败：" + ex.Message, "小站传旨待审核");
        }
    }

    private void OnReceiveAttachmentClick(object sender, RoutedEventArgs e)
    {
        var store = Store;
        var msg = (MessageList.SelectedItem as TextBlock)?.Tag as RemoteMessage;
        if (store is null || msg is null || string.IsNullOrEmpty(msg.AttachmentId))
        {
            MessageBox.Show(this, "请先在消息列表里选中一条带附件的消息。", "确认接收附件");
            return;
        }
        var name = string.IsNullOrWhiteSpace(msg.AttachmentName) ? "attachment.bin" : System.IO.Path.GetFileName(msg.AttachmentName);
        foreach (var c in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        if (name.Length == 0) name = "attachment.bin";
        var dlg = new SaveFileDialog
        {
            Title = "确认接收文件 - ClassPilot",
            FileName = name,
            Filter = "所有文件|*.*",
            OverwritePrompt = true
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            if (!store.TryCopyAttachmentTo(msg.AttachmentId, dlg.FileName))
            {
                MessageBox.Show(this, "接收失败：附件可能已被清理或不存在。", "确认接收附件", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            MessageBox.Show(this, "附件已保存到：\n" + dlg.FileName, "确认接收附件", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "接收失败：" + ex.Message, "确认接收附件", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>v1.16：主端发出消息的发件人显示名；为空时保持旧显示“主端”。</summary>
    private static string SenderLabel(RemoteMessage m)
        => string.IsNullOrWhiteSpace(m.SenderName) ? "主端" : m.SenderName.Trim();

    private static string TargetLabel(RemoteMessage m)
    {
        if (m.ToAll || m.RecipientIds.Count == 0) return "所有人";
        var names = new List<string>();
        for (var i = 0; i < m.RecipientIds.Count; i++)
            names.Add(i < m.RecipientNames.Count && !string.IsNullOrWhiteSpace(m.RecipientNames[i]) ? m.RecipientNames[i] : m.RecipientIds[i]);
        return string.Join("、", names);
    }

    private bool TryGetTargets(out bool toAll, out List<string> recipientIds)
    {
        toAll = false;
        recipientIds = new List<string>();
        if (_recipients.Count == 0)
        {
            MessageBox.Show(this, "当前没有已配对的远端。请先在「手机遥控」窗口启动服务并生成配对码。", "远端消息");
            return false;
        }
        if (_allSelected)
        {
            toAll = true;
            return true;
        }
        recipientIds = _recipients.Where(r => _selectedIds.Contains(r.Id)).Select(r => r.Id).ToList();
        if (recipientIds.Count == 0)
        {
            MessageBox.Show(this, "请先勾选至少一个远端，或勾选「所有人」。", "远端消息");
            return false;
        }
        return true;
    }

    private void SendToTargets(string text, string? attachmentPath)
    {
        var service = AppServices.Current.RemoteControl;
        if (service is null) { MessageBox.Show(this, "手机遥控服务尚未启动。", "远端消息"); return; }
        if (!TryGetTargets(out var toAll, out var recipientIds)) return;
        try
        {
            service.SendOutgoingMessage(text, attachmentPath, toAll, recipientIds);
            InputBox.Text = "";
            RefreshMessages();
        }
        catch (Exception ex) { MessageBox.Show(this, "发送失败：" + ex.Message, "远端消息"); }
    }

    private void OnSendClick(object sender, RoutedEventArgs e)
    {
        var text = InputBox.Text.Trim();
        if (text.Length == 0) return;
        SendToTargets(text, null);
    }

    private void OnAttachClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "选择要发给远端的文件", Filter = "所有文件|*.*" };
        if (dlg.ShowDialog() != true) return;
        var text = InputBox.Text.Trim().Length > 0 ? InputBox.Text.Trim() : "发送了文件：" + System.IO.Path.GetFileName(dlg.FileName);
        SendToTargets(text, dlg.FileName);
    }
}
