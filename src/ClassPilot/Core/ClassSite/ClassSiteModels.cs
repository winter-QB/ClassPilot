namespace ClassPilot.Core.ClassSite;

// ============================================================================
// v1.16.0：离线班级小站（学生端网页首页）的数据模型。
// 这些类型只描述“给页面看的数据”，全部为纯数据、可 JSON 序列化后内嵌进 HTML。
// ============================================================================

/// <summary>小站设置（独立保存到 class-site-settings.json，不塞进 settings.json）。</summary>
public sealed class ClassSiteSettings
{
    public int Version { get; set; } = 1;

    /// <summary>输出目录；空字符串表示使用默认目录 %APPDATA%\ClassPilot\class-site。</summary>
    public string OutputDirectory { get; set; } = "";

    public DateTime? LastGeneratedAt { get; set; }

    /// <summary>
    /// v1.16 安全加固（默认关闭）：是否允许通过主端本地 HTTP 服务（局域网 / 已启用的现有中继）访问在线班级小站 GET /site。
    /// 开启后在线版会展示班级公开信息（班名、课表、同学与老师姓名/学号/生日/积分/座位、值日、作业、徽章等）。
    /// 关闭时 /site 返回 403、GetSiteUrl() 返回空；离线 index.html 的生成与打开不受影响。旧设置文件没有该字段 → false。
    /// </summary>
    public bool OnlineSiteEnabled { get; set; } = false;

    /// <summary>
    /// v1.16 安全加固（默认关闭）：是否允许已登录手机遥控的会话在小站提交传旨（POST /api/site/decree）。
    /// 提交的传旨进入主端「远端消息 → 待审核」，由老师点“通过并全屏传旨”后才提醒；需同时开启 OnlineSiteEnabled。
    /// </summary>
    public bool SiteDecreeEnabled { get; set; } = false;

    public ClassSiteSettings Clone() => new()
    {
        Version = Version,
        OutputDirectory = OutputDirectory,
        LastGeneratedAt = LastGeneratedAt,
        OnlineSiteEnabled = OnlineSiteEnabled,
        SiteDecreeEnabled = SiteDecreeEnabled
    };
}

/// <summary>首页“完整课表”里的一行节次（常规周课表 + 今日临时时间表的并集）。</summary>
public sealed class SitePeriodRow
{
    /// <summary>课表原始节次索引（与 timetable.Days[*].PeriodIndex 对应）。</summary>
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public string TimeText { get; set; } = "";
    /// <summary>今日临时时间表里该节的显示时间（若与常规不同）。</summary>
    public string TodayTimeText { get; set; } = "";
    public bool TimeChanged { get; set; }
    /// <summary>该节今天是否被临时时间表取消（整行置灰用）。</summary>
    public bool TodayCancelled { get; set; }
}

/// <summary>课表一格（某天 × 某节）。</summary>
public sealed class SiteCell
{
    public string Course { get; set; } = "";
    /// <summary>单双周另一周的课程（与 Course 不同时才显示）。</summary>
    public string Alt { get; set; } = "";
    /// <summary>主课程标签（“单周”/“双周”）；无单双周差异时为空。</summary>
    public string Label { get; set; } = "";
    /// <summary>另一周标签（“双周”/“单周”）。</summary>
    public string AltLabel { get; set; } = "";
    /// <summary>标记：replaced（临时换课）/ cancelled（取消）/ temp-cancel（临时时间表取消）。</summary>
    public string NoteKind { get; set; } = "";
    public string Note { get; set; } = "";
    /// <summary>被替换前的原课程（调课时展示删除线）。</summary>
    public string Original { get; set; } = "";
    public bool Empty => string.IsNullOrWhiteSpace(Course) && string.IsNullOrWhiteSpace(Alt) && string.IsNullOrEmpty(NoteKind);
}

public sealed class SiteDay
{
    /// <summary>1=周一 … 7=周日。</summary>
    public int Dow { get; set; }
    public string Name { get; set; } = "";
    /// <summary>本周该天的日期文字（“12月21日”），今天为“今天”。</summary>
    public string DateText { get; set; } = "";
    public bool IsToday { get; set; }
    public bool HasCourses { get; set; }
    public List<SiteCell> Cells { get; set; } = new();
}

/// <summary>今日实际要上的课（已应用调课/取消/单双周/铃声误差），供 JS 实时计算当前课程。</summary>
public sealed class SiteOccurrence
{
    public int PeriodIndex { get; set; }
    public string PeriodName { get; set; } = "";
    public string Course { get; set; } = "";
    public string Start { get; set; } = "";
    public string End { get; set; } = "";
    /// <summary>从 0 点起的分钟数（含秒的小数），JS 直接用本地时钟比较。</summary>
    public double StartMinutes { get; set; }
    public double EndMinutes { get; set; }
}

public sealed class SiteBadge
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = "";
}

public sealed class SitePersonLink
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class SiteSeatInfo
{
    public int Row { get; set; }
    public int Column { get; set; }
    public string Label { get; set; } = "";
    public List<SitePersonLink> DeskMates { get; set; } = new();
    public List<SitePersonLink> Front { get; set; } = new();
    public List<SitePersonLink> Back { get; set; } = new();
}

public sealed class SiteDutyRecord
{
    public string DateText { get; set; } = "";
    public string Task { get; set; } = "";
}

public sealed class SiteStudent
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string StudentId { get; set; } = "";
    public string Initial { get; set; } = "";
    public int Points { get; set; }
    public int PickCount { get; set; }
    /// <summary>成长等级 1–5 与称号（来自 SemesterAwardService 的鼓励口径，不排名）。</summary>
    public int GrowthLevel { get; set; }
    public int GrowthValue { get; set; }
    public string GrowthLevelTitle { get; set; } = "";
    /// <summary>班级职务 / 课代表（来自值日服务的固定任职配置）。</summary>
    public List<string> Roles { get; set; } = new();
    // ---- 生日 ----
    public bool HasBirthday { get; set; }
    public string BirthdayText { get; set; } = "";
    public string Zodiac { get; set; } = "";
    public int DaysToBirthday { get; set; } = -1;
    public string BirthdayCountdownText { get; set; } = "";
    public int? AgeNext { get; set; }
    // ---- 值日 ----
    public List<string> DutyToday { get; set; } = new();
    public List<string> DutyWeek { get; set; } = new();
    public int DutyCheckInCount { get; set; }
    public string LastDutyText { get; set; } = "";
    public string DutyGroupName { get; set; } = "";
    // ---- 徽章 / 座位 ----
    public List<SiteBadge> Badges { get; set; } = new();
    public SiteSeatInfo? Seat { get; set; }
    /// <summary>与 TA 同一天生日的同学姓名（不含自己）。</summary>
    public List<string> SameBirthdayNames { get; set; } = new();
}

public sealed class SiteTeacher
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Initial { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Role { get; set; } = "";
    public string Bio { get; set; } = "";
    public bool HasBirthday { get; set; }
    public string BirthdayText { get; set; } = "";
    public string Zodiac { get; set; } = "";
    public int DaysToBirthday { get; set; } = -1;
    public string BirthdayCountdownText { get; set; } = "";
    public int? AgeNext { get; set; }
    /// <summary>从课表里匹配到的任教课程名（只列真实存在的课程）。</summary>
    public List<string> Courses { get; set; } = new();
    public int WeeklyPeriods { get; set; }
}

public sealed class SiteDutyTask
{
    public string TaskId { get; set; } = "";
    public string TaskName { get; set; } = "";
    public string Category { get; set; } = "";
    public List<SitePersonLink> Members { get; set; } = new();
}

public sealed class SiteDutyInfo
{
    public bool Available { get; set; }
    public bool IsDaily { get; set; }
    /// <summary>“今日值日”/“本周值周”。</summary>
    public string ModeText { get; set; } = "";
    public string GroupName { get; set; } = "";
    public bool Paused { get; set; }
    public string PausedText { get; set; } = "";
    public List<SiteDutyTask> TodayTasks { get; set; } = new();
    /// <summary>轮换预告：值周模式为“本周/下周”，值日模式为“今天/明天/周X”。</summary>
    public List<SiteDutyPreview> Preview { get; set; } = new();
}

public sealed class SiteDutyPreview
{
    public string Label { get; set; } = "";
    public string GroupName { get; set; } = "";
    public bool Paused { get; set; }
    public string Note { get; set; } = "";
    public string Date { get; set; } = "";
}

public sealed class SiteHomeworkEntry
{
    public string Subject { get; set; } = "";
    public string Content { get; set; } = "";
}

public sealed class SiteHomeworkDay
{
    public string Date { get; set; } = "";
    public string Label { get; set; } = "";
    public string DateText { get; set; } = "";
    public List<SiteHomeworkEntry> Entries { get; set; } = new();
    public string EmptyText { get; set; } = "暂无作业";
}

public sealed class SiteHomeworkBlock
{
    public SiteHomeworkDay Today { get; set; } = new();
    public SiteHomeworkDay Yesterday { get; set; } = new();
}

/// <summary>一条换课/调整展示项。</summary>
public sealed class SiteOverrideItem
{
    public string PeriodText { get; set; } = "";
    /// <summary>replaced / cancelled / temp-cancel / temp-time / note。</summary>
    public string Kind { get; set; } = "";
    public string Badge { get; set; } = "";
    public string Text { get; set; } = "";
    public string Detail { get; set; } = "";
}

public sealed class SiteOverrideGroup
{
    public string Date { get; set; } = "";
    /// <summary>“今天”/“明天”/“后天”/“12月30日 周三”。</summary>
    public string DateText { get; set; } = "";
    public bool IsToday { get; set; }
    public string Weekday { get; set; } = "";
    public List<SiteOverrideItem> Items { get; set; } = new();
}

public sealed class SiteBirthdayItem
{
    public string Name { get; set; } = "";
    /// <summary>“学生”/“老师”。</summary>
    public string Role { get; set; } = "";
    public string Detail { get; set; } = "";
    public string DateText { get; set; } = "";   // “12月26日”
    public int DaysUntil { get; set; }
    public string DaysText { get; set; } = "";   // “今天”/“3 天后”
    public bool IsToday { get; set; }
    /// <summary>点击跳转：学生 key 或老师 id；空表示不可跳转。</summary>
    public string TargetKind { get; set; } = "";
    public string TargetKey { get; set; } = "";
}

public sealed class SiteAnniversaryItem
{
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "";
    public string DateText { get; set; } = "";
    public int DaysUntil { get; set; }
    public string DaysText { get; set; } = "";
    public bool IsToday { get; set; }
    public string Note { get; set; } = "";
}

public sealed class SiteCountdownItem
{
    public string Name { get; set; } = "";
    public string DateText { get; set; } = "";
    public int DaysLeft { get; set; }
    public string DaysText { get; set; } = "";
    public string Color { get; set; } = "#FFD166";
}

public sealed class SiteBadgeWallItem
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = "";
    public List<SitePersonLink> Holders { get; set; } = new();
}

/// <summary>整页数据：序列化为 JSON 后注入 &lt;script id="site-data" type="application/json"&gt;。</summary>
public sealed class ClassSiteData
{
    public int SchemaVersion { get; set; } = 1;
    public string SiteTitle { get; set; } = "班级小站";
    public string Version { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string Subject { get; set; } = "";
    public string RosterName { get; set; } = "";
    public int StudentCount { get; set; }
    public string GeneratedAt { get; set; } = "";
    /// <summary>ISO 时间（带时区偏移），JS 用来判断页面数据是否为“今天”。</summary>
    public string GeneratedIso { get; set; } = "";
    public string TodayDate { get; set; } = "";
    public string TodayLabel { get; set; } = "";
    public string WeekdayName { get; set; } = "";
    /// <summary>1=周一 … 7=周日；0=无法确定。</summary>
    public int TodayDow { get; set; }
    public string WeekParityText { get; set; } = "";
    public string WeekInfoText { get; set; } = "";
    // ---- 课表 ----
    public List<SitePeriodRow> Periods { get; set; } = new();
    public List<SiteDay> Days { get; set; } = new();
    public List<SiteOccurrence> Today { get; set; } = new();
    public string TodayEmptyNote { get; set; } = "";
    public bool TimetableAvailable { get; set; }
    public string TimetableNote { get; set; } = "";
    // ---- 名单 ----
    public List<SiteStudent> Students { get; set; } = new();
    public List<SiteTeacher> Teachers { get; set; } = new();
    // ---- 模块 ----
    public SiteDutyInfo Duty { get; set; } = new();
    public SiteHomeworkBlock Homework { get; set; } = new();
    public List<SiteOverrideGroup> Overrides { get; set; } = new();
    public string OverrideEmptyText { get; set; } = "暂无调课";
    public List<SiteBirthdayItem> TodayBirthdays { get; set; } = new();
    public List<SiteBirthdayItem> BirthdayWall { get; set; } = new();
    public List<SiteAnniversaryItem> Anniversaries { get; set; } = new();
    public List<SiteCountdownItem> Countdowns { get; set; } = new();
    public List<SiteBadgeWallItem> BadgeWall { get; set; } = new();
    public string TipOfDay { get; set; } = "";
    /// <summary>离线生成时由主端写入的在线版地址（服务未启动时为空）。</summary>
    public string OnlineUrl { get; set; } = "";
}
