using ClassPilot.Core.Community;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;
using ClassPilot.Core.Schedule;
using ClassPilot.Core.Seating;
using ClassPilot.Core.Settings;

namespace ClassPilot.Core.ClassSite;

/// <summary>
/// v1.16.0：把小站所需的全部只读数据（课表/名单/值日/作业/调课/生日/徽章/倒计时）聚合成 <see cref="ClassSiteData"/>。
/// 只读、不修改任何业务数据；每个板块独立兜底，任何一块数据缺失或异常都不会让整页生成失败。
/// </summary>
public static class ClassSiteDataBuilder
{
    private static readonly string[] WeekdayNames = { "周一", "周二", "周三", "周四", "周五", "周六", "周日" };

    /// <summary>“今日班级小贴士”：按日期轮换的固定暖心短句（不是数据，不编造班级事实）。</summary>
    public static readonly string[] Tips =
    {
        "今天也要好好听课、好好喝水，累了就抬头看看窗外。",
        "把不会的题圈出来，问老师、问同学，都是很酷的事。",
        "课间十分钟，起来走一走，让眼睛也放个假。",
        "认真是一种习惯：把今天的作业写工整，就是很棒的进步。",
        "别怕慢，只怕停；每天进步一点点，就已经很了不起。",
        "对身边的人多说一句“谢谢”，班级会因为你更温暖。",
        "遇到难题先深呼吸，再一步一步拆开，你会发现它没那么可怕。",
        "记得把桌面收拾干净，清爽的环境会让思路更清晰。",
        "今天轮到你发光：大胆举手，说错了也没关系。",
        "早睡早起，是给明天的自己最好的礼物。",
        "把烦恼写下来，再把能做的小事做起来。",
        "友善地对待每一位同学，你的一句话可能温暖别人一整天。",
        "别忘了整理书包和作业，从容的早晨来自前一晚的准备。",
        "阅读一会儿课外书吧，它会带你去更远的地方。",
        "坚持运动，身体棒了，学习才更有劲。",
        "今天也是新的一天，给自己一个微笑，加油！"
    };

    public static ClassSiteData Build(ClassSiteContext ctx, HomeworkStore homework, DateTime now, string? onlineUrl = null)
    {
        if (ctx is null) throw new ArgumentNullException(nameof(ctx));
        if (homework is null) throw new ArgumentNullException(nameof(homework));

        var today = DateOnly.FromDateTime(now);
        var isoDow = ((int)now.DayOfWeek + 6) % 7 + 1; // 1=周一 … 7=周日
        var monday = today.AddDays(-(isoDow - 1));
        var data = new ClassSiteData
        {
            SiteTitle = "班级小站",
            Version = Safe(() => typeof(ClassSiteDataBuilder).Assembly.GetName().Version?.ToString(3) ?? "", "", "读取版本号"),
            GeneratedAt = now.ToString("yyyy-MM-dd HH:mm"),
            GeneratedIso = now.ToString("yyyy-MM-dd'T'HH:mm:sszzz"),
            TodayDate = today.ToString("yyyy-MM-dd"),
            TodayDow = isoDow,
            WeekdayName = WeekdayNames[isoDow - 1],
            TodayLabel = $"{now:yyyy年M月d日} {WeekdayNames[isoDow - 1]}",
            OnlineUrl = NormalizeOnlineUrl(onlineUrl),
            TipOfDay = Tips[Math.Abs(today.DayNumber) % Tips.Length]
        };

        AppSettings settings = Safe(() => ctx.Settings.Current, new AppSettings(), "读取设置");
        WeekTimetable? tt = Safe<WeekTimetable?>(() => ctx.Timetable.Current, null, "读取课表");
        DayOverride? todayOverride = Safe<DayOverride?>(() => ctx.Timetable.GetOverride(today), null, "读取今日调课");
        Roster? roster = Safe<Roster?>(() => ctx.Rosters.Active, null, "读取花名册");

        // ---- 单双周 / 周次 ----
        WeekParity? parity = null;
        var weekNumber = 0;
        Safe(() =>
        {
            if (ctx.WeekParity is { Enabled: true } wp)
            {
                parity = wp.GetParity(today);
                weekNumber = wp.GetWeekNumber(today);
            }
            return 0;
        }, 0, "解析单双周");
        if (parity is not null)
        {
            data.WeekParityText = parity == WeekParity.Odd ? "单周" : "双周";
            data.WeekInfoText = weekNumber > 0 ? $"第 {weekNumber} 周 · {data.WeekParityText}" : data.WeekParityText;
        }

        // ---- 班级名称 ----
        var rosterName = (roster?.Name ?? "").Trim();
        var subject = (roster?.Subject ?? "").Trim();
        data.RosterName = rosterName;
        data.ClassName = rosterName.Length > 0 ? rosterName : "我们的班级";
        data.Subject = subject;

        // ---- 今日实际课程（ScheduleService 快照：已应用调课/取消/单双周/铃声误差） ----
        ScheduleSnapshot? snapshot = null;
        Safe(() =>
        {
            snapshot = ctx.Schedule.SnapshotAt(now);
            return 0;
        }, 0, "计算课表快照");
        if (snapshot is not null)
        {
            foreach (var occ in snapshot.Today ?? Array.Empty<CourseOccurrence>())
            {
                data.Today.Add(new SiteOccurrence
                {
                    PeriodIndex = occ.PeriodIndex,
                    PeriodName = string.IsNullOrWhiteSpace(occ.PeriodName) ? $"第{occ.PeriodIndex}节" : occ.PeriodName,
                    Course = string.IsNullOrWhiteSpace(occ.Course) ? "未设置" : occ.Course.Trim(),
                    Start = occ.Start.ToString("HH:mm"),
                    End = occ.End.ToString("HH:mm"),
                    StartMinutes = occ.Start.Hour * 60 + occ.Start.Minute + occ.Start.Second / 60.0,
                    EndMinutes = occ.End.Hour * 60 + occ.End.Minute + occ.End.Second / 60.0
                });
            }
        }
        if (data.Today.Count == 0 && string.IsNullOrEmpty(data.TodayEmptyNote))
            data.TodayEmptyNote = tt is null || tt.Periods.Count == 0 ? "尚未导入课表" : "今天没有课程安排，好好休息吧。";

        // ---- 完整周课表 ----
        BuildTimetable(data, tt, todayOverride, today, isoDow, parity, monday, snapshot);

        // ---- 值日 / 轮值 ----
        DutySnapshot dutySnap = Safe(() => BuildDuty(ctx, today, roster), new DutySnapshot(), "读取值日安排");
        data.Duty = dutySnap.Info;

        // ---- 学生 ----
        var students = roster?.Students?.Where(s => s is not null && s.IsValid).ToList() ?? new List<Student>();
        data.StudentCount = students.Count;
        var studentNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var s in students) studentNames[s.Key] = s.DisplayName;
        var birthdayMonths = new Dictionary<string, (int Month, int Day)>(StringComparer.Ordinal);
        foreach (var s in students)
        {
            if (BirthdayParser.TryParse(s.Birthday, out var bv)) birthdayMonths[s.Key] = (bv.Month, bv.Day);
        }

        // 学期成长档案（徽章/成长等级/抽签次数/值日打卡次数）；缺失时逐项降级。
        Dictionary<string, SemesterAwardProfile> awardProfiles = new(StringComparer.Ordinal);
        if (roster is not null && ctx.Awards is not null)
        {
            Safe(() =>
            {
                foreach (var profile in ctx.Awards.GetAllStudentAwards(roster.Id) ?? Array.Empty<SemesterAwardProfile>())
                    if (profile is not null && !string.IsNullOrEmpty(profile.StudentKey)) awardProfiles[profile.StudentKey] = profile;
                return 0;
            }, 0, "读取学期徽章");
        }

        // 抽签次数兜底（Awards 不可用时从 RecentPicks 统计）
        Dictionary<string, int> pickFallback = new(StringComparer.Ordinal);
        if (awardProfiles.Count == 0 && ctx.Picker is not null && roster is not null)
        {
            Safe(() =>
            {
                foreach (var p in ctx.Picker.RecentPicks ?? Array.Empty<PickRecord>())
                {
                    if (p is null) continue;
                    if (!string.IsNullOrEmpty(p.RosterId) && p.RosterId != roster.Id) continue;
                    if (string.IsNullOrEmpty(p.StudentKey)) continue;
                    pickFallback[p.StudentKey] = pickFallback.TryGetValue(p.StudentKey, out var n) ? n + 1 : 1;
                }
                return 0;
            }, 0, "统计抽签次数");
        }

        SeatChartSettings seatCfg = settings.SeatChart ?? new SeatChartSettings();
        var seatRosterId = roster?.Id ?? "";

        foreach (var s in students)
        {
            var key = s.Key;
            var item = new SiteStudent
            {
                Key = key,
                Name = s.DisplayName,
                StudentId = s.HasId ? s.Id.Trim() : "",
                Initial = InitialOf(s.DisplayName),
                Points = s.Points
            };

            // 生日
            if (birthdayMonths.TryGetValue(key, out var md))
            {
                ApplyBirthday(item, s.Birthday, md.Month, md.Day, today, out _);
                item.SameBirthdayNames = students
                    .Where(o => !ReferenceEquals(o, s) && birthdayMonths.TryGetValue(o.Key, out var om) && om.Month == md.Month && om.Day == md.Day)
                    .Select(o => o.DisplayName).ToList();
            }

            // 职务 / 课代表 / 值日
            item.Roles = dutySnap.RolesOf(key);
            var group = dutySnap.Config?.Groups?.FirstOrDefault(g => g is not null && g.MemberIds is not null && g.MemberIds.Contains(key));
            if (group is not null && dutySnap.TodayGroupId is not null && group.Id == dutySnap.TodayGroupId)
                item.DutyGroupName = dutySnap.TodayGroupName ?? group.Name;
            item.DutyToday = dutySnap.TodayTasks
                .Where(t => (t.StudentIds ?? Array.Empty<string>()).Contains(key, StringComparer.Ordinal))
                .Select(t => t.TaskName).ToList();
            item.DutyWeek = dutySnap.WeekTasks.TryGetValue(key, out var wt) ? wt : new List<string>();
            item.DutyCheckInCount = dutySnap.CheckIns.TryGetValue(key, out var ci) ? ci.Count : 0;
            item.LastDutyText = dutySnap.CheckIns.TryGetValue(key, out var ci2) && ci2.Count > 0 ? ci2[^1] : "";

            // 成长档案 / 徽章
            if (awardProfiles.TryGetValue(key, out var profile))
            {
                item.GrowthLevel = Math.Clamp(profile.GrowthLevel, 0, 9);
                item.GrowthValue = Math.Max(0, profile.GrowthValue);
                item.GrowthLevelTitle = profile.GrowthLevelTitle ?? "";
                item.PickCount = profile.PickCount;
                item.Badges = (profile.Badges ?? Array.Empty<SemesterBadge>()).Where(b => b is not null).Select(ToSiteBadge).ToList();
            }
            else
            {
                item.PickCount = pickFallback.TryGetValue(key, out var pc) ? pc : 0;
            }

            // 座位 / 同桌 / 前后桌
            item.Seat = Safe(() => BuildSeat(seatCfg, seatRosterId, key, studentNames), null, "解析座位表");
            data.Students.Add(item);
        }

        // ---- 老师 ----
        var teachers = Safe<IReadOnlyList<Teacher>>(() => ctx.Community?.Teachers ?? Array.Empty<Teacher>(), Array.Empty<Teacher>(), "读取老师名单");
        var knownCourses = CollectCourses(tt, parity);
        foreach (var t in teachers)
        {
            if (t is null) continue;
            var name = (t.Name ?? "").Trim();
            if (name.Length == 0) continue;
            var teacher = new SiteTeacher
            {
                Id = string.IsNullOrWhiteSpace(t.Id) ? "t-" + name : t.Id.Trim(),
                Name = name,
                Initial = InitialOf(name),
                Subject = (t.Subject ?? "").Trim(),
                Role = (t.Role ?? "").Trim(),
                Bio = (t.Bio ?? "").Trim()
            };
            if (BirthdayParser.TryParse(t.Birthday, out var bv))
                ApplyBirthday(teacher, t.Birthday, bv.Month, bv.Day, today);
            if (teacher.Subject.Length > 0)
            {
                teacher.Courses = knownCourses.Where(c => SubjectMatches(teacher.Subject, c.Course)).Select(c => c.Course).Distinct(StringComparer.Ordinal).ToList();
                teacher.WeeklyPeriods = knownCourses.Where(c => SubjectMatches(teacher.Subject, c.Course)).Sum(c => c.Count);
            }
            data.Teachers.Add(teacher);
        }

        // ---- 调课计划 ----
        data.Overrides = Safe(() => BuildOverrides(ctx, tt, parity, today, isoDow), new List<SiteOverrideGroup>(), "整理调课计划");

        // ---- 作业 ----
        data.Homework = BuildHomework(homework, today, now);

        // ---- 生日墙 / 今日生日 ----
        foreach (var s in data.Students.Where(s => s.HasBirthday).OrderBy(s => s.DaysToBirthday).ThenBy(s => s.Name, StringComparer.Ordinal))
        {
            data.BirthdayWall.Add(new SiteBirthdayItem
            {
                Name = s.Name, Role = "学生", Detail = s.Roles.Count > 0 ? string.Join(" / ", s.Roles.Take(2)) : (s.StudentId.Length > 0 ? "学号 " + s.StudentId : "同学"),
                DateText = s.BirthdayText, DaysUntil = s.DaysToBirthday, DaysText = DaysText(s.DaysToBirthday), IsToday = s.DaysToBirthday == 0,
                TargetKind = "student", TargetKey = s.Key
            });
        }
        foreach (var t in data.Teachers.Where(t => t.HasBirthday).OrderBy(t => t.DaysToBirthday).ThenBy(t => t.Name, StringComparer.Ordinal))
        {
            data.BirthdayWall.Add(new SiteBirthdayItem
            {
                Name = t.Name, Role = "老师", Detail = t.Subject.Length > 0 ? t.Subject + (t.Role.Length > 0 ? " · " + t.Role : "") : t.Role,
                DateText = t.BirthdayText, DaysUntil = t.DaysToBirthday, DaysText = DaysText(t.DaysToBirthday), IsToday = t.DaysToBirthday == 0,
                TargetKind = "teacher", TargetKey = t.Id
            });
        }
        data.BirthdayWall = data.BirthdayWall.OrderBy(b => b.DaysUntil).ThenBy(b => b.Role, StringComparer.Ordinal).ToList();
        data.TodayBirthdays = data.BirthdayWall.Where(b => b.IsToday).ToList();

        // ---- 纪念日 ----
        data.Anniversaries = Safe(() =>
        {
            var result = new List<SiteAnniversaryItem>();
            if (ctx.Community is null) return result;
            foreach (var a in ctx.Community.GetUpcomingAnniversaries(today, 60) ?? Array.Empty<UpcomingAnniversary>())
            {
                if (a is null) continue;
                result.Add(new SiteAnniversaryItem
                {
                    Name = a.Name ?? "", Icon = string.IsNullOrWhiteSpace(a.Icon) ? "📌" : a.Icon, DateText = $"{a.Date.Month}月{a.Date.Day}日",
                    DaysUntil = a.DaysUntil, DaysText = DaysText(a.DaysUntil), IsToday = a.IsToday, Note = a.Anniversary?.Note ?? ""
                });
            }
            return result.Take(8).ToList();
        }, new List<SiteAnniversaryItem>(), "读取纪念日");

        // ---- 考试/活动倒计时 ----
        Safe(() =>
        {
            foreach (var c in (settings.CountdownEvents ?? new List<CountdownEventItem>()).Where(c => c is not null && c.Enabled).OrderBy(c => c.Date))
            {
                var days = c.DaysLeft(today);
                if (days < 0) continue;
                data.Countdowns.Add(new SiteCountdownItem
                {
                    Name = string.IsNullOrWhiteSpace(c.Name) ? "重要日子" : c.Name.Trim(), DateText = $"{c.Date.Month}月{c.Date.Day}日", DaysLeft = days,
                    DaysText = days == 0 ? "就是今天" : $"还有 {days} 天", Color = Safe(() => NormalizeHex(c.Color), "#FFD166", "倒计时颜色")
                });
            }
            return 0;
        }, 0, "读取倒计时");
        if (data.Countdowns.Count > 8) data.Countdowns = data.Countdowns.Take(8).ToList();

        // ---- 荣誉/徽章墙 ----
        foreach (var s in data.Students)
        {
            foreach (var b in s.Badges)
            {
                var wall = data.BadgeWall.FirstOrDefault(w => w.Id == b.Id && w.Title == b.Title);
                if (wall is null)
                {
                    wall = new SiteBadgeWallItem { Id = b.Id, Title = b.Title, Icon = b.Icon, Description = b.Description, Category = b.Category };
                    data.BadgeWall.Add(wall);
                }
                if (!wall.Holders.Any(h => h.Key == s.Key)) wall.Holders.Add(new SitePersonLink { Key = s.Key, Name = s.Name });
            }
        }

        return data;
    }

    // =========================================================================
    // 完整课表
    // =========================================================================

    private static void BuildTimetable(ClassSiteData data, WeekTimetable? tt, DayOverride? todayOverride, DateOnly today, int isoDow,
        WeekParity? parity, DateOnly monday, ScheduleSnapshot? snapshot)
    {
        var regular = DayPeriodsResolver.Normalize(tt?.Periods);
        var resolved = DayPeriodsResolver.Resolve(tt, todayOverride);
        var resolvedIdx = resolved.ToDictionary(p => p.Index);
        var regularIdx = regular.ToDictionary(p => p.Index);
        var cancelled = new HashSet<int>();
        if (todayOverride is not null)
        {
            foreach (var i in todayOverride.CancelledPeriods ?? new HashSet<int>()) cancelled.Add(i);
            if (todayOverride.CancelledPeriodIndexes is not null)
                foreach (var i in todayOverride.CancelledPeriodIndexes) cancelled.Add(i);
        }
        var hasPeriodsOverride = DayPeriodsResolver.HasPeriodsOverride(todayOverride);

        data.TimetableAvailable = regular.Count > 0 || resolved.Count > 0;
        if (!data.TimetableAvailable)
        {
            data.TimetableNote = "尚未导入课表";
            return;
        }

        // 行：常规节次 ∪ 今日临时时间表节次（按今天实际开始时间排序）
        var allIndexes = new SortedSet<int>(regularIdx.Keys);
        foreach (var i in resolvedIdx.Keys) allIndexes.Add(i);
        var rows = allIndexes
            .Select(idx =>
            {
                var hasReg = regularIdx.TryGetValue(idx, out var reg);
                var hasToday = resolvedIdx.TryGetValue(idx, out var tod);
                var start = hasToday ? tod!.Start : reg!.Start;
                return (Index: idx, Start: start, Reg: reg, Today: tod, HasReg: hasReg, HasToday: hasToday);
            })
            .OrderBy(x => x.Start).ThenBy(x => x.Index).ToList();

        foreach (var r in rows)
        {
            var name = r.Today?.Name ?? r.Reg?.Name ?? $"第{r.Index}节";
            var regTime = r.HasReg ? r.Reg!.TimeText : "";
            var todayTime = r.HasToday ? r.Today!.TimeText : "";
            var row = new SitePeriodRow
            {
                Index = r.Index, Name = name, TimeText = regTime,
                TodayTimeText = todayTime,
                TimeChanged = r.HasReg && r.HasToday && regTime != todayTime,
                TodayCancelled = !r.HasToday || cancelled.Contains(r.Index)
            };
            data.Periods.Add(row);
        }

        // 每天每格
        var days = new List<SiteDay>();
        for (var d = 1; d <= 7; d++)
        {
            var date = monday.AddDays(d - 1);
            var dayOfWeek = date.DayOfWeek;
            var isToday = d == isoDow;
            var day = new SiteDay
            {
                Dow = d, Name = WeekdayNames[d - 1],
                DateText = isToday ? "今天" : $"{date.Month}月{date.Day}日",
                IsToday = isToday
            };
            foreach (var row in data.Periods)
            {
                var cell = new SiteCell();
                var idx = row.Index;
                var inRegular = regularIdx.ContainsKey(idx);
                var (main, alt, mainLabel, altLabel) = WeekCourses(tt, dayOfWeek, idx, parity, inRegular);
                if (isToday)
                {
                    if (cancelled.Contains(idx))
                    {
                        cell.Course = ""; cell.NoteKind = "cancelled"; cell.Note = "取消"; cell.Original = main;
                    }
                    else if (hasPeriodsOverride && !resolvedIdx.ContainsKey(idx))
                    {
                        cell.Course = ""; cell.NoteKind = "temp-cancel"; cell.Note = "今日不上"; cell.Original = main;
                    }
                    else if (todayOverride is not null && todayOverride.CourseReplacements is not null
                             && todayOverride.CourseReplacements.TryGetValue(idx, out var replaced))
                    {
                        var newCourse = (replaced ?? "").Trim();
                        cell.Course = newCourse;
                        cell.NoteKind = "replaced";
                        cell.Note = newCourse.Length == 0 ? "改为空课" : "调课";
                        cell.Original = main;
                    }
                    else
                    {
                        cell.Course = main;
                        cell.Alt = alt; cell.Label = mainLabel; cell.AltLabel = altLabel;
                    }
                }
                else
                {
                    cell.Course = main;
                    cell.Alt = alt; cell.Label = mainLabel; cell.AltLabel = altLabel;
                }
                day.Cells.Add(cell);
                if (!cell.Empty) day.HasCourses = true;
            }
            days.Add(day);
        }
        data.Days = days;
    }

    /// <summary>
    /// 计算某天某节在“本周单双周口径”下的主课程（main）、另一周课程（alt）及标签。
    /// 单双周关闭时 main = 通用条目，alt 为空。若该节不存在于常规节次，返回全空。
    /// </summary>
    private static (string Main, string Alt, string MainLabel, string AltLabel) WeekCourses(WeekTimetable? tt, DayOfWeek day, int idx, WeekParity? parity, bool exists)
    {
        if (tt is null || !exists) return ("", "", "", "");
        string all, odd, even;
        try
        {
            all = (tt.EntryAt(day, idx, WeekType.All)?.Course ?? "").Trim();
            odd = (tt.EntryAt(day, idx, WeekType.Odd)?.Course ?? "").Trim();
            even = (tt.EntryAt(day, idx, WeekType.Even)?.Course ?? "").Trim();
        }
        catch
        {
            return ("", "", "", "");
        }
        if (parity is null)
            return (all, "", "", "");
        var oddCourse = odd.Length > 0 ? odd : all;
        var evenCourse = even.Length > 0 ? even : all;
        var main = parity == WeekParity.Odd ? oddCourse : evenCourse;
        var other = parity == WeekParity.Odd ? evenCourse : oddCourse;
        if (string.Equals(main, other, StringComparison.Ordinal)) return (main, "", "", "");
        return (main, other, parity == WeekParity.Odd ? "单周" : "双周", parity == WeekParity.Odd ? "双周" : "单周");
    }

    // =========================================================================
    // 值日 / 轮值
    // =========================================================================

    private sealed class DutySnapshot
    {
        public SiteDutyInfo Info { get; set; } = new();
        public DutyConfig? Config { get; set; }
        public string? TodayGroupId { get; set; }
        public string? TodayGroupName { get; set; }
        public List<DutyTaskView> TodayTasks { get; set; } = new();
        public Dictionary<string, List<string>> WeekTasks { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<string>> CheckIns { get; set; } = new(StringComparer.Ordinal);

        public List<string> RolesOf(string key)
        {
            var roles = new List<string>();
            if (Config is null) return roles;
            foreach (var c in Config.Committee ?? new List<CommitteeRole>())
                if (c is not null && c.MemberIds is not null && c.MemberIds.Contains(key) && !string.IsNullOrWhiteSpace(c.Type)) roles.Add(c.Type.Trim());
            foreach (var r in Config.SubjectReps ?? new List<SubjectRepRole>())
                if (r is not null && r.MemberIds is not null && r.MemberIds.Contains(key) && !string.IsNullOrWhiteSpace(r.Subject)) roles.Add(r.Subject.Trim() + "课代表");
            return roles.Distinct(StringComparer.Ordinal).ToList();
        }
    }

    private static DutySnapshot BuildDuty(ClassSiteContext ctx, DateOnly today, Roster? roster)
    {
        var snap = new DutySnapshot();
        var duty = ctx.Duty;
        if (duty is null) return snap;
        if (!Safe(() => duty.IsConfigured, false, "读取值日配置状态")) return snap;
        var config = Safe<DutyConfig?>(() => duty.Config, null, "读取值日配置");
        snap.Config = config;
        var view = duty.GetSchedule(today);
        if (view is null) return snap;
        var isDaily = view.Mode == DutyMode.Daily;
        snap.TodayGroupId = view.GroupId;
        snap.TodayGroupName = view.GroupName;
        snap.TodayTasks = (view.Tasks ?? Array.Empty<DutyTaskView>()).ToList();
        var info = snap.Info;
        info.Available = true;
        info.IsDaily = isDaily;
        info.ModeText = isDaily ? "今日值日" : "本周值周";
        info.GroupName = view.GroupName ?? "";
        info.Paused = view.IsPaused;
        info.PausedText = view.IsPaused ? "轮值暂停" : "";
        var names = roster?.Students?.Where(s => s is not null && s.IsValid).ToDictionary(s => s.Key, s => s.DisplayName, StringComparer.Ordinal)
                    ?? new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var t in snap.TodayTasks)
        {
            var ids = t.StudentIds ?? Array.Empty<string>();
            var displayNames = t.StudentNames ?? Array.Empty<string>();
            info.TodayTasks.Add(new SiteDutyTask
            {
                TaskId = t.TaskId, TaskName = t.TaskName, Category = t.Category ?? "",
                Members = ids.Select((id, i) =>
                {
                    if (names.TryGetValue(id, out var n)) return new SitePersonLink { Key = id, Name = n };
                    var raw = i < displayNames.Count ? (displayNames[i] ?? "") : "";
                    if (raw.Contains("已不在花名册", StringComparison.Ordinal)) return null;
                    return raw.Length > 0 ? new SitePersonLink { Key = id, Name = raw } : null;
                }).Where(l => l is not null).Select(l => l!).ToList()
            });
        }
        // 轮换预告
        if (isDaily)
        {
            for (var i = 0; i < 7; i++)
            {
                var date = today.AddDays(i);
                var v = duty.GetSchedule(date);
                if (v is null) continue;
                info.Preview.Add(new SiteDutyPreview
                {
                    Label = i == 0 ? "今天" : i == 1 ? "明天" : WeekdayNames[((int)date.DayOfWeek + 6) % 7],
                    Date = date.ToString("MM-dd"), GroupName = v.GroupName ?? "", Paused = v.IsPaused, Note = v.IsPaused ? "暂停" : ""
                });
            }
        }
        else
        {
            var labels = new[] { "本周", "下周" };
            try
            {
                var preview = duty.GetRotationPreview(today, 2) ?? Array.Empty<DutyWeekInfo>();
                for (var i = 0; i < preview.Count && i < labels.Length; i++)
                {
                    var p = preview[i];
                    if (p is null) continue;
                    info.Preview.Add(new SiteDutyPreview
                    {
                        Label = labels[i], Date = p.WeekMonday.ToString("MM-dd"), GroupName = p.GroupName ?? "", Paused = p.Paused, Note = p.Paused ? "暂停" : (p.Note ?? "")
                    });
                }
            }
            catch (Exception ex) { Log.Warn("读取值周预告失败：" + ex.Message); }
        }

        // 值日模式：未来 7 天各自是否轮到该学生（用于学生主页“本周值日”）
        if (isDaily)
        {
            for (var i = 0; i < 7; i++)
            {
                var date = today.AddDays(i);
                var v = duty.GetSchedule(date);
                if (v is null) continue;
                var label = i == 0 ? "今天" : i == 1 ? "明天" : WeekdayNames[((int)date.DayOfWeek + 6) % 7];
                foreach (var t in v.Tasks ?? Array.Empty<DutyTaskView>())
                    foreach (var id in t.StudentIds ?? Array.Empty<string>())
                    {
                        if (!snap.WeekTasks.TryGetValue(id, out var list)) snap.WeekTasks[id] = list = new List<string>();
                        list.Add($"{label} · {t.TaskName}");
                    }
            }
        }
        else
        {
            // 值周模式：本周固定，当前值周组的学生本周任务 = 今日任务
            foreach (var t in snap.TodayTasks)
                foreach (var id in t.StudentIds ?? Array.Empty<string>())
                {
                    if (!snap.WeekTasks.TryGetValue(id, out var list)) snap.WeekTasks[id] = list = new List<string>();
                    list.Add($"本周 · {t.TaskName}");
                }
        }

        // 值日打卡记录（次数 / 最近一次）
        foreach (var ci in config?.CheckIns ?? new List<DutyCheckInItem>())
        {
            if (ci is null || ci.StudentIds is null) continue;
            if (!string.IsNullOrEmpty(ci.RosterId) && roster is not null && ci.RosterId != roster.Id) continue;
            var text = $"{ci.Date.Month}月{ci.Date.Day}日";
            foreach (var id in ci.StudentIds.Distinct(StringComparer.Ordinal))
            {
                if (!snap.CheckIns.TryGetValue(id, out var list)) snap.CheckIns[id] = list = new List<string>();
                list.Add(text);
            }
        }
        foreach (var list in snap.CheckIns.Values) list.Sort(StringComparer.Ordinal);
        return snap;
    }

    // =========================================================================
    // 调课计划
    // =========================================================================

    private static List<SiteOverrideGroup> BuildOverrides(ClassSiteContext ctx, WeekTimetable? tt, WeekParity? parity, DateOnly today, int isoDow)
    {
        var result = new List<SiteOverrideGroup>();
        var overrides = ctx.Timetable.Overrides ?? Array.Empty<DayOverride>();
        var regular = DayPeriodsResolver.Normalize(tt?.Periods);
        foreach (var ov in overrides.Where(o => o is not null && !o.IsEmpty && o.Date >= today && o.Date <= today.AddDays(13)).OrderBy(o => o.Date))
        {
            var offset = ov.Date.DayNumber - today.DayNumber;
            var dow = ((int)ov.Date.DayOfWeek + 6) % 7;
            var group = new SiteOverrideGroup
            {
                Date = ov.Date.ToString("yyyy-MM-dd"),
                IsToday = offset == 0,
                Weekday = dow < 7 ? WeekdayNames[dow] : "",
                DateText = $"{ov.Date.Month}月{ov.Date.Day}日"
            };
            var resolved = DayPeriodsResolver.Resolve(tt, ov);
            string PeriodName(int idx) => resolved.FirstOrDefault(p => p.Index == idx)?.Name ?? regular.FirstOrDefault(p => p.Index == idx)?.Name ?? $"第{idx}节";
            string BaseCourse(int idx) => WeekCourses(tt, ov.Date.DayOfWeek, idx, parity, true).Main;

            if (ov.PeriodsOverride is { Count: > 0 })
            {
                group.Items.Add(new SiteOverrideItem
                {
                    Kind = "temp-time", Badge = "时间", PeriodText = "临时时间表",
                    Text = "当天按临时时间表上课",
                    Detail = string.Join(" · ", resolved.Select(p => $"{p.Name} {p.Start:hh\\:mm}–{p.End:hh\\:mm}"))
                });
            }
            foreach (var kv in (ov.CourseReplacements ?? new Dictionary<int, string?>()).OrderBy(k => k.Key))
            {
                var original = BaseCourse(kv.Key);
                var newCourse = (kv.Value ?? "").Trim();
                group.Items.Add(new SiteOverrideItem
                {
                    Kind = "replaced", Badge = "换课", PeriodText = PeriodName(kv.Key),
                    Text = newCourse.Length == 0 ? "改为空课（自习）" : newCourse,
                    Detail = original.Length > 0 ? $"原：{original}" : ""
                });
            }
            foreach (var idx in (ov.CancelledPeriods ?? new HashSet<int>()).OrderBy(i => i))
            {
                var original = BaseCourse(idx);
                group.Items.Add(new SiteOverrideItem
                {
                    Kind = "cancelled", Badge = "取消", PeriodText = PeriodName(idx), Text = "本课取消",
                    Detail = original.Length > 0 ? $"原：{original}" : ""
                });
            }
            if (ov.CancelledPeriodIndexes is not null)
            {
                foreach (var idx in ov.CancelledPeriodIndexes.Where(i => !(ov.CancelledPeriods?.Contains(i) ?? false)).OrderBy(i => i))
                {
                    var original = BaseCourse(idx);
                    group.Items.Add(new SiteOverrideItem
                    {
                        Kind = "temp-cancel", Badge = "取消", PeriodText = PeriodName(idx), Text = "临时时间表取消",
                        Detail = original.Length > 0 ? $"原：{original}" : ""
                    });
                }
            }
            if (!string.IsNullOrWhiteSpace(ov.Note))
            {
                group.Items.Add(new SiteOverrideItem { Kind = "note", Badge = "备注", PeriodText = "", Text = ov.Note!.Trim() });
            }
            if (group.Items.Count > 0) result.Add(group);
        }
        return result;
    }

    // =========================================================================
    // 作业
    // =========================================================================

    private static SiteHomeworkBlock BuildHomework(HomeworkStore homework, DateOnly today, DateTime now)
    {
        var yesterday = today.AddDays(-1);
        return new SiteHomeworkBlock
        {
            Today = MakeHomeworkDay(homework.Get(today), today, "今日作业", "今天"),
            Yesterday = MakeHomeworkDay(homework.Get(yesterday), yesterday, "昨日作业", "昨天")
        };
    }

    private static SiteHomeworkDay MakeHomeworkDay(IReadOnlyList<SiteHomeworkEntry> entries, DateOnly date, string label, string shortLabel)
    {
        var week = WeekdayNames[((int)date.DayOfWeek + 6) % 7];
        return new SiteHomeworkDay
        {
            Date = date.ToString("yyyy-MM-dd"),
            Label = label,
            DateText = $"{date.Month}月{date.Day}日 {week}",
            EmptyText = "暂无作业",
            Entries = entries.Select(e => new SiteHomeworkEntry { Subject = e.Subject, Content = e.Content }).ToList()
        };
    }

    // =========================================================================
    // 座位 / 生日 / 小工具
    // =========================================================================

    private static SiteSeatInfo? BuildSeat(SeatChartSettings cfg, string rosterId, string key, Dictionary<string, string> names)
    {
        if (cfg is null || cfg.Seats is null || cfg.Seats.Count == 0) return null;
        if (!string.IsNullOrEmpty(cfg.RosterId) && rosterId.Length > 0 && cfg.RosterId != rosterId) return null;
        var mine = cfg.Seats.FirstOrDefault(s => s is not null && s.StudentKey == key);
        if (mine is null) return null;
        var cols = SeatChartLogic.ParseColumns(cfg.LayoutPattern);
        var group = mine.Column >= 0 && mine.Column < cols.Count ? cols[mine.Column].GroupIndex : -1;

        SitePersonLink? LinkOf(SeatAssignment s)
        {
            var name = names.TryGetValue(s.StudentKey ?? "", out var n) ? n : (s.StudentName ?? "").Trim();
            if (name.Length == 0) return null;
            return new SitePersonLink { Key = s.StudentKey ?? "", Name = name };
        }

        var info = new SiteSeatInfo { Row = mine.Row, Column = mine.Column };
        info.Label = group >= 0 ? $"第 {group + 1} 组 · 第 {mine.Row + 1} 排 · 第 {mine.Column + 1} 列" : $"第 {mine.Row + 1} 排 · 第 {mine.Column + 1} 列";
        foreach (var s in cfg.Seats.Where(s => s is not null && !ReferenceEquals(s, mine)))
        {
            if (s.Row == mine.Row && s.Column >= 0 && s.Column < cols.Count && cols[s.Column].GroupIndex == group)
            {
                var link = LinkOf(s);
                if (link is not null) info.DeskMates.Add(link);
            }
            else if (s.Column == mine.Column && s.Row == mine.Row - 1)
            {
                var link = LinkOf(s);
                if (link is not null) info.Front.Add(link);
            }
            else if (s.Column == mine.Column && s.Row == mine.Row + 1)
            {
                var link = LinkOf(s);
                if (link is not null) info.Back.Add(link);
            }
        }
        info.DeskMates = info.DeskMates.OrderBy(l => Math.Abs((cfg.Seats.FirstOrDefault(s => s.StudentKey == l.Key)?.Column ?? 0) - mine.Column)).ToList();
        return info;
    }

    private static void ApplyBirthday(SiteStudent item, string? stored, int month, int day, DateOnly today, out int days)
    {
        var parsed = BirthdayParser.TryParse(stored, out var bv) ? bv : new BirthdayValue(month, day);
        days = DaysUntilBirthday(month, day, today, out var nextYear);
        item.HasBirthday = true;
        item.BirthdayText = $"{month}月{day}日";
        item.Zodiac = ZodiacOf(month, day);
        item.DaysToBirthday = days;
        item.BirthdayCountdownText = CountdownText(days);
        if (parsed.Year is { } y && y > 1900 && y <= nextYear && nextYear - y is > 0 and < 130) item.AgeNext = nextYear - y;
    }

    private static void ApplyBirthday(SiteTeacher item, string? stored, int month, int day, DateOnly today)
    {
        var parsed = BirthdayParser.TryParse(stored, out var bv) ? bv : new BirthdayValue(month, day);
        var days = DaysUntilBirthday(month, day, today, out var nextYear);
        item.HasBirthday = true;
        item.BirthdayText = $"{month}月{day}日";
        item.Zodiac = ZodiacOf(month, day);
        item.DaysToBirthday = days;
        item.BirthdayCountdownText = CountdownText(days);
        if (parsed.Year is { } y && y > 1900 && y <= nextYear && nextYear - y is > 0 and < 130) item.AgeNext = nextYear - y;
    }

    /// <summary>距下一次生日的天数（0 = 今天）。2 月 29 日在平年按 2 月 28 日庆祝。</summary>
    public static int DaysUntilBirthday(int month, int day, DateOnly today, out int nextYear)
    {
        for (var add = 0; add <= 8; add++)
        {
            var year = today.Year + add;
            var candidate = BirthdayInYear(month, day, year);
            if (candidate >= today)
            {
                nextYear = year;
                return candidate.DayNumber - today.DayNumber;
            }
        }
        nextYear = today.Year + 8;
        return 0;
    }

    private static DateOnly BirthdayInYear(int month, int day, int year)
    {
        var m = Math.Clamp(month, 1, 12);
        var max = DateTime.DaysInMonth(year, m);
        var d = Math.Clamp(day, 1, max);
        return new DateOnly(year, m, d);
    }

    private static string CountdownText(int days) => days == 0 ? "今天生日 🎂" : days == 1 ? "明天生日 🎉" : $"还有 {days} 天生日";

    private static string DaysText(int days) => days == 0 ? "今天" : days == 1 ? "明天" : $"{days} 天后";

    private static string InitialOf(string name)
    {
        var text = (name ?? "").Trim();
        if (text.Length == 0) return "?";
        var first = text[0];
        if (char.IsSurrogate(first) && text.Length >= 2) return text[..2];
        return first.ToString().ToUpperInvariant();
    }

    private static SiteBadge ToSiteBadge(SemesterBadge b) => new()
    {
        Id = b.Id ?? "", Title = b.Title ?? "", Icon = b.Icon ?? "", Description = b.Description ?? "", Category = b.Category ?? ""
    };

    /// <summary>从课表收集真实存在的课程名（按本周单双周口径），以及每周出现次数。</summary>
    private static List<(string Course, int Count)> CollectCourses(WeekTimetable? tt, WeekParity? parity)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (tt is null) return new List<(string, int)>();
        var periods = DayPeriodsResolver.Normalize(tt.Periods);
        foreach (var p in periods)
            foreach (var day in new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday })
            {
                string? course;
                try
                {
                    course = parity is { } w ? tt.CourseAt(day, p.Index, w) : tt.EntryAt(day, p.Index, WeekType.All)?.Course;
                }
                catch { continue; }
                var name = (course ?? "").Trim();
                if (name.Length == 0) continue;
                counts[name] = counts.TryGetValue(name, out var n) ? n + 1 : 1;
            }
        return counts.Select(kv => (kv.Key, kv.Value)).OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.Ordinal).ToList();
    }

    private static bool SubjectMatches(string subject, string course)
    {
        if (subject.Length == 0 || course.Length == 0) return false;
        if (course == subject) return true;
        if (course.Contains(subject, StringComparison.Ordinal) || subject.Contains(course, StringComparison.Ordinal)) return true;
        return false;
    }

    private static string ZodiacOf(int month, int day)
    {
        // 只按公历月日计算的趣味星座，不涉及任何隐私。
        var signs = new (int Month, int Day, string Name)[]
        {
            (1, 20, "水瓶座"), (2, 19, "双鱼座"), (3, 21, "白羊座"), (4, 20, "金牛座"), (5, 21, "双子座"), (6, 22, "巨蟹座"),
            (7, 23, "狮子座"), (8, 23, "处女座"), (9, 23, "天秤座"), (10, 24, "天蝎座"), (11, 23, "射手座"), (12, 22, "摩羯座")
        };
        var result = "摩羯座";
        foreach (var (m, d, name) in signs)
            if (month > m || (month == m && day >= d)) result = name;
        return result;
    }

    private static string NormalizeHex(string? color)
    {
        var c = (color ?? "").Trim();
        if (c.Length == 7 && c[0] == '#' && c.Skip(1).All(Uri.IsHexDigit)) return c;
        return "#FFD166";
    }

    /// <summary>在线版地址只保留 host:port/path（去掉 http(s):// 前缀），避免离线 HTML 里出现任何外链字样。</summary>
    public static string NormalizeOnlineUrl(string? url)
    {
        var value = (url ?? "").Trim();
        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) value = value[7..];
        else if (value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) value = value[8..];
        return value.TrimEnd('/');
    }

    private static T Safe<T>(Func<T> func, T fallback, string what)
    {
        try { return func(); }
        catch (Exception ex)
        {
            Log.Warn($"班级小站：{what}失败（已降级继续生成）：{ex.Message}");
            return fallback;
        }
    }
}
