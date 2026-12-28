using System.Reflection;
using System.Text;
using System.Text.Json;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Boot;
using ClassPilot.Core.ClassSite;
using ClassPilot.Core.Community;
using ClassPilot.Core.Duty;
using ClassPilot.Core.Models;
using ClassPilot.Core.Remote;
using ClassPilot.Core.Rosters;
using ClassPilot.Core.Schedule;
using ClassPilot.Core.Seating;
using ClassPilot.Core.Settings;
using ClassPilot.Core.Timetable;
using ClassPilot.Core.WeekParityEngine;

namespace ClassPilot.Tests;

/// <summary>
/// v1.16.0 离线班级小站（学生端网页首页）回归测试。
/// 只测纯逻辑/存储/HTML 生成与文件行为：不弹窗口、不联网、不碰真实 %APPDATA%（全部用 D 盘临时目录里的注入路径）。
/// </summary>
public static class RegressionV116ClassSiteTests
{
    private static readonly DateTime Now = new(2026, 12, 26, 10, 20, 0); // 周六 10:20
    private static readonly DateOnly Today = DateOnly.FromDateTime(Now);

    // =========================================================================
    // 1) 首页 HTML：班名 / 人数 / 完整课表 / 全部名单 / 今日与昨日作业 / 换课计划
    // =========================================================================
    [ClassPilotTest]
    public static void 班级小站_首页包含班名人数完整课表全部名单作业与换课计划()
    {
        using var fx = Fixture.Create(Now);
        var data = fx.Service.BuildDataForTest(Now);
        var html = fx.Service.BuildHtml(online: false, now: Now);
        // 可选：把样例页写到 D 盘临时目录供人工/截图验证（仅当设置环境变量 CLASSPILOT_SITESAMPLE_DIR 时）
        DumpSample("index-offline.html", fx.Service.BuildHtml(online: false, onlineUrl: "http://192.168.1.50:17890/site", now: Now));
        DumpSample("index-online.html", fx.Service.BuildHtml(online: true, now: Now));

        // 班名 / 人数 / 学科
        Assert.True(html.Contains("高二(3)班"), "首页应包含激活花名册班名");
        Assert.True(html.Contains("全班 4 人"), "首页应包含全班人数（有效学生 4 人）");
        Assert.True(html.Contains("理科"), "首页应包含学科");
        Assert.Equal(4, data.StudentCount);

        // 完整课表：7 天列 + 节次 + 多门课程
        foreach (var name in new[] { "周一", "周二", "周三", "周四", "周五", "周六", "周日" })
            Assert.True(html.Contains(name), $"完整课表应包含 {name} 列");
        foreach (var course in new[] { "语文", "数学", "英语", "物理", "化学", "生物", "自习" })
            Assert.True(html.Contains(course), $"完整课表应包含课程“{course}”");
        Assert.Equal(4, data.Periods.Count);

        // 所有学生与老师姓名
        foreach (var name in new[] { "张三", "李四", "王五", "赵六" })
            Assert.True(html.Contains(name), $"首页应包含学生姓名 {name}");
        foreach (var name in new[] { "陈老师", "刘老师" })
            Assert.True(html.Contains(name), $"首页应包含老师姓名 {name}");
        Assert.True(html.Contains("#/student/01") || html.Contains("#/student/"), "学生卡片应链接到个人主页 hash 路由");
        Assert.True(html.Contains("#/teacher/T1"), "老师卡片应链接到老师个人主页");

        // 今日作业 / 昨日作业
        Assert.True(html.Contains("今日作业") && html.Contains("昨日作业"), "首页应包含今日作业与昨日作业两栏");
        Assert.True(html.Contains("背诵《劝学》"), "今日作业内容应展示");
        Assert.True(html.Contains("订正试卷错题"), "今日作业应包含多科");
        Assert.True(html.Contains("听写单词 Unit 5"), "昨日作业内容应展示");
        Assert.True(html.Contains("今日作业") && html.Contains("12月26日 周六"), "今日作业日期应为 12月26日 周六");
        Assert.True(data.Homework.Yesterday.DateText.Contains("12月25日"), "昨日作业日期应为 12月25日");

        // 换课计划：调课 + 取消 + 临时时间表
        Assert.True(html.Contains("换课计划"), "首页应包含换课计划板块");
        Assert.True(html.Contains("调课"), "应标注今天的临时换课");
        Assert.True(html.Contains("取消"), "应标注今天的取消节次");
        Assert.True(html.Contains("临时时间表"), "应展示今日临时时间表");
        var todayGroup = data.Overrides.FirstOrDefault(g => g.IsToday);
        Assert.NotNull(todayGroup, "应有今天的调课分组");
        Assert.True(todayGroup!.Items.Any(i => i.Kind == "replaced" && i.Text == "英语"), "第 2 节应显示换课为英语");
        Assert.True(todayGroup.Items.Any(i => i.Kind == "cancelled"), "第 3 节应显示取消");
        Assert.True(todayGroup.Items.Any(i => i.Kind == "temp-time" && i.Detail.Contains("08:10")), "应展示临时时间表 08:10 开始");
        // 今日列 cell：换课 / 取消 标注
        var todayCol = data.Days.First(d => d.IsToday);
        Assert.Equal("replaced", todayCol.Cells[1].NoteKind);
        Assert.Equal("英语", todayCol.Cells[1].Course);
        Assert.Equal("语文", todayCol.Cells[1].Original, "周六第 2 节原课程应为语文（被临时换为英语）");
        Assert.Equal("cancelled", todayCol.Cells[2].NoteKind);
        Assert.True(data.Periods[0].TimeChanged && data.Periods[0].TodayTimeText.StartsWith("08:10"), "第 1 节应显示今日临时时间");

        // 值日 / 生日 / 徽章 / 倒计时 / 纪念日等丰富内容
        Assert.True(html.Contains("第一组"), "值日板块应展示今日轮值组");
        Assert.True(html.Contains("擦黑板"), "值日板块应展示岗位");
        Assert.True(html.Contains("班级生日墙"), "有生日数据时应展示生日墙");
        Assert.True(html.Contains("🎉 今天是 TA 的生日"), "今天过生日的同学应有生日横幅");
        Assert.True(html.Contains("李四") && data.TodayBirthdays.Any(b => b.Name == "李四" && b.Role == "学生"), "李四（12-26）应在今日生日里");
        Assert.False(data.TodayBirthdays.Any(b => b.Name == "刘老师"), "刘老师（06-01）不是今天生日，不应出现在今日生日里");
        Assert.True(data.BirthdayWall.Any(b => b.Name == "刘老师" && b.Role == "老师" && b.TargetKind == "teacher"), "刘老师应出现在班级生日墙并可跳转到老师主页");
        Assert.True(html.Contains("学期荣誉墙"), "应有学期荣誉墙（徽章）");
        Assert.True(html.Contains("重要日子倒计时"), "应展示考试倒计时");
        Assert.True(data.Countdowns.Any(c => c.Name == "期末考试" && c.DaysLeft == 10), "倒计时天数应为 10");
    }

    // =========================================================================
    // 2) 离线自包含：无任何外链 / CDN / 外部字体 / 脚本 / 图片；在线地址不写入协议
    // =========================================================================
    [ClassPilotTest]
    public static void 班级小站_HTML完全自包含且没有任何外部链接()
    {
        using var fx = Fixture.Create(Now);
        var offline = fx.Service.BuildHtml(online: false, onlineUrl: "http://192.168.1.50:17890/site", now: Now);
        var online = fx.Service.BuildHtml(online: true, now: Now);

        foreach (var html in new[] { offline, online })
        {
            Assert.False(html.Contains("http://", StringComparison.OrdinalIgnoreCase), "HTML 中不允许出现 http:// 外链");
            Assert.False(html.Contains("https://", StringComparison.OrdinalIgnoreCase), "HTML 中不允许出现 https:// 外链");
            Assert.False(html.Contains("src=", StringComparison.OrdinalIgnoreCase), "HTML 中不允许出现 src= 外部资源引用");
            Assert.False(html.Contains("<link", StringComparison.OrdinalIgnoreCase), "HTML 中不允许出现 <link>");
            Assert.False(html.Contains("<img", StringComparison.OrdinalIgnoreCase), "HTML 中不允许出现 <img>");
            Assert.False(html.Contains("<iframe", StringComparison.OrdinalIgnoreCase), "HTML 中不允许出现 <iframe>");
            Assert.False(html.Contains("@import", StringComparison.OrdinalIgnoreCase), "CSS 中不允许 @import");
            Assert.False(html.Contains("url("), "CSS/JS 中不允许 url( 外部引用");
            Assert.False(html.Contains("cdn.", StringComparison.OrdinalIgnoreCase), "不允许引用 CDN");
            Assert.True(html.Contains("<style>") && html.Contains("<script>"), "CSS 与 JS 应内联在单文件里");
            Assert.True(html.Contains("id=\"site-data\" type=\"application/json\""), "数据应内联为 JSON");
            Assert.False(html.Contains("<form"), "小站不含任何表单提交（只读展示 + 传旨走 JSON 接口）");
        }

        // 离线文件的 data-online=false；在线为 true
        Assert.True(offline.Contains("<html lang=\"zh-CN\" data-online=\"false\">"), "离线版应标记 data-online=false");
        Assert.True(online.Contains("<html lang=\"zh-CN\" data-online=\"true\">"), "在线版应标记 data-online=true");
        Assert.False(offline.Contains("192.168.1.50:17890/site/"), "内嵌在线地址末尾不应有斜杠");
        Assert.True(offline.Contains("192.168.1.50:17890/site"), "离线文件可内嵌已去掉协议的在线地址提示");
        Assert.True(offline.Contains("离线浏览不能传旨"), "离线版应包含离线不能传旨的说明");
        // 页面脚本：file:// 判离线、http(s) 判在线
        Assert.True(offline.Contains("var IS_ONLINE = (location.protocol === 'http:' || location.protocol === 'https:')"), "JS 应依据 location.protocol 区分离线/在线");
        Assert.True(offline.Contains("api/site/decree"), "JS 应调用相对路径 api/site/decree");
    }

    // =========================================================================
    // 3) 个人页数据：学生（生日 / 值日 / 座位同桌 / 徽章 / 成长）与老师（学科 / 简介 / 任教课程）
    // =========================================================================
    [ClassPilotTest]
    public static void 班级小站_个人页数据_学生生日值日座位徽章与老师任教课程()
    {
        using var fx = Fixture.Create(Now);
        var data = fx.Service.BuildDataForTest(Now);
        var zs = data.Students.First(s => s.Name == "张三");
        var ls = data.Students.First(s => s.Name == "李四");
        var ww = data.Students.First(s => s.Name == "王五");

        // 生日：张三 12-28 → 2 天后；李四 12-26 → 今天；王五未录入
        Assert.True(zs.HasBirthday, "张三应识别出生日");
        Assert.Equal("12月28日", zs.BirthdayText);
        Assert.Equal(2, zs.DaysToBirthday);
        Assert.True(zs.BirthdayCountdownText.Contains("还有 2 天"), "生日倒计时应为 2 天");
        Assert.True(zs.Zodiac.Length > 0, "生日应带星座趣味信息");
        Assert.True(ls.HasBirthday && ls.DaysToBirthday == 0, "李四今天生日");
        Assert.False(ww.HasBirthday, "未录入生日的学生 HasBirthday=false，不应编造");
        var zl = data.Students.First(s => s.Name == "赵六");
        Assert.True(zl.HasBirthday && zl.BirthdayText == "5月20日", "带年份的生日应解析为月日");
        Assert.Equal("金牛座", zl.Zodiac);

        // 值日：今天第一组 → 张三 擦黑板、李四 扫地
        Assert.True(zs.DutyToday.Contains("擦黑板"), "张三今天应负责擦黑板");
        Assert.True(ls.DutyToday.Contains("扫地"), "李四今天应负责扫地");
        Assert.Equal(0, ww.DutyToday.Count);
        Assert.Equal("第一组", zs.DutyGroupName);
        Assert.Equal(1, zs.DutyCheckInCount);
        Assert.Equal("12月24日", zs.LastDutyText);
        AssertContains("擦黑板", string.Join("|", zs.DutyWeek), "值日模式应列出本周（未来 7 天）安排");

        // 座位 / 同桌 / 前后桌
        Assert.NotNull(zs.Seat, "张三应有座位信息");
        Assert.Equal(1, zs.Seat!.DeskMates.Count);
        Assert.Equal("李四", zs.Seat.DeskMates[0].Name);
        Assert.Equal(0, zs.Seat.Front.Count);
        Assert.Equal(1, zs.Seat.Back.Count);
        Assert.Equal("王五", zs.Seat.Back[0].Name);
        Assert.True(zs.Seat.Label.Contains("第 1 排") && zs.Seat.Label.Contains("第 1 列"), "座位标签应含排/列");

        // 成长 / 徽章（SemesterAwardService 正面口径）
        Assert.True(zs.GrowthLevel >= 1 && zs.GrowthLevelTitle.Length > 0, "应有成长等级与称号");
        Assert.True(zs.Badges.Count >= 1, "张三有积分与值日打卡记录，应至少获得 1 枚徽章");
        Assert.True(zs.Badges.Any(b => b.Title.Length > 0 && b.Description.Length > 0), "徽章应带标题与说明");
        Assert.True(data.BadgeWall.Count >= 1 && data.BadgeWall.Any(b => b.Holders.Any(h => h.Name == "张三")), "荣誉墙应包含张三的徽章");

        // 老师：学科 / 职务 / 简介 / 生日 / 任教课程匹配
        var chen = data.Teachers.First(t => t.Name == "陈老师");
        Assert.Equal("数学", chen.Subject);
        Assert.Equal("班主任", chen.Role);
        Assert.True(chen.Bio.Contains("带班十年"), "老师简介应完整保留");
        Assert.True(chen.HasBirthday && chen.BirthdayText == "5月20日", "老师生日应解析");
        Assert.True(chen.Courses.Contains("数学"), "陈老师（数学）应匹配到课表课程“数学”");
        Assert.True(chen.WeeklyPeriods >= 4, "每周课时应按课表统计（周一至周五数学共 4 节）");
        Assert.False(chen.Courses.Contains("语文"), "陈老师不应匹配到语文");
        var liu = data.Teachers.First(t => t.Name == "刘老师");
        Assert.True(liu.Courses.Contains("语文"), "刘老师（语文）应匹配到课表课程“语文”");

        // 个人主页 HTML 由 JS 用同一份内嵌数据渲染：确认数据里字段齐全（学生/老师 hash 可解析）
        var html = fx.Service.BuildHtml(online: false, now: Now);
        Assert.True(html.Contains("data-person-act=\"decree\"") || html.Contains("data-person-act"), "个人主页脚本应提供传旨入口");
        Assert.True(html.Contains("sendDecree") || html.Contains("submitDecree"), "应存在传旨提交逻辑");
        Assert.True(html.Contains("renderStudentPage") && html.Contains("renderTeacherPage"), "应存在学生/老师个人主页渲染函数");
    }

    // =========================================================================
    // 4) 单双周：课表同时标注两周课程，本周单/双周决定主课程
    // =========================================================================
    [ClassPilotTest]
    public static void 班级小站_单双周课程分别显示并标注()
    {
        using var fx = Fixture.Create(Now, parity: true);
        var data = fx.Service.BuildDataForTest(Now);
        Assert.Equal("单周", data.WeekParityText); // 2026-12-21 那周为锚点第 1 周（单周）
        var monday = data.Days.First(d => d.Dow == 1);
        var cell = monday.Cells[0]; // 周一第 1 节：通用=语文，单周=英语，双周=物理
        Assert.Equal("英语", cell.Course);
        Assert.Equal("物理", cell.Alt);
        Assert.Equal("单周", cell.Label);
        Assert.Equal("双周", cell.AltLabel);
        var html = fx.Service.BuildHtml(now: Now);
        Assert.True(html.Contains("双周：物理"), "课表应把另一周课程以“双周：物理”形式标注");
        Assert.True(html.Contains("<small class=\"cell-tag\">单周</small>"), "本周主课程应带“单周”标签");
        Assert.True(html.Contains("本周为单周"), "课表标题应说明本周单双周");

        // 单双周关闭时：只按通用条目，无 Alt
        using var fx2 = Fixture.Create(Now, parity: false);
        var c2 = fx2.Service.BuildDataForTest(Now).Days.First(d => d.Dow == 1).Cells[0];
        Assert.Equal("语文", c2.Course);
        Assert.Equal("", c2.Alt);
    }

    // =========================================================================
    // 5) 今日实时课程（含临时时间表/换课/取消）与 Initial 状态
    // =========================================================================
    [ClassPilotTest]
    public static void 班级小站_今日课程按临时调整与单双周解析并可实时计算()
    {
        using var fx = Fixture.Create(Now);
        var data = fx.Service.BuildDataForTest(Now);
        // 今日（周六）临时时间表：p1 08:10-08:50 数学、p2 09:00-09:40 英语（换课）、p3 取消、p4 10:00-10:40 自习
        Assert.Equal(3, data.Today.Count);
        Assert.True(data.Today.Select(o => o.PeriodIndex).SequenceEqual(new[] { 1, 2, 4 }), "今日节次应为 1、2、4（第 3 节取消）");
        Assert.Equal("数学", data.Today[0].Course);
        Assert.Equal("08:10", data.Today[0].Start);
        Assert.Equal(490.0, data.Today[0].StartMinutes, "StartMinutes 应为 490（08:10）");
        Assert.Equal("英语", data.Today[1].Course);
        Assert.Equal("自习", data.Today[2].Course);
        // 10:20 时正在上第 4 节自习 → 服务端渲染的初始实时状态应为“正在上课 / 自习 / 距下课”
        var html = fx.Service.BuildHtml(now: Now);
        Assert.True(html.Contains("id=\"liveLabel\">正在上课"), "10:20 应渲染为正在上课");
        Assert.True(html.Contains("id=\"liveCourse\">自习"), "正在上的课应为自习（第 4 节临时时段）");
        Assert.True(html.Contains("距下课"), "应显示距下课倒计时");
        Assert.True(html.Contains("id=\"liveCount\">20:00<"), "10:40 下课 − 10:20 = 20:00");
        // 18:00 → 放学
        var evening = fx.Service.BuildHtml(now: Now.Date.AddHours(18));
        Assert.True(evening.Contains("id=\"liveLabel\">已放学"), "18:00 应渲染为已放学");
    }

    // =========================================================================
    // 6) HomeworkStore：按日期读写、今天/昨天、持久化、清洗、删除
    // =========================================================================
    [ClassPilotTest]
    public static void 班级小站_作业存储支持按日期读写与今天昨天选择()
    {
        var dir = NewTempDir("hw");
        try
        {
            var path = Path.Combine(dir, "class-site-homework.json");
            var store = new HomeworkStore(path);
            Assert.Equal(0, store.Get(Today).Count);
            Assert.Equal("暂无作业", BuildHomeworkDayText(store, Today));
            Assert.Equal(Today.AddDays(-1), HomeworkStore.Yesterday(Now), "昨日应为今天减一天");

            var n = store.Set(Today, new[]
            {
                new SiteHomeworkEntry { Subject = " 语文 ", Content = " 背诵《劝学》 " },
                new SiteHomeworkEntry { Subject = "", Content = "整理错题本" },
                new SiteHomeworkEntry { Subject = "数学", Content = "   " }, // 无内容且科目规则：保留科目行？→ 规整为“数学/空”仍保留一条
                new SiteHomeworkEntry { Subject = "", Content = "" }        // 空行丢弃
            });
            Assert.Equal(3, n, "空行应丢弃；空科目有内容 → 记为“作业”；仅有科目的条目保留");
            store.Set(Today.AddDays(-1), new[] { new SiteHomeworkEntry { Subject = "英语", Content = "听写单词" } });

            Assert.Equal(3, store.Get(Today).Count);
            Assert.Equal("语文", store.Get(Today)[0].Subject);
            Assert.Equal("背诵《劝学》", store.Get(Today)[0].Content);
            Assert.Equal("作业", store.Get(Today)[1].Subject);
            Assert.Equal("听写单词", store.ForYesterday(Now).Single().Content);
            Assert.Equal(3, store.ForToday(Now).Count);
            Assert.Equal(2, store.Dates.Count);

            // 重新打开（读盘持久化）
            var reopened = new HomeworkStore(path);
            Assert.Equal(3, reopened.Get(Today).Count);
            Assert.Equal("听写单词", reopened.Get(Today.AddDays(-1)).Single().Content);

            // 再次写入相同内容不应视为变化（不触发 Changed）；写入不同内容触发
            var changed = 0;
            reopened.Changed += (_, _) => changed++;
            reopened.Set(Today, reopened.Get(Today).Select(e => new SiteHomeworkEntry { Subject = e.Subject, Content = e.Content }));
            Assert.Equal(0, changed, "内容未变化不应触发 Changed");
            reopened.Set(Today, new[] { new SiteHomeworkEntry { Subject = "物理", Content = "完成实验报告" } });
            Assert.Equal(1, changed);

            // 清空 = 删除当天
            Assert.Equal(0, reopened.Set(Today, Array.Empty<SiteHomeworkEntry>()));
            Assert.Equal(0, reopened.Get(Today).Count);
            Assert.Equal(1, reopened.Dates.Count);
            Assert.True(reopened.Remove(Today.AddDays(-1)));
            Assert.False(reopened.Remove(Today.AddDays(-1)));
            Assert.Equal(0, reopened.Dates.Count);

            // 数据在首页“今日作业 / 昨日作业”中的映射
            using var fx = Fixture.Create(Now);
            var hw = fx.Service.BuildDataForTest(Now).Homework;
            Assert.Equal("今日作业", hw.Today.Label);
            Assert.Equal("昨日作业", hw.Yesterday.Label);
            Assert.Equal("2026-12-26", hw.Today.Date);
            Assert.Equal("2026-12-25", hw.Yesterday.Date);
            Assert.True(hw.Today.Entries.Any(e => e.Subject == "数学"), "今日作业应含数学");
            Assert.True(hw.Yesterday.Entries.Any(e => e.Subject == "英语"), "昨日作业应含英语");
        }
        finally { TryDeleteDir(dir); }
    }

    private static string BuildHomeworkDayText(HomeworkStore store, DateOnly date)
        => store.Get(date).Count == 0 ? "暂无作业" : "有作业";

    // =========================================================================
    // 7) 传旨请求：JSON 解析、发送人、多收件人、格式化、边界
    // =========================================================================
    [ClassPilotTest]
    public static void 班级小站_传旨请求解析发送人与多收件人并生成带收件人的消息正文()
    {
        var json = Encoding.UTF8.GetBytes("{\"sender\":\" 张三 \",\"recipients\":[\"李四\",\"王五\",\"李四\",\"  \"],\"text\":\"明天加油！\\r\\n看好你们\",\"clientId\":\"site-abc123\"}");
        var d = ClassSiteDecree.TryParseJson(json, out var error);
        Assert.NotNull(d, "合法传旨 JSON 应解析成功：" + error);
        Assert.Equal("张三", d!.Sender);
        Assert.True(d.Recipients.SequenceEqual(new[] { "李四", "王五" }), "收件人应去重去空并保持顺序：李四、王五");
        Assert.Equal("明天加油！\n看好你们", d.Text, "换行应规整为 \\n");
        Assert.Equal("classsite:site-abc123", d.SenderId);
        Assert.Equal("致：李四、王五", d.RecipientLine);
        Assert.Equal("致：李四、王五\n明天加油！\n看好你们", d.FormattedText);

        // 单字符串收件人（用顿号/逗号分隔）也能解析；缺 clientId → classsite:anonymous
        var d2 = ClassSiteDecree.TryParseJson(Encoding.UTF8.GetBytes("{\"sender\":\"陈老师\",\"recipients\":\"李四、王五，赵六\",\"text\":\"收到请回复\"}"), out _);
        Assert.NotNull(d2);
        Assert.True(d2!.Recipients.SequenceEqual(new[] { "李四", "王五", "赵六" }), "单字符串收件人应按顿号/逗号拆分：李四、王五、赵六");
        Assert.Equal("classsite:anonymous", d2.SenderId);

        // 非法 clientId 只保留字母数字（清洗后不足 6 位视为无效）→ anonymous
        var d3 = ClassSiteDecree.TryParseJson(Encoding.UTF8.GetBytes("{\"sender\":\"老师\",\"recipients\":[\"李四\"],\"text\":\"好\",\"clientId\":\"a b\"}"), out _);
        Assert.NotNull(d3);
        Assert.Equal("classsite:anonymous", d3!.SenderId);
        var d3b = ClassSiteDecree.TryParseJson(Encoding.UTF8.GetBytes("{\"sender\":\"老师\",\"recipients\":[\"李四\"],\"text\":\"好\",\"clientId\":\"<script>alert(1)</script>\"}"), out _);
        Assert.NotNull(d3b);
        Assert.False(d3b!.SenderId.Contains('<') || d3b.SenderId.Contains('>'), "clientId 中的尖括号必须被清洗掉");

        // v1.16 安全加固：HTTP 层用 requireSender:false 解析，再由服务端会话 DisplayName 写入发送人；
        // 请求体里自填的 sender 一律被忽略（不能冒充老师）。
        var noSender = ClassSiteDecree.TryParseJson(Encoding.UTF8.GetBytes("{\"recipients\":[\"李四\",\"王五\"],\"text\":\"老师您辛苦了\"}"), out var es, requireSender: false);
        Assert.NotNull(noSender, "requireSender:false 时请求体可不带 sender（发送人取登录会话）：" + es);
        Assert.Equal("", noSender!.Sender);
        var bySession = noSender.WithSender(" 王老师 ");
        Assert.NotNull(bySession);
        Assert.Equal("王老师", bySession!.Sender, "发送人必须来自服务端会话显示名");
        Assert.Equal("致：李四、王五\n老师您辛苦了", bySession.FormattedText);
        Assert.Null(noSender.WithSender("   "), "会话显示名为空时不能生成传旨");
        var spoof = ClassSiteDecree.TryParseJson(Encoding.UTF8.GetBytes("{\"sender\":\"冒充的班主任\",\"recipients\":[\"李四\"],\"text\":\"交作业\"}"), out _, requireSender: false);
        Assert.NotNull(spoof);
        var authoritative = spoof!.WithSender("学生 · 小明");
        Assert.NotNull(authoritative);
        Assert.Equal("学生 · 小明", authoritative!.Sender, "客户端自填的 sender 必须被会话身份覆盖");
        Assert.False(authoritative.FormattedText.Contains("冒充的班主任"), "冒充的发送人不能进入消息正文");
        Assert.Equal(ClassSiteDecree.MaxSenderLength, noSender.WithSender(new string('名', 30))!.Sender.Length, "会话显示名同样按 20 字截断");

        // 错误分支
        Assert.Null(ClassSiteDecree.TryParseJson(Array.Empty<byte>(), out var e0)); Assert.True(e0.Length > 0);
        Assert.Null(ClassSiteDecree.TryParseJson(Encoding.UTF8.GetBytes("not json"), out var e1)); Assert.Equal("请求格式无效", e1);
        Assert.Null(ClassSiteDecree.TryParseJson(Encoding.UTF8.GetBytes("[]"), out _));
        Assert.Null(ClassSiteDecree.TryParseJson(Encoding.UTF8.GetBytes("{\"recipients\":[\"李四\"],\"text\":\"好\"}"), out var e2)); Assert.Equal("请填写发送人姓名", e2);
        Assert.Null(ClassSiteDecree.TryParseJson(Encoding.UTF8.GetBytes("{\"sender\":\"张三\",\"recipients\":[],\"text\":\"好\"}"), out var e3)); Assert.Equal("请至少选择一位收件人", e3);
        Assert.Null(ClassSiteDecree.TryParseJson(Encoding.UTF8.GetBytes("{\"sender\":\"张三\",\"recipients\":[\"李四\"],\"text\":\"   \"}"), out var e4)); Assert.Equal("传旨内容不能为空", e4);
        var longText = new string('字', ClassSiteDecree.MaxTextLength + 1);
        Assert.Null(ClassSiteDecree.Create("张三", new[] { "李四" }, longText, "", out var e5)); Assert.True(e5.Contains("不能超过 500 字"), "超长文本应拒绝");
        var tooLongSender = new string('名', ClassSiteDecree.MaxSenderLength + 1);
        // 发送人按上限截断到 20 字（仍是有效发送人，不整条拒绝）
        var truncated = ClassSiteDecree.Create(tooLongSender, new[] { "李四" }, "好", "", out _);
        Assert.NotNull(truncated);
        Assert.Equal(ClassSiteDecree.MaxSenderLength, truncated!.Sender.Length);

        // 控制字符清洗
        var clean = ClassSiteDecree.Create("张\u0001三", new[] { "李\u0007四" }, "你\u0002好", "", out _);
        Assert.NotNull(clean);
        Assert.Equal("张三", clean!.Sender);
        Assert.Equal("李四", clean.Recipients[0]);
        Assert.Equal("你好", clean.Text);

        // 收发件人数量上限
        var many = Enumerable.Range(0, ClassSiteDecree.MaxRecipients + 1).Select(i => "同学" + i).ToList();
        Assert.Null(ClassSiteDecree.Create("张三", many, "好", "", out var e7)); Assert.True(e7.Contains("最多"), "超过收件人上限应拒绝");

        // 请求体过大
        var huge = Encoding.UTF8.GetBytes("{\"sender\":\"张三\",\"recipients\":[\"李四\"],\"text\":\"" + new string('a', ClassSiteDecree.MaxBodyBytes) + "\"}");
        Assert.Null(ClassSiteDecree.TryParseJson(huge, out _));
    }

    // =========================================================================
    // 8) 路由、方法与 Source 契约
    // =========================================================================
    [ClassPilotTest]
    public static void 班级小站_路由常量与共享文件增补存在且旧调用兼容()
    {
        Assert.Equal("/site", ClassSiteService.SiteRoute);
        Assert.Equal("/api/site/decree", ClassSiteService.DecreeRoute);

        // ClassSiteService 公共契约（dev-bigscreen / Settings 使用）
        var svcType = typeof(ClassSiteService);
        foreach (var name in new[] { "OpenSite", "GetSiteFilePath", "GetSiteUrl", "Regenerate", "BuildHtml", "SetOutputDirectory", "Dispose" })
            Assert.NotNull(svcType.GetMethod(name, BindingFlags.Public | BindingFlags.Instance), $"ClassSiteService 缺少公共方法 {name}");
        Assert.Equal(typeof(string), svcType.GetMethod("OpenSite")!.ReturnType, "OpenSite() 应返回 string（文件路径）");
        Assert.Equal(typeof(string), svcType.GetMethod("GetSiteUrl")!.ReturnType, "GetSiteUrl() 应返回 string（未运行返回空串）");
        Assert.NotNull(typeof(ClassSiteService).GetConstructor(new[] { typeof(ClassPilot.Core.Boot.AppServices) }), "应有 AppServices 生产构造函数");

        // RemoteControlService：站点开关 / 登录 / 限流相关成员
        var rcType = typeof(RemoteControlService);
        Assert.NotNull(rcType.GetProperty("SiteHtmlProvider", BindingFlags.Public | BindingFlags.Instance), "RemoteControlService 应有 SiteHtmlProvider 属性");
        Assert.NotNull(rcType.GetProperty("SiteOnlineEnabledProvider", BindingFlags.Public | BindingFlags.Instance), "应有 SiteOnlineEnabledProvider（在线小站开关，默认关闭）");
        Assert.NotNull(rcType.GetProperty("SiteDecreeEnabledProvider", BindingFlags.Public | BindingFlags.Instance), "应有 SiteDecreeEnabledProvider（小站传旨开关，默认关闭）");
        Assert.NotNull(rcType.GetMethod("HandleSiteHtmlAsync", BindingFlags.NonPublic | BindingFlags.Instance), "应存在 HandleSiteHtmlAsync");
        Assert.NotNull(rcType.GetMethod("HandleSiteDecreeAsync", BindingFlags.NonPublic | BindingFlags.Instance), "应存在 HandleSiteDecreeAsync");
        Assert.NotNull(rcType.GetField("_siteDecreeLimiter", BindingFlags.NonPublic | BindingFlags.Instance), "应有每 IP 传旨限流器 _siteDecreeLimiter");
        Assert.NotNull(rcType.GetField("_siteDecreeSessionLimiter", BindingFlags.NonPublic | BindingFlags.Instance), "应有每会话传旨限额器 _siteDecreeSessionLimiter");

        // AppServices：审核通过/忽略 公共方法；ClassSiteService 开关属性；Store 开关写入方法
        Assert.NotNull(typeof(ClassPilot.Core.Boot.AppServices).GetMethod("ApprovePendingDecree", BindingFlags.Public | BindingFlags.Instance), "AppServices 应有 ApprovePendingDecree(long)");
        Assert.NotNull(typeof(ClassPilot.Core.Boot.AppServices).GetMethod("IgnorePendingDecree", BindingFlags.Public | BindingFlags.Instance), "AppServices 应有 IgnorePendingDecree(long)");
        Assert.NotNull(typeof(ClassSiteService).GetProperty("OnlineSiteEnabled", BindingFlags.Public | BindingFlags.Instance), "ClassSiteService 应有 OnlineSiteEnabled");
        Assert.NotNull(typeof(ClassSiteService).GetProperty("SiteDecreeEnabled", BindingFlags.Public | BindingFlags.Instance), "ClassSiteService 应有 SiteDecreeEnabled");
        Assert.NotNull(typeof(ClassSiteSettingsStore).GetMethod("SetOnlineSiteEnabled"), "Store 应有 SetOnlineSiteEnabled");
        Assert.NotNull(typeof(ClassSiteSettingsStore).GetMethod("SetSiteDecreeEnabled"), "Store 应有 SetSiteDecreeEnabled");
        var defaults = new ClassSiteSettings();
        Assert.False(defaults.OnlineSiteEnabled, "OnlineSiteEnabled 默认必须关闭");
        Assert.False(defaults.SiteDecreeEnabled, "SiteDecreeEnabled 默认必须关闭");

        // RemoteMessage：Recipients 只定义一次；审核字段存在；AddIncoming 旧参数位置不变、新参数在末尾且可选
        var msgProps = typeof(RemoteMessage).GetProperties(BindingFlags.Public | BindingFlags.Instance);
        Assert.Equal(1, msgProps.Count(p => p.Name == "Recipients"), "Recipients 只能定义一次");
        Assert.NotNull(msgProps.FirstOrDefault(p => p.Name == "PendingReview"), "RemoteMessage 应有 PendingReview");
        Assert.NotNull(msgProps.FirstOrDefault(p => p.Name == "Ignored"), "RemoteMessage 应有 Ignored");
        Assert.NotNull(msgProps.FirstOrDefault(p => p.Name == "Source"), "RemoteMessage 应有 Source");
        var parameters = typeof(RemoteMessageStore).GetMethod("AddIncoming")!.GetParameters();
        Assert.Equal("recipients", parameters[^3].Name, "AddIncoming 原 recipients 参数位置不变");
        Assert.True(parameters[^3].IsOptional, "recipients 必须是可选参数（旧调用兼容）");
        Assert.True(parameters[^4].IsOptional && parameters[^4].Name == "senderId", "原有 senderId 参数位置与默认值不变");
        Assert.Equal("pendingReview", parameters[^2].Name); Assert.True(parameters[^2].IsOptional && parameters[^2].DefaultValue is false, "pendingReview 可选且默认 false");
        Assert.Equal("source", parameters[^1].Name); Assert.True(parameters[^1].IsOptional, "source 可选");

        // SettingsWindow：班级小站分区构造方法 + 导航
        Assert.NotNull(typeof(ClassPilot.Views.SettingsWindow).GetMethod("BuildClassSiteSection", BindingFlags.NonPublic | BindingFlags.Instance), "SettingsWindow 应有 BuildClassSiteSection");

        // 源码契约（防并行合并丢失）
        var rcSource = File.ReadAllText(FindSourceFile("Core", "Remote", "RemoteControlService.cs")!);
        AssertContains("path == \"/site\"", rcSource);
        AssertContains("path == \"/api/site/decree\"", rcSource);
        AssertContains("SiteHtmlProvider", rcSource);
        // GET /site：未开启在线小站 → 403
        AssertContains("if (!IsSiteOnlineEnabled())", rcSource);
        AssertContains("ClassSiteDecree.OnlineDisabledMessage", rcSource);
        AssertContains("SiteOnlineEnabledProvider?.Invoke() == true", rcSource);
        // POST /api/site/decree：开关 403 → 登录 401 → 只读 403 → 每会话限额 → 发送人取会话 → 待审核
        AssertContains("ClassSiteDecree.DecreeDisabledMessage", rcSource);
        AssertContains("var session = FindSession(request.Token);", rcSource);
        AssertContains("ClassSiteDecree.LoginRequiredMessage", rcSource);
        AssertContains("if (!RemoteRoles.CanControl(session.Role))", rcSource);
        AssertContains("ClassSiteDecree.ReadOnlyRoleMessage", rcSource);
        AssertContains("_siteDecreeSessionLimiter.TryAcquire(session.Token, DateTime.Now, out var sessionLimitError)", rcSource);
        AssertContains("ClassSiteDecree.TryParseJson(request.Body, out var error, requireSender: false)", rcSource);
        AssertContains("var decree = parsed.WithSender(session.DisplayName);", rcSource);
        AssertContains("ClassSiteDecreeLimiter.TryCheckPending(Messages.CountPendingReview(), out var pendingError)", rcSource);
        AssertContains("pendingReview: true, source: RemoteMessageStore.SourceClassSite", rcSource);
        Assert.False(rcSource.Contains("Messages.AddIncoming(decree.FormattedText, decree.Sender, senderId: decree.SenderId, recipients: decree.Recipients);", StringComparison.Ordinal), "不能再用不带 pendingReview 的旧 AddIncoming 调用（否则会直通全屏）");
        Assert.True(rcSource.IndexOf("var session = FindSession(request.Token);", StringComparison.Ordinal) < rcSource.IndexOf("pendingReview: true, source: RemoteMessageStore.SourceClassSite", StringComparison.Ordinal), "登录校验必须先于写入消息");
        Assert.True(rcSource.Contains("HandleSiteHtmlAsync") && rcSource.Contains("HandleSiteDecreeAsync"), "处理方法应在源码中");
        // 其他人的路由片段必须保留（整合时不丢失）
        AssertContains("path == \"/api/duty/photo\"", rcSource);
        AssertContains("HandleDutyPhotoAsync", rcSource);
        AssertContains("senderName", rcSource);
        var appSource = File.ReadAllText(FindSourceFile("Core", "Boot", "AppServices.cs")!);
        AssertContains("RemoteControl.SiteHtmlProvider = () => ClassSite.BuildHtml(online: true)", appSource);
        AssertContains("RemoteControl.SiteOnlineEnabledProvider = () => ClassSite.Store.Current.OnlineSiteEnabled", appSource);
        AssertContains("RemoteControl.SiteDecreeEnabledProvider = () => ClassSite.Store.Current.SiteDecreeEnabled", appSource);
        AssertContains("if (!RemoteMessageStore.ShouldRaiseDecreeAlert(m)) return;", appSource);
        AssertContains("ClassSite.Dispose()", appSource);
        AssertContains("public bool ApprovePendingDecree(long messageId)", appSource);
        AssertContains("public bool IgnorePendingDecree(long messageId)", appSource);
        var settingsXaml = File.ReadAllText(FindSourceFile("Views", "SettingsWindow.xaml")!);
        AssertContains("Tag=\"classsite\"", settingsXaml);
        var settingsCs = File.ReadAllText(FindSourceFile("Views", "SettingsWindow.xaml.cs")!);
        AssertContains("\"classsite\" => BuildClassSiteSection()", settingsCs);
        var settingsSite = File.ReadAllText(FindSourceFile("Views", "SettingsWindow.ClassSite.cs")!);
        AssertContains("开启在线班级小站", settingsSite);
        AssertContains("允许小站传旨（需登录 + 老师审核）", settingsSite);
        AssertContains("SetOnlineSiteEnabled(v)", settingsSite);
        AssertContains("SetSiteDecreeEnabled(v)", settingsSite);
        var rmsSource = File.ReadAllText(FindSourceFile("Core", "Remote", "RemoteMessageStore.cs")!);
        Assert.Equal(1, CountOccurrences(rmsSource, "public List<string> Recipients { get; set; }"), "RemoteMessageStore 源码中 Recipients 属性只能出现一次");
        AssertContains("public static bool ShouldRaiseDecreeAlert(RemoteMessage? message)", rmsSource);
        AssertContains("public RemoteMessage? ApprovePendingReview(long id)", rmsSource);
        AssertContains("public bool IgnorePendingReview(long id)", rmsSource);
        var rmwXaml = File.ReadAllText(FindSourceFile("Views", "RemoteMessagesWindow.xaml")!);
        AssertContains("x:Name=\"PendingReviewBar\"", rmwXaml);
        AssertContains("通过并全屏传旨", rmwXaml);
        AssertContains("OnApprovePendingClick", rmwXaml);
        AssertContains("OnIgnorePendingClick", rmwXaml);
        var rmwCs = File.ReadAllText(FindSourceFile("Views", "RemoteMessagesWindow.xaml.cs")!);
        AssertContains("小站传旨 · 待审核", rmwCs);
        AssertContains("小站传旨 · 已忽略", rmwCs);
        AssertContains("小站传旨 · 已通过", rmwCs);
        AssertContains("UpdatePendingReviewBar();", rmwCs);
        AssertContains("OnApprovePendingClick", rmwCs);
        AssertContains("OnIgnorePendingClick", rmwCs);
    }

    // =========================================================================
    // 9) 空数据 / 缺老师 / 缺生日 / 缺值日 / 缺徽章：生成不崩且有友好空态
    // =========================================================================
    [ClassPilotTest]
    public static void 班级小站_空数据缺老师缺生日缺值日时生成不崩()
    {
        var dir = NewTempDir("empty");
        try
        {
            var settings = new FakeSettings();
            var rosters = new RosterService(settings, Path.Combine(dir, "rosters.json"), () => Now);
            var timetable = new TimetableService(Path.Combine(dir, "timetable.json"), Path.Combine(dir, "overrides.json"));
            // 清空默认示例课表 → 空课表
            timetable.SetTimetable(new WeekTimetable());
            var parity = new WeekParityService(settings, () => Now);
            var schedule = new ScheduleService(timetable, settings, parity);
            var ctx = new ClassSiteContext
            {
                Settings = settings, Rosters = rosters, Timetable = timetable, Schedule = schedule, WeekParity = parity,
                Duty = null, Picker = null, Community = null, Awards = null, Now = () => Now
            };
            var hw = new HomeworkStore(Path.Combine(dir, "class-site-homework.json"));
            var store = new ClassSiteSettingsStore(Path.Combine(dir, "class-site-settings.json"), Path.Combine(dir, "out"));
            using var svc = new ClassSiteService(ctx, hw, store, enableAutoRefresh: false);

            var html = svc.BuildHtml(online: false, now: Now);
            Assert.True(html.Contains("我们的班级"), "没有花名册时班名应回退为“我们的班级”");
            Assert.True(html.Contains("全班 0 人"), "没有学生时人数应为 0");
            Assert.True(html.Contains("尚未导入课表"), "没有课表时应显示友好空态");
            Assert.True(html.Contains("暂无调课"), "没有调课时应显示“暂无调课”");
            Assert.True(html.Contains("暂无作业"), "没有作业时应显示“暂无作业”");
            Assert.True(html.Contains("值日安排尚未配置"), "没有值日配置时应显示友好空态");
            Assert.True(html.Contains("还没有花名册"), "没有学生时应显示花名册空态");
            Assert.True(html.Contains("还没有录入老师信息"), "没有老师时应显示老师空态");
            Assert.False(html.Contains("班级生日墙"), "没有任何生日时不显示生日墙（不编造）");
            Assert.False(html.Contains("学期荣誉墙"), "没有任何徽章时不显示荣誉墙");
            var data = svc.BuildDataForTest(Now);
            Assert.Equal(0, data.StudentCount);
            Assert.Equal(0, data.Students.Count);
            Assert.Equal(0, data.Teachers.Count);
            Assert.Equal(0, data.Today.Count);
            Assert.True(data.TodayEmptyNote.Length > 0, "无课时应有说明文案");

            // 只有学生没有生日 / 没有老师 / 没有值日（Duty 存在但未配置）
            var rs = new RosterService(settings, Path.Combine(dir, "rosters2.json"), () => Now);
            var r = rs.Add(new Roster { Id = "r2", Name = "初一(1)班", Students = { new Student { Id = "1", Name = "小明" } } });
            rs.SetActive(r.Id);
            var duty = new DutyService(settings, rs, Path.Combine(dir, "duty.json"), () => Now);
            var ctx2 = new ClassSiteContext { Settings = settings, Rosters = rs, Timetable = timetable, Schedule = new ScheduleService(timetable, settings, new WeekParityService(settings, () => Now)), Duty = duty, Now = () => Now };
            using var svc2 = new ClassSiteService(ctx2, new HomeworkStore(Path.Combine(dir, "hw2.json")), new ClassSiteSettingsStore(Path.Combine(dir, "s2.json"), Path.Combine(dir, "out2")), enableAutoRefresh: false);
            var d2 = svc2.BuildDataForTest(Now);
            Assert.Equal(1, d2.StudentCount);
            Assert.False(d2.Students[0].HasBirthday, "没录生日不能编造生日");
            Assert.Equal(0, d2.Students[0].Badges.Count, "没有 Awards 服务时徽章为空");
            Assert.Equal(0, d2.Teachers.Count);
            Assert.False(d2.Duty.Available, "未配置值日时 Available=false");
            var html2 = svc2.BuildHtml(now: Now);
            Assert.True(html2.Contains("小明") && html2.Contains("值日安排尚未配置"), "半空数据也应正常生成");
        }
        finally { TryDeleteDir(dir); }
    }

    // =========================================================================
    // 10) 离线文件生成 / 原子写入 / 输出目录设置 / 在线地址 / 自动刷新
    // =========================================================================
    [ClassPilotTest]
    public static void 班级小站_离线文件生成输出目录与自动刷新()
    {
        using var fx = Fixture.Create(Now, enableAutoRefresh: true);
        // 未运行在线服务时 GetSiteUrl() 返回空串（永不为 null）
        Assert.Equal("", fx.Service.GetSiteUrl());
        Assert.Equal(Path.Combine(fx.Dir, "site-out", "index.html"), fx.Service.GetSiteFilePath());
        Assert.False(File.Exists(fx.Service.GetSiteFilePath()), "未生成前文件不存在");

        var path = fx.Service.Regenerate(Now);
        Assert.True(File.Exists(path), "Regenerate 应写出 index.html");
        Assert.Equal(fx.Service.GetSiteFilePath(), path);
        var first = File.ReadAllText(path, Encoding.UTF8);
        Assert.True(first.StartsWith("<!DOCTYPE html>"), "输出应为完整 HTML 文档");
        Assert.True(first.Contains("高二(3)班"), "离线文件应含班名");
        Assert.False(File.Exists(path + ".tmp"), "原子写入后不应残留 .tmp");
        Assert.NotNull(fx.Store.Current.LastGeneratedAt, "应记录上次生成时间");

        // 再次生成 → 保留上一版 .bak
        fx.Service.Regenerate(Now);
        Assert.True(File.Exists(path + ".bak"), "再次生成应保留上一版 index.html.bak");

        // 数据变化→自动刷新（防抖 1.2s）：把今天第 4 节（周六）改成“班会”
        fx.Timetable.SetCourse(DayOfWeek.Saturday, 4, "班会");
        var autoRefreshed = WaitUntil(() => SafeRead(path).Contains("班会"), 8000);
        Assert.True(autoRefreshed, "课表变化后离线网页应自动重新生成并包含新课程“班会”");

        // 输出目录：相对路径 / 根目录应被拒绝
        Assert.Throws<ArgumentException>(() => fx.Store.SetOutputDirectory("relative\\site"));
        Assert.Throws<ArgumentException>(() => fx.Store.SetOutputDirectory(@"D:\"));
        Assert.Throws<ArgumentException>(() => fx.Store.SetOutputDirectory("D:\\bad<dir>"));
        var custom = Path.Combine(fx.Dir, "custom-out", "nested");
        fx.Service.SetOutputDirectory(custom);
        Assert.Equal(Path.Combine(custom, "index.html"), fx.Service.GetSiteFilePath());
        Assert.True(File.Exists(Path.Combine(custom, "index.html")), "已有离线文件时改输出目录应立即在新目录重新生成");
        // 设置独立持久化在 class-site-settings.json（不写 settings.json）
        var reloaded = new ClassSiteSettingsStore(fx.Store.SettingsPath, fx.Store.DefaultOutputDirectory);
        Assert.Equal(custom, reloaded.EffectiveOutputDirectory, "输出目录应持久化在 class-site-settings.json");
        Assert.True(File.Exists(fx.Store.SettingsPath));
        Assert.False(File.Exists(Path.Combine(fx.Dir, "settings.json")), "小站设置不应写入主 settings.json");
        // 恢复默认目录
        var def = fx.Store.SetOutputDirectory(null);
        Assert.Equal(fx.Store.DefaultOutputDirectory, def);
        Assert.Equal("", fx.Store.Current.OutputDirectory);

        // 在线地址：受“开启在线班级小站”开关（默认关闭）控制——关闭时 GetSiteUrl() 为空、离线页不内嵌地址
        var store2 = new ClassSiteSettingsStore(Path.Combine(fx.Dir, "s2.json"), Path.Combine(fx.Dir, "out2"));
        using var svc2 = new ClassSiteService(fx.Context, new HomeworkStore(Path.Combine(fx.Dir, "hw-x.json")), store2, () => "http://192.168.1.50:17890/site", enableAutoRefresh: false);
        Assert.False(store2.Current.OnlineSiteEnabled, "在线小站默认关闭");
        Assert.Equal("", svc2.GetSiteUrl(), "在线小站开关关闭时 GetSiteUrl() 必须返回空串（即使 HTTP 服务在运行）");
        var offHtml = svc2.BuildHtml(online: false, now: Now);
        Assert.False(offHtml.Contains("192.168.1.50:17890/site"), "在线小站关闭时离线页不应内嵌在线地址");
        Assert.True(offHtml.Contains("离线浏览不能传旨"), "在线小站关闭不影响离线文件的只读提示");
        store2.SetOnlineSiteEnabled(true);
        Assert.True(svc2.OnlineSiteEnabled);
        Assert.Equal("http://192.168.1.50:17890/site", svc2.GetSiteUrl());
        var html = svc2.BuildHtml(online: false, now: Now);
        Assert.True(html.Contains("192.168.1.50:17890/site"), "离线文件应内嵌主端在线地址（去掉协议）");
        Assert.False(html.Contains("http://", StringComparison.OrdinalIgnoreCase), "内嵌在线地址后仍不得出现 http:// 外链");
        store2.SetOnlineSiteEnabled(false);
        Assert.Equal("", svc2.GetSiteUrl(), "关闭在线小站后 GetSiteUrl() 立即恢复为空串");
        // 离线文件生成/打开不受在线开关影响
        Assert.True(File.Exists(svc2.Regenerate(Now)), "在线开关关闭时离线 index.html 仍可正常生成");
    }

    // =========================================================================
    // 11) 生日倒计时（含闰年 2 月 29 日）
    // =========================================================================
    [ClassPilotTest]
    public static void 班级小站_生日倒计时处理今天明天跨年与闰年()
    {
        Assert.Equal(0, ClassSiteDataBuilder.DaysUntilBirthday(12, 26, new DateOnly(2026, 12, 26), out var y0)); Assert.Equal(2026, y0);
        Assert.Equal(1, ClassSiteDataBuilder.DaysUntilBirthday(12, 27, new DateOnly(2026, 12, 26), out _));
        Assert.Equal(6, ClassSiteDataBuilder.DaysUntilBirthday(1, 1, new DateOnly(2026, 12, 26), out var y1)); Assert.Equal(2027, y1);
        Assert.Equal(364, ClassSiteDataBuilder.DaysUntilBirthday(12, 25, new DateOnly(2026, 12, 26), out var y2)); Assert.Equal(2027, y2);
        // 2 月 29 日：平年按 2 月 28 日庆祝，闰年当天
        Assert.Equal(64, ClassSiteDataBuilder.DaysUntilBirthday(2, 29, new DateOnly(2026, 12, 26), out var y3)); Assert.Equal(2027, y3);
        Assert.Equal(1, ClassSiteDataBuilder.DaysUntilBirthday(2, 29, new DateOnly(2028, 2, 28), out var y4)); Assert.Equal(2028, y4);
        Assert.Equal(0, ClassSiteDataBuilder.DaysUntilBirthday(2, 29, new DateOnly(2028, 2, 29), out _));
    }

    // =========================================================================
    // 12) 离在线差异 & 传旨模板/禁用逻辑在脚本里（离线禁用 + 在线 POST）
    // =========================================================================
    [ClassPilotTest]
    public static void 班级小站_脚本包含离线禁用与在线传旨逻辑和生日祝福模板()
    {
        using var fx = Fixture.Create(Now);
        var html = fx.Service.BuildHtml(online: false, now: Now);
        var onlineHtml = fx.Service.BuildHtml(online: true, now: Now);
        // 未登录在线页禁用提交并提示先登录；发送人只读、以登录身份为准（不存在自填发送人的本地记忆）
        AssertContains("请先登录后传旨", onlineHtml);
        AssertContains("请先在手机遥控页输入配对码登录，再来小站发传旨", onlineHtml);
        AssertContains("btn.disabled = true; btn.textContent = '离线浏览不能传旨'", onlineHtml);
        AssertContains("senderInput.readOnly = true", onlineHtml);
        AssertContains("if (!sessionSender) { setHint('请先在手机遥控页输入配对码登录，再来小站发传旨。', 'err'); return; }", onlineHtml);
        Assert.False(onlineHtml.Contains("classpilot_site_sender", StringComparison.Ordinal), "不能再用访客自填的发送人记忆");
        Assert.False(onlineHtml.Contains("var payload = { sender: sender", StringComparison.Ordinal), "提交载荷不能带客户端自填的 sender");
        AssertContains("提交传旨（待老师审核）", onlineHtml);
        AssertContains("已提交，等待老师审核", onlineHtml);
        AssertContains("applyDecreeState", onlineHtml);
        AssertContains("var payload = { recipients: list.map(function (p) { return p.name; }), text: text, clientId: clientId };", onlineHtml);
        AssertContains("离线浏览不能传旨", html);
        AssertContains("method: 'POST', headers: { 'Content-Type': 'application/json', 'X-ClassPilot-Token': sessionToken }", onlineHtml);
        AssertContains("fetch(apiUrl('api/state'), { headers: { 'X-ClassPilot-Token': token } })", onlineHtml);
        AssertContains("var sessionToken = '';", onlineHtml);
        AssertContains("X-ClassPilot-Token", html);
        AssertContains("classpilot_remote_token", html);
        AssertContains("全选", html);
        AssertContains("recipientSearch", html);
        AssertContains("生日快乐！🎂", html);
        AssertContains("localStorage", html);
        AssertContains("请先在手机遥控页输入配对码登录，再来小站发传旨", html);
        // 内嵌 JSON 可被原样解析回来（数据与渲染一致）
        var start = html.IndexOf("<script id=\"site-data\" type=\"application/json\">", StringComparison.Ordinal);
        Assert.True(start > 0, "应存在 site-data JSON 脚本块");
        start = html.IndexOf('>', start) + 1;
        var end = html.IndexOf("</script>", start, StringComparison.Ordinal);
        var json = html.Substring(start, end - start);
        var data = JsonSerializer.Deserialize<ClassSiteData>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(data, "内嵌 JSON 应可反序列化回 ClassSiteData");
        Assert.Equal(4, data!.StudentCount);
        Assert.Equal(2, data.Teachers.Count);
        Assert.True(data.Students.Any(s => s.Name == "张三" && s.HasBirthday));
        Assert.True(data.Teachers.Any(t => t.Name == "陈老师" && t.Courses.Contains("数学")));
    }

    // =========================================================================
    // 13) v1.16 安全加固 H2：在线小站 / 小站传旨开关默认关闭 + 旧设置兼容 + 统一提示文案
    // =========================================================================
    [ClassPilotTest]
    public static void 班级小站_安全开关默认关闭且持久化_旧设置文件缺字段也关闭()
    {
        var dir = NewTempDir("switches");
        try
        {
            var settingsPath = Path.Combine(dir, "class-site-settings.json");
            // 旧版本设置文件（没有 OnlineSiteEnabled / SiteDecreeEnabled 字段）→ 两个开关都必须是关闭
            File.WriteAllText(settingsPath, "{\"version\":1,\"outputDirectory\":\"\",\"lastGeneratedAt\":null}");
            var store = new ClassSiteSettingsStore(settingsPath, Path.Combine(dir, "site-out"));
            Assert.False(store.Current.OnlineSiteEnabled, "旧设置文件缺字段时在线小站必须默认关闭");
            Assert.False(store.Current.SiteDecreeEnabled, "旧设置文件缺字段时小站传旨必须默认关闭");

            var changed = 0;
            store.Changed += (_, _) => changed++;
            store.SetOnlineSiteEnabled(true);
            Assert.True(store.Current.OnlineSiteEnabled);
            Assert.Equal(1, changed);
            store.SetOnlineSiteEnabled(true);
            Assert.Equal(1, changed, "重复设置相同值不应重复触发 Changed");
            store.SetSiteDecreeEnabled(true);
            Assert.True(store.Current.SiteDecreeEnabled);
            Assert.Equal(2, changed);

            var reloaded = new ClassSiteSettingsStore(settingsPath, Path.Combine(dir, "site-out"));
            Assert.True(reloaded.Current.OnlineSiteEnabled && reloaded.Current.SiteDecreeEnabled, "两个开关应持久化到 class-site-settings.json");
            var raw = File.ReadAllText(settingsPath);
            AssertContains("onlineSiteEnabled", raw);
            AssertContains("siteDecreeEnabled", raw);

            reloaded.SetOnlineSiteEnabled(false);
            reloaded.SetSiteDecreeEnabled(false);
            var off = new ClassSiteSettingsStore(settingsPath, Path.Combine(dir, "site-out"));
            Assert.False(off.Current.OnlineSiteEnabled || off.Current.SiteDecreeEnabled, "关闭状态也应持久化");

            // 统一提示文案（HTTP 403/401 与设置页共用）
            AssertContains("未开启", ClassSiteDecree.OnlineDisabledMessage);
            AssertContains("离线网页仍可打开", ClassSiteDecree.OnlineDisabledMessage);
            AssertContains("小站传旨未开启", ClassSiteDecree.DecreeDisabledMessage);
            AssertContains("配对码登录", ClassSiteDecree.LoginRequiredMessage);
            AssertContains("只读", ClassSiteDecree.ReadOnlyRoleMessage);
        }
        finally { TryDeleteDir(dir); }
    }

    // =========================================================================
    // 14) v1.16 安全加固 H2：待审核小站传旨不直接进全屏队列；通过后满足入队条件；忽略后不触发；通过后长期保留
    // =========================================================================
    [ClassPilotTest]
    public static void 班级小站_待审核传旨不触发提醒_通过后进入队列_忽略后不触发()
    {
        var dir = NewTempDir("review");
        try
        {
            var root = Path.Combine(dir, "store");
            var store = new RemoteMessageStore(root);
            // 1) 待审核的小站传旨：持久化进列表，但不满足“进入全屏提醒队列”的条件
            var pending = store.AddIncoming("致：李四、王五\n明天加油！", "王老师", senderId: "classsite:site-abc123",
                recipients: new[] { "李四", "王五" }, pendingReview: true, source: RemoteMessageStore.SourceClassSite);
            Assert.True(pending.PendingReview && !pending.Ignored && pending.Source == RemoteMessageStore.SourceClassSite, "小站传旨应为待审核");
            Assert.Equal("王老师", pending.Sender);
            Assert.True(pending.Recipients.SequenceEqual(new[] { "李四", "王五" }), "收件人应保存");
            Assert.False(RemoteMessageStore.ShouldRaiseDecreeAlert(pending), "待审核消息绝不能直接进入全屏传旨队列");
            Assert.True(RemoteMessageStore.ShouldRaiseDecreeAlert(new RemoteMessage { Direction = "in", Sender = "旧版远端" }), "旧版普通来信仍应触发全屏提醒（向后兼容）");
            Assert.False(RemoteMessageStore.ShouldRaiseDecreeAlert(new RemoteMessage { Direction = "out", Sender = "主端" }), "主端发出的消息不触发");
            Assert.Equal(1, store.CountPendingReview());
            Assert.Equal(pending.Id, store.GetPendingReview().Single().Id);
            Assert.False(RemoteMessageStore.IsVisibleToClient(pending, "classsite:site-abc123"), "待审核消息不应对小站提交端可见");
            Assert.Equal(0, store.GetAfterForClient(0, "teacher-client", 200, includeAllIncoming: true).Count, "待审核消息不应经 /api/messages 下发给老师远端客户端");

            // 重新打开（落盘持久化待审核字段）
            var reopened = new RemoteMessageStore(root);
            var reopenedAdded = 0;
            reopened.MessageAdded += (_, _) => reopenedAdded++;
            var reloaded = reopened.GetAfter(0, 500).Single(m => m.Id == pending.Id);
            Assert.True(reloaded.PendingReview && reloaded.Source == "classsite" && reloaded.Recipients.Count == 2, "待审核字段/来源/收件人应持久化");
            Assert.Equal(1, reopened.CountPendingReview());

            // 2) 通过：清除待审核、满足全屏提醒条件、老师中继可见、长期保留（pinned）
            var approved = reopened.ApprovePendingReview(pending.Id);
            Assert.NotNull(approved, "ApprovePendingReview 应返回审核通过的消息");
            Assert.False(approved!.PendingReview || approved.Ignored, "通过后 PendingReview/Ignored 都应清除");
            Assert.True(RemoteMessageStore.ShouldRaiseDecreeAlert(approved), "审核通过后应可进入全屏传旨队列（AppServices.ApprovePendingDecree 负责入队）");
            Assert.True(RemoteMessageStore.IsPinnedForRetention(approved), "审核通过的小站传旨应长期保留");
            Assert.Equal("王老师", approved.Sender);
            Assert.True(approved.Recipients.SequenceEqual(new[] { "李四", "王五" }));
            AssertContains("致：李四、王五", approved.Text);
            Assert.Equal(0, reopened.CountPendingReview());
            Assert.Null(reopened.ApprovePendingReview(pending.Id), "重复通过应返回 null（幂等）");
            Assert.False(reopened.IgnorePendingReview(pending.Id), "已通过的消息不能再被忽略");
            Assert.Equal(0, reopenedAdded, "审核通过不应再次触发 MessageAdded（避免重复入队）");
            Assert.Equal(1, reopened.GetAfterForClient(0, "teacher-client", 200, includeAllIncoming: true).Count(m => m.Id == approved.Id), "审核通过后老师中继客户端可收到该传旨");
            Assert.Equal(0, reopened.GetAfterForClient(0, "student-web", 200, includeAllIncoming: false).Count(m => m.Id == approved.Id), "普通远端客户端看不到以 classsite: 身份保存的传旨");

            // 3) 忽略：标记已忽略、不满足提醒条件、不 pin、不能再通过
            var pending2 = reopened.AddIncoming("致：张三\n随便发一条", "陈同学", senderId: "classsite:site-xyz",
                recipients: new[] { "张三" }, pendingReview: true, source: RemoteMessageStore.SourceClassSite);
            Assert.Equal(1, reopenedAdded);
            Assert.True(reopened.IgnorePendingReview(pending2.Id), "忽略待审核消息应成功");
            var ignored = reopened.GetAfter(0, 500).Single(m => m.Id == pending2.Id);
            Assert.True(ignored.Ignored && !ignored.PendingReview, "忽略后应标记 Ignored 并清除 PendingReview");
            Assert.False(RemoteMessageStore.ShouldRaiseDecreeAlert(ignored), "已忽略的消息不触发全屏提醒");
            Assert.False(RemoteMessageStore.IsPinnedForRetention(ignored), "已忽略的消息不长期保留");
            Assert.Null(reopened.ApprovePendingReview(pending2.Id), "已忽略的消息不能再通过");
            Assert.False(reopened.IgnorePendingReview(pending2.Id), "重复忽略返回 false");
            Assert.False(RemoteMessageStore.IsVisibleToClient(ignored, "any"), "已忽略消息不下发远端");
            Assert.Equal(1, reopenedAdded, "忽略不应触发 MessageAdded");

            // 4) 审核通过后长期保留：历史裁剪跳过 pinned（普通消息仍按上限顶掉最早一条）
            reopened.SetHistoryLimit(20);
            for (var i = 0; i < 24; i++) reopened.AddIncoming("普通来信 " + i, "远端同学", senderId: "student-device");
            var all = reopened.GetAfter(0, 500);
            Assert.Equal(20, all.Count, "历史条数仍以 HistoryLimit 为上界（pinned 占名额）");
            Assert.True(all.Any(m => m.Id == approved.Id), "最早的那条已通过小站传旨不应被历史裁剪顶掉");
            Assert.False(all.Any(m => m.Text == "普通来信 0" || m.Text == "普通来信 3"), "超出上限的普通旧消息仍应被顶掉");
            Assert.Equal(0, reopened.CountPendingReview());
            var reopened2 = new RemoteMessageStore(root);
            Assert.True(reopened2.GetAfter(0, 500).Any(m => m.Id == approved.Id), "重新打开后已通过传旨仍在");
        }
        finally { TryDeleteDir(dir); }
    }

    // =========================================================================
    // 15) v1.16 安全加固 H2：每会话限额（5 条/分钟、30 条/天）+ 待审核满 50 条暂停接收
    // =========================================================================
    [ClassPilotTest]
    public static void 班级小站_传旨限额_每会话5每分钟30每天与待审核50条()
    {
        Assert.Equal(5, ClassSiteDecreeLimiter.PerMinuteLimit);
        Assert.Equal(30, ClassSiteDecreeLimiter.PerDayLimit);
        Assert.Equal(50, ClassSiteDecreeLimiter.MaxPendingReview);

        var limiter = new ClassSiteDecreeLimiter();
        var t0 = new DateTime(2026, 12, 26, 10, 0, 0);
        for (var i = 0; i < 5; i++)
            Assert.True(limiter.TryAcquire("session-A", t0.AddSeconds(i), out var e), $"第 {i + 1} 条应放行：{e}");
        Assert.False(limiter.TryAcquire("session-A", t0.AddSeconds(10), out var e6), "同一会话每分钟第 6 条应被拒绝");
        AssertContains("每分钟最多 5 条", e6);
        Assert.True(limiter.TryAcquire("session-B", t0.AddSeconds(11), out var eB), "不同会话的限额互不影响：" + eB);
        var baseTime = t0.AddSeconds(61);
        Assert.True(limiter.TryAcquire("session-A", baseTime, out var eOk), "窗口滑过后应恢复：" + eOk);
        // 继续把 session-A 当天配额补满到 30 条：base 时刻 1 条 + 之后每分钟 5 条（共 5 批 24 条 + 1 条 = 25）
        var total = 6;
        for (var i = 0; i < 24; i++)
        {
            var t = baseTime.AddMinutes(i / 5 + 1).AddSeconds(i % 5);
            Assert.True(limiter.TryAcquire("session-A", t, out var err), $"当天第 {total + 1} 条应放行：{err}");
            total++;
        }
        Assert.Equal(30, total);
        Assert.False(limiter.TryAcquire("session-A", baseTime.AddMinutes(8), out var eDay), "同一会话每天第 31 条应被拒绝");
        AssertContains("已达上限（30 条）", eDay);
        Assert.True(limiter.TryAcquire("session-A", t0.Date.AddDays(1).AddHours(10), out var eNext), "次日配额应重置：" + eNext);
        Assert.True(limiter.TryAcquire("session-C", t0.AddMinutes(20), out _), "其他会话不受影响");

        // 待审核总量上限
        Assert.True(ClassSiteDecreeLimiter.TryCheckPending(0, out _));
        Assert.True(ClassSiteDecreeLimiter.TryCheckPending(49, out _));
        Assert.False(ClassSiteDecreeLimiter.TryCheckPending(50, out var p50), "待审核满 50 条应暂停接收");
        AssertContains("已有 50 条", p50);
        Assert.False(ClassSiteDecreeLimiter.TryCheckPending(51, out _));
        limiter.Reset();
        Assert.True(limiter.TryAcquire("session-A", t0, out _), "Reset 后限额清零");
    }

    // =========================================================================
    // 16) v1.16.0 实机冒烟修复：设置→班级小站 构建控件树时，同一控件不能被加到两个父容器
    //     （曾因 copyButton 同时进入 ButtonRow 与 urlRow，点开「班级小站」必抛
    //      “指定的元素已经是另一个元素的逻辑子元素。请先将其断开连接”。）
    // =========================================================================
    [ClassPilotTest]
    public static void 班级小站_设置分区源码不允许同一控件被加到两个父容器()
    {
        var path = FindSourceFile("Views", "SettingsWindow.ClassSite.cs");
        Assert.NotNull(path, "找不到 SettingsWindow.ClassSite.cs");
        var source = File.ReadAllText(path!);

        // 复制地址按钮只属于 urlRow（紧挨在线地址输入框），不得再作为 ButtonRow 的实参
        AssertContains("urlRow.Children.Add(copyButton);", source);
        Assert.False(IsInsideInvocationArgs(source, "copyButton", "ButtonRow("), "copyButton 不能再作为 ButtonRow 的实参（否则同时有两个父容器）");
        AssertContains("复制地址", source);
        AssertContains("在浏览器打开在线版", source);

        // 通用静态检查：所有“控件类局部变量”最多只能出现一次父容器挂载
        var declared = new List<string>();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(source,
                     @"var\s+(\w+)\s*=\s*(?:ActionButton\s*\(|ButtonRow\s*\(|new\s+(?:Button|TextBlock|StackPanel|Grid|Border|CheckBox|DatePicker|TextBox|WrapPanel|DockPanel)\b)"))
            declared.Add(m.Groups[1].Value);
        Assert.True(declared.Count >= 20, "应识别出至少 20 个局部控件变量（静态检查未失效），实际 " + declared.Count);

        var duplicates = new List<string>();
        foreach (var name in declared.Distinct(StringComparer.Ordinal))
        {
            var attaches = 0;
            // 1) xxx.Children.Add(name) / xxx.Children.Add((UIElement)name)
            attaches += System.Text.RegularExpressions.Regex.Matches(source,
                @"\.Children\.Add\(\s*(?:\([^)]*\)\s*)?" + System.Text.RegularExpressions.Regex.Escape(name) + @"\s*\)").Count;
            // 2) new StackPanel { ..., Children = { (UIElement)name } }
            foreach (System.Text.RegularExpressions.Match init in System.Text.RegularExpressions.Regex.Matches(source, @"Children\s*=\s*\{[^{}]*\}"))
                if (System.Text.RegularExpressions.Regex.IsMatch(init.Value, @"\b" + System.Text.RegularExpressions.Regex.Escape(name) + @"\b")) attaches++;
            // 3) 作为 ButtonRow(...) 的实参（ButtonRow 会把实参加到自己的 StackPanel）
            if (IsInsideInvocationArgs(source, name, "ButtonRow(")) attaches++;
            if (attaches > 1) duplicates.Add($"{name}×{attaches}");
        }
        Assert.True(duplicates.Count == 0, "以下控件被挂到多个父容器（会抛“指定的元素已经是另一个元素的逻辑子元素”）：" + string.Join("、", duplicates));
    }

    /// <summary>name 是否出现在某次 callPrefix（如 "ButtonRow("）的括号实参里；跳过字符串与注释。</summary>
    private static bool IsInsideInvocationArgs(string source, string name, string callPrefix)
    {
        var token = source.IndexOf(callPrefix, StringComparison.Ordinal);
        while (token >= 0)
        {
            var open = token + callPrefix.Length - 1; // '(' 的位置
            var end = FindMatchingParen(source, open);
            if (end > open)
            {
                var args = source.Substring(open + 1, end - open - 1);
                if (System.Text.RegularExpressions.Regex.IsMatch(args, @"\b" + System.Text.RegularExpressions.Regex.Escape(name) + @"\b")) return true;
            }
            token = source.IndexOf(callPrefix, token + callPrefix.Length, StringComparison.Ordinal);
        }
        return false;
    }

    private static int FindMatchingParen(string source, int openIndex)
    {
        var depth = 0;
        for (var i = openIndex; i < source.Length; i++)
        {
            var c = source[i];
            if (c == '"')
            {
                i++;
                while (i < source.Length)
                {
                    if (source[i] == '\\') { i += 2; continue; }
                    if (source[i] == '"') break;
                    i++;
                }
                continue;
            }
            if (c == '\'')
            {
                i++;
                while (i < source.Length)
                {
                    if (source[i] == '\\') { i += 2; continue; }
                    if (source[i] == '\'') break;
                    i++;
                }
                continue;
            }
            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                while (i < source.Length && source[i] != '\n') i++;
                continue;
            }
            if (c == '(') depth++;
            else if (c == ')') { depth--; if (depth == 0) return i; }
        }
        return -1;
    }

    // =========================================================================
    // 17) v1.16.0 实机冒烟修复：在独立 STA 子进程里真实构造班级小站设置分区（0 异常）
    //     —— 父进程派生 `ClassPilot.Tests.exe <子进程测试名>`，子进程带隔离数据目录
    //     （CLASSPILOT_INSTANCE_SUFFIX=uiconstruct-xxxx → %APPDATA%\ClassPilot-qa-uiconstruct-xxxx，跑完删除），
    //     创建 WPF Application + 加载 Theme.xaml → AppServices.Create() → new SettingsWindow()
    //     → 反射调用 BuildClassSiteSection() 与 SelectSection("classsite")，验证 ContentHost 已挂入分区。
    // =========================================================================
    [ClassPilotTest]
    public static void 班级小站_设置分区真实构造_子进程()
    {
        // 普通全量运行时（父进程）直接返回；只有父测试派生的隔离子进程才会真正构造 WPF 控件树。
        if (Environment.GetEnvironmentVariable("CLASSPILOT_UICONSTRUCT_CHILD") != "1") return;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new System.Windows.Application();
                app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/ClassPilot;component/Resources/Theme.xaml", UriKind.Absolute)
                });
                AppServices.Create();
                var window = new ClassPilot.Views.SettingsWindow();
                var build = typeof(ClassPilot.Views.SettingsWindow).GetMethod("BuildClassSiteSection", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var section = build.Invoke(window, null) as System.Windows.FrameworkElement;
                if (section is null) throw new Exception("BuildClassSiteSection 返回空");
                // 走真实导航路径：SelectSection("classsite") → ShowSection → BuildSection → ContentHost.Children.Add
                var select = typeof(ClassPilot.Views.SettingsWindow).GetMethod("SelectSection", BindingFlags.NonPublic | BindingFlags.Instance)!;
                select.Invoke(window, new object?[] { "classsite" });
                var host = window.FindName("ContentHost") as System.Windows.Controls.Panel;
                if (host is null || host.Children.Count == 0) throw new Exception("ContentHost 未包含班级小站分区（SelectSection 失败）");
                // 再次构建（幂等、不受上一次构建残留影响）
                var again = build.Invoke(window, null) as System.Windows.FrameworkElement;
                if (again is null) throw new Exception("第二次 BuildClassSiteSection 返回空");
                window.Close();
                Console.WriteLine("[uiconstruct] classsite section built OK; ContentHost.Children=" + host.Children.Count);
            }
            catch (TargetInvocationException tie) { failure = tie.InnerException ?? tie; }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(90))) throw new Exception("STA 构造线程超时");
        if (failure is not null) throw new Exception("班级小站设置分区真实构造失败：" + failure);
    }

    [ClassPilotTest]
    public static void 班级小站_设置分区真实构造_父进程验证()
    {
        var exe = Environment.ProcessPath;
        Assert.True(!string.IsNullOrEmpty(exe), "无法定位测试进程路径");
        var suffix = "uiconstruct" + Guid.NewGuid().ToString("N")[..8];
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = exe!, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add(typeof(RegressionV116ClassSiteTests).Assembly.Location);
        psi.ArgumentList.Add("RegressionV116ClassSiteTests.班级小站_设置分区真实构造_子进程");
        psi.Environment["CLASSPILOT_UICONSTRUCT_CHILD"] = "1";
        psi.Environment["CLASSPILOT_INSTANCE_SUFFIX"] = suffix;
        var qaDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ClassPilot-qa-" + suffix);
        try
        {
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var stdout = proc.StandardOutput.ReadToEndAsync();
            var stderr = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(150000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                throw new Exception("设置分区真实构造子进程超时（150s）");
            }
            var output = stdout.GetAwaiter().GetResult() + "\n" + stderr.GetAwaiter().GetResult();
            Assert.True(proc.ExitCode == 0 && output.Contains("[uiconstruct] classsite section built OK", StringComparison.Ordinal) && !output.Contains("FAIL", StringComparison.Ordinal),
                "设置分区真实构造子进程失败（exit=" + proc.ExitCode + "）：\n" + Tail(output, 1800));
        }
        finally
        {
            try { if (Directory.Exists(qaDir)) Directory.Delete(qaDir, recursive: true); } catch { /* 子进程退出后清理隔离数据目录 */ }
        }
    }

    private static string Tail(string text, int max)
        => string.IsNullOrEmpty(text) || text.Length <= max ? text : text[^max..];

    // =========================================================================
    // 测试夹具
    // =========================================================================

    private sealed class FakeSettings : ISettingsService
    {
        private AppSettings _current = new();
        public AppSettings Current => _current;
        public event EventHandler? Changed;
        public void Update(Action<AppSettings> mutate)
        {
            mutate(_current);
            _current.Normalize();
            Changed?.Invoke(this, EventArgs.Empty);
        }
        public void Save() { }
        public void ResetToDefaults()
        {
            _current = new AppSettings();
            _current.Normalize();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class Fixture : IDisposable
    {
        public string Dir = "";
        public FakeSettings Settings = new();
        public RosterService Rosters = null!;
        public TimetableService Timetable = null!;
        public WeekParityService WeekParity = null!;
        public ScheduleService Schedule = null!;
        public DutyService Duty = null!;
        public CommunityService Community = null!;
        public SemesterAwardService Awards = null!;
        public HomeworkStore Homework = null!;
        public ClassSiteSettingsStore Store = null!;
        public ClassSiteService Service = null!;
        public ClassSiteContext Context = null!;

        public static Fixture Create(DateTime now, bool parity = false, bool enableAutoRefresh = false)
        {
            var fx = new Fixture();
            fx.Dir = NewTempDir("fx");
            var dir = fx.Dir;
            var today = DateOnly.FromDateTime(now);
            var settings = fx.Settings;

            // ---- 设置：倒计时 + 座位表 + 单双周锚点 ----
            settings.Update(s =>
            {
                s.CountdownEvents.Add(new CountdownEventItem { Name = "期末考试", Date = today.AddDays(10), Enabled = true });
                s.CountdownEvents.Add(new CountdownEventItem { Name = "已过去的考试", Date = today.AddDays(-3), Enabled = true });
                s.CountdownEvents.Add(new CountdownEventItem { Name = "未启用", Date = today.AddDays(5), Enabled = false });
                s.SeatChart = new SeatChartSettings
                {
                    RosterId = "r1", LayoutPattern = "43|21", RowCount = 2,
                    Seats =
                    {
                        new SeatAssignment { Column = 0, Row = 0, StudentKey = "01", StudentName = "张三" },
                        new SeatAssignment { Column = 1, Row = 0, StudentKey = "02", StudentName = "李四" },
                        new SeatAssignment { Column = 0, Row = 1, StudentKey = "03", StudentName = "王五" },
                        new SeatAssignment { Column = 1, Row = 1, StudentKey = "04", StudentName = "赵六" }
                    }
                };
                if (parity)
                {
                    s.EnableWeekParity = true;
                    s.WeekParityAnchorDate = new DateOnly(2026, 12, 21); // 周一，锚点周 = 第 1 周
                    s.FirstWeekIsOdd = true;
                    s.WeekParityOverride = WeekParityOverrideMode.Auto;
                }
            });

            // ---- 花名册 ----
            fx.Rosters = new RosterService(settings, Path.Combine(dir, "rosters.json"), () => now);
            var roster = fx.Rosters.Add(new Roster
            {
                Id = "r1", Name = "高二(3)班", Subject = "理科",
                Students =
                {
                    new Student { Id = "01", Name = "张三", Birthday = "12-28", Points = 12 },
                    new Student { Id = "02", Name = "李四", Birthday = "12-26", Points = 5 },
                    new Student { Id = "03", Name = "王五", Points = -1 },
                    new Student { Id = "04", Name = "赵六", Birthday = "2009-05-20", Points = 0 }
                }
            });
            fx.Rosters.SetActive(roster.Id);

            // ---- 课表 + 今日临时调整 ----
            fx.Timetable = new TimetableService(Path.Combine(dir, "timetable.json"), Path.Combine(dir, "overrides.json"));
            var tt = new WeekTimetable();
            var starts = new[] { new TimeSpan(8, 0, 0), new TimeSpan(9, 0, 0), new TimeSpan(10, 0, 0), new TimeSpan(11, 0, 0) };
            for (var i = 0; i < 4; i++)
                tt.Periods.Add(new ClassPeriod { Index = i + 1, Name = $"第{i + 1}节", Start = starts[i], End = starts[i] + TimeSpan.FromMinutes(45) });
            tt.Breaks.Add(new BreakSegment { Name = "午休", Start = new TimeSpan(12, 0, 0), End = new TimeSpan(14, 0, 0) });
            // 下标 = (int)DayOfWeek：0=周日、1=周一、…、6=周六
            var courses = new[]
            {
                new[] { "自习", "自习", "自习", "自习" }, // 周日
                new[] { "语文", "数学", "英语", "物理" }, // 周一
                new[] { "数学", "英语", "化学", "生物" }, // 周二
                new[] { "英语", "物理", "数学", "语文" }, // 周三
                new[] { "物理", "化学", "生物", "数学" }, // 周四
                new[] { "化学", "生物", "语文", "英语" }, // 周五
                new[] { "数学", "语文", "英语", "自习" }  // 周六（今天）
            };
            foreach (var day in new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday })
            {
                var list = new List<TimetableEntry>();
                for (var i = 0; i < 4; i++)
                    list.Add(new TimetableEntry { PeriodIndex = i + 1, Course = courses[(int)day][i], Weeks = WeekType.All });
                tt.Days[day] = list;
            }
            if (parity)
            {
                // 周一第 1 节：单周=英语、双周=物理（通用仍为语文）
                tt.Days[DayOfWeek.Monday].Add(new TimetableEntry { PeriodIndex = 1, Course = "英语", Weeks = WeekType.Odd });
                tt.Days[DayOfWeek.Monday].Add(new TimetableEntry { PeriodIndex = 1, Course = "物理", Weeks = WeekType.Even });
            }
            fx.Timetable.SetTimetable(tt);

            var todayDow = now.DayOfWeek;
            fx.Timetable.SetOverride(new DayOverride
            {
                Date = today,
                Note = "今天下午教职工大会，第四节后放学",
                CourseReplacements = new Dictionary<int, string?> { [2] = "英语" },
                CancelledPeriods = new HashSet<int> { 3 },
                PeriodsOverride = new List<ClassPeriod>
                {
                    new() { Index = 1, Name = "第1节", Start = new TimeSpan(8, 10, 0), End = new TimeSpan(8, 50, 0) },
                    new() { Index = 2, Name = "第2节", Start = new TimeSpan(9, 0, 0), End = new TimeSpan(9, 40, 0) },
                    new() { Index = 4, Name = "第4节", Start = new TimeSpan(10, 0, 0), End = new TimeSpan(10, 40, 0) }
                },
                CancelledPeriodIndexes = new HashSet<int>()
            });

            fx.WeekParity = new WeekParityService(settings, () => now);
            fx.Schedule = new ScheduleService(fx.Timetable, settings, fx.WeekParity);

            // ---- 值日（每日轮换，两组，保证今天轮到第一组） ----
            fx.Duty = new DutyService(settings, fx.Rosters, Path.Combine(dir, "duty.json"), () => now);
            var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
            var cfg = new DutyConfig
            {
                Mode = DutyMode.Daily, AssignmentMode = DutyAssignmentMode.FixedPerGroup, AnchorMonday = monday,
                Tasks = { new DutyTask { Id = "t1", Name = "擦黑板", Category = "卫生", RequiredCount = 1 }, new DutyTask { Id = "t2", Name = "扫地", Category = "卫生", RequiredCount = 1 } },
                Groups =
                {
                    new DutyGroup
                    {
                        Id = "g1", Name = "第一组", MemberIds = { "01", "02" },
                        Assignments = { new DutyAssignment { StudentId = "01", TaskId = "t1" }, new DutyAssignment { StudentId = "02", TaskId = "t2" } }
                    },
                    new DutyGroup
                    {
                        Id = "g2", Name = "第二组", MemberIds = { "03", "04" },
                        Assignments = { new DutyAssignment { StudentId = "03", TaskId = "t1" }, new DutyAssignment { StudentId = "04", TaskId = "t2" } }
                    }
                },
                Order = { "g2", "g1" }, // 先放 g2，若今天不是 g1 再调整
                CheckIns = { new DutyCheckInItem { Date = today.AddDays(-2), StudentIds = { "01" }, Points = 0, RosterId = "r1" } }
            };
            fx.Duty.Save(cfg);
            if (fx.Duty.GetSchedule(today).GroupId != "g1")
            {
                cfg.Order = new List<string> { "g1", "g2" };
                fx.Duty.Save(cfg);
            }
            Assert.Equal("g1", fx.Duty.GetSchedule(today).GroupId, "夹具：今天应轮到第一组");

            // ---- 老师 / 纪念日 ----
            fx.Community = new CommunityService(Path.Combine(dir, "community.json"), () => fx.Rosters.Rosters, () => fx.Rosters.Active?.Id, () => now);
            fx.Community.AddOrUpdateTeacher(new Teacher { Id = "T1", Name = "陈老师", Subject = "数学", Role = "班主任", Birthday = "1988-05-20", Bio = "带班十年，喜欢和同学们一起研究难题。" });
            fx.Community.AddOrUpdateTeacher(new Teacher { Id = "T2", Name = "刘老师", Subject = "语文", Role = "语文老师", Birthday = "06-01", Bio = "爱读诗，也爱听同学们朗读。" });
            fx.Community.AddOrUpdateAnniversary(new Anniversary { Id = "a1", Name = "校运动会", Date = "01-05", Recurring = true, Note = "全校运动会，记得穿运动鞋", Icon = "🏃" });

            // ---- 学期徽章（正面口径） ----
            fx.Awards = new SemesterAwardService(() => fx.Rosters.Rosters, () => fx.Duty.Config.CheckIns, () => Array.Empty<PickRecord>(), () => today);

            // ---- 作业 ----
            fx.Homework = new HomeworkStore(Path.Combine(dir, "class-site-homework.json"));
            fx.Homework.Set(today, new[]
            {
                new SiteHomeworkEntry { Subject = "语文", Content = "背诵《劝学》\n完成练习册 P12" },
                new SiteHomeworkEntry { Subject = "数学", Content = "订正试卷错题" }
            });
            fx.Homework.Set(today.AddDays(-1), new[] { new SiteHomeworkEntry { Subject = "英语", Content = "听写单词 Unit 5" } });

            fx.Store = new ClassSiteSettingsStore(Path.Combine(dir, "class-site-settings.json"), Path.Combine(dir, "site-out"));
            fx.Context = new ClassSiteContext
            {
                Settings = settings, Rosters = fx.Rosters, Timetable = fx.Timetable, Schedule = fx.Schedule, WeekParity = fx.WeekParity,
                Duty = fx.Duty, Picker = null, Community = fx.Community, Awards = fx.Awards, Now = () => now
            };
            fx.Service = new ClassSiteService(fx.Context, fx.Homework, fx.Store, siteUrlProvider: null, enableAutoRefresh: enableAutoRefresh);
            return fx;
        }

        public void Dispose()
        {
            try { Service.Dispose(); } catch { /* ignore */ }
            try { TryDeleteDir(Dir); } catch { /* ignore */ }
        }
    }

    // =========================================================================
    // 小工具
    // =========================================================================

    private static ClassSiteData BuildDataForTest(this ClassSiteService svc, DateTime now)
    {
        // 与 BuildHtml 相同的数据管道；直接调用内嵌 JSON 解析可同时验证序列化后的数据。
        var html = svc.BuildHtml(online: false, now: now);
        var marker = "<script id=\"site-data\" type=\"application/json\">";
        var start = html.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, "HTML 里应内嵌 site-data JSON");
        start += marker.Length;
        var end = html.IndexOf("</script>", start, StringComparison.Ordinal);
        var data = JsonSerializer.Deserialize<ClassSiteData>(html.Substring(start, end - start), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(data, "site-data JSON 应可反序列化");
        return data!;
    }

    private static string? FindSourceFile(params string[] relativeParts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 16 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(new[] { dir.FullName, "src", "ClassPilot" }.Concat(relativeParts).ToArray());
            if (File.Exists(candidate)) return candidate;
        }
        // 兜底：本机固定工作区（隔离构建输出目录较深时使用）
        var fallback = Path.Combine(new[] { @"D:\Program\workshop\ClassPilot\src\ClassPilot" }.Concat(relativeParts).ToArray());
        if (File.Exists(fallback)) return fallback;
        return null;
    }

    private static string NewTempDir(string tag)
    {
        // 按约定临时文件只写 D 盘（D 盘不可用时才退回系统临时目录）
        var root = @"D:\Program\workshop\.runtime\tmp\v116-classsite\tests";
        if (!Directory.Exists(@"D:\Program\workshop\.runtime")) root = Path.Combine(Path.GetTempPath(), "classpilot-v116-tests");
        var dir = Path.Combine(root, $"cs-{tag}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string dir)
    {
        try
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            // 等自动刷新计时器/文件句柄释放
            for (var i = 0; i < 5; i++)
            {
                try { Directory.Delete(dir, recursive: true); return; }
                catch (IOException) { Thread.Sleep(150); }
                catch (UnauthorizedAccessException) { Thread.Sleep(150); }
            }
        }
        catch { /* 测试临时目录清理失败不影响结果 */ }
    }

    private static bool WaitUntil(Func<bool> condition, int timeoutMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            Thread.Sleep(200);
        }
        return condition();
    }

    private static string SafeRead(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : ""; }
        catch (IOException) { return ""; }
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }

    private static void DumpSample(string name, string html)
    {
        var dir = Environment.GetEnvironmentVariable("CLASSPILOT_SITESAMPLE_DIR");
        if (string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, name), html, new UTF8Encoding(false));
    }

    private static void AssertContains(string expected, string actual)
        => Assert.True(actual.Contains(expected, StringComparison.Ordinal), $"期望包含 [{expected}]，实际未找到");

    private static void AssertContains(string expected, IEnumerable<string> actual)
        => Assert.True(actual.Contains(expected, StringComparer.Ordinal), $"期望包含 [{expected}]");

    private static void AssertContains(string expected, string actual, string message)
        => Assert.True(actual.Contains(expected, StringComparison.Ordinal), message);
}
