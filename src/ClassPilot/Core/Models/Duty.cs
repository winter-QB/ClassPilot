namespace ClassPilot.Core.Models;

// ============================================================================
// v1.4.0 值周 / 值日 / 固定任职 数据模型（Lead 冻结契约）
// ============================================================================

public enum DutyMode
{
    /// <summary>值周：整组负责一周，按组轮换。</summary>
    Weekly = 0,
    /// <summary>值日：整组负责一天，按组轮换；组内任务固定。</summary>
    Daily = 1
}

public enum DutyAssignmentMode
{
    /// <summary>每组各自固定任务（第 1 组张三擦黑板、第 2 组李四擦黑板…）。</summary>
    FixedPerGroup = 0,
    /// <summary>所有组共用“任务顺序 → 组员顺序”的自动分配。</summary>
    AutoByOrder = 1
}

/// <summary>岗位（擦黑板 / 扫地 / 班长 / 语文课代表…）。</summary>
public sealed class DutyTask
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>卫生 / 值周 / 班委 / 课代表 / 其他。</summary>
    public string Category { get; set; } = "卫生";
    /// <summary>默认需要人数（每组可覆盖为更多人，如力气活分给女生时安排 2 人）。</summary>
    public int RequiredCount { get; set; } = 1;
    public string Note { get; set; } = "";
    public int Sort { get; set; }

    public DutyTask Clone() => (DutyTask)MemberwiseClone();
}

public sealed class DutyAssignment
{
    public string StudentId { get; set; } = "";
    public string TaskId { get; set; } = "";

    public DutyAssignment Clone() => (DutyAssignment)MemberwiseClone();
}

/// <summary>轮值组：成员名单 + 组内任务分配（每组的成员人数、岗位人数可不同）。</summary>
public sealed class DutyGroup
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> MemberIds { get; set; } = new();
    /// <summary>组内「学生 → 岗位」分配；同一岗位可以有多名学生（一个岗位 2 人）。</summary>
    public List<DutyAssignment> Assignments { get; set; } = new();

    public DutyGroup Clone()
    {
        var copy = (DutyGroup)MemberwiseClone();
        copy.MemberIds = MemberIds.ToList();
        copy.Assignments = Assignments.Select(a => a.Clone()).ToList();
        return copy;
    }
}

/// <summary>某一周的手动覆盖（换组 / 暂停值周）。</summary>
public sealed class DutyWeekOverride
{
    public DateOnly WeekMonday { get; set; }
    /// <summary>null 且 Paused=false 表示按正常轮换。</summary>
    public string? GroupId { get; set; }
    public bool Paused { get; set; }
    public string Note { get; set; } = "";

    public DutyWeekOverride Clone() => (DutyWeekOverride)MemberwiseClone();
}

/// <summary>固定任职：班委（类型/人数/成员均可自定义）。</summary>
public sealed class CommitteeRole
{
    public string Type { get; set; } = "";
    public int Count { get; set; } = 1;
    public List<string> MemberIds { get; set; } = new();

    public CommitteeRole Clone()
    {
        var copy = (CommitteeRole)MemberwiseClone();
        copy.MemberIds = MemberIds.ToList();
        return copy;
    }
}

/// <summary>固定任职：课代表（按科目，人数可自定义）。</summary>
public sealed class SubjectRepRole
{
    public string Subject { get; set; } = "";
    public int Count { get; set; } = 1;
    public List<string> MemberIds { get; set; } = new();

    public SubjectRepRole Clone()
    {
        var copy = (SubjectRepRole)MemberwiseClone();
        copy.MemberIds = MemberIds.ToList();
        return copy;
    }
}

/// <summary>提醒设置（全部可关；v1.4 不强制早读/放学气泡提醒）。</summary>
public sealed class DutyReminderSettings
{
    public bool Enabled { get; set; } = false;
    public bool WeekChangeEnabled { get; set; } = true;
    public int WeekChangeMinutesBefore { get; set; } = 10;
    public bool DailyEnabled { get; set; } = true;
    public int DailyMinutesBefore { get; set; } = 5;
    public bool HandoverEnabled { get; set; } = true;
    public int HandoverMinutesBefore { get; set; } = 5;

    public DutyReminderSettings Clone() => (DutyReminderSettings)MemberwiseClone();
}

/// <summary>展示设置：宠物面板、放学后替换课表、黑板类岗位置顶。</summary>
public sealed class DutyDisplaySettings
{
    public bool ShowOnPet { get; set; } = true;
    /// <summary>放学后把课表位置换成轮值信息。</summary>
    public bool ShowAfterSchoolInfo { get; set; } = true;
    /// <summary>放学后展示时长（分钟），之后恢复“已放学”。</summary>
    public int AfterSchoolMinutes { get; set; } = 60;
    /// <summary>这些关键词的岗位在课表折叠/展开态常驻最顶端（如擦黑板）。</summary>
    public List<string> TopTaskKeywords { get; set; } = new() { "擦黑板", "黑板", "讲台" };
    public bool ShowBlackboardTop { get; set; } = true;

    public DutyDisplaySettings Clone()
    {
        var copy = (DutyDisplaySettings)MemberwiseClone();
        copy.TopTaskKeywords = TopTaskKeywords.ToList();
        return copy;
    }
}

public sealed class DutyCheckInItem
{
    public DateOnly Date { get; set; }
    public List<string> StudentIds { get; set; } = new();
    public int Points { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
    /// <summary>
    /// 打卡时加分所用的花名册 Id（v1.15 起记录）。撤销打卡时按这个花名册扣回积分，
    /// 即使之后切换了激活花名册也不会扣错人；旧数据为空时回退到当前激活花名册。
    /// </summary>
    public string RosterId { get; set; } = "";

    public DutyCheckInItem Clone()
    {
        var copy = (DutyCheckInItem)MemberwiseClone();
        copy.StudentIds = StudentIds.ToList();
        return copy;
    }
}

/// <summary>v1.16 值日清单：某天某个岗位的完成勾选（按 日期 + 岗位 定位）。</summary>
public sealed class DutyChecklistItem
{
    public string TaskId { get; set; } = "";
    public bool Done { get; set; }
    public DateTime? DoneAt { get; set; }

    public DutyChecklistItem Clone() => (DutyChecklistItem)MemberwiseClone();
}

/// <summary>v1.16 值日清单：某一天的清单状态（GroupId 记录生成清单时的值日组，换组后当天清单自动按新组重建）。</summary>
public sealed class DutyChecklistDay
{
    public DateOnly Date { get; set; }
    public string GroupId { get; set; } = "";
    public List<DutyChecklistItem> Items { get; set; } = new();

    public DutyChecklistDay Clone()
    {
        var copy = (DutyChecklistDay)MemberwiseClone();
        copy.Items = Items.Select(i => i.Clone()).ToList();
        return copy;
    }
}

/// <summary>
/// v1.16 缺值日 / 替值 / 次日还值记录（随 duty.json 一起备份）。
/// 语义：<see cref="AbsentStudentId"/> 在 <see cref="Date"/> 缺值日，由 <see cref="SubstituteStudentId"/>（可空=无人替）替其完成
/// <see cref="TaskIds"/> 岗位；<see cref="Repaid"/> 表示缺值学生后来是否替回原替值学生（还值），<see cref="RepaidDate"/> 为还值日期。
/// </summary>
public sealed class DutySubstitutionRecord
{
    public string Id { get; set; } = "";
    /// <summary>缺值日日期。</summary>
    public DateOnly Date { get; set; }
    public string AbsentStudentId { get; set; } = "";
    /// <summary>记录时的缺值学生姓名快照（花名册后续改名/换班不影响历史）。</summary>
    public string AbsentStudentName { get; set; } = "";
    public string GroupId { get; set; } = "";
    public string GroupName { get; set; } = "";
    /// <summary>缺值的岗位（可多选；空 = 未指定/全部）。</summary>
    public List<string> TaskIds { get; set; } = new();
    public List<string> TaskNames { get; set; } = new();
    /// <summary>替值学生；空 = 无人替。</summary>
    public string SubstituteStudentId { get; set; } = "";
    public string SubstituteStudentName { get; set; } = "";
    /// <summary>缺值学生是否已经还值（替回原替值学生）。</summary>
    public bool Repaid { get; set; }
    public DateOnly? RepaidDate { get; set; }
    public string RepaidNote { get; set; } = "";
    public string Note { get; set; } = "";
    public DateTime RecordedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    public DutySubstitutionRecord Clone()
    {
        var copy = (DutySubstitutionRecord)MemberwiseClone();
        copy.TaskIds = TaskIds.ToList();
        copy.TaskNames = TaskNames.ToList();
        return copy;
    }
}

/// <summary>值周/值日完整配置，持久化到 %APPDATA%\ClassPilot\duty.json。</summary>
public sealed class DutyConfig
{
    public int Version { get; set; } = 1;
    public DutyMode Mode { get; set; } = DutyMode.Weekly;
    public DutyAssignmentMode AssignmentMode { get; set; } = DutyAssignmentMode.FixedPerGroup;
    /// <summary>第一个值周组 / 第一轮值日从哪一周（周一）开始；null = 用学期第一周。</summary>
    public DateOnly? AnchorMonday { get; set; }
    public List<DutyTask> Tasks { get; set; } = new();
    public List<DutyGroup> Groups { get; set; } = new();
    /// <summary>组轮换顺序（GroupId）。</summary>
    public List<string> Order { get; set; } = new();
    public List<DutyWeekOverride> WeekOverrides { get; set; } = new();
    public List<CommitteeRole> Committee { get; set; } = new();
    public List<SubjectRepRole> SubjectReps { get; set; } = new();
    public DutyReminderSettings Reminders { get; set; } = new();
    public DutyDisplaySettings Display { get; set; } = new();
    /// <summary>打卡是否加课堂积分（默认关），打卡记录历史。</summary>
    public bool AwardPointsOnCheckIn { get; set; } = false;
    public List<DutyCheckInItem> CheckIns { get; set; } = new();

    // ---------------- v1.16 值日 2.0 ----------------
    /// <summary>
    /// 永久轮换基准：自这个周期（值周制 = 所在周周一；值日制 = 当天）起，轮换顺序从 <see cref="RotationBaseGroupId"/> 开始。
    /// null = 没有永久调整，仍按 <see cref="AnchorMonday"/>（开学第一周）从 Order 第一组开始。
    /// 基准之前的历史周期不受影响；基准之后按 Order 顺序自然轮换。
    /// </summary>
    public DateOnly? RotationBaseMonday { get; set; }
    public string? RotationBaseGroupId { get; set; }
    public DateTime? RotationBaseSetAt { get; set; }
    /// <summary>每日值日清单勾选状态（按日期持久化；零点后自然切换到新的一天）。</summary>
    public List<DutyChecklistDay> Checklists { get; set; } = new();
    /// <summary>最近一次自动弹出值日清单的日期（每日最多自动弹一次；手动关闭后不再反复弹）。</summary>
    public DateOnly? ChecklistAutoShownDate { get; set; }
    /// <summary>缺值日 / 替值 / 还值记录。</summary>
    public List<DutySubstitutionRecord> Substitutions { get; set; } = new();

    public DutyConfig Clone()
    {
        var copy = (DutyConfig)MemberwiseClone();
        copy.Tasks = Tasks.Select(t => t.Clone()).ToList();
        copy.Groups = Groups.Select(g => g.Clone()).ToList();
        copy.Order = Order.ToList();
        copy.WeekOverrides = WeekOverrides.Select(w => w.Clone()).ToList();
        copy.Committee = Committee.Select(c => c.Clone()).ToList();
        copy.SubjectReps = SubjectReps.Select(s => s.Clone()).ToList();
        copy.Reminders = Reminders.Clone();
        copy.Display = Display.Clone();
        copy.CheckIns = CheckIns.Select(c => c.Clone()).ToList();
        copy.Checklists = Checklists.Select(c => c.Clone()).ToList();
        copy.Substitutions = Substitutions.Select(s => s.Clone()).ToList();
        return copy;
    }
}

// ------------------------- 解析后的展示 DTO -------------------------

public sealed class DutyTaskView
{
    public string TaskId { get; init; } = "";
    public string TaskName { get; init; } = "";
    public string Category { get; init; } = "";
    public IReadOnlyList<string> StudentIds { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> StudentNames { get; init; } = Array.Empty<string>();
    public bool IsTopTask { get; init; }
    /// <summary>成员键（= <see cref="StudentIds"/> 的别名；v1.16 班级小站等只读聚合使用）。</summary>
    public IReadOnlyList<string> MemberKeys => StudentIds;
    public string MembersText => StudentNames.Count == 0 ? "未安排" : string.Join("、", StudentNames);
}

public sealed class DutyScheduleView
{
    public DateOnly Date { get; init; }
    public DutyMode Mode { get; init; }
    public bool IsPaused { get; init; }
    public string? GroupId { get; init; }
    public string? GroupName { get; init; }
    public IReadOnlyList<DutyTaskView> Tasks { get; init; } = Array.Empty<DutyTaskView>();
    /// <summary>宠物面板用短文本行（已按“黑板类置顶”排序）。</summary>
    public IReadOnlyList<string> PanelLines { get; init; } = Array.Empty<string>();

    public string Summary => IsPaused
        ? "本周暂停"
        : !string.IsNullOrEmpty(GroupName) ? GroupName! : "未配置";
}

// ------------------------- v1.16 值日清单 / 统计 DTO -------------------------

public sealed class DutyChecklistTaskView
{
    public string TaskId { get; init; } = "";
    public string TaskName { get; init; } = "";
    public IReadOnlyList<string> StudentIds { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> StudentNames { get; init; } = Array.Empty<string>();
    public bool Done { get; init; }
    public string MembersText => StudentNames.Count == 0 ? "未安排" : string.Join("、", StudentNames);
}

public sealed class DutyChecklistView
{
    public DateOnly Date { get; init; }
    public string GroupId { get; init; } = "";
    public string GroupName { get; init; } = "";
    public bool IsPaused { get; init; }
    public IReadOnlyList<DutyChecklistTaskView> Items { get; init; } = Array.Empty<DutyChecklistTaskView>();
    public int DoneCount => Items.Count(i => i.Done);
    public int TotalCount => Items.Count;
    public bool IsEmpty => TotalCount == 0;
    public bool IsComplete => TotalCount > 0 && DoneCount == TotalCount;
}

/// <summary>v1.16 本学期每人值日统计（按当前激活花名册）。</summary>
public sealed class DutyStudentStat
{
    public string StudentId { get; init; } = "";
    public string StudentName { get; init; } = "";
    /// <summary>已排班次数（值周制 = 被排到的周数；值日制 = 被排到的天数，含临时换组/暂停后的实际安排）。</summary>
    public int ScheduledCount { get; set; }
    /// <summary>完成次数：当天清单全部勾选 或 当天值日打卡（同一人同一天只计 1 次）。</summary>
    public int CompletedCount { get; set; }
    /// <summary>替别人值日的次数（缺值/替值记录中作为“替值学生”）。</summary>
    public int SubstituteCount { get; set; }
    /// <summary>缺值次数（缺值/替值记录中作为“缺值学生”）。</summary>
    public int AbsentCount { get; set; }
    /// <summary>已还值次数（缺值后替回原替值学生，且已标记“已还值”）。</summary>
    public int RepaidCount { get; set; }
}

public sealed class DutySemesterStats
{
    public string RosterId { get; init; } = "";
    public string RosterName { get; init; } = "";
    public DateOnly From { get; init; }
    public DateOnly To { get; init; }
    public IReadOnlyList<DutyStudentStat> Students { get; init; } = Array.Empty<DutyStudentStat>();
    public string Note { get; init; } = "";
    public bool HasRange { get; init; }
}
