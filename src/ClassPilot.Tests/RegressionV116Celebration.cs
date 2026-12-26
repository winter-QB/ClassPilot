using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Celebrations;
using ClassPilot.Core.Community;
using ClassPilot.Core.IO;
using ClassPilot.Core.Models;
using ClassPilot.Core.Rosters;
using ClassPilot.Core.Settings;

namespace ClassPilot.Tests;

/// <summary>
/// v1.16 生日 / 午间庆祝 / 班级纪念日 / 学期徽章回归测试（纯逻辑与文件，不弹窗口、不依赖网络、不依赖真实时间）。
/// 临时文件只写 D 盘工作区运行目录。
/// </summary>
public static class RegressionV116Celebration
{
    private sealed class TestDir : IDisposable
    {
        public string Path { get; }

        public TestDir()
        {
            var root = Directory.Exists(@"D:\")
                ? @"D:\Program\workshop\.runtime\tmp\v116-celebration\tests"
                : System.IO.Path.Combine(System.IO.Path.GetTempPath(), "classpilot-v116-tests");
            Path = System.IO.Path.Combine(root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string File(string name) => System.IO.Path.Combine(Path, name);

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { /* ignore */ }
        }
    }

    private static Roster MakeRoster(params Student[] students) => new()
    {
        Id = "roster-116",
        Name = "高二(3)班",
        Students = students.ToList()
    };

    // =========================================================================
    // 生日解析
    // =========================================================================

    [ClassPilotTest(Name = "v1.16 生日解析：常见格式统一归一化")]
    public static void 生日解析_多种格式()
    {
        void Ok(string raw, string expected)
        {
            Assert.Equal(expected, BirthdayParser.NormalizeToStored(raw), $"解析 {raw}");
        }
        Ok("2008-09-01", "2008-09-01");
        Ok("2008/9/1", "2008-09-01");
        Ok("2008.9.1", "2008-09-01");
        Ok("2008年9月1日", "2008-09-01");
        Ok("2008 年 9 月 1 日", "2008-09-01");
        Ok("20080901", "2008-09-01");
        Ok("2008-09-01 00:00:00", "2008-09-01");
        Ok("2008/9/1 0:00:00", "2008-09-01");
        Ok("2008-09-01T00:00:00", "2008-09-01");
        Ok("9/1", "09-01");
        Ok("09-01", "09-01");
        Ok("9-1", "09-01");
        Ok("9.1", "09-01");
        Ok("9月1日", "09-01");
        Ok("09月01日", "09-01");
        Ok("9月1号", "09-01");
        Ok(" 2008-09-01 （公历）", "2008-09-01");
        Ok("２月３日", "02-03");
        // Excel 日期序列号（1900 日期系统）
        var serial = ((int)new DateTime(2008, 9, 1).ToOADate()).ToString(CultureInfo.InvariantCulture);
        Ok(serial, "2008-09-01");
        Ok(serial + ".0", "2008-09-01");
        Assert.Equal(45123, (int)new DateTime(2023, 7, 16).ToOADate(), "Excel 序列号基准");
        Ok("45123", "2023-07-16");
        // 12/05 与 05/12 月份在前（清晰无歧义）；25/12 这类第一段大于 12 的按日/月兜底
        Ok("12/05", "12-05");
        Ok("25/12", "12-25");
        // 闰年 2 月 29 日
        Ok("2008-02-29", "2008-02-29");
        Ok("02-29", "02-29");
        Ok("2008年2月29日", "2008-02-29");
    }

    [ClassPilotTest(Name = "v1.16 生日解析：非法值返回 null/false，不误伤旧数据")]
    public static void 生日解析_非法值()
    {
        foreach (var bad in new[] { "", "   ", null, "abc", "2009-02-29", "2008-02-30", "2008-13-01", "13/40", "2月30日", "20081301", "0-0", "123", "2026", "2008-09" })
        {
            Assert.False(BirthdayParser.TryParse(bad, out _), $"不应解析成功：{bad}");
            Assert.Equal<string?>(null, BirthdayParser.NormalizeToStored(bad), $"非法值应归一化为 null：{bad}");
        }
        Assert.Equal("1999-12-31", BirthdayParser.NormalizeToStored("1999-12-31"));
        Assert.False(BirthdayParser.TryParse("1899-01-01", out _), "早于 1900 年不作为生日");
        Assert.False(BirthdayParser.TryParse("2101-01-01", out _));
    }

    [ClassPilotTest(Name = "v1.16 生日展示/2月29日匹配/日期形态判断")]
    public static void 生日解析_展示与匹配()
    {
        Assert.Equal("9月1日", BirthdayParser.FormatDisplay("09-01"));
        Assert.Equal("2008年9月1日", BirthdayParser.FormatDisplay("2008-09-01"));
        Assert.Equal("", BirthdayParser.FormatDisplay("bad"));
        Assert.True(BirthdayParser.MatchesDate("09-01", new DateOnly(2026, 9, 1)));
        Assert.False(BirthdayParser.MatchesDate("09-01", new DateOnly(2026, 9, 2)));
        Assert.False(BirthdayParser.MatchesDate(null, new DateOnly(2026, 9, 1)));
        // 2 月 29 日：闰年当天；平年按 2 月 28 日
        Assert.True(BirthdayParser.MatchesDate("02-29", new DateOnly(2028, 2, 29)));
        Assert.True(BirthdayParser.MatchesDate("02-29", new DateOnly(2027, 2, 28)));
        Assert.False(BirthdayParser.MatchesDate("02-29", new DateOnly(2027, 3, 1)));
        Assert.False(BirthdayParser.MatchesDate("02-28", new DateOnly(2028, 2, 29)));
        // 批量粘贴用：带分隔符/中文日期视为生日；纯数字（8 位学号/日期串、5 位 Excel 序列号）不自动吞，避免误伤学号
        Assert.True(BirthdayParser.LooksLikeDateText("2008-09-01"));
        Assert.True(BirthdayParser.LooksLikeDateText("9月1日"));
        Assert.False(BirthdayParser.LooksLikeDateText("20080901"));
        Assert.False(BirthdayParser.LooksLikeDateText("45123"));
        Assert.False(BirthdayParser.LooksLikeDateText("20260101"));
        Assert.False(BirthdayParser.LooksLikeDateText("95"));
    }

    // =========================================================================
    // 导入保留生日
    // =========================================================================

    [ClassPilotTest(Name = "v1.16 表头识别：生日/出生日期/出生年月日/出生日期(公历)/birthday 等")]
    public static void 导入_表头识别生日列()
    {
        Assert.Equal(RosterColumnKind.Birthday, RosterImportAnalyzer.MatchHeaderCell("生日"));
        Assert.Equal(RosterColumnKind.Birthday, RosterImportAnalyzer.MatchHeaderCell("出生日期"));
        Assert.Equal(RosterColumnKind.Birthday, RosterImportAnalyzer.MatchHeaderCell("出生年月日"));
        Assert.Equal(RosterColumnKind.Birthday, RosterImportAnalyzer.MatchHeaderCell("出生日期(公历)"));
        Assert.Equal(RosterColumnKind.Birthday, RosterImportAnalyzer.MatchHeaderCell("出生日期（公历）"));
        Assert.Equal(RosterColumnKind.Birthday, RosterImportAnalyzer.MatchHeaderCell("Birthday"));
        Assert.Equal(RosterColumnKind.Birthday, RosterImportAnalyzer.MatchHeaderCell("birth_date"));
        Assert.Equal(RosterColumnKind.Birthday, RosterImportAnalyzer.MatchHeaderCell("Date of Birth"));
        Assert.Equal(RosterColumnKind.Unknown, RosterImportAnalyzer.MatchHeaderCell("出生地"));
        Assert.Equal(RosterColumnKind.Name, RosterImportAnalyzer.MatchHeaderCell("姓名"));
        Assert.Equal(RosterColumnKind.StudentId, RosterImportAnalyzer.MatchHeaderCell("学号"));
        Assert.Equal(RosterColumnKind.Score, RosterImportAnalyzer.MatchHeaderCell("成绩"));

        // 无表头数据推断：日期列不被当成绩/学号/姓名，能被推断为生日列
        var sheet = new SheetData
        {
            Name = "Sheet1",
            Rows = new List<IReadOnlyList<string>>
            {
                new[] { "20260101", "王浩然", "95", "2008-09-01" },
                new[] { "20260102", "李思远", "88", "2009/3/5" },
                new[] { "20260103", "张雨桐", "76", "2010.12.31" },
                new[] { "20260104", "赵一鸣", "81", "2011年6月1日" }
            }
        };
        var analysis = RosterImportAnalyzer.Analyze(sheet);
        Assert.Equal(-1, analysis.HeaderRow, "无表头");
        Assert.Equal(1, analysis.NameColumn);
        Assert.Equal(3, analysis.BirthdayColumn, "日期列应被推断为生日列");
        Assert.Equal(3, analysis.ColumnKinds[3] == RosterColumnKind.Birthday ? 3 : -1);
    }

    [ClassPilotTest(Name = "v1.16 导入 CSV 保留并归一化生日；导入后重新加载仍在")]
    public static void 导入_CSV保留生日()
    {
        using var dir = new TestDir();
        var settings = new FakeSettingsService();
        var rosterFile = dir.File("rosters.json");
        var svc = new RosterService(settings, rosterFile, () => new DateTime(2026, 9, 1, 8, 0, 0));
        var csv = dir.File("students.csv");
        File.WriteAllText(csv,
            "学号,姓名,成绩,出生日期(公历)\r\n" +
            "20260101,王浩然,95,2008-09-01\r\n" +
            "20260102,李思远,88.5,2009/3/5\r\n" +
            "20260103,张雨桐,76,2010.12.31\r\n" +
            "20260104,赵一鸣,81,2011年6月1日\r\n" +
            "20260105,陈小满,90,9月9日\r\n" +
            "20260106,周未填,70,\r\n" +
            "20260107,吴写错,60,不是日期\r\n",
            new UTF8Encoding(false));

        var preview = svc.PreviewImport(csv);
        Assert.Equal(0, preview.SuggestedHeaderRow);
        Assert.Equal(0, preview.SuggestedIdColumn);
        Assert.Equal(1, preview.SuggestedNameColumn);
        Assert.Equal(2, preview.SuggestedScoreColumn);
        Assert.Equal(3, preview.SuggestedBirthdayColumn, "预览应给出建议生日列");

        var roster = svc.Import(csv, new RosterImportOptions
        {
            RosterName = "导入生日测试",
            SheetName = preview.SuggestedSheet,
            HeaderRow = preview.SuggestedHeaderRow,
            IdColumn = preview.SuggestedIdColumn,
            NameColumn = preview.SuggestedNameColumn,
            ScoreColumn = preview.SuggestedScoreColumn,
            BirthdayColumn = preview.SuggestedBirthdayColumn
        });
        Assert.Equal(7, roster.Students.Count);
        Assert.Equal("2008-09-01", roster.Students[0].Birthday);
        Assert.Equal("2009-03-05", roster.Students[1].Birthday);
        Assert.Equal("2010-12-31", roster.Students[2].Birthday);
        Assert.Equal("2011-06-01", roster.Students[3].Birthday);
        Assert.Equal("09-09", roster.Students[4].Birthday);
        Assert.Equal<string?>(null, roster.Students[5].Birthday);
        Assert.Equal<string?>(null, roster.Students[6].Birthday, "无法识别的生日留空，不影响该学生导入");
        Assert.True(svc.LastImportWarnings.Any(w => w.Contains("生日格式无法识别")), "应提示有生日格式无法识别");

        // 重新加载：生日仍在（JSON 兼容旧数据）
        var svc2 = new RosterService(settings, rosterFile, () => new DateTime(2026, 9, 1, 9, 0, 0));
        var reloaded = svc2.Get(roster.Id)!;
        Assert.Equal("2008-09-01", reloaded.Students[0].Birthday);
        Assert.Equal("09-09", reloaded.Students[4].Birthday);
        Assert.Equal<string?>(null, reloaded.Students[5].Birthday);

        // CreateManual 保留生日并归一化
        var manual = svc2.CreateManual("手动", new[]
        {
            new Student { Id = "1", Name = "甲", Birthday = "2008/9/1" },
            new Student { Id = "2", Name = "乙", Birthday = "03-05" },
            new Student { Id = "3", Name = "丙", Birthday = "乱写" }
        });
        Assert.Equal("2008-09-01", manual.Students[0].Birthday);
        Assert.Equal("03-05", manual.Students[1].Birthday);
        Assert.Equal<string?>(null, manual.Students[2].Birthday);

        // Clone 保留生日
        var clone = manual.Students[0].Clone();
        Assert.Equal("2008-09-01", clone.Birthday);

        // 更新时归一化生日（在花名册窗口直接改了生日再保存）
        manual.Students[1].Birthday = "2008-03-05";
        manual.Students[2].Birthday = "7月8日";
        svc2.Update(manual);
        var updated = svc2.Get(manual.Id)!;
        Assert.Equal("2008-03-05", updated.Students[1].Birthday);
        Assert.Equal("07-08", updated.Students[2].Birthday);
    }

    // =========================================================================
    // 老师 CRUD + 持久化
    // =========================================================================

    [ClassPilotTest(Name = "v1.16 教师 CRUD、生日归一化、原子持久化与重载")]
    public static void 教师_CRUD与持久化()
    {
        using var dir = new TestDir();
        var file = dir.File("community.json");
        var svc = new CommunityService(file);
        Assert.Equal(0, svc.Teachers.Count);
        Assert.Equal(0, svc.Anniversaries.Count);

        var changed = 0;
        svc.Changed += (_, _) => changed++;

        var t = svc.AddOrUpdateTeacher(new Teacher { Name = " 李华 ", Subject = "语文", Role = "班主任", Birthday = "1985/3/5", Bio = "带过很多届" });
        Assert.True(!string.IsNullOrWhiteSpace(t.Id), "新增应分配 Id");
        Assert.Equal("李华", t.Name);
        Assert.Equal("1985-03-05", t.Birthday, "生日应归一化");
        Assert.Equal(1, svc.Teachers.Count);
        Assert.Equal(1, changed);
        Assert.True(File.Exists(file), "CRUD 后应已落盘");

        var t2 = svc.AddOrUpdateTeacher(new Teacher { Name = "王芳", Subject = "数学", Role = "老师", Birthday = "07-08" });
        Assert.Equal("07-08", t2.Birthday);
        Assert.Equal(2, svc.Teachers.Count);

        // 更新
        t.Role = "年级组长";
        t.Birthday = "1985-03-06";
        svc.AddOrUpdateTeacher(t);
        Assert.Equal(2, svc.Teachers.Count, "更新不应新增");
        Assert.Equal("年级组长", svc.Teachers.First(x => x.Id == t.Id).Role);

        // 非法生日按未填写处理；空姓名抛异常
        var t3 = svc.AddOrUpdateTeacher(new Teacher { Name = "赵老师", Birthday = "不是日期" });
        Assert.Equal("", t3.Birthday);
        Assert.Throws<ArgumentException>(() => svc.AddOrUpdateTeacher(new Teacher { Name = "  " }));

        // 重载（新实例读同一个文件）
        var svc2 = new CommunityService(file);
        Assert.Equal(3, svc2.Teachers.Count);
        var li = svc2.Teachers.First(x => x.Id == t.Id);
        Assert.Equal("李华", li.Name);
        Assert.Equal("1985-03-06", li.Birthday);
        Assert.Equal("年级组长", li.Role);
        Assert.Equal("带过很多届", li.Bio);

        // 列表返回副本：外部修改不影响服务
        var copy = svc2.Teachers[0];
        copy.Name = "被外部改了";
        Assert.True(svc2.Teachers.All(x => x.Name != "被外部改了"));

        // 删除
        Assert.True(svc2.RemoveTeacher(t2.Id));
        Assert.False(svc2.RemoveTeacher(t2.Id), "重复删除返回 false");
        Assert.Equal(2, svc2.Teachers.Count);
        Assert.Equal(2, new CommunityService(file).Teachers.Count);

        // 损坏的 JSON 不崩溃，回退空白
        var badDir = dir.File("bad");
        Directory.CreateDirectory(badDir);
        File.WriteAllText(System.IO.Path.Combine(badDir, "community.json"), "{ not valid json", new UTF8Encoding(false));
        var recovered = new CommunityService(badDir);
        Assert.Equal(0, recovered.Teachers.Count);
    }

    // =========================================================================
    // 今日生日（学生 + 老师）
    // =========================================================================

    [ClassPilotTest(Name = "v1.16 今日生日合并学生+老师、即将到来的生日、2月29日")]
    public static void 今日生日_合并学生与老师()
    {
        using var dir = new TestDir();
        var roster = MakeRoster(
            new Student { Id = "202601", Name = "张三", Birthday = "09-01" },
            new Student { Id = "202602", Name = "李四", Birthday = "2008-09-02" },
            new Student { Id = "202603", Name = "王五" },
            new Student { Id = "202604", Name = "闰年同学", Birthday = "02-29" });
        var now = new DateTime(2026, 9, 1, 10, 0, 0);
        var svc = new CommunityService(dir.File("community.json"), () => new[] { roster }, () => roster.Id, () => now);
        svc.AddOrUpdateTeacher(new Teacher { Name = "李华", Subject = "语文", Role = "班主任", Birthday = "09-01" });
        svc.AddOrUpdateTeacher(new Teacher { Name = "王芳", Subject = "数学", Role = "老师", Birthday = "2008-09-02" });

        var today = svc.GetTodayBirthdayPeople();
        Assert.Equal(2, today.Count, "9 月 1 日应有学生张三 + 老师李华");
        Assert.Equal(2, svc.GetTodayBirthdayCount());
        Assert.Equal("张三", today[0].Name);
        Assert.False(today[0].IsTeacher);
        Assert.Equal("学生", today[0].Role);
        Assert.Equal("202601", today[0].StudentId);
        Assert.Equal(roster.Id, today[0].RosterId);
        Assert.Equal("202601", today[0].StudentKey);
        Assert.Equal("李华", today[1].Name);
        Assert.True(today[1].IsTeacher);
        Assert.Equal("班主任", today[1].Role);
        Assert.Equal("语文", today[1].Subject);

        var sep2 = svc.GetTodayBirthdayPeople(new DateOnly(2026, 9, 2));
        Assert.Equal(2, sep2.Count);
        Assert.Equal("李四", sep2[0].Name);
        Assert.Equal("王芳", sep2[1].Name);
        Assert.True(sep2[1].IsTeacher);

        Assert.Equal(0, svc.GetTodayBirthdayPeople(new DateOnly(2026, 9, 3)).Count, "没有生日的日期返回空");

        // 即将到来的生日（含今天）
        var upcoming = svc.GetUpcomingBirthdays(new DateOnly(2026, 8, 30), 2);
        Assert.Equal(2, upcoming.Count);
        Assert.Equal(2, upcoming[0].DaysUntil);
        Assert.Equal("张三", upcoming[0].Name);
        Assert.Equal("李华", upcoming[1].Name);
        Assert.True(upcoming[1].IsTeacher);

        // 2 月 29 日：平年 2 月 28 日提醒
        var leap = svc.GetTodayBirthdayPeople(new DateOnly(2027, 2, 28));
        Assert.Equal(1, leap.Count);
        Assert.Equal("闰年同学", leap[0].Name);

        // 没有花名册提供者时只返回老师
        var onlyTeachers = new CommunityService(dir.File("community2.json"), null, null, () => now);
        onlyTeachers.AddOrUpdateTeacher(new Teacher { Name = "李华", Birthday = "09-01" });
        Assert.Equal(1, onlyTeachers.GetTodayBirthdayPeople().Count);
    }

    // =========================================================================
    // 纪念日倒计时（跨年 / 仅一次 / 每年重复）
    // =========================================================================

    [ClassPilotTest(Name = "v1.16 班级纪念日 CRUD 与倒计时（今天/跨年/仅一次/2月29日）")]
    public static void 纪念日_倒计时跨年()
    {
        using var dir = new TestDir();
        var svc = new CommunityService(dir.File("community.json"), null, null, () => new DateTime(2026, 12, 20, 9, 0, 0));

        var newYear = svc.AddOrUpdateAnniversary(new Anniversary { Name = "新年愿望日", Date = "1月5日", Recurring = true, Icon = "🎆" });
        Assert.Equal("01-05", newYear.Date, "每年重复只存月-日");
        var xmas = svc.AddOrUpdateAnniversary(new Anniversary { Name = "班级联欢", Date = "2026-12-25", Recurring = true });
        Assert.Equal("12-25", xmas.Date, "每年重复时年份被去掉");
        var today = svc.AddOrUpdateAnniversary(new Anniversary { Name = "建班纪念日", Date = "12-20", Recurring = true });
        var onceFuture = svc.AddOrUpdateAnniversary(new Anniversary { Name = "校运会", Date = "2026-12-21", Recurring = false, Note = "仅一次" });
        var oncePast = svc.AddOrUpdateAnniversary(new Anniversary { Name = "已过去的开放日", Date = "2026-12-19", Recurring = false });
        var leap = svc.AddOrUpdateAnniversary(new Anniversary { Name = "闰年纪念", Date = "02-29", Recurring = true });
        Assert.Equal("2026-12-21", onceFuture.Date);
        Assert.Equal(6, new CommunityService(dir.File("community.json")).Anniversaries.Count);

        var from = new DateOnly(2026, 12, 20);
        var upcoming = svc.GetUpcomingAnniversaries(from, 20);
        // 今天(0) 建班纪念日 → 12-21 校运会(1) → 12-25 班级联欢(5) → 2027-01-05 新年愿望日(16)；已过去的仅一次不返回
        Assert.Equal(4, upcoming.Count, "应含今天、跨年的每年重复，不含已过去的仅一次");
        Assert.Equal("建班纪念日", upcoming[0].Name);
        Assert.Equal(0, upcoming[0].DaysUntil);
        Assert.True(upcoming[0].IsToday);
        Assert.Equal("校运会", upcoming[1].Name);
        Assert.Equal(1, upcoming[1].DaysUntil);
        Assert.Equal("班级联欢", upcoming[2].Name);
        Assert.Equal(5, upcoming[2].DaysUntil);
        Assert.Equal("新年愿望日", upcoming[3].Name);
        Assert.Equal(16, upcoming[3].DaysUntil);
        Assert.Equal(new DateOnly(2027, 1, 5), upcoming[3].Date, "跨年应取明年");
        Assert.Equal("🎆", upcoming[3].Icon);
        Assert.True(upcoming.All(u => u.Name != "已过去的开放日"));

        // 天数限制：只看 5 天内
        var shortList = svc.GetUpcomingAnniversaries(from, 5);
        Assert.Equal(3, shortList.Count);
        // days=0：仅当天
        var onlyToday = svc.GetUpcomingAnniversaries(from, 0);
        Assert.Equal(1, onlyToday.Count);
        Assert.Equal("建班纪念日", onlyToday[0].Name);
        // 负数天数：空
        Assert.Equal(0, svc.GetUpcomingAnniversaries(from, -1).Count);
        // 跨年后的视角：2027-01-01 看新年愿望日还有 4 天
        var afterNewYear = svc.GetUpcomingAnniversaries(new DateOnly(2027, 1, 1), 10);
        Assert.True(afterNewYear.Any(u => u.Name == "新年愿望日" && u.DaysUntil == 4));
        // 2 月 29 日每年重复 → 平年 2027-02-28
        var feb = svc.GetUpcomingAnniversaries(new DateOnly(2027, 2, 20), 10);
        Assert.True(feb.Any(u => u.Name == "闰年纪念" && u.DaysUntil == 8 && u.Date == new DateOnly(2027, 2, 28)));
        // 最近纪念日
        var nearest = svc.GetNearestAnniversary(from);
        Assert.NotNull(nearest);
        Assert.Equal("建班纪念日", nearest!.Name);

        // 更新（改名/改日期/改重复）
        xmas.Name = "元旦联欢";
        xmas.Date = "01-01";
        svc.AddOrUpdateAnniversary(xmas);
        Assert.Equal(6, svc.Anniversaries.Count, "更新不应新增");
        Assert.True(svc.GetUpcomingAnniversaries(from, 20).Any(u => u.Name == "元旦联欢" && u.DaysUntil == 12));
        Assert.Equal("01-01", svc.Anniversaries.First(a => a.Id == xmas.Id).Date);

        // 非法名称/日期
        Assert.Throws<ArgumentException>(() => svc.AddOrUpdateAnniversary(new Anniversary { Name = "", Date = "01-01" }));
        Assert.Throws<ArgumentException>(() => svc.AddOrUpdateAnniversary(new Anniversary { Name = "坏日期", Date = "不是日期" }));
        Assert.Throws<ArgumentException>(() => svc.AddOrUpdateAnniversary(new Anniversary { Name = "坏日期", Date = "02-30" }));

        // 删除 + 持久化
        Assert.True(svc.RemoveAnniversary(oncePast.Id));
        Assert.False(svc.RemoveAnniversary(oncePast.Id));
        Assert.Equal(5, svc.Anniversaries.Count);
        Assert.Equal(5, new CommunityService(dir.File("community.json")).Anniversaries.Count);
    }

    // =========================================================================
    // 午间时段设置 Normalize
    // =========================================================================

    [ClassPilotTest(Name = "v1.16 午间时段默认值/解析/AppSettings.Normalize 非法回退默认")]
    public static void 午间时段_设置Normalize()
    {
        var s = new AppSettings();
        Assert.Equal("12:05", s.LunchStartTime);
        Assert.Equal("12:50", s.LunchEndTime);
        Assert.True(s.BirthdayCelebrationEnabled, "生日庆祝默认开启");
        Assert.True(s.BirthdayCelebrationSoundEnabled, "轻柔提示音默认开启（可关）");

        // 合法值：保留并规范化为两位小时
        s.LunchStartTime = "8:00";
        s.LunchEndTime = "12:30";
        s.Normalize();
        Assert.Equal("08:00", s.LunchStartTime);
        Assert.Equal("12:30", s.LunchEndTime);
        s.LunchStartTime = "11：40";
        s.LunchEndTime = " 12:50 ";
        s.Normalize();
        Assert.Equal("11:40", s.LunchStartTime);
        Assert.Equal("12:50", s.LunchEndTime);

        // 非法格式各自回退默认
        s.LunchStartTime = "abc";
        s.LunchEndTime = "12:45";
        s.Normalize();
        Assert.Equal("12:05", s.LunchStartTime);
        Assert.Equal("12:45", s.LunchEndTime);
        s.LunchStartTime = "25:00";
        s.LunchEndTime = "12:60";
        s.Normalize();
        Assert.Equal("12:05", s.LunchStartTime);
        Assert.Equal("12:50", s.LunchEndTime);

        // 结束不晚于开始：整对回退默认
        s.LunchStartTime = "12:50";
        s.LunchEndTime = "12:50";
        s.Normalize();
        Assert.Equal("12:05", s.LunchStartTime);
        Assert.Equal("12:50", s.LunchEndTime);
        s.LunchStartTime = "13:10";
        s.LunchEndTime = "12:00";
        s.Normalize();
        Assert.Equal("12:05", s.LunchStartTime);
        Assert.Equal("12:50", s.LunchEndTime);
        s.LunchStartTime = null!;
        s.LunchEndTime = null!;
        s.Normalize();
        Assert.Equal("12:05", s.LunchStartTime);
        Assert.Equal("12:50", s.LunchEndTime);

        // LunchTime.TryParseRange
        Assert.True(LunchTime.TryParseRange("12:05", "12:50", out var st, out var en));
        Assert.Equal(new TimeSpan(12, 5, 0), st);
        Assert.Equal(new TimeSpan(12, 50, 0), en);
        Assert.False(LunchTime.TryParseRange("12:50", "12:05", out _, out _));
        Assert.False(LunchTime.TryParseRange("12:05", "12:05", out _, out _));
        Assert.False(LunchTime.TryParseRange("24:00", "24:30", out _, out _));
        Assert.Equal("12:05", LunchTime.NormalizeOne("bad", LunchTime.DefaultStart));
    }

    // =========================================================================
    // 午间生日庆祝调度（随机区间 / 15–30 秒 / 一天一次 / 无非生日不触发 / 过点立即 / 过午不补）
    // =========================================================================

    private static readonly TimeSpan LunchStart = new(12, 5, 0);
    private static readonly TimeSpan LunchEnd = new(12, 50, 0);

    [ClassPilotTest(Name = "v1.16 午间庆祝：随机触发区间 [开始+40%, 结束−展示时长]、展示时长 15–30 秒")]
    public static void 午间庆祝_随机区间与时长()
    {
        // 展示时长：rng=0 → 15；rng→1 → 30；始终在 15..30
        Assert.Equal(15, BirthdayCelebrationEngine.PickDurationSeconds(() => 0.0));
        Assert.Equal(30, BirthdayCelebrationEngine.PickDurationSeconds(() => 0.9999999));
        foreach (var r in new[] { 0.0, 0.1, 0.25, 0.5, 0.75, 0.99, 0.9999999 })
        {
            var d = BirthdayCelebrationEngine.PickDurationSeconds(() => r);
            Assert.True(d >= 15 && d <= 30, $"展示时长应在 15–30 秒：{d}");
        }

        // 触发区间：午间开始 + 45 分钟×0.4 = 12:23:00；最晚 = 结束 − 展示时长
        foreach (var duration in new[] { 15, 20, 27, 30 })
        {
            var (earliest, latest) = BirthdayCelebrationEngine.TriggerWindow(LunchStart, LunchEnd, duration);
            Assert.Equal(new TimeSpan(12, 23, 0), earliest, "最早随机点 = 午间开始 + 时段长度×0.4");
            Assert.Equal(LunchEnd - TimeSpan.FromSeconds(duration), latest, "最晚随机点保证完整展示不越过午间结束");
            foreach (var r in new[] { 0.0, 0.0001, 0.2, 0.5, 0.8, 0.9999, 0.999999999, 2.0, -1.0 })
            {
                var t = BirthdayCelebrationEngine.PickTrigger(LunchStart, LunchEnd, TimeSpan.FromSeconds(duration), () => r);
                Assert.True(t >= earliest && t <= latest, $"rng={r} duration={duration} 触发时刻 {t} 应落在 [{earliest}, {latest}]");
                Assert.True(t >= LunchStart && t < LunchEnd);
            }
        }
        // rng=0 → earliest；rng 接近 1 → 接近 latest
        Assert.Equal(new TimeSpan(12, 23, 0), BirthdayCelebrationEngine.PickTrigger(LunchStart, LunchEnd, TimeSpan.FromSeconds(20), () => 0));
        var nearLatest = BirthdayCelebrationEngine.PickTrigger(LunchStart, LunchEnd, TimeSpan.FromSeconds(20), () => 0.999999999);
        Assert.Equal(LunchEnd - TimeSpan.FromSeconds(20), nearLatest, "rng 接近 1 时取到区间上界");

        // 均匀性粗检：1000 次采样落入 10 个等宽桶，每桶都应非空且偏差不过分
        var rng = new Random(20261226);
        var buckets = new int[10];
        var lo = new TimeSpan(12, 23, 0).TotalSeconds;
        var hi = (LunchEnd - TimeSpan.FromSeconds(20)).TotalSeconds;
        for (var i = 0; i < 1000; i++)
        {
            var t = BirthdayCelebrationEngine.PickTrigger(LunchStart, LunchEnd, TimeSpan.FromSeconds(20), rng.NextDouble);
            var idx = Math.Clamp((int)((t.TotalSeconds - lo) / (hi - lo) * 10), 0, 9);
            buckets[idx]++;
        }
        Assert.True(buckets.All(b => b > 40), "随机点应大致均匀覆盖整个区间：" + string.Join(",", buckets));
    }

    [ClassPilotTest(Name = "v1.16 午间庆祝：专属随机器生成的计划落在合法区间且一天只触发一次")]
    public static void 午间庆祝_一天一次()
    {
        var now = new DateTime(2026, 9, 1, 12, 0, 0); // 午间前
        var engine = new BirthdayCelebrationEngine(() => now, new Random(7).NextDouble);
        // 午间前：只生成计划，不展示
        var d0 = engine.Tick(LunchStart, LunchEnd, true, 2);
        Assert.False(d0.ShouldShow, "午间前不应展示");
        Assert.Equal("2026-09-01", engine.State.Date);
        Assert.False(engine.State.Celebrated);
        Assert.True(TimeSpan.TryParseExact(engine.State.TriggerAt, @"hh\:mm\:ss", CultureInfo.InvariantCulture, out var trigger));
        var (earliest, latest) = BirthdayCelebrationEngine.TriggerWindow(LunchStart, LunchEnd, engine.State.DurationSeconds);
        Assert.True(trigger >= earliest && trigger <= latest, $"随机触发时刻 {trigger} 应在 [{earliest}, {latest}]");
        Assert.True(engine.State.DurationSeconds >= 15 && engine.State.DurationSeconds <= 30);
        var planned = engine.State.TriggerAt;
        var plannedDuration = engine.State.DurationSeconds;

        // 触发前 1 秒：不展示，计划不变
        now = new DateTime(2026, 9, 1).Add(trigger - TimeSpan.FromSeconds(1));
        Assert.False(engine.Tick(LunchStart, LunchEnd, true, 2).ShouldShow);
        Assert.Equal(planned, engine.State.TriggerAt);

        // 到点：展示一次，时长 = 计划时长
        now = new DateTime(2026, 9, 1).Add(trigger);
        var due = engine.Tick(LunchStart, LunchEnd, true, 2);
        Assert.True(due.ShouldShow, "到随机点应立即展示");
        Assert.Equal(plannedDuration, due.DurationSeconds);
        Assert.Equal(2, due.BirthdayCount);
        Assert.True(engine.State.Celebrated);
        Assert.Equal(planned, engine.State.TriggerAt, "庆祝后不应再重排");

        // 同一天后续多次 Tick：不再展示
        for (var i = 0; i < 20; i++)
        {
            now = now.AddSeconds(30);
            Assert.False(engine.Tick(LunchStart, LunchEnd, true, 2).ShouldShow, "一天只能庆祝一次");
        }

        // 次日：重新随机计划，到点再庆祝一次
        now = new DateTime(2026, 9, 2, 12, 0, 0);
        Assert.False(engine.Tick(LunchStart, LunchEnd, true, 1).ShouldShow);
        Assert.Equal("2026-09-02", engine.State.Date);
        Assert.False(engine.State.Celebrated);
        TimeSpan.TryParseExact(engine.State.TriggerAt, @"hh\:mm\:ss", CultureInfo.InvariantCulture, out var trigger2);
        now = new DateTime(2026, 9, 2).Add(trigger2);
        var due2 = engine.Tick(LunchStart, LunchEnd, true, 1);
        Assert.True(due2.ShouldShow, "次日到点应再次庆祝");
        Assert.Equal(1, due2.BirthdayCount);
    }

    [ClassPilotTest(Name = "v1.16 午间庆祝：没有生日不触发；已过随机点但午间未结束立即庆祝；午间结束不补")]
    public static void 午间庆祝_边界()
    {
        // 1) 当天没有生日人员：任何时刻都不触发，也不产生计划
        var now = new DateTime(2026, 9, 1, 12, 30, 0);
        var none = new BirthdayCelebrationEngine(() => now, () => 0.5);
        Assert.False(none.Tick(LunchStart, LunchEnd, false, 0).ShouldShow);
        Assert.Equal("", none.State.Date);
        Assert.Equal("", none.State.TriggerAt);
        Assert.False(none.Tick(LunchStart, LunchEnd, true, 0).ShouldShow, "人数为 0 不触发");

        // 2) 当天随机点已过（12:30 计划），12:40 启动检查：立即庆祝
        var plan = new BirthdayCelebrationState { Date = "2026-09-01", TriggerAt = "12:30:00", DurationSeconds = 22 };
        now = new DateTime(2026, 9, 1, 12, 40, 0);
        var late = new BirthdayCelebrationEngine(() => now, () => 0.5, plan);
        var due = late.Tick(LunchStart, LunchEnd, true, 3);
        Assert.True(due.ShouldShow, "已过随机点但午间未结束且未庆祝，应立即庆祝");
        Assert.Equal(22, due.DurationSeconds);
        Assert.Equal(3, due.BirthdayCount);
        Assert.False(late.Tick(LunchStart, LunchEnd, true, 3).ShouldShow, "立即庆祝后当天不再触发");

        // 3) 已有“已庆祝”状态（重启后）：再次启动不再庆祝
        var celebrated = plan.Clone();
        celebrated.Celebrated = true;
        now = new DateTime(2026, 9, 1, 12, 35, 0);
        var restarted = new BirthdayCelebrationEngine(() => now, () => 0.5, celebrated);
        Assert.False(restarted.Tick(LunchStart, LunchEnd, true, 2).ShouldShow, "持久化的已庆祝状态应保证一天一次");

        // 4) 午间结束仍未触发：标记 Skipped，不补
        var uncelebrated = new BirthdayCelebrationState { Date = "2026-09-01", TriggerAt = "12:45:00", DurationSeconds = 20 };
        now = new DateTime(2026, 9, 1, 12, 51, 0);
        var expired = new BirthdayCelebrationEngine(() => now, () => 0.5, uncelebrated);
        Assert.False(expired.Tick(LunchStart, LunchEnd, true, 2).ShouldShow, "午间已结束不补庆祝");
        Assert.True(expired.State.Skipped);
        Assert.False(expired.State.Celebrated);
        // 后续再检查（12:55 / 甚至时间回拨到午间内）也不补
        now = new DateTime(2026, 9, 1, 12, 40, 0);
        Assert.False(expired.Tick(LunchStart, LunchEnd, true, 2).ShouldShow, "标记 Skipped 后当天不再补");
        Assert.False(expired.State.Celebrated);

        // 5) 不在午间时段：上午/午间前不展示；生成计划后等到点
        now = new DateTime(2026, 9, 1, 11, 30, 0);
        var morning = new BirthdayCelebrationEngine(() => now, () => 0.3);
        Assert.False(morning.Tick(LunchStart, LunchEnd, true, 1).ShouldShow);
        TimeSpan.TryParseExact(morning.State.TriggerAt, @"hh\:mm\:ss", CultureInfo.InvariantCulture, out var trig);
        now = new DateTime(2026, 9, 1).Add(trig - TimeSpan.FromSeconds(1));
        Assert.False(morning.Tick(LunchStart, LunchEnd, true, 1).ShouldShow);
        now = new DateTime(2026, 9, 1).Add(trig);
        Assert.True(morning.Tick(LunchStart, LunchEnd, true, 1).ShouldShow);

        // 6) 午间时段被改窄导致原随机点不合法：当天未庆祝时重排，且新计划仍在新区间内
        var narrowPlan = new BirthdayCelebrationState { Date = "2026-09-01", TriggerAt = "12:45:00", DurationSeconds = 20 };
        now = new DateTime(2026, 9, 1, 12, 10, 0);
        var narrowed = new BirthdayCelebrationEngine(() => now, () => 0.0, narrowPlan);
        var newStart = new TimeSpan(12, 8, 0);
        var newEnd = new TimeSpan(12, 30, 0);
        Assert.False(narrowed.Tick(newStart, newEnd, true, 1).ShouldShow);
        var (ne, nl) = BirthdayCelebrationEngine.TriggerWindow(newStart, newEnd, narrowed.State.DurationSeconds);
        TimeSpan.TryParseExact(narrowed.State.TriggerAt, @"hh\:mm\:ss", CultureInfo.InvariantCulture, out var newTrig);
        Assert.True(newTrig >= ne && newTrig <= nl, $"重排后的随机点 {newTrig} 应在新午间区间 [{ne}, {nl}]");
        Assert.False(narrowed.State.Celebrated);

        // 7) 持久化回调：生成计划/庆祝/跳过都会通知保存
        var saved = new List<BirthdayCelebrationState>();
        now = new DateTime(2026, 9, 1, 12, 0, 0);
        var persisted = new BirthdayCelebrationEngine(() => now, () => 0.5, null, s => saved.Add(s.Clone()));
        persisted.Tick(LunchStart, LunchEnd, true, 1);
        Assert.Equal(1, saved.Count);
        TimeSpan.TryParseExact(persisted.State.TriggerAt, @"hh\:mm\:ss", CultureInfo.InvariantCulture, out var pt);
        now = new DateTime(2026, 9, 1).Add(pt);
        persisted.Tick(LunchStart, LunchEnd, true, 1);
        Assert.Equal(2, saved.Count);
        Assert.True(saved[1].Celebrated);
        // 回放保存的状态 → 不会重复庆祝
        var replay = new BirthdayCelebrationEngine(() => now, () => 0.5, saved[1]);
        Assert.False(replay.Tick(LunchStart, LunchEnd, true, 1).ShouldShow);
    }

    // =========================================================================
    // 学期徽章与奖状导出
    // =========================================================================

    private static (Roster Roster, List<DutyCheckInItem> Duty, List<PickRecord> Picks) BuildAwardFixture()
    {
        var roster = MakeRoster(
            new Student { Id = "1", Name = "甲同学", Points = 5 },
            new Student { Id = "2", Name = "乙同学", Points = 12 },
            new Student { Id = "3", Name = "丙同学", Points = 0 },
            new Student { Id = "4", Name = "丁同学", Points = 25 });
        var duty = new List<DutyCheckInItem>
        {
            new() { Date = new DateOnly(2026, 9, 2), StudentIds = new List<string> { "1" } },
            new() { Date = new DateOnly(2026, 9, 9), StudentIds = new List<string> { "1" } },
            new() { Date = new DateOnly(2026, 9, 16), StudentIds = new List<string> { "4" } },
            new() { Date = new DateOnly(2026, 9, 23), StudentIds = new List<string> { "4" } },
            new() { Date = new DateOnly(2026, 9, 30), StudentIds = new List<string> { "4" } },
            new() { Date = new DateOnly(2026, 10, 7), StudentIds = new List<string> { "4" } },
            new() { Date = new DateOnly(2026, 10, 14), StudentIds = new List<string> { "4" } },
            new() { Date = new DateOnly(2026, 10, 21), StudentIds = new List<string> { "4" } }
        };
        var picks = new List<PickRecord>();
        void AddPicks(string key, int count)
        {
            for (var i = 0; i < count; i++)
                picks.Add(new PickRecord { RosterId = roster.Id, StudentKey = key, StudentId = key, StudentName = key, PickedAt = new DateTime(2026, 9, 1).AddDays(i) });
        }
        AddPicks("1", 1);
        AddPicks("2", 3);
        AddPicks("4", 5);
        picks.Add(new PickRecord { RosterId = "other-roster", StudentKey = "3", StudentId = "3", PickedAt = new DateTime(2026, 9, 1) });
        return (roster, duty, picks);
    }

    [ClassPilotTest(Name = "v1.16 学期徽章：值日/抽签/积分/成长等级/全面发展/保底，不排名且口径稳定")]
    public static void 学期徽章_计算()
    {
        var (roster, duty, picks) = BuildAwardFixture();
        var svc = new SemesterAwardService(() => new[] { roster }, () => duty, () => picks, () => new DateOnly(2027, 1, 15));

        // 甲：值日 2 次、抽签 1 次、积分 5 → 成长值 4+1+5=10 → Lv.3 闪耀星
        var a = svc.GetStudentAwards(roster.Id, "1")!;
        Assert.Equal("甲同学", a.StudentName);
        Assert.Equal(2, a.DutyCount);
        Assert.Equal(1, a.PickCount);
        Assert.Equal(5, a.Points);
        Assert.Equal(10, a.GrowthValue);
        Assert.Equal(3, a.GrowthLevel);
        Assert.Equal("闪耀星", a.GrowthLevelTitle);
        var idsA = a.Badges.Select(b => b.Id).ToList();
        Assert.True(idsA.Contains("duty_star"), "值日 ≥1 → 值日小达人");
        Assert.False(idsA.Contains("duty_helper"), "同一类别只取最高一档");
        Assert.True(idsA.Contains("pick_brave"));
        Assert.True(idsA.Contains("points_positive"));
        Assert.True(idsA.Contains("growth_shining"));
        Assert.True(idsA.Contains("all_round"));
        Assert.False(idsA.Contains("warm_peers"));
        Assert.Equal("🧹", a.Badges.First(b => b.Id == "duty_star").Icon);
        Assert.True(a.Badges.First(b => b.Id == "duty_star").Description.Contains("值日"));

        // 乙：抽签 3 次、积分 12、无值日 → 成长值 0+3+12=15 → Lv.4 璀璨星
        var b = svc.GetStudentAwards(roster.Id, "2")!;
        Assert.Equal(0, b.DutyCount);
        Assert.Equal(3, b.PickCount);
        Assert.Equal(12, b.Points);
        Assert.Equal(15, b.GrowthValue);
        Assert.Equal(4, b.GrowthLevel);
        Assert.Equal("璀璨星", b.GrowthLevelTitle);
        var idsB = b.Badges.Select(x => x.Id).ToList();
        Assert.True(idsB.Contains("pick_active"));
        Assert.True(idsB.Contains("points_expert"));
        Assert.True(idsB.Contains("growth_star"));
        Assert.False(idsB.Contains("all_round"), "没有值日就不算三项全面发展");
        Assert.False(idsB.Contains("pick_star"));

        // 丙：只有其他花名册的抽签记录（不计入）、无值日、0 分 → 保底“温暖同行星”
        var c = svc.GetStudentAwards(roster.Id, "3")!;
        Assert.Equal(0, c.DutyCount);
        Assert.Equal(0, c.PickCount);
        Assert.Equal(0, c.Points);
        Assert.Equal(1, c.GrowthLevel);
        Assert.Equal("新星", c.GrowthLevelTitle);
        Assert.Equal(1, c.Badges.Count);
        Assert.Equal("warm_peers", c.Badges[0].Id);
        Assert.Equal("温暖同行星", c.Badges[0].Title);

        // 丁：值日 6 次、抽签 5 次、积分 25 → 成长值 12+5+25=42 → Lv.5 星耀
        var d = svc.GetStudentAwards(roster.Id, "4")!;
        Assert.Equal(6, d.DutyCount);
        Assert.Equal(5, d.PickCount);
        Assert.Equal(42, d.GrowthValue);
        Assert.Equal(5, d.GrowthLevel);
        Assert.Equal("星耀", d.GrowthLevelTitle);
        var idsD = d.Badges.Select(x => x.Id).ToList();
        Assert.True(idsD.Contains("duty_master"));
        Assert.True(idsD.Contains("pick_star"));
        Assert.True(idsD.Contains("points_star"));
        Assert.True(idsD.Contains("growth_star"));
        Assert.True(idsD.Contains("all_round"));

        // GetStudentBadges 与档案一致；未知学生/花名册返回空
        Assert.Equal(d.Badges.Count, svc.GetStudentBadges(roster.Id, "4").Count);
        Assert.Equal("值日金牌管家", svc.GetStudentBadges(roster.Id, "4").First(x => x.Id == "duty_master").Title);
        Assert.Equal(0, svc.GetStudentBadges(roster.Id, "不存在").Count);
        Assert.Equal(0, svc.GetStudentBadges("不存在", "1").Count);
        Assert.Null(svc.GetStudentAwards("不存在", "1"));

        // 全部学生：不排名（保持花名册原始顺序）、每人至少一枚徽章、不出现分数/名次
        var all = svc.GetAllStudentAwards(roster.Id);
        Assert.Equal(4, all.Count);
        Assert.Equal("甲同学|乙同学|丙同学|丁同学", string.Join("|", all.Select(x => x.StudentName)));
        Assert.True(all.All(x => x.Badges.Count >= 1), "每位学生至少一枚正面徽章");
        Assert.True(all.All(x => !x.BadgeSummary.Contains("排名") && !x.BadgeSummary.Contains("第1名")));

        // 等级边界
        Assert.Equal((1, "新星"), SemesterAwardService.LevelFor(0));
        Assert.Equal((1, "新星"), SemesterAwardService.LevelFor(2));
        Assert.Equal((2, "启航星"), SemesterAwardService.LevelFor(3));
        Assert.Equal((2, "启航星"), SemesterAwardService.LevelFor(7));
        Assert.Equal((3, "闪耀星"), SemesterAwardService.LevelFor(8));
        Assert.Equal((4, "璀璨星"), SemesterAwardService.LevelFor(15));
        Assert.Equal((5, "星耀"), SemesterAwardService.LevelFor(25));
        // 负积分不扣徽章、不计入成长值
        var negative = SemesterAwardService.BuildBadges(0, 0, -8, 1);
        Assert.Equal(1, negative.Count);
        Assert.Equal("warm_peers", negative[0].Id);
        // 各类别阈值
        Assert.True(SemesterAwardService.BuildBadges(3, 0, 0, 1).Any(x => x.Id == "duty_helper"));
        Assert.True(SemesterAwardService.BuildBadges(0, 5, 0, 1).Any(x => x.Id == "pick_star"));
        Assert.True(SemesterAwardService.BuildBadges(0, 0, 10, 1).Any(x => x.Id == "points_expert"));
        Assert.True(SemesterAwardService.BuildBadges(0, 0, 1, 1).Any(x => x.Id == "all_round") == false);
        Assert.True(SemesterAwardService.BuildBadges(1, 1, 1, 1).Any(x => x.Id == "all_round"));
    }

    [ClassPilotTest(Name = "v1.16 学期奖状导出：自包含可打印 HTML、含姓名/徽章、HTML 转义、单个与全部导出")]
    public static void 奖状_导出HTML()
    {
        using var dir = new TestDir();
        var (roster, duty, picks) = BuildAwardFixture();
        var svc = new SemesterAwardService(() => new[] { roster }, () => duty, () => picks, () => new DateOnly(2027, 1, 15));

        // 单个导出
        var singlePath = dir.File("single.html");
        var returned = svc.ExportStudentHtml(roster.Id, "4", singlePath);
        Assert.Equal(System.IO.Path.GetFullPath(singlePath), returned);
        Assert.True(File.Exists(singlePath), "应写出奖状 HTML");
        var html = File.ReadAllText(singlePath, Encoding.UTF8);
        Assert.True(html.StartsWith("<!DOCTYPE html>"), "应是完整 HTML 文档");
        Assert.True(html.Contains("<meta charset=\"utf-8\">"));
        Assert.True(html.Contains("学期奖状"));
        Assert.True(html.Contains("丁同学"), "奖状应含学生姓名");
        Assert.True(html.Contains("高二(3)班"), "奖状应含花名册/班级名");
        Assert.True(html.Contains("值日金牌管家"));
        Assert.True(html.Contains("幸运之星"));
        Assert.True(html.Contains("积分之星"));
        Assert.True(html.Contains("成长璀璨星"));
        Assert.True(html.Contains("全面发展星"));
        Assert.True(html.Contains("值日打卡 6 次"), "应展示统计口径数据");
        Assert.True(html.Contains("2027年1月15日"), "应含导出日期");
        Assert.True(html.Contains("班主任签名"), "应留签名栏");
        Assert.True(html.Contains("@page") && html.Contains("A4 landscape"), "应含打印页面规则");
        Assert.True(html.Contains("print-color-adjust"), "应保留打印背景色");
        Assert.False(html.Contains("http://") || html.Contains("https://"), "不得依赖外部 CDN/资源");
        Assert.False(html.Contains("<script"), "奖状不需要脚本");
        Assert.False(html.Contains("src="), "不得引用外部资源");
        var certCount = System.Text.RegularExpressions.Regex.Matches(html, "class=\"cert\"").Count;
        Assert.Equal(1, certCount, "单个导出只含 1 张奖状");

        // 全部导出：一个文件，每个学生一张，样式只出现一次
        var allPath = dir.File("all.html");
        var allReturned = svc.ExportAllHtml(roster.Id, allPath);
        Assert.Equal(System.IO.Path.GetFullPath(allPath), allReturned);
        var allHtml = File.ReadAllText(allPath, Encoding.UTF8);
        foreach (var name in new[] { "甲同学", "乙同学", "丙同学", "丁同学" })
            Assert.True(allHtml.Contains(name), "全部奖状应含：" + name);
        Assert.Equal(4, System.Text.RegularExpressions.Regex.Matches(allHtml, "class=\"cert\"").Count, "4 名学生 4 张奖状");
        Assert.True(allHtml.Contains("温暖同行星"), "丙同学的保底徽章应出现在奖状里");
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(allHtml, "<style>").Count, "样式只内联一次");
        Assert.True(allHtml.Contains("page-break-after"), "多张奖状应分页打印");

        // 默认导出目录（不传路径）：写到 awards 默认目录
        var defaultPath = svc.ExportStudentHtml(roster.Id, "1");
        try
        {
            Assert.True(File.Exists(defaultPath), "默认路径应写出文件：" + defaultPath);
            Assert.True(defaultPath.StartsWith(SemesterAwardService.DefaultExportDirectory, StringComparison.OrdinalIgnoreCase),
                "默认导出应在 awards 目录：" + defaultPath);
            Assert.True(defaultPath.EndsWith(".html", StringComparison.OrdinalIgnoreCase));
            Assert.True(System.IO.Path.GetFileName(defaultPath).Contains("甲同学"));
        }
        finally
        {
            try { File.Delete(defaultPath); } catch { /* ignore */ }
        }

        // HTML 转义：姓名/班级名里的特殊字符不能原样注入
        var xss = new Roster
        {
            Id = "xss",
            Name = "一班 <b>&\"测试\"</b>",
            Students = new List<Student> { new() { Id = "1", Name = "李<四>&\"同学\"", Points = 1 } }
        };
        var xssSvc = new SemesterAwardService(() => new[] { xss }, () => Array.Empty<DutyCheckInItem>(), () => Array.Empty<PickRecord>(), () => new DateOnly(2027, 1, 15));
        var xssHtml = xssSvc.ExportAllHtml("xss", dir.File("xss.html"));
        var escaped = File.ReadAllText(xssHtml, Encoding.UTF8);
        Assert.True(escaped.Contains("李&lt;四&gt;&amp;&quot;同学&quot;"), "学生姓名应 HTML 转义");
        Assert.True(escaped.Contains("一班 &lt;b&gt;&amp;&quot;测试&quot;&lt;/b&gt;"), "班级名应 HTML 转义");
        Assert.False(escaped.Contains("<b>&\"测试\""), "不得出现未转义标签");

        // 找不到花名册/没有学生/找不到学生 → 明确异常
        Assert.Throws<InvalidOperationException>(() => svc.ExportAllHtml("不存在", dir.File("x.html")));
        Assert.Throws<InvalidOperationException>(() => svc.ExportStudentHtml(roster.Id, "不存在", dir.File("y.html")));
        var emptyRoster = new Roster { Id = "empty", Name = "空班" };
        var emptySvc = new SemesterAwardService(() => new[] { emptyRoster }, () => Array.Empty<DutyCheckInItem>(), () => Array.Empty<PickRecord>(), () => new DateOnly(2027, 1, 15));
        Assert.Throws<InvalidOperationException>(() => emptySvc.ExportAllHtml("empty", dir.File("z.html")));
        Assert.Equal(0, emptySvc.GetAllStudentAwards("empty").Count);
    }
}
