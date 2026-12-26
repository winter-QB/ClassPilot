using System.Text;
using System.Text.Json;

namespace ClassPilot.Core.ClassSite;

/// <summary>
/// v1.16.0：班级小站“传旨”请求的纯逻辑解析/校验（与 HTTP 层解耦，便于单测）。
/// 请求 JSON：{ "recipients": ["李四","王五"], "text": "…", "clientId": "可选" }。
/// <para>
/// v1.16 安全加固：发送人不再信任客户端自填——HTTP 层必须用已登录的远端会话身份调用
/// <see cref="WithSender"/> 写入 Sender（以服务端会话 DisplayName 为准）；请求体里的 sender 字段被忽略。
/// 主端收到后生成一条带发送人的待审核“小站传旨”，正文以“致：收件人”开头，经老师审核通过后才全屏提醒。
/// </para>
/// </summary>
public sealed class ClassSiteDecree
{
    public const int MaxSenderLength = 20;
    public const int MaxRecipientLength = 24;
    public const int MaxRecipients = 60;
    public const int MaxTextLength = 500;
    public const int MaxBodyBytes = 8 * 1024;
    public const string DefaultSenderPrefix = "班级小站";

    // ---- 统一的安全提示文案（HTTP 层与测试共用） ----
    public const string OnlineDisabledMessage = "在线班级小站未开启，请在主端「设置 → 班级小站」开启；离线网页仍可打开";
    public const string DecreeDisabledMessage = "小站传旨未开启，请在主端「设置 → 班级小站」开启";
    public const string LoginRequiredMessage = "请先在手机遥控页输入配对码登录，再来小站发传旨";
    public const string ReadOnlyRoleMessage = "当前登录为只读身份，不能在小站发送传旨";
    public const string SessionIdentityMissingMessage = "无法识别当前登录身份，请重新登录手机遥控后再试";

    public string Sender { get; init; } = "";
    public IReadOnlyList<string> Recipients { get; init; } = Array.Empty<string>();
    public string Text { get; init; } = "";
    /// <summary>浏览器生成的稳定客户端 ID（已清洗，可能为空）。</summary>
    public string ClientId { get; init; } = "";

    /// <summary>保存到 RemoteMessage.SenderId 的值：classsite:&lt;clientId&gt;（缺省 classsite:anonymous）。</summary>
    public string SenderId => "classsite:" + (ClientId.Length > 0 ? ClientId : "anonymous");

    /// <summary>收件人展示文案：“致：李四、王五”。</summary>
    public string RecipientLine => "致：" + string.Join("、", Recipients);

    /// <summary>最终写入 RemoteMessage.Text 的正文（收件人 + 换行 + 内容）。</summary>
    public string FormattedText => RecipientLine + "\n" + Text;

    /// <summary>
    /// 以服务端登录会话的显示名作为发送人，返回新的传旨对象；会话名为空返回 null。
    /// HTTP 层必须使用本方法写入 Sender，绝不采用客户端请求体里的 sender。
    /// </summary>
    public ClassSiteDecree? WithSender(string? sessionDisplayName)
    {
        var sender = CleanSingleLine(sessionDisplayName, MaxSenderLength);
        if (sender.Length == 0) return null;
        return new ClassSiteDecree { Sender = sender, Recipients = Recipients, Text = Text, ClientId = ClientId };
    }

    /// <summary>
    /// 从 HTTP 请求体解析并校验；失败返回 null，error 为可直接回给前端的中文提示。
    /// requireSender=true（默认）时校验请求体 sender 非空（仅用于兼容旧调用/纯逻辑测试）；
    /// HTTP 层应传 requireSender:false，再用 <see cref="WithSender"/> 写入服务端会话身份（请求体 sender 被忽略）。
    /// </summary>
    public static ClassSiteDecree? TryParseJson(byte[]? body, out string error, bool requireSender = true)
    {
        error = "";
        if (body is null || body.Length == 0) { error = "传旨内容不能为空"; return null; }
        if (body.Length > MaxBodyBytes) { error = "传旨内容过长"; return null; }
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { error = "请求格式无效"; return null; }
            string? sender = null, text = null, clientId = null;
            var recipients = new List<string>();
            foreach (var prop in root.EnumerateObject())
            {
                if (prop.NameEquals("sender") || prop.NameEquals("from")) sender = AsString(prop.Value);
                else if (prop.NameEquals("text") || prop.NameEquals("content")) text = AsString(prop.Value);
                else if (prop.NameEquals("clientId")) clientId = AsString(prop.Value);
                else if (prop.NameEquals("recipients") || prop.NameEquals("to"))
                {
                    if (prop.Value.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in prop.Value.EnumerateArray())
                        {
                            if (item.ValueKind == JsonValueKind.String) recipients.Add(item.GetString() ?? "");
                            else if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                                recipients.Add(n.GetString() ?? "");
                        }
                    }
                    else if (prop.Value.ValueKind == JsonValueKind.String)
                    {
                        var single = prop.Value.GetString() ?? "";
                        recipients.AddRange(single.Split(new[] { '、', ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries));
                    }
                }
            }
            return Build(sender, recipients, text, clientId, requireSender, out error);
        }
        catch (JsonException)
        {
            error = "请求格式无效";
            return null;
        }
    }

    private static string? AsString(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        _ => null
    };

    /// <summary>按小站规则清洗并校验字段（发送人必填）；失败返回 null 并给出中文原因。</summary>
    public static ClassSiteDecree? Create(string? sender, IEnumerable<string>? recipients, string? text, string? clientId, out string error)
        => Build(sender, recipients, text, clientId, requireSender: true, out error);

    private static ClassSiteDecree? Build(string? sender, IEnumerable<string>? recipients, string? text, string? clientId, bool requireSender, out string error)
    {
        error = "";
        var cleanSender = CleanSingleLine(sender, MaxSenderLength);
        if (requireSender && cleanSender.Length == 0) { error = "请填写发送人姓名"; return null; }

        var cleanRecipients = new List<string>();
        foreach (var raw in recipients ?? Array.Empty<string>())
        {
            var name = CleanSingleLine(raw, MaxRecipientLength);
            if (name.Length == 0) continue;
            if (raw is not null && raw.Trim().Length > MaxRecipientLength)
            {
                error = $"收件人名称不能超过 {MaxRecipientLength} 个字";
                return null;
            }
            if (!cleanRecipients.Contains(name, StringComparer.Ordinal)) cleanRecipients.Add(name);
        }
        if (cleanRecipients.Count == 0) { error = "请至少选择一位收件人"; return null; }
        if (cleanRecipients.Count > MaxRecipients) { error = $"一次最多传给 {MaxRecipients} 位收件人"; return null; }

        var cleanText = CleanMultiLine(text);
        if (cleanText.Length == 0) { error = "传旨内容不能为空"; return null; }
        if (cleanText.Length > MaxTextLength) { error = $"传旨内容不能超过 {MaxTextLength} 字"; return null; }

        return new ClassSiteDecree
        {
            Sender = cleanSender,
            Recipients = cleanRecipients,
            Text = cleanText,
            ClientId = CleanClientId(clientId)
        };
    }

    /// <summary>单行文本清洗：丢弃控制字符，把连续空白压成一个空格，并按上限截断。</summary>
    public static string CleanSingleLine(string? raw, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var sb = new StringBuilder();
        var lastSpace = false;
        foreach (var ch in raw!.Trim())
        {
            // 控制字符直接丢弃（不变成空格）；普通空白（空格/制表符/全角空格）压成一个空格。
            if (char.IsControl(ch)) continue;
            if (char.IsWhiteSpace(ch))
            {
                if (!lastSpace) sb.Append(' ');
                lastSpace = true;
                continue;
            }
            sb.Append(ch);
            lastSpace = false;
            if (sb.Length >= maxLength) break;
        }
        return sb.ToString().Trim();
    }

    private static string CleanMultiLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var normalized = text!.Replace("\r\n", "\n").Replace('\r', '\n');
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (ch == '\n') { sb.Append('\n'); continue; }
            if (ch == '\t') { sb.Append(' '); continue; }
            if (char.IsControl(ch)) continue;
            sb.Append(ch);
        }
        var lines = sb.ToString().Split('\n').Select(l => l.TrimEnd()).ToArray();
        var joined = string.Join("\n", lines).Trim();
        while (joined.Contains("\n\n\n", StringComparison.Ordinal)) joined = joined.Replace("\n\n\n", "\n\n");
        return joined;
    }

    private static string CleanClientId(string? raw)
    {
        var value = (raw ?? "").Trim();
        if (value.Length == 0 || value.Length > 48) return "";
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.') sb.Append(ch);
        }
        return sb.Length >= 6 ? sb.ToString() : "";
    }
}

/// <summary>
/// v1.16 安全加固：小站传旨的“每会话”限额 + 待审核总量上限（纯逻辑，可注入时间，便于单测）。
/// 与 RemoteControlService 里的每 IP 限流叠加：同一登录会话每分钟最多 <see cref="PerMinuteLimit"/> 条、
/// 每天最多 <see cref="PerDayLimit"/> 条；待审核达到 <see cref="MaxPendingReview"/> 条时暂停接收新传旨。
/// </summary>
public sealed class ClassSiteDecreeLimiter
{
    public const int PerMinuteLimit = 5;
    public const int PerDayLimit = 30;
    public const int MaxPendingReview = 50;
    private static readonly TimeSpan MinuteWindow = TimeSpan.FromMinutes(1);

    private readonly object _gate = new();
    private readonly Dictionary<string, Queue<DateTime>> _minute = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DateOnly Day, int DayCount)> _day = new(StringComparer.Ordinal);

    /// <summary>尝试为某会话占用一次配额；超限返回 false 并给出可直接展示的中文原因。</summary>
    public bool TryAcquire(string? sessionKey, DateTime now, out string error)
    {
        error = "";
        var key = string.IsNullOrWhiteSpace(sessionKey) ? "unknown" : sessionKey!;
        lock (_gate)
        {
            if (!_minute.TryGetValue(key, out var queue)) { queue = new Queue<DateTime>(); _minute[key] = queue; }
            while (queue.Count > 0 && now - queue.Peek() >= MinuteWindow) queue.Dequeue();
            if (queue.Count >= PerMinuteLimit)
            {
                error = $"传旨太频繁啦：每分钟最多 {PerMinuteLimit} 条，请稍后再试";
                return false;
            }
            var today = DateOnly.FromDateTime(now);
            (DateOnly Day, int DayCount) day = _day.TryGetValue(key, out var existing) && existing.Day == today ? existing : (today, 0);
            if (day.DayCount >= PerDayLimit)
            {
                error = $"今天的小站传旨已达上限（{PerDayLimit} 条），请明天再试";
                return false;
            }
            queue.Enqueue(now);
            _day[key] = (today, day.DayCount + 1);
            if (_minute.Count > 4096 || _day.Count > 4096) PruneLocked(today, now);
            return true;
        }
    }

    /// <summary>待审核总量是否已满（&gt;= <see cref="MaxPendingReview"/> 条时拒绝新提交）。</summary>
    public static bool TryCheckPending(int pendingCount, out string error)
    {
        if (pendingCount >= MaxPendingReview)
        {
            error = $"待审核的小站传旨已有 {pendingCount} 条，请稍后再试";
            return false;
        }
        error = "";
        return true;
    }

    public void Reset()
    {
        lock (_gate) { _minute.Clear(); _day.Clear(); }
    }

    private void PruneLocked(DateOnly today, DateTime now)
    {
        foreach (var key in _minute.Where(kv => kv.Value.Count == 0 || now - kv.Value.Last() >= MinuteWindow).Select(kv => kv.Key).ToList())
            if (_minute.TryGetValue(key, out var q) && (q.Count == 0 || now - q.Last() >= MinuteWindow) && (!_day.TryGetValue(key, out var d) || d.Day != today))
                _minute.Remove(key);
    }
}
