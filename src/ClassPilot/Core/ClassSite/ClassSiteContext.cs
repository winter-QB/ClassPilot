using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Community;

namespace ClassPilot.Core.ClassSite;

/// <summary>
/// v1.16.0：班级小站数据聚合所需的依赖集合（生产由 AppServices 注入；测试可注入临时文件/固定时钟的服务实例）。
/// 所有依赖均可空：缺老师、缺徽章、缺值日配置、甚至没有花名册时，小站仍能生成不崩。
/// </summary>
public sealed class ClassSiteContext
{
    public ISettingsService Settings { get; init; } = null!;
    public IRosterService Rosters { get; init; } = null!;
    public ITimetableService Timetable { get; init; } = null!;
    public IScheduleService Schedule { get; init; } = null!;
    public IWeekParityService? WeekParity { get; init; }
    public IDutyService? Duty { get; init; }
    public IPickService? Picker { get; init; }
    public CommunityService? Community { get; init; }
    public SemesterAwardService? Awards { get; init; }
    /// <summary>可注入的“现在”（测试固定时间；生产为 DateTime.Now）。</summary>
    public Func<DateTime> Now { get; init; } = () => DateTime.Now;
}
