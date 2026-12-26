using System.Globalization;

namespace ClassPilot.Core.Remote;

/// <summary>v1.16：定时传旨的重复策略。</summary>
public enum DecreeRepeatMode
{
    /// <summary>不重复：只在指定日期（或今天）的 HH:mm 发送一次。</summary>
    Once = 0,
    /// <summary>每天同一时间。</summary>
    Daily = 1,
    /// <summary>每周指定星期几（可多选）同一时间。</summary>
    Weekly = 2,
    /// <summary>工作日：周一至周五同一时间。</summary>
    Weekdays = 3
}

/// <summary>
/// v1.16：一条定时传旨。发送内容 / 发件人 / 收件对象 / HH:mm / 重复策略 / 启用开关 / 最近执行记录。
/// 持久化在 <c>scheduled-decrees.json</c>（camelCase JSON，字段缺省时按默认值兼容）。
/// </summary>
public sealed class ScheduledDecree
{
    public string Id { get; set; } = "";
    /// <summary>可选名称/备注（显示在列表里，便于辨认）。</summary>
    public string Name { get; set; } = "";
    /// <summary>传旨正文，可含占位符 {班名} / {日期} / {时间} / {发件人}。</summary>
    public string Text { get; set; } = "";
    /// <summary>发件人显示名（如“班主任”“王老师”）；为空时沿用现有显示“主端”。</summary>
    public string SenderName { get; set; } = "";
    /// <summary>收件对象：true = 所有人；false = 只发给 <see cref="RecipientIds"/> 指定的远端客户端。</summary>
    public bool ToAll { get; set; } = true;
    /// <summary>定向收件远端客户端稳定 ID（与 RemoteControlService.GetRecipients() 的 Id 一致）。</summary>
    public List<string> RecipientIds { get; set; } = new();
    /// <summary>定向收件对象名称快照（仅用于显示/留档；实际发送按 Id 匹配）。</summary>
    public List<string> RecipientNames { get; set; } = new();
    /// <summary>发送时间 HH:mm（24 小时制，本地时间）。</summary>
    public string Time { get; set; } = "08:00";
    public DecreeRepeatMode Repeat { get; set; } = DecreeRepeatMode.Daily;
    /// <summary>仅 Once 使用：指定日期；null 表示“今天”（保存时由服务补成当天日期）。</summary>
    public DateOnly? OnceDate { get; set; }
    /// <summary>仅 Weekly 使用：每周哪几天（可多选）。</summary>
    public List<DayOfWeek> DaysOfWeek { get; set; } = new();
    public bool Enabled { get; set; } = true;
    /// <summary>上次成功执行的本地日期（同一天内防重复触发）。</summary>
    public DateOnly? LastFiredDate { get; set; }
    /// <summary>上次成功执行的本地时刻。</summary>
    public DateTime? LastFiredAt { get; set; }
    /// <summary>上次尝试执行的本地时刻（成功或失败都会更新）。</summary>
    public DateTime? LastAttemptAt { get; set; }
    /// <summary>上次执行失败的错误信息；成功后清空。</summary>
    public string LastError { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>一次性项是否已经发过。</summary>
    public bool IsOnceCompleted => Repeat == DecreeRepeatMode.Once && OnceDate is { } d && LastFiredDate == d;

    public ScheduledDecree Clone() => new()
    {
        Id = Id,
        Name = Name,
        Text = Text,
        SenderName = SenderName,
        ToAll = ToAll,
        RecipientIds = new List<string>(RecipientIds ?? new List<string>()),
        RecipientNames = new List<string>(RecipientNames ?? new List<string>()),
        Time = Time,
        Repeat = Repeat,
        OnceDate = OnceDate,
        DaysOfWeek = new List<DayOfWeek>(DaysOfWeek ?? new List<DayOfWeek>()),
        Enabled = Enabled,
        LastFiredDate = LastFiredDate,
        LastFiredAt = LastFiredAt,
        LastAttemptAt = LastAttemptAt,
        LastError = LastError ?? "",
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt
    };
}

/// <summary>v1.16：消息模板（定时传旨编辑时可套用；“远端消息”普通发送框旁也可快捷插入）。</summary>
public sealed class DecreeTemplate
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>模板内容，可含占位符 {班名} / {日期} / {时间} / {发件人}。</summary>
    public string Content { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public DecreeTemplate Clone() => new()
    {
        Id = Id, Title = Title, Content = Content, CreatedAt = CreatedAt, UpdatedAt = UpdatedAt
    };
}

/// <summary>scheduled-decrees.json 的根文档。</summary>
public sealed class ScheduledDecreeData
{
    public int Version { get; set; } = 1;
    public List<ScheduledDecree> Decrees { get; set; } = new();
    public List<DecreeTemplate> Templates { get; set; } = new();
}

/// <summary>交给发送通路的纯数据（与 UI 解耦，便于测试映射）。</summary>
public sealed record DecreeSendRequest(
    string Text,
    string? AttachmentPath,
    bool ToAll,
    IReadOnlyList<string> RecipientIds,
    string SenderName);

/// <summary>HH:mm 解析/格式化（24 小时制本地时间）。</summary>
public static class DecreeTime
{
    public static bool TryParse(string? text, out TimeSpan time)
    {
        time = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Trim().Split(':');
        if (parts.Length != 2) return false;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h)) return false;
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m)) return false;
        if (h < 0 || h > 23 || m < 0 || m > 59) return false;
        time = new TimeSpan(h, m, 0);
        return true;
    }

    public static string Format(TimeSpan time) => $"{time.Hours:00}:{time.Minutes:00}";

    /// <summary>规范化为 "HH:mm"；无法解析时返回 fallback（默认 null → 空串）。</summary>
    public static string Normalize(string? text, TimeSpan? fallback = null)
        => TryParse(text, out var t) ? Format(t) : fallback is { } f ? Format(f) : "";
}

/// <summary>v1.16：模板/定时传旨的正文本占位符渲染（纯函数）。</summary>
public static class DecreeTemplateRenderer
{
    /// <summary>支持占位符：{班名}（当前激活花名册名称）、{日期}（yyyy年M月d日）、{时间}（HH:mm）、{发件人}。</summary>
    public static string Render(string? text, string? className, DateTime now, string? senderName = null)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return text
            .Replace("{班名}", className ?? "")
            .Replace("{日期}", now.ToString("yyyy年M月d日", CultureInfo.InvariantCulture))
            .Replace("{时间}", now.ToString("HH:mm", CultureInfo.InvariantCulture))
            .Replace("{发件人}", senderName ?? "");
    }
}

/// <summary>v1.16：定时传旨的时间计算（纯函数，全部按本地时间，便于注入时钟测试）。</summary>
public static class DecreeSchedule
{
    /// <summary>
    /// 严格晚于 <paramref name="afterExclusive"/> 的下一次计划触发时刻；没有（如一次性已过期、每周未选星期）返回 null。
    /// 只计算“计划”，不考虑 Enabled / LastFiredDate（由调度器判断）。
    /// </summary>
    public static DateTime? NextOccurrence(ScheduledDecree item, DateTime afterExclusive)
    {
        if (item is null || !DecreeTime.TryParse(item.Time, out var tod)) return null;
        var startDate = DateOnly.FromDateTime(afterExclusive);
        switch (item.Repeat)
        {
            case DecreeRepeatMode.Once:
                if (item.OnceDate is not { } onceDate) return null;
                var once = At(onceDate, tod);
                return once > afterExclusive ? once : null;

            case DecreeRepeatMode.Daily:
                // 最多看 2 天即可（今天或明天）
                for (var i = 0; i <= 1; i++)
                {
                    var dt = At(startDate.AddDays(i), tod);
                    if (dt > afterExclusive) return dt;
                }
                return null;

            case DecreeRepeatMode.Weekdays:
                for (var i = 0; i <= 7; i++)
                {
                    var date = startDate.AddDays(i);
                    if (!IsWorkday(date.DayOfWeek)) continue;
                    var dt = At(date, tod);
                    if (dt > afterExclusive) return dt;
                }
                return null;

            case DecreeRepeatMode.Weekly:
                var days = NormalizeDays(item.DaysOfWeek);
                if (days.Count == 0) return null;
                for (var i = 0; i <= 7; i++)
                {
                    var date = startDate.AddDays(i);
                    if (!days.Contains(date.DayOfWeek)) continue;
                    var dt = At(date, tod);
                    if (dt > afterExclusive) return dt;
                }
                return null;

            default:
                return null;
        }
    }

    /// <summary>
    /// 不晚于 <paramref name="now"/> 的最近一次计划触发时刻；没有（一次性未到/已过、每周未选星期）返回 null。
    /// 调度器用它判断“现在这一刻是不是某个计划点刚过去”：只认最近的一个点，避免长时间没检查时把很久以前的点翻出来补发。
    /// </summary>
    public static DateTime? LatestOccurrenceAtOrBefore(ScheduledDecree item, DateTime now)
    {
        if (item is null || !DecreeTime.TryParse(item.Time, out var tod)) return null;
        var today = DateOnly.FromDateTime(now);
        switch (item.Repeat)
        {
            case DecreeRepeatMode.Once:
                if (item.OnceDate is not { } onceDate) return null;
                var once = At(onceDate, tod);
                return once <= now ? once : null;

            case DecreeRepeatMode.Daily:
                var todayAt = At(today, tod);
                return todayAt <= now ? todayAt : At(today.AddDays(-1), tod);

            case DecreeRepeatMode.Weekdays:
                for (var i = 0; i <= 7; i++)
                {
                    var date = today.AddDays(-i);
                    if (!IsWorkday(date.DayOfWeek)) continue;
                    var dt = At(date, tod);
                    if (dt <= now) return dt;
                }
                return null;

            case DecreeRepeatMode.Weekly:
                var days = NormalizeDays(item.DaysOfWeek);
                if (days.Count == 0) return null;
                for (var i = 0; i <= 7; i++)
                {
                    var date = today.AddDays(-i);
                    if (!days.Contains(date.DayOfWeek)) continue;
                    var dt = At(date, tod);
                    if (dt <= now) return dt;
                }
                return null;

            default:
                return null;
        }
    }

    public static bool IsWorkday(DayOfWeek day) => day is DayOfWeek.Monday or DayOfWeek.Tuesday or DayOfWeek.Wednesday
        or DayOfWeek.Thursday or DayOfWeek.Friday;

    /// <summary>去重、按周一..周日的顺序排序并过滤非法枚举值。</summary>
    public static List<DayOfWeek> NormalizeDays(IEnumerable<DayOfWeek>? days)
    {
        var set = new HashSet<DayOfWeek>();
        if (days is not null)
        {
            foreach (var d in days)
                if (Enum.IsDefined(typeof(DayOfWeek), d)) set.Add(d);
        }
        return set.OrderBy(d => ((int)d + 6) % 7).ToList();
    }

    private static DateTime At(DateOnly date, TimeSpan tod)
        => new(date.Year, date.Month, date.Day, tod.Hours, tod.Minutes, 0, DateTimeKind.Unspecified);

    public static string WeekdayName(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "周一",
        DayOfWeek.Tuesday => "周二",
        DayOfWeek.Wednesday => "周三",
        DayOfWeek.Thursday => "周四",
        DayOfWeek.Friday => "周五",
        DayOfWeek.Saturday => "周六",
        DayOfWeek.Sunday => "周日",
        _ => ""
    };

    /// <summary>给列表/提示用的一行重复策略说明。</summary>
    public static string DescribeRepeat(ScheduledDecree item)
    {
        if (item is null) return "";
        var time = DecreeTime.Normalize(item.Time, TimeSpan.Zero);
        return item.Repeat switch
        {
            DecreeRepeatMode.Once => item.OnceDate is { } d ? $"{d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} {time}（仅一次）" : $"仅一次 {time}",
            DecreeRepeatMode.Daily => $"每天 {time}",
            DecreeRepeatMode.Weekdays => $"工作日（周一至周五）{time}",
            DecreeRepeatMode.Weekly => item.NormalizeWeekdaysForDisplay() is { Length: > 0 } w ? $"每周{w} {time}" : $"每周（未选择星期）{time}",
            _ => time
        };
    }
}

internal static class ScheduledDecreeDisplayExtensions
{
    public static string NormalizeWeekdaysForDisplay(this ScheduledDecree item)
        => string.Concat(DecreeSchedule.NormalizeDays(item.DaysOfWeek).Select(DecreeSchedule.WeekdayName));
}
