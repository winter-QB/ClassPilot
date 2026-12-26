using System.Globalization;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.IO;

namespace ClassPilot.Core.Remote;

/// <summary>
/// v1.16：定时传旨 + 消息模板服务。
/// <para>• 数据（定时传旨项 + 消息模板）原子持久化在 <c>%APPDATA%\ClassPilot\scheduled-decrees.json</c>（可用构造参数改路径）；</para>
/// <para>• 调度：<see cref="Start"/> 后启动轻量定时器（每 <see cref="CheckInterval"/> 检查一次），到点的启用项调用
///   <see cref="RemoteControlService.SendOutgoingMessage"/> 发送（带发件人 / 收件对象）；</para>
/// <para>• 一次性 / 每天 / 每周多选 / 工作日，都按<b>本地时间</b>的 HH:mm 计算；同一项同一天最多成功执行一次（LastFiredDate 去重）；</para>
/// <para>• 应用未运行期间错过的时刻<b>不补发</b>：调度基线（上次检查时刻）在启动/新建时初始化为当前时间，
///   只会触发运行期间“基线之后、当前时刻及之前”到的点；</para>
/// <para>• 可注入时钟与发送委托，便于单测 <see cref="CheckDue"/> 的全部边界。</para>
/// </summary>
public sealed class ScheduledDecreeService : IDisposable
{
    /// <summary>轻量定时器检查间隔（20–30 秒之间）。</summary>
    public static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(25);

    /// <summary>
    /// “到点”宽限窗口：定时器每 25 秒检查一次，计划时刻之后该窗口内仍视为到点（容忍系统卡顿/短暂休眠）；
    /// 超过该窗口（例如电脑休眠/挂起很久后才恢复）视为错过，只把检查基线前移、不补发历史。
    /// </summary>
    public static readonly TimeSpan DueGrace = TimeSpan.FromMinutes(2);

    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(5);

    private readonly object _gate = new();
    private readonly string _filePath;
    private readonly Func<DateTime> _clock;
    private readonly Func<string?>? _classNameProvider;
    private readonly List<ScheduledDecree> _decrees = new();
    private readonly List<DecreeTemplate> _templates = new();
    /// <summary>本次运行内已经尝试过的“项 + 触发时刻”，失败的不在同一轮运行里反复重试/刷屏。</summary>
    private readonly HashSet<string> _attemptedSlots = new(StringComparer.Ordinal);

    private DateTime _lastCheck;
    private Timer? _timer;
    private bool _started;
    private bool _disposed;

    /// <summary>实际发送委托。默认走 AppServices.Current.RemoteControl.SendOutgoingMessage；测试可注入替身。</summary>
    public Func<DecreeSendRequest, RemoteMessage>? SendHandler { get; set; }

    /// <summary>定时列表/模板发生变化（增删改、启用禁用、执行记录更新）时触发；可能在后台线程触发，UI 需切回 UI 线程。</summary>
    public event EventHandler? Changed;

    /// <summary>某条定时传旨在到点后成功发出时触发（参数为发出后的副本）。</summary>
    public event EventHandler<ScheduledDecree>? Fired;

    /// <summary>当前数据文件路径。</summary>
    public string FilePath => _filePath;
    public bool IsStarted { get { lock (_gate) return _started; } }

    public ScheduledDecreeService(
        string? filePath = null,
        Func<DateTime>? now = null,
        Func<string?>? classNameProvider = null,
        Func<DecreeSendRequest, RemoteMessage>? sendHandler = null)
    {
        _filePath = string.IsNullOrWhiteSpace(filePath) ? AppPaths.ScheduledDecreesFile : filePath;
        _clock = now ?? (() => DateTime.Now);
        _classNameProvider = classNameProvider;
        SendHandler = sendHandler;
        _lastCheck = _clock();
        Load();
    }

    // =========================================================================
    // 定时传旨 CRUD
    // =========================================================================

    public IReadOnlyList<ScheduledDecree> Decrees
    {
        get
        {
            lock (_gate)
                return _decrees.Select(d => d.Clone())
                    .OrderBy(d => d.Time, StringComparer.Ordinal)
                    .ThenBy(d => d.CreatedAt)
                    .ToList();
        }
    }

    public ScheduledDecree? GetDecree(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_gate) return _decrees.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.Ordinal))?.Clone();
    }

    /// <summary>新增（Id 为空或不存在）或更新（Id 已存在）一条定时传旨；校验失败抛出带中文说明的 ArgumentException。</summary>
    public ScheduledDecree SaveDecree(ScheduledDecree decree)
    {
        if (decree is null) throw new ArgumentNullException(nameof(decree));
        var now = _clock();
        ScheduledDecree saved;
        lock (_gate)
        {
            var item = decree.Clone();
            item.Id = (item.Id ?? "").Trim();
            item.Name = (item.Name ?? "").Trim();
            item.Text = (item.Text ?? "").Trim();
            item.SenderName = (item.SenderName ?? "").Trim();
            item.LastError ??= "";
            item.RecipientIds = (item.RecipientIds ?? new List<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.Ordinal).ToList();
            item.RecipientNames ??= new List<string>();
            item.DaysOfWeek = DecreeSchedule.NormalizeDays(item.DaysOfWeek);

            if (!Enum.IsDefined(typeof(DecreeRepeatMode), item.Repeat))
                throw new ArgumentException("重复策略无效，请重新选择。");
            if (!DecreeTime.TryParse(item.Time, out var tod))
                throw new ArgumentException("发送时间格式应为 HH:mm（例如 07:30）。");
            item.Time = DecreeTime.Format(tod);
            if (item.Text.Length == 0)
                throw new ArgumentException("传旨内容不能为空。");
            if (item.Text.Length > 4000)
                throw new ArgumentException("传旨内容过长（最多 4000 字）。");
            if (item.Repeat == DecreeRepeatMode.Once)
            {
                item.OnceDate ??= DateOnly.FromDateTime(now); // “今天”
                item.DaysOfWeek.Clear();
            }
            else if (item.Repeat == DecreeRepeatMode.Weekdays)
            {
                item.OnceDate = null;
                item.DaysOfWeek.Clear();
            }
            else if (item.Repeat == DecreeRepeatMode.Weekly)
            {
                item.OnceDate = null;
                if (item.DaysOfWeek.Count == 0)
                    throw new ArgumentException("每周重复至少选择一个星期几（周一至周日可多选）。");
            }
            else
            {
                item.OnceDate = null;
                item.DaysOfWeek.Clear();
            }
            if (item.ToAll)
            {
                item.RecipientIds.Clear();
                item.RecipientNames.Clear();
            }
            else if (item.RecipientIds.Count == 0)
            {
                throw new ArgumentException("收件对象为“指定远端”时，请至少勾选一个发送对象（远端）。");
            }

            var existing = _decrees.FirstOrDefault(d => string.Equals(d.Id, item.Id, StringComparison.Ordinal));
            if (existing is null)
            {
                if (item.Id.Length == 0) item.Id = Guid.NewGuid().ToString("N");
                item.CreatedAt = now;
                item.UpdatedAt = now;
                // 新项没有执行记录（即使调用方带入了旧值也忽略）
                item.LastFiredDate = null;
                item.LastFiredAt = null;
                item.LastAttemptAt = null;
                item.LastError = "";
                _decrees.Add(item);
            }
            else
            {
                // 执行记录只由调度器/发送结果维护，编辑表单不会清掉它们。
                item.CreatedAt = existing.CreatedAt;
                item.LastFiredDate = existing.LastFiredDate;
                item.LastFiredAt = existing.LastFiredAt;
                item.LastAttemptAt = existing.LastAttemptAt;
                item.LastError = existing.LastError;
                item.UpdatedAt = now;
                _decrees[_decrees.IndexOf(existing)] = item;
            }
            saved = item.Clone();
            SaveLocked();
        }
        RaiseChanged();
        return saved;
    }

    public bool DeleteDecree(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        bool removed;
        lock (_gate)
        {
            removed = _decrees.RemoveAll(d => string.Equals(d.Id, id, StringComparison.Ordinal)) > 0;
            if (removed) SaveLocked();
        }
        if (removed) RaiseChanged();
        return removed;
    }

    public bool SetEnabled(string? id, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        bool changed;
        lock (_gate)
        {
            var item = _decrees.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.Ordinal));
            if (item is null || item.Enabled == enabled) return false;
            item.Enabled = enabled;
            item.UpdatedAt = _clock();
            SaveLocked();
            changed = true;
        }
        if (changed) RaiseChanged();
        return changed;
    }

    /// <summary>
    /// 立即发送一次（不影响定时计划，也不占用/改写 LastFiredDate，也不会被去重拦住）。
    /// 收件对象 / 发件人 / 占位符与到点自动发送完全一致。
    /// </summary>
    public RemoteMessage SendNow(string? id)
    {
        ScheduledDecree item;
        lock (_gate)
        {
            var found = _decrees.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.Ordinal));
            if (found is null) throw new InvalidOperationException("定时传旨不存在或已被删除。");
            item = found.Clone();
        }
        var request = BuildSendRequest(item, _clock(), _classNameProvider?.Invoke());
        return SendCore(request);
    }

    // =========================================================================
    // 消息模板 CRUD
    // =========================================================================

    public IReadOnlyList<DecreeTemplate> Templates
    {
        get { lock (_gate) return _templates.Select(t => t.Clone()).OrderBy(t => t.Title, StringComparer.Ordinal).ToList(); }
    }

    public DecreeTemplate? GetTemplate(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_gate) return _templates.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.Ordinal))?.Clone();
    }

    public DecreeTemplate SaveTemplate(DecreeTemplate template)
    {
        if (template is null) throw new ArgumentNullException(nameof(template));
        var now = _clock();
        DecreeTemplate saved;
        lock (_gate)
        {
            var item = template.Clone();
            item.Id = (item.Id ?? "").Trim();
            item.Title = (item.Title ?? "").Trim();
            item.Content = (item.Content ?? "").Trim();
            if (item.Title.Length == 0) throw new ArgumentException("模板标题不能为空。");
            if (item.Title.Length > 60) throw new ArgumentException("模板标题过长（最多 60 字）。");
            if (item.Content.Length == 0) throw new ArgumentException("模板内容不能为空。");
            var existing = _templates.FirstOrDefault(t => string.Equals(t.Id, item.Id, StringComparison.Ordinal));
            if (existing is null)
            {
                if (item.Id.Length == 0) item.Id = Guid.NewGuid().ToString("N");
                item.CreatedAt = now;
                item.UpdatedAt = now;
                _templates.Add(item);
            }
            else
            {
                item.CreatedAt = existing.CreatedAt;
                item.UpdatedAt = now;
                _templates[_templates.IndexOf(existing)] = item;
            }
            saved = item.Clone();
            SaveLocked();
        }
        RaiseChanged();
        return saved;
    }

    public bool DeleteTemplate(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        bool removed;
        lock (_gate)
        {
            removed = _templates.RemoveAll(t => string.Equals(t.Id, id, StringComparison.Ordinal)) > 0;
            if (removed) SaveLocked();
        }
        if (removed) RaiseChanged();
        return removed;
    }

    /// <summary>渲染文本里的占位符（{班名}/{日期}/{时间}/{发件人}）。供 UI 预览与发送共用。</summary>
    public string RenderText(string? text, string? senderName = null, DateTime? at = null)
        => DecreeTemplateRenderer.Render(text, _classNameProvider?.Invoke(), at ?? _clock(), senderName ?? "");

    // =========================================================================
    // 调度核心
    // =========================================================================

    /// <summary>
    /// 纯映射：把一条定时传旨（+ 当前时间 / 班名）变成发送请求（渲染占位符、整理收件对象、带发件人）。
    /// 与 UI 解耦，测试可直接验证“发件人 / 收件对象 / 内容”映射。
    /// </summary>
    public static DecreeSendRequest BuildSendRequest(ScheduledDecree item, DateTime now, string? className)
    {
        if (item is null) throw new ArgumentNullException(nameof(item));
        var text = DecreeTemplateRenderer.Render(item.Text, className, now, item.SenderName ?? "");
        var toAll = item.ToAll;
        var ids = toAll
            ? Array.Empty<string>()
            : (item.RecipientIds ?? new List<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        if (!toAll && ids.Length == 0)
            throw new InvalidOperationException("定时传旨未选择发送对象。");
        return new DecreeSendRequest(text, null, toAll, ids, (item.SenderName ?? "").Trim());
    }

    /// <summary>
    /// 检查到点的定时传旨并发送，返回本次成功发送的条数。
    /// <paramref name="now"/> 为本地时间。到点判定（三项同时满足）：
    /// ① 该项最近的一个计划时刻 <c>occurrence</c> 已经到达（occurrence ≤ now）；
    /// ② 该时刻发生在上次检查之后（occurrence &gt; 基线）——每个计划时刻只处理一次；
    /// ③ 现在距该时刻不超过 <see cref="DueGrace"/>（2 分钟）——超过视为运行外/休眠期间错过，不补发历史。
    /// 时钟回拨（now &lt; 上次检查时刻）时只把基线重置为 now，不触发任何项，避免误补发。
    /// </summary>
    public int CheckDue(DateTime now)
    {
        var fired = new List<ScheduledDecree>();
        var changed = false;
        lock (_gate)
        {
            if (now < _lastCheck)
            {
                _lastCheck = now;
                return 0;
            }
            var baseline = _lastCheck;
            foreach (var item in _decrees)
            {
                if (!item.Enabled) continue;
                var occurrence = DecreeSchedule.LatestOccurrenceAtOrBefore(item, now);
                if (occurrence is null) continue;
                if (occurrence.Value <= baseline) continue; // 这个计划时刻已在上次检查之前处理过
                if (now - occurrence.Value > DueGrace) continue; // 过点太久（休眠/挂起/长间隔）：视为错过，不补发
                var fireDate = DateOnly.FromDateTime(occurrence.Value);
                if (item.LastFiredDate == fireDate) continue; // 同一天已成功执行过：去重
                var slotKey = item.Id + "|" + occurrence.Value.Ticks.ToString(CultureInfo.InvariantCulture);
                if (!_attemptedSlots.Add(slotKey)) continue; // 本次运行已尝试过（失败也不重复刷屏）
                try
                {
                    var request = BuildSendRequest(item, now, _classNameProvider?.Invoke());
                    SendCore(request);
                    item.LastFiredDate = fireDate;
                    item.LastFiredAt = now;
                    item.LastAttemptAt = now;
                    item.LastError = "";
                    fired.Add(item.Clone());
                    changed = true;
                }
                catch (Exception ex)
                {
                    item.LastAttemptAt = now;
                    item.LastError = ex.Message;
                    changed = true;
                    Log.Warn($"定时传旨「{item.Name}」发送失败：{ex.Message}");
                }
            }
            _lastCheck = now;
            if (changed) SaveLocked();
        }
        if (changed) RaiseChanged();
        foreach (var item in fired)
        {
            try { Fired?.Invoke(this, item); }
            catch (Exception ex) { Log.Error("定时传旨 Fired 事件处理失败", ex); }
        }
        return fired.Count;
    }

    private RemoteMessage SendCore(DecreeSendRequest request)
    {
        var handler = SendHandler ?? DefaultSend;
        return handler(request);
    }

    /// <summary>默认发送通路：现有主端→远端消息发送（带可选发件人）。</summary>
    private static RemoteMessage DefaultSend(DecreeSendRequest request)
    {
        var remote = AppServices.IsInitialized ? AppServices.Current.RemoteControl : null;
        if (remote is null)
            throw new InvalidOperationException("手机遥控/远端消息服务尚未启动，无法发送定时传旨。");
        return remote.SendOutgoingMessage(request.Text, request.AttachmentPath, request.ToAll,
            request.RecipientIds.ToList(), request.SenderName);
    }

    // =========================================================================
    // 生命周期
    // =========================================================================

    /// <summary>启动轻量定时器（检查间隔 25 秒）。以当前时刻为调度基线：启动前错过的时刻不补发。</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _lastCheck = _clock();
            _timer ??= new Timer(_ => OnTimer(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _timer.Change(FirstCheckDelay, CheckInterval);
            _started = true;
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            try { _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan); } catch { /* ignore */ }
            _started = false;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _started = false;
            try { _timer?.Dispose(); } catch { /* ignore */ }
            _timer = null;
        }
    }

    private void OnTimer()
    {
        try
        {
            CheckDue(_clock());
        }
        catch (Exception ex)
        {
            Log.Error("定时传旨调度检查失败", ex);
        }
    }

    // =========================================================================
    // 持久化（原子写 / 容错读取）
    // =========================================================================

    private void Load()
    {
        try
        {
            var data = SafeJsonStore.Load(_filePath, () => new ScheduledDecreeData());
            data ??= new ScheduledDecreeData();
            data.Decrees ??= new List<ScheduledDecree>();
            data.Templates ??= new List<DecreeTemplate>();
            _decrees.Clear();
            _templates.Clear();
            foreach (var d in data.Decrees)
            {
                if (d is null) continue;
                var item = d.Clone();
                if (string.IsNullOrWhiteSpace(item.Id)) item.Id = Guid.NewGuid().ToString("N");
                if (!Enum.IsDefined(typeof(DecreeRepeatMode), item.Repeat)) item.Repeat = DecreeRepeatMode.Daily;
                // 合法时间规范为 HH:mm；非法/缺失时间置空（不默认成 00:00 误触发）：调度时会被安全跳过。
                item.Time = DecreeTime.TryParse(item.Time, out var loadedTime) ? DecreeTime.Format(loadedTime) : "";
                item.DaysOfWeek = DecreeSchedule.NormalizeDays(item.DaysOfWeek);
                item.RecipientIds = (item.RecipientIds ?? new List<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.Ordinal).ToList();
                item.RecipientNames ??= new List<string>();
                if (item.SenderName is null) item.SenderName = "";
                if (item.Name is null) item.Name = "";
                if (item.Text is null) item.Text = "";
                if (item.LastError is null) item.LastError = "";
                if (item.Id.Length > 0 && _decrees.All(x => !string.Equals(x.Id, item.Id, StringComparison.Ordinal)))
                    _decrees.Add(item);
            }
            foreach (var t in data.Templates)
            {
                if (t is null) continue;
                var item = t.Clone();
                if (string.IsNullOrWhiteSpace(item.Id)) item.Id = Guid.NewGuid().ToString("N");
                if (item.Title is null) item.Title = "";
                if (item.Content is null) item.Content = "";
                if (_templates.All(x => !string.Equals(x.Id, item.Id, StringComparison.Ordinal)))
                    _templates.Add(item);
            }
        }
        catch (Exception ex)
        {
            Log.Error("读取定时传旨/消息模板失败，本次从空数据开始", ex);
            _decrees.Clear();
            _templates.Clear();
        }
    }

    private void SaveLocked()
    {
        try
        {
            var data = new ScheduledDecreeData { Version = 1, Decrees = _decrees, Templates = _templates };
            SafeJsonStore.Save(_filePath, data);
        }
        catch (Exception ex)
        {
            Log.Error("保存定时传旨/消息模板失败", ex);
        }
    }

    private void RaiseChanged()
    {
        try { Changed?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { Log.Error("定时传旨 Changed 事件处理失败", ex); }
    }
}
