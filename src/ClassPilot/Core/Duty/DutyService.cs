using System.Text;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.IO;
using ClassPilot.Core.Models;
using ClassPilot.Core.Settings;

namespace ClassPilot.Core.Duty;

/// <summary>
/// v1.4.0 值周 / 值日 / 固定任职服务（完整实现）。
///
/// 设计依据：`docs/值周值日与单双周设计-v1.4.md`（§29 为最终决定）+ `ARCHITECTURE.md` §13。
/// 核心规则：
/// • 统一“按组轮换”：Weekly = 每周换一组；Daily = 每天换一组；
///   轮换起点 = <see cref="DutyConfig.AnchorMonday"/>（null 时取 <c>Settings.SemesterFirstWeekMonday</c>），
///   顺序 = <see cref="DutyConfig.Order"/>；负数周 / 跨年用 floor-division + 非负取模。
/// • 覆盖优先：值周模式按“周”覆盖/暂停（键=周一），值日模式按“当天”覆盖/暂停（键=日期）；
///   暂停仍占一个周期（值周的下一周继续下一组；值日的第二天继续下一组）。
/// • 任务分配两种模式：FixedPerGroup（每组各自固定）/ AutoByOrder（任务顺序 → 组员顺序自动分配）；
///   同一岗位可安排多人（同 TaskId 多条 Assignment）；允许一人多岗；每组成员数/岗位人数可不同。
/// • 班委 / 课代表为固定任职，不参与轮换；姓名按当前花名册解析，缺失显示“已不在花名册”。
/// • 黑板/讲台类岗位（关键词可配置）在排班与宠物面板中置顶。
/// • 打卡默认不积分；开启 <see cref="DutyConfig.AwardPointsOnCheckIn"/> 时调用 <see cref="IRosterService.AddPoints"/>。
/// 配置持久化到 <c>%APPDATA%\ClassPilot\duty.json</c>（原子写），并纳入备份。
/// 时间通过 <c>Func&lt;DateTime&gt;</c> 注入，轮换只依赖传入日期，便于测试。
/// </summary>
public sealed class DutyService : IDutyService
{
    /// <summary>周覆盖/轮换最多向前预览的周数。</summary>
    public const int MaxPreviewWeeks = 52;

    private readonly object _gate = new();
    private readonly ISettingsService _settings;
    private readonly IRosterService _rosters;
    private readonly string _path;
    private readonly Func<DateTime> _now;
    private DutyConfig _config;

    // =========================================================================
    // 构造 / 生命周期
    // =========================================================================

    /// <summary>宿主（AppServices）使用的构造函数。</summary>
    public DutyService(ISettingsService settings, IRosterService rosters)
        : this(settings, rosters, Path.Combine(AppPaths.Root, "duty.json"), null)
    {
    }

    public DutyService(ISettingsService settings, IRosterService rosters, string path)
        : this(settings, rosters, path, null)
    {
    }

    /// <summary>可测试构造函数：注入 duty.json 路径与时间。</summary>
    public DutyService(ISettingsService settings, IRosterService rosters, string path, Func<DateTime>? now)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _rosters = rosters ?? throw new ArgumentNullException(nameof(rosters));
        _path = string.IsNullOrWhiteSpace(path) ? Path.Combine(AppPaths.Root, "duty.json") : path;
        _now = now ?? (() => DateTime.Now);
        _config = LoadCore();
    }

    public DutyConfig Config
    {
        // 返回克隆：调用方不能直接改内部状态，修改后必须 Save
        get { lock (_gate) return _config.Clone(); }
    }

    public bool IsConfigured
    {
        get
        {
            lock (_gate)
            {
                return _config.Tasks.Count > 0 && EffectiveOrder(_config).Count > 0 && ResolveAnchor(_config) is not null;
            }
        }
    }

    public bool NeedsFirstTimeSetup => !_settings.Current.DutySetupCompleted;

    public event EventHandler? Changed;

    // =========================================================================
    // 保存 / 重载
    // =========================================================================

    public void Save(DutyConfig config)
    {
        lock (_gate)
        {
            // 保持原有语义：保存传入的配置对象（CheckIn 等会继续写入它的 CheckIns；
            // 外部读取请用 Config 属性，那里返回的是克隆）
            _config = Normalize(config ?? new DutyConfig());
            PersistCore();
        }
        SyncSettingsFromConfig();
        RaiseChanged();
    }

    public void Reload()
    {
        lock (_gate)
        {
            _config = LoadCore();
        }
        RaiseChanged();
    }

    // =========================================================================
    // 排班解析
    // =========================================================================

    public DutyScheduleView GetSchedule(DateOnly date)
    {
        DutyConfig config;
        lock (_gate) config = _config;
        return BuildSchedule(config, date);
    }

    public IReadOnlyList<DutyWeekInfo> GetRotationPreview(DateOnly fromAnyDay, int weeks)
    {
        DutyConfig config;
        lock (_gate) config = _config;
        weeks = Math.Clamp(weeks, 1, MaxPreviewWeeks);
        var result = new List<DutyWeekInfo>(weeks);
        var anchor = ResolveAnchor(config);
        var order = EffectiveOrder(config);
        if (anchor is null || order.Count == 0 || config.Tasks.Count == 0) return result;

        if (config.Mode == DutyMode.Weekly)
        {
            var startMonday = ToMonday(fromAnyDay);
            for (var i = 0; i < weeks; i++)
            {
                var monday = startMonday.AddDays(7 * i);
                result.Add(BuildWeekInfo(config, anchor.Value, order, monday));
            }
        }
        else
        {
            // 值日模式：每天一组，这里返回未来 N 天的安排（每项一个日期）
            for (var i = 0; i < weeks; i++)
            {
                var day = fromAnyDay.AddDays(i);
                var schedule = BuildSchedule(config, day);
                result.Add(new DutyWeekInfo
                {
                    WeekMonday = day,
                    GroupId = schedule.GroupId,
                    GroupName = schedule.GroupName,
                    Paused = schedule.IsPaused,
                    Note = schedule.IsPaused ? "值日暂停" : ""
                });
            }
        }
        return result;
    }

    public void SetWeekOverride(DateOnly weekMonday, string? groupId, bool paused, string? note)
    {
        var groupIdTrimmed = groupId?.Trim() ?? "";
        var noteTrimmed = note?.Trim() ?? "";

        lock (_gate)
        {
            // 值周模式：键为所在周周一；值日模式：键为传入的“当天”（DutyWindow 日模式传今天）
            var key = _config.Mode == DutyMode.Weekly ? ToMonday(weekMonday) : weekMonday;
            var existing = _config.WeekOverrides.FirstOrDefault(w => w.WeekMonday == key);
            if (!paused && groupIdTrimmed.Length == 0)
            {
                // 恢复自动轮换
                if (existing is null) return;
                _config.WeekOverrides.Remove(existing);
            }
            else
            {
                var targetGroupId = paused ? null : groupIdTrimmed;
                if (!paused && !_config.Groups.Any(g => string.Equals(g.Id, targetGroupId, StringComparison.Ordinal)))
                    throw new InvalidOperationException("找不到要指定的小组，请刷新后重试。");

                if (existing is null)
                {
                    _config.WeekOverrides.Add(new DutyWeekOverride
                    {
                        WeekMonday = key,
                        GroupId = targetGroupId,
                        Paused = paused,
                        Note = noteTrimmed
                    });
                }
                else
                {
                    existing.GroupId = targetGroupId;
                    existing.Paused = paused;
                    existing.Note = noteTrimmed;
                }
            }

            _config = Normalize(_config);
            PersistCore();
        }
        RaiseChanged();
    }

    // =========================================================================
    // v1.16 值日 2.0：永久轮换 / 值日清单 / 缺值替值还值 / 学期统计
    // =========================================================================

    /// <summary>
    /// v1.16 永久轮换：把 <paramref name="cycleDate"/> 所在的当前周期（值周制 = 所在周；值日制 = 当天）
    /// 设为 <paramref name="groupId"/>，并永久以此为新基准 —— 下一个周期（下周 / 明天）从所选组的下一组继续，
    /// 再下一个周期继续下一组，依此循环。
    /// 与 <see cref="SetWeekOverride"/>（临时换组，只改当前周期，原基准不变）互相独立：
    /// • 本次周期若之前设过“临时换组（指定组）”，会被移除，让新基准在本周期直接生效；
    /// • 暂停记录保留（暂停仍占一个周期，下一周期 = 所选组的下一组）；
    /// • 其他周期已有的临时覆盖/暂停、打卡历史、清单勾选都不受影响。
    /// </summary>
    public void SetPermanentRotation(DateOnly cycleDate, string groupId)
    {
        var gid = (groupId ?? "").Trim();
        if (gid.Length == 0) throw new ArgumentException("请选择要从哪一组开始轮换。", nameof(groupId));

        lock (_gate)
        {
            if (!_config.Groups.Any(g => string.Equals(g.Id, gid, StringComparison.Ordinal)))
                throw new InvalidOperationException("找不到要指定的小组，请刷新后重试。");
            var order = EffectiveOrder(_config);
            if (!order.Contains(gid, StringComparer.Ordinal))
                throw new InvalidOperationException("该小组不在轮换顺序中，请检查分组顺序。");

            var key = _config.Mode == DutyMode.Weekly ? ToMonday(cycleDate) : cycleDate;
            _config.RotationBaseMonday = key;
            _config.RotationBaseGroupId = gid;
            _config.RotationBaseSetAt = _now();

            // 本周期若只是“临时换组（指定组）”，移除它，让永久基准在本周期直接生效；暂停记录保留。
            var sameCycle = _config.WeekOverrides.FirstOrDefault(w => w.WeekMonday == key);
            if (sameCycle is not null && !sameCycle.Paused) _config.WeekOverrides.Remove(sameCycle);

            _config = Normalize(_config);
            PersistCore();
        }
        RaiseChanged();
    }

    /// <summary>v1.16 清除永久轮换基准，恢复为按开学第一周（AnchorMonday）从 Order 第一组开始轮换。已有的临时覆盖/暂停保留。</summary>
    public void ClearPermanentRotation()
    {
        lock (_gate)
        {
            if (_config.RotationBaseMonday is null && _config.RotationBaseGroupId is null) return;
            _config.RotationBaseMonday = null;
            _config.RotationBaseGroupId = null;
            _config.RotationBaseSetAt = null;
            _config = Normalize(_config);
            PersistCore();
        }
        RaiseChanged();
    }

    /// <summary>v1.16 某一天的值日检查清单（岗位来自当天实际值日安排；勾选状态按日期持久化；换组后当天清单按新组重建）。</summary>
    public DutyChecklistView GetChecklist(DateOnly date)
    {
        DutyConfig config;
        lock (_gate) config = _config;
        return BuildChecklistView(config, date, RosterMap());
    }

    /// <summary>v1.16 勾选/取消某一个岗位。岗位不在当天安排里时返回 false 且不改动。</summary>
    public bool SetChecklistItem(DateOnly date, string taskId, bool done)
    {
        var tid = (taskId ?? "").Trim();
        if (tid.Length == 0) return false;
        var changed = false;
        lock (_gate)
        {
            var schedule = BuildSchedule(_config, date);
            if (!schedule.Tasks.Any(t => string.Equals(t.TaskId, tid, StringComparison.Ordinal))) return false;
            var day = EnsureChecklistDay(_config, date, schedule, out var reset);
            var item = day.Items.FirstOrDefault(i => string.Equals(i.TaskId, tid, StringComparison.Ordinal));
            if (item is null)
            {
                item = new DutyChecklistItem { TaskId = tid };
                day.Items.Add(item);
            }
            if (item.Done != done)
            {
                item.Done = done;
                item.DoneAt = done ? _now() : null;
                changed = true;
            }
            else if (!reset)
            {
                return false;
            }
            _config = Normalize(_config);
            PersistCore();
        }
        RaiseChanged();
        return changed;
    }

    /// <summary>v1.16 全部勾选（<paramref name="done"/>=true）或全部撤销（false）。返回状态发生变化的岗位数。</summary>
    public int SetChecklistAll(DateOnly date, bool done)
    {
        var changed = 0;
        lock (_gate)
        {
            var schedule = BuildSchedule(_config, date);
            if (schedule.Tasks.Count == 0) return 0;
            var day = EnsureChecklistDay(_config, date, schedule, out var reset);
            foreach (var task in schedule.Tasks)
            {
                var item = day.Items.FirstOrDefault(i => string.Equals(i.TaskId, task.TaskId, StringComparison.Ordinal));
                if (item is null)
                {
                    item = new DutyChecklistItem { TaskId = task.TaskId };
                    day.Items.Add(item);
                }
                if (item.Done == done) continue;
                item.Done = done;
                item.DoneAt = done ? _now() : null;
                changed++;
            }
            if (changed == 0 && !reset) return 0;
            _config = Normalize(_config);
            PersistCore();
        }
        RaiseChanged();
        return changed;
    }

    /// <summary>
    /// v1.16 自动弹出判定（纯逻辑，便于测试）：只有“放学后”（ClassClock 进入 AfterSchool）才返回 true，
    /// 午休/普通课间/上课/放学前都不弹；当天没有有效值日安排（暂停/未配置/无岗位）不弹；
    /// 同一天已经自动弹过一次（ChecklistAutoShownDate == date）不再弹 —— 手动关闭后不反复弹。
    /// </summary>
    public bool ShouldAutoShowChecklist(DateOnly date, bool isAfterSchool)
    {
        if (!isAfterSchool) return false;
        lock (_gate)
        {
            if (_config.ChecklistAutoShownDate == date) return false;
            var schedule = BuildSchedule(_config, date);
            return !schedule.IsPaused && schedule.Tasks.Count > 0;
        }
    }

    /// <summary>
    /// v1.16 尝试占用“今天自动弹出过”的标记：成功返回 true（调用方随后弹出清单窗口）；
    /// 已弹过或当天没有有效值日安排返回 false。标记写入 duty.json，重启应用后同一天也不会重复弹。
    /// </summary>
    public bool TryBeginChecklistAutoShow(DateOnly date)
    {
        lock (_gate)
        {
            if (_config.ChecklistAutoShownDate == date) return false;
            var schedule = BuildSchedule(_config, date);
            if (schedule.IsPaused || schedule.Tasks.Count == 0) return false;
            _config.ChecklistAutoShownDate = date;
            PersistCore();
            return true;
        }
    }

    /// <summary>v1.16 查询缺值日 / 替值 / 还值记录（可按日期范围过滤），按日期倒序。</summary>
    public IReadOnlyList<DutySubstitutionRecord> GetSubstitutions(DateOnly? from = null, DateOnly? to = null)
    {
        lock (_gate)
        {
            return _config.Substitutions
                .Where(r => (from is null || r.Date >= from.Value) && (to is null || r.Date <= to.Value))
                .OrderByDescending(r => r.Date)
                .ThenByDescending(r => r.RecordedAt)
                .Select(r => r.Clone())
                .ToList();
        }
    }

    /// <summary>v1.16 新建一条缺值日/替值记录并保存，返回保存后的记录（含生成的 Id 与解析出的姓名/组/岗位名）。</summary>
    public DutySubstitutionRecord AddSubstitution(DutySubstitutionRecord draft)
    {
        if (draft is null) throw new ArgumentNullException(nameof(draft));
        DutySubstitutionRecord saved;
        lock (_gate)
        {
            var record = PrepareSubstitution(_config, draft, _now(), isNew: true);
            _config.Substitutions.Add(record);
            _config = Normalize(_config);
            PersistCore();
            saved = _config.Substitutions.First(r => string.Equals(r.Id, record.Id, StringComparison.Ordinal)).Clone();
        }
        RaiseChanged();
        return saved;
    }

    /// <summary>v1.16 修改一条缺值日/替值记录（按 Id 定位）。找不到返回 false。</summary>
    public bool UpdateSubstitution(DutySubstitutionRecord record)
    {
        if (record is null) throw new ArgumentNullException(nameof(record));
        var id = (record.Id ?? "").Trim();
        if (id.Length == 0) return false;
        lock (_gate)
        {
            var index = _config.Substitutions.FindIndex(r => string.Equals(r.Id, id, StringComparison.Ordinal));
            if (index < 0) return false;
            var existing = _config.Substitutions[index];
            var copy = record.Clone();
            copy.Id = id;
            copy.RecordedAt = existing.RecordedAt;
            var prepared = PrepareSubstitution(_config, copy, _now(), isNew: false);
            // 保留原来的记录时间（编辑不改变“记录时间”）
            prepared.RecordedAt = existing.RecordedAt;
            _config.Substitutions[index] = prepared;
            _config = Normalize(_config);
            PersistCore();
        }
        RaiseChanged();
        return true;
    }

    /// <summary>v1.16 删除一条缺值日/替值记录。找不到返回 false。</summary>
    public bool DeleteSubstitution(string id)
    {
        var key = (id ?? "").Trim();
        if (key.Length == 0) return false;
        lock (_gate)
        {
            var removed = _config.Substitutions.RemoveAll(r => string.Equals(r.Id, key, StringComparison.Ordinal));
            if (removed == 0) return false;
            _config = Normalize(_config);
            PersistCore();
        }
        RaiseChanged();
        return true;
    }

    /// <summary>
    /// v1.16 标记“已还值”：缺值学生在 <paramref name="repaidDate"/>（通常是第二天）替回了原替值学生。
    /// 记录没有替值学生时无法还值，返回 false。
    /// </summary>
    public bool MarkSubstitutionRepaid(string id, DateOnly repaidDate, string? note = null)
    {
        var key = (id ?? "").Trim();
        if (key.Length == 0) return false;
        lock (_gate)
        {
            var record = _config.Substitutions.FirstOrDefault(r => string.Equals(r.Id, key, StringComparison.Ordinal));
            if (record is null) return false;
            if (string.IsNullOrWhiteSpace(record.SubstituteStudentId))
                throw new InvalidOperationException("这条记录没有替值同学（无人替），不需要还值；如需记录请先编辑补上替值同学。");
            record.Repaid = true;
            record.RepaidDate = repaidDate;
            record.RepaidNote = string.IsNullOrWhiteSpace(note) ? "已还值" : note!.Trim();
            record.UpdatedAt = _now();
            _config = Normalize(_config);
            PersistCore();
        }
        RaiseChanged();
        return true;
    }

    /// <summary>v1.16 把记录改回“未还值”（纠错用）。</summary>
    public bool MarkSubstitutionUnrepaid(string id)
    {
        var key = (id ?? "").Trim();
        if (key.Length == 0) return false;
        lock (_gate)
        {
            var record = _config.Substitutions.FirstOrDefault(r => string.Equals(r.Id, key, StringComparison.Ordinal));
            if (record is null) return false;
            record.Repaid = false;
            record.RepaidDate = null;
            record.RepaidNote = "";
            record.UpdatedAt = _now();
            PersistCore();
        }
        RaiseChanged();
        return true;
    }

    /// <summary>
    /// v1.16 本学期每人值日统计（按当前激活花名册；统计区间 = 开学第一周（或值日锚点）至今天）。
    /// 口径：
    /// • 已排班次数：值周制 = 被排到的周数；值日制 = 被排到的天数（均按实际安排，含临时换组/永久轮换/覆盖，暂停不计）。
    /// • 完成次数：当天值日清单“全部岗位均勾选” 或 当天值日打卡（CheckIn）包含该生；同一人同一天只计 1 次。
    /// • 替值次数：缺值/替值记录中作为“替值学生”的次数；缺值次数：作为“缺值学生”的次数；已还值次数：其中已标记还值的次数。
    /// </summary>
    public DutySemesterStats GetSemesterDutyStats(DateOnly? asOf = null)
    {
        DutyConfig config;
        lock (_gate) config = _config.Clone();
        var today = asOf ?? DateOnly.FromDateTime(_now());
        var roster = _rosters.Active;
        if (roster is null)
            return new DutySemesterStats { To = today, Note = "还没有激活的花名册", HasRange = false };

        var students = roster.Students.Where(s => s is not null && s.IsValid).ToList();
        var map = new Dictionary<string, DutyStudentStat>(StringComparer.Ordinal);
        var ordered = new List<DutyStudentStat>();
        foreach (var student in students)
        {
            if (map.ContainsKey(student.Key)) continue;
            var stat = new DutyStudentStat { StudentId = student.Key, StudentName = student.DisplayName };
            map[student.Key] = stat;
            ordered.Add(stat);
        }

        var startRaw = _settings.Current.SemesterFirstWeekMonday ?? config.AnchorMonday;
        if (startRaw is null)
            return new DutySemesterStats
            {
                RosterId = roster.Id, RosterName = roster.Name, To = today, Students = ordered,
                Note = "尚未设置开学第一周（值日锚点），暂无法统计", HasRange = false
            };

        var from = ToMonday(startRaw.Value);
        if (from > today)
            return new DutySemesterStats
            {
                RosterId = roster.Id, RosterName = roster.Name, From = from, To = today, Students = ordered,
                Note = "本学期尚未开始", HasRange = false
            };
        // 兜底：极端跨度（如误填多年前的开学日）最多回溯一年，避免卡死界面。
        if (today.DayNumber - from.DayNumber > 400) from = today.AddDays(-400);

        var checksByDate = new Dictionary<DateOnly, DutyCheckInItem>();
        foreach (var item in config.CheckIns)
        {
            if (item is null || item.Date < from || item.Date > today) continue;
            checksByDate[item.Date] = item;
        }
        var checklistByDate = new Dictionary<DateOnly, DutyChecklistDay>();
        foreach (var day in config.Checklists)
        {
            if (day is null || day.Date < from || day.Date > today) continue;
            checklistByDate[day.Date] = day;
        }

        for (var d = from; d <= today; d = d.AddDays(1))
        {
            var schedule = BuildSchedule(config, d);
            if (schedule.IsPaused || schedule.Tasks.Count == 0) continue;
            var dutyIds = schedule.Tasks
                .SelectMany(t => t.StudentIds)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            // 已排班：值日制每天计 1 次；值周制每个自然周（周一）计 1 次（暂停周不计）。
            var countScheduled = config.Mode == DutyMode.Daily || d == from || d.DayOfWeek == DayOfWeek.Monday;
            if (countScheduled)
            {
                foreach (var id in dutyIds)
                    if (map.TryGetValue(id, out var stat)) stat.ScheduledCount++;
            }

            // 完成：清单全部勾选（且清单属于当天这个值日组）或 当天有值日打卡。
            var completed = new HashSet<string>(StringComparer.Ordinal);
            if (checksByDate.TryGetValue(d, out var checkIn))
                completed.UnionWith(checkIn.StudentIds ?? new List<string>());
            if (checklistByDate.TryGetValue(d, out var dayState)
                && !string.IsNullOrWhiteSpace(schedule.GroupId)
                && string.Equals(dayState.GroupId, schedule.GroupId, StringComparison.Ordinal))
            {
                var allDone = schedule.Tasks.All(t => dayState.Items.Any(i => i.Done && string.Equals(i.TaskId, t.TaskId, StringComparison.Ordinal)));
                if (allDone) completed.UnionWith(dutyIds);
            }
            foreach (var id in completed)
                if (map.TryGetValue(id, out var stat)) stat.CompletedCount++;
        }

        foreach (var record in config.Substitutions)
        {
            if (record is null || record.Date < from || record.Date > today) continue;
            if (!string.IsNullOrWhiteSpace(record.AbsentStudentId) && map.TryGetValue(record.AbsentStudentId, out var absent))
            {
                absent.AbsentCount++;
                if (record.Repaid) absent.RepaidCount++;
            }
            if (!string.IsNullOrWhiteSpace(record.SubstituteStudentId) && map.TryGetValue(record.SubstituteStudentId, out var sub))
                sub.SubstituteCount++;
        }

        return new DutySemesterStats
        {
            RosterId = roster.Id,
            RosterName = roster.Name,
            From = from,
            To = today,
            Students = ordered,
            HasRange = true,
            Note = "完成 = 当天值日清单全部勾选 或 当天值日打卡（同一人同一天只计 1 次）；替值/缺值/已还值按记录次数统计。"
        };
    }

    private DutyChecklistView BuildChecklistView(DutyConfig config, DateOnly date, IReadOnlyDictionary<string, Student> students)
    {
        var schedule = BuildSchedule(config, date);
        var day = config.Checklists.FirstOrDefault(d => d.Date == date);
        var groupMatches = day is not null && string.Equals(day.GroupId ?? "", schedule.GroupId ?? "", StringComparison.Ordinal);
        var items = new List<DutyChecklistTaskView>();
        foreach (var task in schedule.Tasks)
        {
            var done = groupMatches && day!.Items.Any(i => i.Done && string.Equals(i.TaskId, task.TaskId, StringComparison.Ordinal));
            items.Add(new DutyChecklistTaskView
            {
                TaskId = task.TaskId,
                TaskName = task.TaskName,
                StudentIds = task.StudentIds,
                StudentNames = task.StudentNames,
                Done = done
            });
        }
        return new DutyChecklistView
        {
            Date = date,
            GroupId = schedule.GroupId ?? "",
            GroupName = schedule.GroupName ?? "",
            IsPaused = schedule.IsPaused,
            Items = items
        };
    }

    /// <summary>取（或创建）某天的清单状态；若当天值日组与清单记录的组不一致（临时换组/轮换变化），清空旧勾选按新组重建。</summary>
    private static DutyChecklistDay EnsureChecklistDay(DutyConfig config, DateOnly date, DutyScheduleView schedule, out bool reset)
    {
        reset = false;
        var groupId = schedule.GroupId ?? "";
        var day = config.Checklists.FirstOrDefault(d => d.Date == date);
        if (day is null)
        {
            day = new DutyChecklistDay { Date = date, GroupId = groupId };
            config.Checklists.Add(day);
            return day;
        }
        if (!string.Equals(day.GroupId ?? "", groupId, StringComparison.Ordinal))
        {
            day.GroupId = groupId;
            day.Items.Clear();
            reset = true;
        }
        return day;
    }

    /// <summary>校验并补齐一条缺值/替值记录（姓名、值日组、岗位名）；不合法时抛 InvalidOperationException（中文原因）。</summary>
    private DutySubstitutionRecord PrepareSubstitution(DutyConfig config, DutySubstitutionRecord draft, DateTime now, bool isNew)
    {
        var record = draft.Clone();
        var students = RosterMap();
        record.Date = draft.Date;
        record.AbsentStudentId = (draft.AbsentStudentId ?? "").Trim();
        if (record.AbsentStudentId.Length == 0)
            throw new InvalidOperationException("请选择缺值日的学生。");
        record.SubstituteStudentId = (draft.SubstituteStudentId ?? "").Trim();
        if (record.SubstituteStudentId.Length > 0
            && string.Equals(record.SubstituteStudentId, record.AbsentStudentId, StringComparison.Ordinal))
            throw new InvalidOperationException("替值同学不能和缺值同学是同一人；如果没人替，请把“谁替”留空（无人替）。");

        record.AbsentStudentName = ResolveStudentName(students, record.AbsentStudentId, draft.AbsentStudentName);
        record.SubstituteStudentName = record.SubstituteStudentId.Length == 0
            ? ""
            : ResolveStudentName(students, record.SubstituteStudentId, draft.SubstituteStudentName);

        var taskIds = (draft.TaskIds ?? new List<string>())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        record.TaskIds = taskIds;
        record.TaskNames = taskIds
            .Select(id => config.Tasks.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.Ordinal))?.Name)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n!)
            .ToList();

        if (string.IsNullOrWhiteSpace(record.GroupId))
        {
            var schedule = BuildSchedule(config, record.Date);
            record.GroupId = schedule.GroupId ?? "";
            record.GroupName = schedule.GroupName ?? "";
        }
        record.GroupId = (record.GroupId ?? "").Trim();
        record.GroupName = (record.GroupName ?? "").Trim();
        record.Note = (record.Note ?? "").Trim();
        if (record.Note.Length > 500) record.Note = record.Note[..500];

        if (string.IsNullOrWhiteSpace(record.Id))
            record.Id = "sub-" + Guid.NewGuid().ToString("N")[..10];
        if (isNew)
        {
            while (config.Substitutions.Any(r => string.Equals(r.Id, record.Id, StringComparison.Ordinal)))
                record.Id = "sub-" + Guid.NewGuid().ToString("N")[..10];
            record.RecordedAt = now;
        }
        record.UpdatedAt = now;

        if (record.SubstituteStudentId.Length == 0)
        {
            // 无人替：谈不上还值
            record.Repaid = false;
            record.RepaidDate = null;
            record.RepaidNote = "";
        }
        else if (record.Repaid)
        {
            record.RepaidDate ??= record.Date.AddDays(1);
            record.RepaidNote = string.IsNullOrWhiteSpace(record.RepaidNote) ? "已还值" : record.RepaidNote.Trim();
        }
        else
        {
            record.RepaidDate = null;
            record.RepaidNote = "";
        }
        return record;
    }

    private static string ResolveStudentName(IReadOnlyDictionary<string, Student> map, string studentId, string? fallback)
    {
        if (map.TryGetValue(studentId, out var student)) return student.DisplayName;
        var provided = (fallback ?? "").Trim();
        return provided.Length > 0 ? provided : studentId;
    }

    /// <summary>
    /// 撤销某天的值日打卡：删除打卡记录；若该次打卡加过积分，则给当时参与的学生扣回同样分值。
    /// 返回是否真的删除了记录（当天没有打卡时返回 false）。
    /// 积分回滚使用打卡记录里保存的花名册（CheckIn 当时的激活花名册），打卡后切换激活花名册也不会扣错人；
    /// 旧数据的 RosterId 为空时回退到当前激活花名册。学生已不在该花名册时跳过该学生并记日志。
    /// </summary>
    public bool UndoCheckIn(DateOnly date)
    {
        DutyCheckInItem? removed = null;
        lock (_gate)
        {
            removed = _config.CheckIns.FirstOrDefault(c => c.Date == date);
            if (removed is null) return false;
            _config.CheckIns.RemoveAll(c => c.Date == date);
            PersistCore();
        }

        if (removed.Points > 0 && removed.StudentIds.Count > 0)
            AwardCheckInPoints(removed.RosterId, removed.StudentIds, -removed.Points, "撤销值日打卡积分");
        RaiseChanged();
        return true;
    }

    public void CheckIn(DateOnly date)
    {
        var awardPoints = false;
        List<string> awardStudentIds = new();
        var rosterId = "";
        var recorded = false;

        lock (_gate)
        {
            if (!_config.CheckIns.Any(c => c.Date == date)) // 同日防重复
            {
                var schedule = BuildSchedule(_config, date);
                var ids = schedule.Tasks
                    .SelectMany(t => t.StudentIds)
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                if (ids.Count > 0)
                {
                    // 记录本次加分所用的花名册（当前激活）；撤销时按它扣回
                    rosterId = _rosters.Active?.Id ?? "";
                    _config.CheckIns.Add(new DutyCheckInItem
                    {
                        Date = date,
                        StudentIds = ids,
                        Points = _config.AwardPointsOnCheckIn ? 1 : 0,
                        At = _now(),
                        RosterId = rosterId
                    });
                    recorded = true;
                    if (_config.AwardPointsOnCheckIn)
                    {
                        awardPoints = true;
                        awardStudentIds = ids;
                    }
                    _config = Normalize(_config);
                    PersistCore();
                }
            }
        }

        // 积分在锁外执行，避免花名册 Changed 事件回调里再访问 Duty 造成阻塞
        if (awardPoints && awardStudentIds.Count > 0) AwardCheckInPoints(rosterId, awardStudentIds, 1, "值日打卡积分");
        if (recorded) RaiseChanged();
    }

    public IReadOnlyList<string> GetPetPanelLines(DateOnly date)
    {
        bool enabled;
        lock (_gate)
        {
            enabled = _config.Display.ShowOnPet && _settings.Current.ShowDutyOnPet;
        }
        if (!enabled) return Array.Empty<string>();
        return GetSchedule(date).PanelLines;
    }

    public string BuildCopyText(DateOnly date)
    {
        DutyConfig config;
        lock (_gate) config = _config;

        var schedule = BuildSchedule(config, date);
        var rosterName = _rosters.Active?.Name;
        var title = string.IsNullOrWhiteSpace(rosterName) ? "本班" : rosterName.Trim();
        var sb = new StringBuilder();

        if (config.Mode == DutyMode.Weekly)
        {
            var monday = ToMonday(date);
            sb.AppendLine($"{title} 值周安排（{monday:yyyy-MM-dd} 起）");
        }
        else
        {
            sb.AppendLine($"{title} 值日安排（{date:yyyy-MM-dd}）");
        }

        var modeText = config.Mode == DutyMode.Weekly ? "本周值周" : "今日值日";
        if (schedule.IsPaused)
        {
            sb.AppendLine($"{modeText}：暂停");
            if (schedule.PanelLines.Count > 0)
                sb.AppendLine($"原因：{schedule.PanelLines[0]}");
        }
        else if (string.IsNullOrWhiteSpace(schedule.GroupName))
        {
            sb.AppendLine($"{modeText}：暂未配置");
        }
        else
        {
            sb.AppendLine($"{modeText}：{schedule.GroupName}");
            foreach (var task in schedule.Tasks)
                sb.AppendLine($"{task.TaskName}：{task.MembersText}");
        }

        AppendFixedRoles(sb, config);
        return sb.ToString().TrimEnd();
    }

    // =========================================================================
    // 排班校验（未分配岗位 / 人员 / 花名册缺失成员，供 UI 提示）
    // =========================================================================

    /// <summary>校验某个组的任务分配情况（UI 向导/窗口用；不属于冻结接口，但稳定可用）。</summary>
    public DutyAssignmentCheck CheckAssignments(string? groupId)
    {
        DutyConfig config;
        lock (_gate) config = _config;

        if (string.IsNullOrWhiteSpace(groupId))
            return new DutyAssignmentCheck { GroupId = "", GroupName = "" };

        var group = config.Groups.FirstOrDefault(g => string.Equals(g.Id, groupId, StringComparison.Ordinal));
        if (group is null)
            return new DutyAssignmentCheck { GroupId = groupId, GroupName = "" };

        var students = RosterMap();
        var assignments = ResolveAssignments(config, group);
        var enabledTasks = config.Tasks.Where(t => t.RequiredCount > 0).ToList();
        var assignedTaskIds = assignments.Select(a => a.TaskId).ToHashSet(StringComparer.Ordinal);

        var unassignedTasks = enabledTasks
            .Where(t => !assignedTaskIds.Contains(t.Id))
            .Select(t => t.Name)
            .ToList();

        var assignedStudentIds = assignments.Select(a => a.StudentId).ToHashSet(StringComparer.Ordinal);
        var unassignedStudents = group.MemberIds
            .Where(id => !assignedStudentIds.Contains(id))
            .Select(id => students.TryGetValue(id, out var student) ? student.DisplayName : $"{id}（已不在花名册）")
            .ToList();

        var missingStudentIds = group.MemberIds.Where(id => !students.ContainsKey(id)).ToList();

        return new DutyAssignmentCheck
        {
            GroupId = group.Id,
            GroupName = group.Name,
            UnassignedTaskNames = unassignedTasks,
            UnassignedStudentNames = unassignedStudents,
            MissingStudentIds = missingStudentIds
        };
    }

    // =========================================================================
    // 核心算法
    // =========================================================================

    private DutyScheduleView BuildSchedule(DutyConfig config, DateOnly date)
    {
        var anchor = ResolveAnchor(config);
        var order = EffectiveOrder(config);
        if (config.Tasks.Count == 0 || order.Count == 0 || anchor is null)
            return EmptySchedule(date, config.Mode);

        var (groupId, paused, note) = ResolveRotation(config, anchor.Value, order, date);
        if (paused)
        {
            var text = config.Mode == DutyMode.Weekly ? "本周值周暂停" : "今日值日暂停";
            if (!string.IsNullOrWhiteSpace(note)) text += $"（{note}）";
            return new DutyScheduleView
            {
                Date = date,
                Mode = config.Mode,
                IsPaused = true,
                Tasks = Array.Empty<DutyTaskView>(),
                PanelLines = new[] { text }
            };
        }

        var group = groupId is null ? null : config.Groups.FirstOrDefault(g => string.Equals(g.Id, groupId, StringComparison.Ordinal));
        if (group is null) return EmptySchedule(date, config.Mode);

        var students = RosterMap();
        var assignments = ResolveAssignments(config, group);
        var tasks = BuildTaskViews(config, assignments, students);
        return new DutyScheduleView
        {
            Date = date,
            Mode = config.Mode,
            GroupId = group.Id,
            GroupName = group.Name,
            Tasks = tasks,
            PanelLines = BuildPanelLines(config, group.Name, tasks)
        };
    }

    private static DutyScheduleView EmptySchedule(DateOnly date, DutyMode mode) => new()
    {
        Date = date,
        Mode = mode,
        Tasks = Array.Empty<DutyTaskView>(),
        PanelLines = Array.Empty<string>()
    };

    /// <summary>
    /// 解析某一天的轮换组：覆盖（暂停/指定组）优先，否则按周期取模。
    /// 值周模式的覆盖键是所在周周一；值日模式的覆盖键是“当天”本身。
    /// </summary>
    private (string? GroupId, bool Paused, string Note) ResolveRotation(
        DutyConfig config, DateOnly anchorMonday, IReadOnlyList<string> order, DateOnly date)
    {
        var monday = ToMonday(date);
        var overrideKey = config.Mode == DutyMode.Weekly ? monday : date;
        var weekOverride = config.WeekOverrides.FirstOrDefault(w => w.WeekMonday == overrideKey);

        if (weekOverride?.Paused == true) return (null, true, weekOverride.Note ?? "");
        if (weekOverride?.GroupId is { Length: > 0 } overriddenGroup
            && config.Groups.Any(g => string.Equals(g.Id, overriddenGroup, StringComparison.Ordinal)))
        {
            return (overriddenGroup, false, weekOverride.Note ?? "");
        }
        if (order.Count == 0) return (null, false, weekOverride?.Note ?? "");

        return (GroupForCycle(config, anchorMonday, order, overrideKey), false, weekOverride?.Note ?? "");
    }

    /// <summary>
    /// v1.16：解析某个周期（值周 = 周一；值日 = 当天）的轮换组（不含覆盖/暂停）。
    /// 永久轮换基准优先：周期 &gt;= RotationBaseMonday 时，从 RotationBaseGroupId 起按 Order 顺序轮换；
    /// 基准之前的历史周期仍按 AnchorMonday 起始的第 1 组公式计算，保证“永久调整只影响基准及之后”。
    /// </summary>
    private static string GroupForCycle(DutyConfig config, DateOnly anchorMonday, IReadOnlyList<string> order, DateOnly cycleKey)
    {
        if (config.RotationBaseMonday is { } baseCycle && !string.IsNullOrWhiteSpace(config.RotationBaseGroupId))
        {
            var baseIndex = -1;
            for (var i = 0; i < order.Count; i++)
            {
                if (string.Equals(order[i], config.RotationBaseGroupId, StringComparison.Ordinal)) { baseIndex = i; break; }
            }
            if (baseIndex >= 0)
            {
                var delta = config.Mode == DutyMode.Weekly
                    ? WeekIndex(ToMonday(baseCycle), cycleKey)
                    : DayIndex(baseCycle, cycleKey);
                if (delta >= 0) return order[Mod(baseIndex + delta, order.Count)];
            }
        }
        var index = config.Mode == DutyMode.Weekly
            ? WeekIndex(anchorMonday, cycleKey)
            : DayIndex(anchorMonday, cycleKey);
        return order[Mod(index, order.Count)];
    }

    private DutyWeekInfo BuildWeekInfo(DutyConfig config, DateOnly anchorMonday, IReadOnlyList<string> order, DateOnly monday)
    {
        var overrideEntry = config.WeekOverrides.FirstOrDefault(w => w.WeekMonday == monday);
        if (overrideEntry?.Paused == true)
        {
            return new DutyWeekInfo { WeekMonday = monday, Paused = true, Note = overrideEntry.Note ?? "" };
        }

        string? groupId = null;
        if (overrideEntry?.GroupId is { Length: > 0 } overridden
            && config.Groups.Any(g => string.Equals(g.Id, overridden, StringComparison.Ordinal)))
        {
            groupId = overridden;
        }
        groupId ??= GroupForCycle(config, anchorMonday, order, monday);

        var group = config.Groups.FirstOrDefault(g => string.Equals(g.Id, groupId, StringComparison.Ordinal));
        return new DutyWeekInfo
        {
            WeekMonday = monday,
            GroupId = group?.Id,
            GroupName = group?.Name,
            Paused = false,
            Note = overrideEntry?.Note ?? ""
        };
    }

    /// <summary>按模式解析任务分配：FixedPerGroup 用组内固定分配，AutoByOrder 用任务顺序→组员顺序自动分配。</summary>
    private static List<DutyAssignment> ResolveAssignments(DutyConfig config, DutyGroup group)
    {
        var enabledTasks = config.Tasks.Where(t => t.RequiredCount > 0).ToList();
        var enabledTaskIds = enabledTasks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);

        if (config.AssignmentMode == DutyAssignmentMode.AutoByOrder)
        {
            var members = group.MemberIds
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (members.Count == 0) return new List<DutyAssignment>();

            var result = new List<DutyAssignment>();
            var slotIndex = 0;
            foreach (var task in enabledTasks.OrderBy(t => t.Sort))
            {
                for (var i = 0; i < Math.Clamp(task.RequiredCount, 0, 50); i++)
                {
                    result.Add(new DutyAssignment
                    {
                        StudentId = members[slotIndex % members.Count],
                        TaskId = task.Id
                    });
                    slotIndex++;
                }
            }
            return result;
        }

        // FixedPerGroup：使用组内配置（同 TaskId 可以有多名学生 = 一个岗位 2 人）
        return group.Assignments
            .Where(a => a is not null
                        && !string.IsNullOrWhiteSpace(a.StudentId)
                        && !string.IsNullOrWhiteSpace(a.TaskId)
                        && enabledTaskIds.Contains(a.TaskId))
            .Select(a => new DutyAssignment { StudentId = a.StudentId.Trim(), TaskId = a.TaskId.Trim() })
            .GroupBy(a => a.StudentId + "\u0001" + a.TaskId, StringComparer.Ordinal)
            .Select(g => g.First())
            .ToList();
    }

    private List<DutyTaskView> BuildTaskViews(
        DutyConfig config, IReadOnlyList<DutyAssignment> assignments, IReadOnlyDictionary<string, Student> students)
    {
        var views = new List<DutyTaskView>();
        var orderedTasks = config.Tasks
            .Where(t => t.RequiredCount > 0)
            .Select((task, index) => (Task: task, Index: index))
            .OrderBy(x => IsTopTask(config, x.Task) ? 0 : 1)
            .ThenBy(x => x.Task.Sort)
            .ThenBy(x => x.Index)
            .ToList();

        foreach (var (task, _) in orderedTasks)
        {
            var studentIds = assignments
                .Where(a => string.Equals(a.TaskId, task.Id, StringComparison.Ordinal))
                .Select(a => a.StudentId)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var studentNames = studentIds
                .Select(id => students.TryGetValue(id, out var student)
                    ? student.DisplayName
                    : $"{id}（已不在花名册）")
                .ToList();

            views.Add(new DutyTaskView
            {
                TaskId = task.Id,
                TaskName = task.Name,
                Category = task.Category,
                StudentIds = studentIds,
                StudentNames = studentNames,
                IsTopTask = IsTopTask(config, task)
            });
        }
        return views;
    }

    private static IReadOnlyList<string> BuildPanelLines(
        DutyConfig config, string groupName, IReadOnlyList<DutyTaskView> tasks)
    {
        var lines = new List<string>(4)
        {
            config.Mode == DutyMode.Weekly ? $"本周值周：{groupName}" : $"今日值日：{groupName}"
        };

        // 黑板类岗位优先（tasks 已按置顶排序），最多再显示 2 行
        foreach (var task in tasks.Where(t => t.IsTopTask).Take(2))
            lines.Add($"{task.TaskName}：{task.MembersText}");
        foreach (var task in tasks.Where(t => !t.IsTopTask && t.StudentNames.Count > 0).Take(1))
            lines.Add($"{task.TaskName}：{task.MembersText}");
        return lines;
    }

    private void AppendFixedRoles(StringBuilder sb, DutyConfig config)
    {
        var committee = config.Committee
            .Where(r => r is not null && !string.IsNullOrWhiteSpace(r.Type))
            .ToList();
        var reps = config.SubjectReps
            .Where(r => r is not null && !string.IsNullOrWhiteSpace(r.Subject))
            .ToList();
        if (committee.Count == 0 && reps.Count == 0) return;

        var students = RosterMap();
        sb.AppendLine();
        if (committee.Count > 0)
        {
            sb.AppendLine("【班委】");
            foreach (var role in committee)
                sb.AppendLine($"{role.Type}：{MembersText(role.MemberIds, students)}");
        }
        if (reps.Count > 0)
        {
            if (committee.Count > 0) sb.AppendLine();
            sb.AppendLine("【课代表】");
            foreach (var role in reps)
                sb.AppendLine($"{role.Subject}：{MembersText(role.MemberIds, students)}");
        }
    }

    private static string MembersText(IEnumerable<string> memberIds, IReadOnlyDictionary<string, Student> students)
    {
        var names = (memberIds ?? Enumerable.Empty<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => students.TryGetValue(id, out var student) ? student.DisplayName : $"{id}（已不在花名册）")
            .ToList();
        return names.Count == 0 ? "未安排" : string.Join("、", names);
    }

    private bool IsTopTask(DutyConfig config, DutyTask task)
    {
        var display = config.Display;
        if (!display.ShowBlackboardTop) return false;
        var keywords = display.TopTaskKeywords;
        if (keywords is null || keywords.Count == 0) return false;
        return keywords
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Any(k => task.Name.Contains(k, StringComparison.OrdinalIgnoreCase)
                      || task.Category.Contains(k, StringComparison.OrdinalIgnoreCase));
    }

    // =========================================================================
    // 打卡积分
    // =========================================================================

    /// <summary>
    /// 给打卡参与学生加/扣积分。rosterId 为空（旧版打卡记录）时回退到当前激活花名册；
    /// 指定的花名册已被删除时不做任何扣分（避免扣到别的班），并记日志。
    /// </summary>
    private void AwardCheckInPoints(string? rosterId, IReadOnlyList<string> studentIds, int points, string actionLabel)
    {
        try
        {
            var recordedId = (rosterId ?? "").Trim();
            var roster = recordedId.Length == 0 ? _rosters.Active : _rosters.Get(recordedId);
            if (roster is null)
            {
                if (recordedId.Length > 0)
                    Log.Warn($"{actionLabel}：找不到打卡记录对应的花名册 {recordedId}（可能已被删除），已跳过积分回滚。");
                return;
            }
            foreach (var studentId in studentIds)
            {
                try
                {
                    _rosters.AddPoints(roster.Id, studentId, points);
                }
                catch (Exception ex)
                {
                    Log.Error($"{actionLabel}失败：{studentId}", ex);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error($"{actionLabel}失败（花名册不可用）", ex);
        }
    }

    // =========================================================================
    // 配置规范化 / 持久化
    // =========================================================================

    private DutyConfig LoadCore()
    {
        try
        {
            var loaded = SafeJsonStore.Load(_path, () => new DutyConfig()) ?? new DutyConfig();
            // 旧数据兼容：v1.15 之前值日模式的覆盖也以“周一”为键、影响整周；
            // 读到旧版本（Version < 2）的值日配置时，把每条覆盖展开到周一~周日每一天，
            // 迁移后值日覆盖即可按“当天”独立生效/撤销，旧数据的整周效果保持不变。
            if (loaded.Version < 2 && loaded.Mode == DutyMode.Daily && loaded.WeekOverrides is { Count: > 0 })
            {
                var expanded = new List<DutyWeekOverride>();
                foreach (var entry in loaded.WeekOverrides)
                {
                    if (entry is null) continue;
                    var monday = ToMonday(entry.WeekMonday);
                    for (var d = 0; d < 7; d++)
                    {
                        expanded.Add(new DutyWeekOverride
                        {
                            WeekMonday = monday.AddDays(d),
                            GroupId = entry.GroupId,
                            Paused = entry.Paused,
                            Note = entry.Note
                        });
                    }
                }
                loaded.WeekOverrides = expanded;
            }
            loaded.Version = Math.Max(loaded.Version, 2);
            return Normalize(loaded);
        }
        catch (Exception ex)
        {
            Log.Error("读取 duty.json 失败，已从默认配置开始", ex);
            return Normalize(new DutyConfig());
        }
    }

    private void PersistCore()
    {
        try
        {
            SafeJsonStore.Save(_path, _config);
        }
        catch (Exception ex)
        {
            Log.Error("保存 duty.json 失败", ex);
        }
    }

    private void SyncSettingsFromConfig()
    {
        try
        {
            DutyConfig config;
            lock (_gate) config = _config;
            if (config.AnchorMonday is not { } anchor) return;
            if (_settings.Current.SemesterFirstWeekMonday == anchor) return;
            // 值周轮换起点与单双周锚点共用“开学第一周”
            _settings.Update(x => x.SemesterFirstWeekMonday = anchor);
        }
        catch (Exception ex)
        {
            Log.Error("同步开学第一周到设置失败", ex);
        }
    }

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Log.Error("值周/值日 Changed 事件处理失败", ex);
        }
    }

    /// <summary>把配置收敛到合法状态：补 Id/名称、去重、清空非法引用、限制数值范围。</summary>
    private DutyConfig Normalize(DutyConfig config)
    {
        config.Tasks ??= new List<DutyTask>();
        config.Groups ??= new List<DutyGroup>();
        config.Order ??= new List<string>();
        config.WeekOverrides ??= new List<DutyWeekOverride>();
        config.Committee ??= new List<CommitteeRole>();
        config.SubjectReps ??= new List<SubjectRepRole>();
        config.Reminders ??= new DutyReminderSettings();
        config.Display ??= new DutyDisplaySettings();
        config.CheckIns ??= new List<DutyCheckInItem>();
        // Version 2：值日模式覆盖以“当天”为键（Version 1 的旧值日覆盖已在 LoadCore 迁移为每天一条）
        config.Version = Math.Max(2, config.Version);

        // ---------- 岗位 ----------
        var usedTaskIds = new HashSet<string>(StringComparer.Ordinal);
        var tasks = new List<DutyTask>();
        foreach (var task in config.Tasks)
        {
            if (task is null) continue;
            task.Name = string.IsNullOrWhiteSpace(task.Name) ? "未命名岗位" : task.Name.Trim();
            task.Category = string.IsNullOrWhiteSpace(task.Category) ? "卫生" : task.Category.Trim();
            task.Note ??= "";
            task.RequiredCount = Math.Clamp(task.RequiredCount, 0, 50);
            if (string.IsNullOrWhiteSpace(task.Id) || !usedTaskIds.Add(task.Id))
                task.Id = UniqueId(usedTaskIds, "task-");
            tasks.Add(task);
        }
        config.Tasks = tasks;

        // ---------- 轮值组 ----------
        var usedGroupIds = new HashSet<string>(StringComparer.Ordinal);
        var groups = new List<DutyGroup>();
        var groupIndex = 0;
        foreach (var group in config.Groups)
        {
            if (group is null) continue;
            groupIndex++;
            group.Name = string.IsNullOrWhiteSpace(group.Name) ? $"第{groupIndex}组" : group.Name.Trim();
            group.MemberIds = (group.MemberIds ?? new List<string>())
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToList();
            group.Assignments = (group.Assignments ?? new List<DutyAssignment>())
                .Where(a => a is not null
                            && !string.IsNullOrWhiteSpace(a.StudentId)
                            && !string.IsNullOrWhiteSpace(a.TaskId))
                .Select(a => new DutyAssignment { StudentId = a.StudentId.Trim(), TaskId = a.TaskId.Trim() })
                .GroupBy(a => a.StudentId + "\u0001" + a.TaskId, StringComparer.Ordinal)
                .Select(g => g.First())
                .ToList();
            if (string.IsNullOrWhiteSpace(group.Id) || !usedGroupIds.Add(group.Id))
                group.Id = UniqueId(usedGroupIds, "group-");
            groups.Add(group);
        }
        config.Groups = groups;

        // ---------- 轮换顺序 ----------
        var validGroupIds = config.Groups.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        var order = (config.Order ?? new List<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id) && validGroupIds.Contains(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        foreach (var group in config.Groups)
        {
            if (!order.Contains(group.Id)) order.Add(group.Id);
        }
        config.Order = order;

        // ---------- 轮换覆盖（值周：周一为键；值日：当天为键） ----------
        var weekOverrides = new List<DutyWeekOverride>();
        foreach (var entry in config.WeekOverrides)
        {
            if (entry is null) continue;
            if (config.Mode == DutyMode.Weekly) entry.WeekMonday = ToMonday(entry.WeekMonday);
            entry.Note ??= "";
            if (entry.GroupId is { Length: > 0 } groupId && !validGroupIds.Contains(groupId))
                entry.GroupId = null;
            if (entry.GroupId is not null) entry.GroupId = entry.GroupId.Trim();
            if (entry.Paused) entry.GroupId = null;
            var duplicate = weekOverrides.FirstOrDefault(w => w.WeekMonday == entry.WeekMonday);
            if (duplicate is not null) weekOverrides.Remove(duplicate);
            weekOverrides.Add(entry);
        }
        config.WeekOverrides = weekOverrides
            .OrderBy(w => w.WeekMonday.DayNumber)
            .ToList();

        // ---------- 固定任职 ----------
        config.Committee = NormalizeRoles(config.Committee, r => r.Type, (r, key) => r.Type = key);
        config.SubjectReps = NormalizeRoles(config.SubjectReps, r => r.Subject, (r, key) => r.Subject = key);

        // ---------- 提醒 / 展示 ----------
        config.Reminders.WeekChangeMinutesBefore = Math.Clamp(config.Reminders.WeekChangeMinutesBefore, 0, 120);
        config.Reminders.DailyMinutesBefore = Math.Clamp(config.Reminders.DailyMinutesBefore, 0, 120);
        config.Reminders.HandoverMinutesBefore = Math.Clamp(config.Reminders.HandoverMinutesBefore, 0, 120);

        var display = config.Display;
        display.AfterSchoolMinutes = Math.Clamp(display.AfterSchoolMinutes, 0, 600);
        var keywords = (display.TopTaskKeywords ?? new List<string>())
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.Trim())
            .Distinct(StringComparer.Ordinal)
            .Take(20)
            .ToList();
        if (keywords.Count == 0) keywords = new List<string> { "擦黑板", "黑板", "讲台" };
        display.TopTaskKeywords = keywords;

        // ---------- 打卡记录 ----------
        var checkIns = new List<DutyCheckInItem>();
        foreach (var item in config.CheckIns)
        {
            if (item is null) continue;
            item.StudentIds = (item.StudentIds ?? new List<string>())
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (item.StudentIds.Count == 0) continue;
            item.Points = Math.Clamp(item.Points, 0, 100);
            item.RosterId = (item.RosterId ?? "").Trim();
            checkIns.Add(item);
        }
        config.CheckIns = checkIns
            .OrderBy(c => c.Date.DayNumber)
            .ThenBy(c => c.At)
            .TakeLast(730)
            .ToList();

        // ---------- v1.16 永久轮换基准 ----------
        config.RotationBaseGroupId = string.IsNullOrWhiteSpace(config.RotationBaseGroupId) ? null : config.RotationBaseGroupId.Trim();
        if (config.RotationBaseMonday is null || config.RotationBaseGroupId is null || !validGroupIds.Contains(config.RotationBaseGroupId))
        {
            config.RotationBaseMonday = null;
            config.RotationBaseGroupId = null;
            config.RotationBaseSetAt = null;
        }
        else if (config.Mode == DutyMode.Weekly)
        {
            config.RotationBaseMonday = ToMonday(config.RotationBaseMonday.Value);
        }

        // ---------- v1.16 值日清单（按日期持久化，保留最近 400 天） ----------
        config.Checklists ??= new List<DutyChecklistDay>();
        var checklistDays = new Dictionary<DateOnly, DutyChecklistDay>();
        foreach (var day in config.Checklists)
        {
            if (day is null) continue;
            day.GroupId = (day.GroupId ?? "").Trim();
            var items = new List<DutyChecklistItem>();
            var seenTaskIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in day.Items ?? new List<DutyChecklistItem>())
            {
                if (item is null || string.IsNullOrWhiteSpace(item.TaskId)) continue;
                item.TaskId = item.TaskId.Trim();
                if (!seenTaskIds.Add(item.TaskId)) continue;
                if (!item.Done) item.DoneAt = null;
                items.Add(item);
            }
            day.Items = items;
            checklistDays[day.Date] = day;
        }
        config.Checklists = checklistDays.Values
            .OrderBy(d => d.Date.DayNumber)
            .TakeLast(400)
            .ToList();
        if (config.ChecklistAutoShownDate is { } lastAuto && lastAuto > _nowDate())
            config.ChecklistAutoShownDate = null;

        // ---------- v1.16 缺值日 / 替值 / 还值记录 ----------
        config.Substitutions ??= new List<DutySubstitutionRecord>();
        var substitutions = new List<DutySubstitutionRecord>();
        var usedSubIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in config.Substitutions)
        {
            if (record is null) continue;
            record.Id = (record.Id ?? "").Trim();
            if (record.Id.Length == 0 || !usedSubIds.Add(record.Id))
            {
                do { record.Id = "sub-" + Guid.NewGuid().ToString("N")[..10]; } while (!usedSubIds.Add(record.Id));
            }
            record.AbsentStudentId = (record.AbsentStudentId ?? "").Trim();
            record.SubstituteStudentId = (record.SubstituteStudentId ?? "").Trim();
            if (record.AbsentStudentId.Length == 0) continue;
            if (string.Equals(record.AbsentStudentId, record.SubstituteStudentId, StringComparison.Ordinal))
                record.SubstituteStudentId = "";
            record.AbsentStudentName = (record.AbsentStudentName ?? "").Trim();
            if (record.AbsentStudentName.Length == 0) record.AbsentStudentName = record.AbsentStudentId;
            record.SubstituteStudentName = record.SubstituteStudentId.Length == 0 ? "" : (record.SubstituteStudentName ?? "").Trim();
            record.GroupId = (record.GroupId ?? "").Trim();
            record.GroupName = (record.GroupName ?? "").Trim();
            record.TaskIds = CleanIds(record.TaskIds);
            record.TaskNames = (record.TaskNames ?? new List<string>())
                .Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).ToList();
            if (record.TaskIds.Count == 0) record.TaskNames = new List<string>();
            record.Note = (record.Note ?? "").Trim();
            record.RepaidNote = (record.RepaidNote ?? "").Trim();
            if (record.SubstituteStudentId.Length == 0)
            {
                record.Repaid = false;
                record.RepaidDate = null;
                record.RepaidNote = "";
            }
            else if (record.Repaid)
            {
                record.RepaidDate ??= record.Date.AddDays(1);
                if (record.RepaidNote.Length == 0) record.RepaidNote = "已还值";
            }
            else
            {
                record.RepaidDate = null;
                record.RepaidNote = "";
            }
            if (record.RecordedAt == default) record.RecordedAt = _now();
            if (record.UpdatedAt == default) record.UpdatedAt = record.RecordedAt;
            substitutions.Add(record);
        }
        config.Substitutions = substitutions
            .OrderBy(r => r.Date.DayNumber)
            .ThenBy(r => r.RecordedAt)
            .ToList();

        return config;
    }

    private DateOnly _nowDate() => DateOnly.FromDateTime(_now());

    private static List<T> NormalizeRoles<T>(List<T> roles, Func<T, string> getKey, Action<T, string> setKey)
        where T : class
    {
        var result = new List<T>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var role in roles)
        {
            if (role is null) continue;
            var key = (getKey(role) ?? "").Trim();
            if (key.Length == 0) continue;
            if (!used.Add(key)) continue;
            setKey(role, key);

            switch (role)
            {
                case CommitteeRole committee:
                    committee.Count = Math.Clamp(committee.Count, 0, 20);
                    committee.MemberIds = CleanIds(committee.MemberIds);
                    break;
                case SubjectRepRole rep:
                    rep.Count = Math.Clamp(rep.Count, 0, 20);
                    rep.MemberIds = CleanIds(rep.MemberIds);
                    break;
            }
            result.Add(role);
        }
        return result;
    }

    private static List<string> CleanIds(IEnumerable<string>? ids)
        => (ids ?? Enumerable.Empty<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private static string UniqueId(HashSet<string> used, string prefix)
    {
        var index = 1;
        while (true)
        {
            var id = prefix + index;
            if (used.Add(id)) return id;
            index++;
        }
    }

    // =========================================================================
    // 轮换数学 / 花名册
    // =========================================================================

    private DateOnly? ResolveAnchor(DutyConfig config)
    {
        var raw = config.AnchorMonday ?? _settings.Current.SemesterFirstWeekMonday;
        return raw is null ? null : ToMonday(raw.Value);
    }

    private static IReadOnlyList<string> EffectiveOrder(DutyConfig config)
    {
        if (config.Groups.Count == 0) return Array.Empty<string>();
        var valid = config.Groups.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        var order = config.Order
            .Where(id => !string.IsNullOrWhiteSpace(id) && valid.Contains(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        foreach (var group in config.Groups)
        {
            if (!order.Contains(group.Id)) order.Add(group.Id);
        }
        return order;
    }

    private static int WeekIndex(DateOnly anchorMonday, DateOnly monday)
        => (int)Math.Floor((ToMonday(monday).DayNumber - anchorMonday.DayNumber) / 7.0);

    private static int DayIndex(DateOnly anchorMonday, DateOnly date)
        => date.DayNumber - anchorMonday.DayNumber;

    /// <summary>非负取模（负数周也能得到正确组号）。</summary>
    private static int Mod(int value, int modulus)
    {
        if (modulus <= 0) return 0;
        var result = value % modulus;
        return result < 0 ? result + modulus : result;
    }

    /// <summary>把日期对齐到所在周的周一（Monday=0 … Sunday=6）。</summary>
    public static DateOnly ToMonday(DateOnly date)
    {
        var offset = ((int)date.DayOfWeek + 6) % 7;
        return date.AddDays(-offset);
    }

    private Dictionary<string, Student> RosterMap()
    {
        var map = new Dictionary<string, Student>(StringComparer.Ordinal);
        try
        {
            var roster = _rosters.Active;
            if (roster is null) return map;
            foreach (var student in roster.Students.Where(s => s is not null && s.IsValid))
                map[student.Key] = student;
        }
        catch (Exception ex)
        {
            Log.Error("读取花名册失败（值日姓名解析）", ex);
        }
        return map;
    }
}

/// <summary>某个轮值组的任务分配体检结果（UI 提示用）。</summary>
public sealed class DutyAssignmentCheck
{
    public string GroupId { get; init; } = "";
    public string GroupName { get; init; } = "";
    /// <summary>没人负责的岗位名（启用但无分配）。</summary>
    public IReadOnlyList<string> UnassignedTaskNames { get; init; } = Array.Empty<string>();
    /// <summary>没有岗位的组成员显示名。</summary>
    public IReadOnlyList<string> UnassignedStudentNames { get; init; } = Array.Empty<string>();
    /// <summary>花名册里已找不到的成员 Id。</summary>
    public IReadOnlyList<string> MissingStudentIds { get; init; } = Array.Empty<string>();

    public bool HasIssues
        => UnassignedTaskNames.Count > 0 || UnassignedStudentNames.Count > 0 || MissingStudentIds.Count > 0;

    /// <summary>中文提示（没有问题时返回空串）。</summary>
    public string Summary
    {
        get
        {
            var parts = new List<string>();
            if (UnassignedTaskNames.Count > 0)
                parts.Add($"未分配岗位：{string.Join("、", UnassignedTaskNames)}");
            if (UnassignedStudentNames.Count > 0)
                parts.Add($"未分配任务：{string.Join("、", UnassignedStudentNames)}");
            if (MissingStudentIds.Count > 0)
                parts.Add($"已不在花名册：{string.Join("、", MissingStudentIds)}");
            return string.Join("；", parts);
        }
    }
}
