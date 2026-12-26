using System.Text;
using ClassPilot.Core.Models;
using ClassPilot.Core.Remote;

namespace ClassPilot.Tests;

/// <summary>
/// v1.16 定时传旨 + 消息模板回归测试（不依赖 UI/真实网络/真实用户数据目录）。
/// 覆盖：下次触发计算（once/daily/weekly 多选/weekdays）、今天已过不触发、已触发去重、跨午夜/月/年边界、
/// 运行外错过不补发、启用开关与失败记录、模板 CRUD 与占位符、发件人/收件对象映射、存储 roundtrip 与旧/坏数据兼容。
/// </summary>
public static class RegressionV116Decree
{
    private sealed class Capture
    {
        public List<DecreeSendRequest> Requests { get; } = new();
        public Func<DecreeSendRequest, Exception?>? Fail { get; set; }

        public RemoteMessage Send(DecreeSendRequest request)
        {
            Requests.Add(request);
            if (Fail?.Invoke(request) is { } ex) throw ex;
            return new RemoteMessage
            {
                Id = Requests.Count, Direction = "out", Sender = "主端", SenderName = request.SenderName,
                Text = request.Text, ToAll = request.ToAll, Time = DateTime.Now
            };
        }
    }

    private static readonly DateTime Xmas2026 = new(2026, 12, 26, 9, 0, 0);

    private static ScheduledDecree Daily(string text, string time = "08:00", string sender = "班主任")
        => new() { Text = text, SenderName = sender, Time = time, Repeat = DecreeRepeatMode.Daily, Enabled = true, ToAll = true };

    // =========================================================================
    // 1. 一次性（指定日期 / 今天）
    // =========================================================================

    [ClassPilotTest]
    public static void V116定时传旨_一次性指定日期时间_仅到点触发一次()
    {
        using var ws = new TempWorkspace();
        var now = Xmas2026;
        var cap = new Capture();
        using var svc = new ScheduledDecreeService(ws.File("scheduled-decrees.json"), () => now, () => "高一(3)班", cap.Send);

        var once = svc.SaveDecree(new ScheduledDecree
        {
            Text = "明天交作业", SenderName = "班主任", Time = "07:30", Repeat = DecreeRepeatMode.Once,
            OnceDate = new DateOnly(2026, 12, 27), Enabled = true, ToAll = true
        });
        Assert.True(once.Id.Length > 0, "保存后应分配 Id");
        Assert.Equal("07:30", once.Time);

        // 纯函数：下一次触发 = 指定日期时间
        Assert.Equal(new DateTime(2026, 12, 27, 7, 30, 0), DecreeSchedule.NextOccurrence(once, new DateTime(2026, 12, 26, 23, 0, 0))!.Value);
        Assert.Null(DecreeSchedule.NextOccurrence(once, new DateTime(2026, 12, 27, 7, 30, 0)), "到点之后一次性项没有下一次");
        Assert.Null(DecreeSchedule.NextOccurrence(once, new DateTime(2026, 12, 27, 8, 0, 0)));

        now = new DateTime(2026, 12, 27, 7, 29, 59);
        Assert.Equal(0, svc.CheckDue(now), "到点前 1 秒不应触发");
        now = new DateTime(2026, 12, 27, 7, 30, 0);
        Assert.Equal(1, svc.CheckDue(now), "到点应触发一次");
        Assert.Equal(1, cap.Requests.Count);
        Assert.Equal("明天交作业", cap.Requests[0].Text);
        Assert.Equal("班主任", cap.Requests[0].SenderName);
        Assert.True(cap.Requests[0].ToAll);

        var fired = svc.GetDecree(once.Id)!;
        Assert.Equal(new DateOnly(2026, 12, 27), fired.LastFiredDate);
        Assert.Equal(now, fired.LastFiredAt);
        Assert.Equal("", fired.LastError);
        Assert.True(fired.IsOnceCompleted);

        now = now.AddSeconds(25);
        Assert.Equal(0, svc.CheckDue(now), "同一天同一项不应重复触发");
        now = new DateTime(2026, 12, 27, 12, 0, 0);
        Assert.Equal(0, svc.CheckDue(now));
        now = new DateTime(2026, 12, 28, 7, 30, 0);
        Assert.Equal(0, svc.CheckDue(now), "一次性项过了指定日期后不应再触发");
        Assert.Equal(1, cap.Requests.Count, "一次性项总共只发送 1 次");

        // 重启后也不会再次触发已发送的一次性项
        using var reloaded = new ScheduledDecreeService(ws.File("scheduled-decrees.json"), () => now, () => "高一(3)班", cap.Send);
        Assert.Equal(0, reloaded.CheckDue(new DateTime(2026, 12, 29, 7, 30, 0)), "重启后已发送的一次性项不应再触发");
        Assert.Equal(1, cap.Requests.Count, "重启后已发送的一次性项不应再发");
    }

    [ClassPilotTest]
    public static void V116定时传旨_一次性今天已过不触发_今天未来到点触发()
    {
        using var ws = new TempWorkspace();
        var now = new DateTime(2026, 12, 26, 9, 0, 0);
        var cap = new Capture();
        using var svc = new ScheduledDecreeService(ws.File("scheduled-decrees.json"), () => now, null, cap.Send);

        // 一次性：日期为今天但时间已过（08:00 < 现在 09:00）
        var passed = svc.SaveDecree(new ScheduledDecree { Text = "已过时", Time = "08:00", Repeat = DecreeRepeatMode.Once, OnceDate = new DateOnly(2026, 12, 26) });
        Assert.Null(DecreeSchedule.NextOccurrence(passed, now), "今天已过的一次性项不应有下一次触发");
        Assert.Equal(0, svc.CheckDue(now), "今天已过不触发");
        Assert.Equal(0, svc.CheckDue(now.AddMinutes(5)), "今天已过不触发（5 分钟后）");
        Assert.Equal(0, svc.CheckDue(now.AddDays(1)), "一次性项次日不触发");
        Assert.Equal(0, cap.Requests.Count);

        // 一次性：未指定日期 = 今天；今天未来时刻到点触发
        using var ws2 = new TempWorkspace();
        var now2 = new DateTime(2026, 12, 26, 9, 0, 0);
        var cap2 = new Capture();
        using var svc2 = new ScheduledDecreeService(ws2.File("scheduled-decrees.json"), () => now2, null, cap2.Send);
        var today = svc2.SaveDecree(new ScheduledDecree { Text = "今天稍后", Time = "09:01", Repeat = DecreeRepeatMode.Once, OnceDate = null });
        Assert.Equal(new DateOnly(2026, 12, 26), today.OnceDate, "一次性未指定日期时应补成“今天”");
        Assert.Equal(0, svc2.CheckDue(new DateTime(2026, 12, 26, 9, 0, 50)), "09:00:50 还没到 09:01");
        Assert.Equal(1, svc2.CheckDue(new DateTime(2026, 12, 26, 9, 1, 10)), "09:01:10 应触发今天 09:01 的一次性项");
        Assert.Equal(0, svc2.CheckDue(new DateTime(2026, 12, 26, 9, 2, 0)), "不应重复");
        Assert.Equal(1, cap2.Requests.Count);
    }

    // =========================================================================
    // 2. 每天 / 跨午夜 / 跨月 / 跨年
    // =========================================================================

    [ClassPilotTest]
    public static void V116定时传旨_每天重复_跨午夜跨月跨年边界与去重()
    {
        using var ws = new TempWorkspace();
        var now = new DateTime(2026, 12, 31, 7, 0, 0);
        var cap = new Capture();
        using var svc = new ScheduledDecreeService(ws.File("scheduled-decrees.json"), () => now, null, cap.Send);
        var item = svc.SaveDecree(Daily("每日早读", "07:30"));

        // 纯函数：从 12-31 07:30 之后下一次是跨年的 2027-01-01 07:30
        Assert.Equal(new DateTime(2027, 1, 1, 7, 30, 0), DecreeSchedule.NextOccurrence(item, new DateTime(2026, 12, 31, 7, 30, 0))!.Value);
        // 从 23:59:59 跨午夜
        Assert.Equal(new DateTime(2027, 1, 1, 7, 30, 0), DecreeSchedule.NextOccurrence(item, new DateTime(2026, 12, 31, 23, 59, 59))!.Value);
        // 2 月月末到 3 月（2027 非闰年）
        Assert.Equal(new DateTime(2027, 3, 1, 7, 30, 0), DecreeSchedule.NextOccurrence(item, new DateTime(2027, 2, 28, 7, 30, 0))!.Value);
        // 闰年 2 月 29 日
        Assert.Equal(new DateTime(2028, 2, 29, 7, 30, 0), DecreeSchedule.NextOccurrence(item, new DateTime(2028, 2, 28, 7, 30, 0))!.Value);

        now = new DateTime(2026, 12, 31, 7, 30, 0);
        Assert.Equal(1, svc.CheckDue(now), "12-31 07:30 到点触发");
        Assert.Equal(0, svc.CheckDue(now.AddSeconds(25)), "同一天同一项去重");
        Assert.Equal(0, svc.CheckDue(new DateTime(2026, 12, 31, 23, 59, 50)), "同一天深夜不重复");
        Assert.Equal(0, svc.CheckDue(new DateTime(2027, 1, 1, 0, 0, 10)), "跨午夜后的凌晨不触发（当天时刻未到）");
        Assert.Equal(1, svc.CheckDue(new DateTime(2027, 1, 1, 7, 30, 5)), "跨年后 2027-01-01 07:30 应触发");
        Assert.Equal(0, svc.CheckDue(new DateTime(2027, 1, 1, 7, 30, 30)), "去重");
        Assert.Equal(0, svc.CheckDue(new DateTime(2027, 1, 1, 23, 59, 59)));
        Assert.Equal(1, svc.CheckDue(new DateTime(2027, 1, 2, 7, 30, 0)), "1 月 2 日触发");
        // 跳到 2 月 28 日与 3 月 1 日：跨月边界各触发一次
        Assert.Equal(0, svc.CheckDue(new DateTime(2027, 2, 28, 7, 29, 0)));
        Assert.Equal(1, svc.CheckDue(new DateTime(2027, 2, 28, 7, 30, 0)));
        Assert.Equal(0, svc.CheckDue(new DateTime(2027, 2, 28, 7, 31, 0)));
        Assert.Equal(1, svc.CheckDue(new DateTime(2027, 3, 1, 7, 30, 0)), "跨月后 3 月 1 日应触发");
        Assert.Equal(0, svc.CheckDue(new DateTime(2027, 3, 1, 7, 30, 20)));

        Assert.Equal(5, cap.Requests.Count, "共触发：12-31、01-01、01-02、02-28、03-01");
        var fired = svc.GetDecree(item.Id)!;
        Assert.Equal(new DateOnly(2027, 3, 1), fired.LastFiredDate);
        Assert.Equal(new DateTime(2027, 3, 1, 7, 30, 0), fired.LastFiredAt);
    }

    // =========================================================================
    // 3. 每周多选
    // =========================================================================

    [ClassPilotTest]
    public static void V116定时传旨_每周多选_只在选中的星期触发()
    {
        using var ws = new TempWorkspace();
        var now = new DateTime(2026, 12, 27, 7, 0, 0); // 周日
        Assert.Equal(DayOfWeek.Sunday, now.DayOfWeek);
        var cap = new Capture();
        using var svc = new ScheduledDecreeService(ws.File("scheduled-decrees.json"), () => now, null, cap.Send);
        var item = svc.SaveDecree(new ScheduledDecree
        {
            Text = "一三五交作业", Time = "08:00", Repeat = DecreeRepeatMode.Weekly,
            DaysOfWeek = new List<DayOfWeek> { DayOfWeek.Friday, DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Monday }
        });
        Assert.Equal(3, item.DaysOfWeek.Count, "星期应去重");
        Assert.Equal(DayOfWeek.Monday, item.DaysOfWeek[0]);
        Assert.Equal(DayOfWeek.Wednesday, item.DaysOfWeek[1]);
        Assert.Equal(DayOfWeek.Friday, item.DaysOfWeek[2]);

        // 纯函数：周日中午之后 → 周一 08:00；周一 08:00 之后 → 周三；周三 → 周五；周五 → 下周一（跨周跨年）
        Assert.Equal(new DateTime(2026, 12, 28, 8, 0, 0), DecreeSchedule.NextOccurrence(item, new DateTime(2026, 12, 27, 12, 0, 0))!.Value);
        Assert.Equal(new DateTime(2026, 12, 30, 8, 0, 0), DecreeSchedule.NextOccurrence(item, new DateTime(2026, 12, 28, 8, 0, 0))!.Value);
        Assert.Equal(new DateTime(2027, 1, 1, 8, 0, 0), DecreeSchedule.NextOccurrence(item, new DateTime(2026, 12, 30, 8, 0, 0))!.Value);
        Assert.Equal(new DateTime(2027, 1, 4, 8, 0, 0), DecreeSchedule.NextOccurrence(item, new DateTime(2027, 1, 1, 8, 0, 0))!.Value);
        var described = DecreeSchedule.DescribeRepeat(item);
        Assert.True(described.Contains("每周") && described.Contains("周一") && described.Contains("周三") && described.Contains("周五") && described.Contains("08:00"),
            "重复策略说明应列出选中的星期与时间，实际：" + described);

        // 逐日扫描 12-27（周日）~ 01-10（周日）：只有周一/三/五 08:00:05 触发
        var expected = new HashSet<DateOnly>
        {
            new(2026, 12, 28), new(2026, 12, 30), new(2027, 1, 1),
            new(2027, 1, 4), new(2027, 1, 6), new(2027, 1, 8)
        };
        for (var day = new DateTime(2026, 12, 27); day <= new DateTime(2027, 1, 10); day = day.AddDays(1))
        {
            now = day.AddHours(8).AddSeconds(5);
            var firedCount = svc.CheckDue(now);
            var date = DateOnly.FromDateTime(day);
            if (expected.Contains(date))
                Assert.Equal(1, firedCount, $"{date:yyyy-MM-dd}（{day.DayOfWeek}）是选中的星期，应触发");
            else
                Assert.Equal(0, firedCount, $"{date:yyyy-MM-dd}（{day.DayOfWeek}）未被选中，不应触发");
            Assert.Equal(0, svc.CheckDue(now.AddSeconds(20)), "同一时刻后 20 秒不应重复");
        }
        Assert.Equal(expected.Count, cap.Requests.Count);
        Assert.Equal(new DateOnly(2027, 1, 8), svc.GetDecree(item.Id)!.LastFiredDate);

        // 每周未选任何星期：保存应被拒绝；纯函数返回 null
        var ex = Assert.Throws<ArgumentException>(() => svc.SaveDecree(new ScheduledDecree
        {
            Text = "没选星期", Time = "08:00", Repeat = DecreeRepeatMode.Weekly, DaysOfWeek = new List<DayOfWeek>()
        }));
        Assert.True(ex.Message.Contains("星期"), "应提示至少选择一天");
        Assert.Null(DecreeSchedule.NextOccurrence(new ScheduledDecree { Time = "08:00", Repeat = DecreeRepeatMode.Weekly }, now));
        // 非法枚举值被过滤后也视为未选择
        var invalid = new ScheduledDecree { Time = "08:00", Repeat = DecreeRepeatMode.Weekly, DaysOfWeek = new List<DayOfWeek> { (DayOfWeek)99 } };
        Assert.Null(DecreeSchedule.NextOccurrence(invalid, now));
    }

    // =========================================================================
    // 4. 工作日（周一至周五）
    // =========================================================================

    [ClassPilotTest]
    public static void V116定时传旨_工作日跳过周末()
    {
        using var ws = new TempWorkspace();
        var now = new DateTime(2026, 12, 27, 12, 0, 0); // 周日
        var cap = new Capture();
        using var svc = new ScheduledDecreeService(ws.File("scheduled-decrees.json"), () => now, null, cap.Send);
        var item = svc.SaveDecree(new ScheduledDecree { Text = "工作日提醒", Time = "07:50", Repeat = DecreeRepeatMode.Weekdays });
        Assert.Equal(0, item.DaysOfWeek.Count, "工作日不保存具体星期列表");
        Assert.True(DecreeSchedule.IsWorkday(DayOfWeek.Monday) && DecreeSchedule.IsWorkday(DayOfWeek.Friday));
        Assert.False(DecreeSchedule.IsWorkday(DayOfWeek.Saturday) || DecreeSchedule.IsWorkday(DayOfWeek.Sunday));

        // 纯函数：周五 07:50 之后 → 跳过周六/周日 → 下周一 07:50
        Assert.Equal(new DateTime(2027, 1, 4, 7, 50, 0), DecreeSchedule.NextOccurrence(item, new DateTime(2027, 1, 1, 7, 50, 0))!.Value);
        // 周六 → 周一
        Assert.Equal(new DateTime(2027, 1, 4, 7, 50, 0), DecreeSchedule.NextOccurrence(item, new DateTime(2027, 1, 2, 10, 0, 0))!.Value);
        // 周日 07:50 之后 → 周一
        Assert.Equal(new DateTime(2026, 12, 28, 7, 50, 0), DecreeSchedule.NextOccurrence(item, new DateTime(2026, 12, 27, 12, 0, 0))!.Value);

        var weekdays = new List<DateOnly>();
        for (var day = new DateTime(2026, 12, 28); day <= new DateTime(2027, 1, 10); day = day.AddDays(1))
        {
            now = day.AddHours(7).AddMinutes(50).AddSeconds(10);
            var isWeekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            var fired = svc.CheckDue(now);
            if (isWeekend)
                Assert.Equal(0, fired, $"{day:yyyy-MM-dd} 是周末，工作日传旨不应触发");
            else
            {
                Assert.Equal(1, fired, $"{day:yyyy-MM-dd} 是工作日，应触发");
                weekdays.Add(DateOnly.FromDateTime(day));
            }
            // 周末中午再检查一次：也不应补发
            if (isWeekend)
            {
                now = day.AddHours(12);
                Assert.Equal(0, svc.CheckDue(now));
            }
        }
        Assert.Equal(10, weekdays.Count, "12-28 ~ 01-08 共 10 个工作日");
        Assert.True(weekdays.All(d => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)));
        Assert.Equal(10, cap.Requests.Count);
    }

    // =========================================================================
    // 5. 今天已过不触发 / 运行外错过不补发 / 启用开关
    // =========================================================================

    [ClassPilotTest]
    public static void V116定时传旨_今天已过不触发_运行外错过的时刻不补发()
    {
        using var ws = new TempWorkspace();
        var now = new DateTime(2026, 12, 26, 10, 0, 0);
        var cap = new Capture();
        using var svc = new ScheduledDecreeService(ws.File("scheduled-decrees.json"), () => now, null, cap.Send);
        var item = svc.SaveDecree(Daily("已过时的每天传旨", "09:00"));
        Assert.Equal(new DateTime(2026, 12, 27, 9, 0, 0), DecreeSchedule.NextOccurrence(item, now)!.Value, "今天 09:00 已过，下一次应是明天 09:00");
        Assert.Equal(0, svc.CheckDue(now), "今天已过不触发（服务刚创建）");
        Assert.Equal(0, svc.CheckDue(now.AddHours(8)), "今天已过不触发（当天更晚）");
        Assert.Equal(0, cap.Requests.Count, "创建当天不应补发已过的时刻");
        Assert.Equal(1, svc.CheckDue(new DateTime(2026, 12, 27, 9, 0, 0)), "次日的 09:00 到点应触发");
        Assert.Equal(0, svc.CheckDue(new DateTime(2026, 12, 27, 9, 0, 25)), "去重");
        Assert.Equal(1, cap.Requests.Count);

        // 持久化后模拟“应用未运行错过”：第二天 09:00 时应用没开，10:00 才启动 → 不补发，之后正常
        using var ws2 = new TempWorkspace();
        var file = ws2.File("scheduled-decrees.json");
        var cap2 = new Capture();
        var t0 = new DateTime(2026, 12, 26, 7, 0, 0);
        using (var first = new ScheduledDecreeService(file, () => t0, null, cap2.Send))
            first.SaveDecree(Daily("每天 09:00 的传旨", "09:00"));

        var t1 = new DateTime(2026, 12, 27, 10, 0, 0); // 12-27 09:00 已过才启动
        using var second = new ScheduledDecreeService(file, () => t1, null, cap2.Send);
        Assert.Equal(0, second.CheckDue(t1), "启动时已过点的传旨不补发");
        Assert.Equal(0, second.CheckDue(t1.AddSeconds(25)), "启动后 25 秒也不补发");
        Assert.Equal(0, second.CheckDue(new DateTime(2026, 12, 27, 23, 59, 50)), "当天稍晚也不补发");
        Assert.Equal(0, cap2.Requests.Count, "应用未运行时错过的时刻一条都不应补发");
        Assert.Equal(1, second.CheckDue(new DateTime(2026, 12, 28, 9, 0, 5)), "运行期间到点（次日 09:00:05）应触发");
        Assert.Equal(1, cap2.Requests.Count);
        // 应用关闭期间（12-29 09:00）再次错过，12-29 11:00 启动 → 不补发
        var t2 = new DateTime(2026, 12, 29, 11, 0, 0);
        using var third = new ScheduledDecreeService(file, () => t2, null, cap2.Send);
        Assert.Equal(0, third.CheckDue(t2));
        Assert.Equal(1, cap2.Requests.Count, "关闭期间错过的 12-29 09:00 不补发");
        Assert.Equal(1, third.CheckDue(new DateTime(2026, 12, 30, 9, 0, 0)));
        Assert.Equal(2, cap2.Requests.Count);
    }

    [ClassPilotTest]
    public static void V116定时传旨_停用不触发_重新启用后只在运行期间到点触发()
    {
        using var ws = new TempWorkspace();
        var now = new DateTime(2026, 12, 26, 8, 0, 0);
        var cap = new Capture();
        using var svc = new ScheduledDecreeService(ws.File("scheduled-decrees.json"), () => now, null, cap.Send);
        var item = svc.SaveDecree(Daily("停用的传旨", "09:00"));
        Assert.True(svc.SetEnabled(item.Id, false));
        Assert.False(svc.SetEnabled(item.Id, false), "重复设置同一状态应返回 false");
        now = new DateTime(2026, 12, 26, 9, 0, 10);
        Assert.Equal(0, svc.CheckDue(now), "停用项到点不触发");
        Assert.Equal(0, cap.Requests.Count);
        Assert.Equal(0, svc.CheckDue(new DateTime(2026, 12, 27, 9, 0, 5)), "停用项次日也不触发");

        now = new DateTime(2026, 12, 27, 9, 0, 30);
        Assert.True(svc.SetEnabled(item.Id, true));
        Assert.Equal(0, svc.CheckDue(now.AddSeconds(10)), "刚启用时今天 09:00 已过，不补发");
        Assert.Equal(0, cap.Requests.Count);
        Assert.Equal(1, svc.CheckDue(new DateTime(2026, 12, 28, 9, 0, 5)), "启用后下一个到点时刻触发");
        Assert.Equal(1, cap.Requests.Count);
        Assert.True(svc.GetDecree(item.Id)!.Enabled);

        // 再次停用后重启：停用状态应持久化
        Assert.True(svc.SetEnabled(item.Id, false));
        using var reloaded = new ScheduledDecreeService(ws.File("scheduled-decrees.json"), () => now, null, cap.Send);
        Assert.False(reloaded.GetDecree(item.Id)!.Enabled);
        Assert.Equal(0, reloaded.CheckDue(new DateTime(2026, 12, 29, 9, 0, 5)));
        Assert.Equal(1, cap.Requests.Count, "停用状态下重启后到点也不应发送");
    }

    // =========================================================================
    // 6. 已触发去重 / 时钟回拨 / 失败记录
    // =========================================================================

    [ClassPilotTest]
    public static void V116定时传旨_已触发去重_时钟回拨不重复_重启后同日不重复()
    {
        using var ws = new TempWorkspace();
        var file = ws.File("scheduled-decrees.json");
        var now = new DateTime(2026, 12, 26, 7, 0, 0);
        var cap = new Capture();
        var id = "";
        using (var svc = new ScheduledDecreeService(file, () => now, null, cap.Send))
        {
            id = svc.SaveDecree(Daily("去重测试", "08:00")).Id;
            Assert.Equal(1, svc.CheckDue(new DateTime(2026, 12, 26, 8, 0, 0)), "08:00 到点触发");
            Assert.Equal(0, svc.CheckDue(new DateTime(2026, 12, 26, 8, 0, 0)), "同一时刻重复调用不应再次触发");
            Assert.Equal(0, svc.CheckDue(new DateTime(2026, 12, 26, 8, 0, 25)), "25 秒后不应再次触发");
            Assert.Equal(1, cap.Requests.Count);
            Assert.Equal(new DateOnly(2026, 12, 26), svc.GetDecree(id)!.LastFiredDate);

            // 系统时钟回拨到 07:30（当天已发送过）：只重置基线，不触发任何项
            Assert.Equal(0, svc.CheckDue(new DateTime(2026, 12, 26, 7, 30, 0)), "时钟回拨当次不触发");
            now = new DateTime(2026, 12, 26, 8, 0, 30);
            Assert.Equal(0, svc.CheckDue(now), "回拨后再次走到 08:00：LastFiredDate 去重，不重复发送");
            Assert.Equal(1, cap.Requests.Count, "时钟回拨不应造成重复发送");
        }

        // 重启（数据文件保留 LastFiredDate=12-26）：同日不会重发；次日 08:00 正常触发
        now = new DateTime(2026, 12, 26, 8, 30, 0);
        using (var reloaded = new ScheduledDecreeService(file, () => now, null, cap.Send))
        {
            Assert.Equal(new DateOnly(2026, 12, 26), reloaded.GetDecree(id)!.LastFiredDate, "LastFiredDate 应持久化");
            Assert.Equal(0, reloaded.CheckDue(new DateTime(2026, 12, 26, 8, 30, 0)));
            // 即使把基线拨回当天 08:00 之前（模拟时钟异常后再次前进），也因 LastFiredDate 去重
            Assert.Equal(0, reloaded.CheckDue(new DateTime(2026, 12, 26, 7, 59, 0)), "回拨到 07:59 只重置基线");
            Assert.Equal(0, reloaded.CheckDue(new DateTime(2026, 12, 26, 8, 0, 10)), "同日同项已触发过：去重");
            Assert.Equal(1, cap.Requests.Count, "重启/回拨都不应重复发送");
        }
        now = new DateTime(2026, 12, 27, 7, 0, 0);
        using (var nextDay = new ScheduledDecreeService(file, () => now, null, cap.Send))
        {
            Assert.Equal(0, nextDay.CheckDue(new DateTime(2026, 12, 27, 7, 59, 59)));
            Assert.Equal(1, nextDay.CheckDue(new DateTime(2026, 12, 27, 8, 0, 5)), "次日 08:00 应触发");
            Assert.Equal(2, cap.Requests.Count);
            Assert.Equal(new DateOnly(2026, 12, 27), nextDay.GetDecree(id)!.LastFiredDate);
        }
    }

    [ClassPilotTest]
    public static void V116定时传旨_发送失败记录错误不标记已发送_同一次运行不刷屏重试_次日恢复()
    {
        using var ws = new TempWorkspace();
        var now = new DateTime(2026, 12, 26, 7, 0, 0);
        var cap = new Capture { Fail = _ => new InvalidOperationException("远端服务未启动") };
        using var svc = new ScheduledDecreeService(ws.File("scheduled-decrees.json"), () => now, null, cap.Send);
        var item = svc.SaveDecree(Daily("失败重试测试", "08:00"));

        now = new DateTime(2026, 12, 26, 8, 0, 5);
        Assert.Equal(0, svc.CheckDue(now), "发送抛异常时 CheckDue 不计成功、不抛出");
        var afterFail = svc.GetDecree(item.Id)!;
        Assert.Null(afterFail.LastFiredDate, "发送失败不应标记 LastFiredDate");
        Assert.Null(afterFail.LastFiredAt);
        Assert.Equal(now, afterFail.LastAttemptAt);
        Assert.True(afterFail.LastError.Contains("远端服务未启动"), "应记录失败原因");
        Assert.Equal(1, cap.Requests.Count);

        // 同一次运行内后续 tick 不重复尝试（避免每 25 秒刷屏）
        cap.Fail = null;
        Assert.Equal(0, svc.CheckDue(now.AddSeconds(25)), "同一次运行内失败项不重试");
        Assert.Equal(0, svc.CheckDue(new DateTime(2026, 12, 26, 8, 30, 0)));
        Assert.Equal(1, cap.Requests.Count, "失败后同一次运行不重复发送");

        // 次日 08:00 正常触发，成功后清空错误
        Assert.Equal(1, svc.CheckDue(new DateTime(2026, 12, 27, 8, 0, 5)), "次日应正常触发");
        var afterOk = svc.GetDecree(item.Id)!;
        Assert.Equal("", afterOk.LastError, "成功后应清空错误信息");
        Assert.Equal(new DateOnly(2026, 12, 27), afterOk.LastFiredDate);
        Assert.Equal(2, cap.Requests.Count);
    }

    // =========================================================================
    // 7. 消息模板 CRUD 与占位符
    // =========================================================================

    [ClassPilotTest]
    public static void V116消息模板_CRUD_持久化_占位符渲染()
    {
        using var ws = new TempWorkspace();
        var file = ws.File("scheduled-decrees.json");
        var now = new DateTime(2026, 12, 26, 7, 5, 0);
        var cap = new Capture();
        var svc = new ScheduledDecreeService(file, () => now, () => "高一(3)班", cap.Send);

        // Create
        var created = svc.SaveTemplate(new DecreeTemplate { Title = " 交作业提醒 ", Content = "请{班名}的同学在{日期}{时间}前交作业。—— {发件人}" });
        Assert.True(created.Id.Length > 0, "新建模板应分配 Id");
        Assert.Equal("交作业提醒", created.Title, "标题应去除首尾空白");
        Assert.Equal(now, created.CreatedAt);
        Assert.Equal(1, svc.Templates.Count);

        // Read + 占位符渲染
        var read = svc.GetTemplate(created.Id)!;
        Assert.Equal(created.Content, read.Content);
        Assert.Equal("请高一(3)班的同学在2026年12月26日07:05前交作业。—— 王老师", svc.RenderText(read.Content, "王老师"));
        Assert.Equal("请高一(3)班的同学在2026年12月26日07:05前交作业。—— ", svc.RenderText(read.Content));
        Assert.Equal("请同学在2026年12月26日07:05交", DecreeTemplateRenderer.Render("请{班名}同学在{日期}{时间}交", null, now));
        Assert.Equal("", DecreeTemplateRenderer.Render(null, "x", now));

        // Update（同 Id）
        now = now.AddMinutes(10);
        var updated = svc.SaveTemplate(new DecreeTemplate { Id = created.Id, Title = "交作业提醒（改）", Content = "新内容 {班名}" });
        Assert.Equal(created.Id, updated.Id);
        Assert.Equal(1, svc.Templates.Count, "更新不应新增一条");
        Assert.Equal("交作业提醒（改）", updated.Title);
        Assert.Equal(created.CreatedAt, updated.CreatedAt, "更新应保留创建时间");
        Assert.Equal(now, updated.UpdatedAt);
        Assert.Equal("新内容 高一(3)班", svc.RenderText(updated.Content));

        // 校验
        var titleEx = Assert.Throws<ArgumentException>(() => svc.SaveTemplate(new DecreeTemplate { Title = "  ", Content = "有内容" }));
        Assert.True(titleEx.Message.Contains("标题"));
        var contentEx = Assert.Throws<ArgumentException>(() => svc.SaveTemplate(new DecreeTemplate { Title = "有标题", Content = "  " }));
        Assert.True(contentEx.Message.Contains("内容"));

        // 多条按标题排序
        svc.SaveTemplate(new DecreeTemplate { Title = "A 模板", Content = "内容A" });
        svc.SaveTemplate(new DecreeTemplate { Title = "Z 模板", Content = "内容Z" });
        Assert.Equal(3, svc.Templates.Count);

        // 重启后仍在（roundtrip）
        var reloaded = new ScheduledDecreeService(file, () => now, () => "高一(3)班", cap.Send);
        Assert.Equal(3, reloaded.Templates.Count, "模板应持久化");
        var reloadedItem = reloaded.GetTemplate(created.Id)!;
        Assert.Equal("交作业提醒（改）", reloadedItem.Title);
        Assert.Equal("新内容 {班名}", reloadedItem.Content);
        Assert.Equal("新内容 高一(3)班", reloaded.RenderText(reloadedItem.Content));

        // Delete
        Assert.True(svc.DeleteTemplate(created.Id));
        Assert.False(svc.DeleteTemplate(created.Id), "重复删除返回 false");
        Assert.Null(svc.GetTemplate(created.Id));
        Assert.Equal(2, svc.Templates.Count);
        var afterDelete = new ScheduledDecreeService(file, () => now, null, cap.Send);
        Assert.Equal(2, afterDelete.Templates.Count, "删除应持久化");
        Assert.Equal("A 模板", afterDelete.Templates[0].Title);
        Assert.Equal("Z 模板", afterDelete.Templates[1].Title);
        svc.Dispose();
    }

    // =========================================================================
    // 8. 发件人 / 收件对象 → SendOutgoingMessage 映射
    // =========================================================================

    [ClassPilotTest]
    public static void V116定时传旨_发件人与收件对象映射到发送请求()
    {
        using var ws = new TempWorkspace();
        var now = new DateTime(2026, 12, 26, 7, 0, 0);
        var cap = new Capture();
        using var svc = new ScheduledDecreeService(ws.File("scheduled-decrees.json"), () => now, () => "高一(3)班", cap.Send);

        // 定向：多个收件人（含重复/空白）→ 去重后的 Id；发件人首尾空白去除；时间 "7:5" 规范为 "07:05"
        var targeted = svc.SaveDecree(new ScheduledDecree
        {
            Name = "叫课代表", Text = "请{班名}的课代表到办公室。", SenderName = " 王老师 ",
            ToAll = false, RecipientIds = new List<string> { "client-b", "client-a", "client-b", "  " },
            RecipientNames = new List<string> { "小B", "小A", "小B", "" },
            Time = "7:5", Repeat = DecreeRepeatMode.Daily, Enabled = true
        });
        Assert.Equal("王老师", targeted.SenderName);
        Assert.Equal("07:05", targeted.Time);
        Assert.False(targeted.ToAll);
        Assert.Equal(2, targeted.RecipientIds.Count);
        Assert.Equal("client-b", targeted.RecipientIds[0]);
        Assert.Equal("client-a", targeted.RecipientIds[1]);

        // 静态 Builder：渲染占位符 + 收件对象 + 发件人
        var request = ScheduledDecreeService.BuildSendRequest(targeted, now, "高一(3)班");
        Assert.Equal("请高一(3)班的课代表到办公室。", request.Text);
        Assert.Equal("王老师", request.SenderName);
        Assert.False(request.ToAll);
        Assert.Equal(2, request.RecipientIds.Count);
        Assert.Equal("client-b", request.RecipientIds[0]);
        Assert.Equal("client-a", request.RecipientIds[1]);
        Assert.Null(request.AttachmentPath);

        // 到点发送：SendHandler 收到的就是上述映射
        now = new DateTime(2026, 12, 26, 7, 5, 5);
        Assert.Equal(1, svc.CheckDue(now));
        Assert.Equal(1, cap.Requests.Count);
        Assert.Equal("请高一(3)班的课代表到办公室。", cap.Requests[0].Text);
        Assert.Equal("王老师", cap.Requests[0].SenderName);
        Assert.False(cap.Requests[0].ToAll);
        Assert.True(cap.Requests[0].RecipientIds.SequenceEqual(new[] { "client-b", "client-a" }));

        // 所有人：ToAll=true，即使表单带了收件人也会被清空
        var toAll = svc.SaveDecree(new ScheduledDecree
        {
            Text = "全体通知", SenderName = "", ToAll = true,
            RecipientIds = new List<string> { "x" }, RecipientNames = new List<string> { "X" },
            Time = "07:10", Repeat = DecreeRepeatMode.Daily
        });
        Assert.Equal(0, toAll.RecipientIds.Count);
        Assert.Equal(0, toAll.RecipientNames.Count);
        var allReq = ScheduledDecreeService.BuildSendRequest(toAll, now, "高一(3)班");
        Assert.True(allReq.ToAll);
        Assert.Equal(0, allReq.RecipientIds.Count);
        Assert.Equal("", allReq.SenderName, "发件人为空时保持旧行为（显示“主端”）");
        now = new DateTime(2026, 12, 26, 7, 10, 5);
        Assert.Equal(1, svc.CheckDue(now));
        Assert.True(cap.Requests[1].ToAll);
        Assert.Equal("全体通知", cap.Requests[1].Text);

        // 校验
        var noTarget = Assert.Throws<ArgumentException>(() => svc.SaveDecree(new ScheduledDecree { Text = "x", Time = "08:00", ToAll = false }));
        Assert.True(noTarget.Message.Contains("发送对象"));
        var noText = Assert.Throws<ArgumentException>(() => svc.SaveDecree(new ScheduledDecree { Text = "   ", Time = "08:00" }));
        Assert.True(noText.Message.Contains("内容"));
        var badTime = Assert.Throws<ArgumentException>(() => svc.SaveDecree(new ScheduledDecree { Text = "x", Time = "25:00" }));
        Assert.True(badTime.Message.Contains("HH:mm"));
        Assert.Throws<ArgumentException>(() => svc.SaveDecree(new ScheduledDecree { Text = "x", Time = "8:60" }));
        Assert.True(DecreeTime.TryParse("8:05", out var parsed) && parsed == new TimeSpan(8, 5, 0));
        Assert.False(DecreeTime.TryParse("abc", out _));
        Assert.Equal("08:05", DecreeTime.Normalize("8:5"));
    }

    [ClassPilotTest]
    public static void V116定时传旨_立即发送一次不影响定时计划()
    {
        using var ws = new TempWorkspace();
        var now = new DateTime(2026, 12, 26, 7, 0, 0);
        var cap = new Capture();
        using var svc = new ScheduledDecreeService(ws.File("scheduled-decrees.json"), () => now, () => "高一(3)班", cap.Send);
        var item = svc.SaveDecree(Daily("每日一句", "08:00"));

        var first = svc.SendNow(item.Id);
        Assert.NotNull(first);
        Assert.Equal(1, cap.Requests.Count);
        Assert.Equal("每日一句", cap.Requests[0].Text);
        Assert.Null(svc.GetDecree(item.Id)!.LastFiredDate, "立即发送不应占用当天定时");
        Assert.Equal(1, svc.CheckDue(new DateTime(2026, 12, 26, 8, 0, 5)), "到点仍应自动发送");
        Assert.Equal(2, cap.Requests.Count);
        svc.SendNow(item.Id);
        Assert.Equal(3, cap.Requests.Count);
        Assert.Equal(new DateOnly(2026, 12, 26), svc.GetDecree(item.Id)!.LastFiredDate);
        Assert.Throws<InvalidOperationException>(() => svc.SendNow("不存在"));
    }

    [ClassPilotTest]
    public static void V116定时传旨_消息存储带发件人字段_定向发送与旧数据兼容()
    {
        // 用临时目录的真实 RemoteMessageStore 验证 AddOutgoing 的可选 senderName 与 JSON 兼容
        using var ws = new TempWorkspace();
        var store = new RemoteMessageStore(ws.Dir);
        var toAll = store.AddOutgoing("给所有人的传旨", null, toAll: true, senderName: "王老师");
        Assert.Equal("out", toAll.Direction);
        Assert.Equal("主端", toAll.Sender, "旧的 Sender 字段保持不变");
        Assert.Equal("王老师", toAll.SenderName);
        Assert.True(toAll.ToAll);

        var targeted = store.AddOutgoing("只给小明", null, toAll: false, recipientIds: new[] { "client-a" }, recipientNames: new[] { "小明" }, senderName: "班主任");
        Assert.Equal("班主任", targeted.SenderName);
        Assert.False(targeted.ToAll);
        Assert.Equal(1, targeted.RecipientIds.Count);
        Assert.Equal("client-a", targeted.RecipientIds[0]);
        Assert.True(RemoteMessageStore.IsVisibleToClient(targeted, "client-a"));
        Assert.False(RemoteMessageStore.IsVisibleToClient(targeted, "client-b"), "定向消息只对指定远端可见");

        // 旧调用方式（不带 senderName）仍可用，SenderName 为空
        var legacyCall = store.AddOutgoing("旧调用", null, toAll: true);
        Assert.Equal("", legacyCall.SenderName);
        Assert.Equal("主端", legacyCall.Sender);

        // 重启后字段保留
        var reloaded = new RemoteMessageStore(ws.Dir);
        var list = reloaded.GetAfter(0);
        Assert.Equal(3, list.Count);
        Assert.Equal("王老师", list[0].SenderName);
        Assert.Equal("班主任", list[1].SenderName);
        Assert.Equal("", list[2].SenderName);

        // 旧 JSON（没有 senderName / senderId 字段）加载兼容：发件人为空 → 显示回退“主端”
        using var ws2 = new TempWorkspace();
        File.WriteAllText(Path.Combine(ws2.Dir, "remote-messages.json"),
            "[{\"id\":1,\"direction\":\"out\",\"sender\":\"主端\",\"text\":\"旧版主端消息\",\"time\":\"2026-12-20T08:00:00\",\"toAll\":true}]",
            Encoding.UTF8);
        var fromOld = new RemoteMessageStore(ws2.Dir);
        var oldList = fromOld.GetAfter(0);
        Assert.Equal(1, oldList.Count);
        Assert.Equal("", oldList[0].SenderName, "旧 JSON 没有 senderName 时为空");
        Assert.Equal("主端", oldList[0].Sender);
        Assert.Equal("旧版主端消息", oldList[0].Text);
        Assert.True(RemoteMessageStore.IsVisibleToClient(oldList[0], "any-client"), "旧版主端消息仍对所有人可见");
    }

    // =========================================================================
    // 9. 存储 roundtrip / 旧数据 / 损坏容错
    // =========================================================================

    [ClassPilotTest]
    public static void V116定时传旨_存储Roundtrip字段完整_camelCase()
    {
        using var ws = new TempWorkspace();
        var file = ws.File("scheduled-decrees.json");
        var now = new DateTime(2026, 12, 26, 9, 30, 0);
        var cap = new Capture();
        ScheduledDecree saved;
        using (var svc = new ScheduledDecreeService(file, () => now, null, cap.Send))
        {
            saved = svc.SaveDecree(new ScheduledDecree
            {
                Name = "周五班会", Text = "班会主题：{班名}", SenderName = "班主任", ToAll = false,
                RecipientIds = new List<string> { "c1", "c2" }, RecipientNames = new List<string> { "小明", "小红" },
                Time = "15:40", Repeat = DecreeRepeatMode.Weekly,
                DaysOfWeek = new List<DayOfWeek> { DayOfWeek.Saturday }, Enabled = true
            });
            svc.SaveTemplate(new DecreeTemplate { Title = "模板一", Content = "内容一" });
            // 到点触发一次，写回 LastFiredDate/LastFiredAt
            now = new DateTime(2026, 12, 26, 15, 40, 5);
            Assert.Equal(1, svc.CheckDue(now));
        }
        var raw = File.ReadAllText(file, Encoding.UTF8);
        Assert.True(raw.Contains("\"senderName\": \"班主任\""), "JSON 应使用 camelCase 的 senderName 字段");
        Assert.True(raw.Contains("\"recipientIds\""), "JSON 应保存 recipientIds");
        Assert.True(raw.Contains("\"templates\""), "JSON 应保存 templates");
        Assert.False(File.Exists(file + ".tmp"), "原子写完成后不应遗留 .tmp");

        var reloaded = new ScheduledDecreeService(file, () => now, null, cap.Send);
        var d = reloaded.GetDecree(saved.Id)!;
        Assert.Equal("周五班会", d.Name);
        Assert.Equal("班会主题：{班名}", d.Text);
        Assert.Equal("班主任", d.SenderName);
        Assert.False(d.ToAll);
        Assert.True(d.RecipientIds.SequenceEqual(new[] { "c1", "c2" }));
        Assert.True(d.RecipientNames.SequenceEqual(new[] { "小明", "小红" }));
        Assert.Equal("15:40", d.Time);
        Assert.Equal(DecreeRepeatMode.Weekly, d.Repeat);
        Assert.Null(d.OnceDate);
        Assert.True(d.DaysOfWeek.SequenceEqual(new[] { DayOfWeek.Saturday }));
        Assert.True(d.Enabled);
        Assert.Equal(new DateOnly(2026, 12, 26), d.LastFiredDate);
        Assert.Equal(new DateTime(2026, 12, 26, 15, 40, 5), d.LastFiredAt);
        Assert.Equal(saved.CreatedAt, d.CreatedAt);
        Assert.Equal(1, reloaded.Templates.Count);
        Assert.Equal("模板一", reloaded.Templates[0].Title);
        // 当天已触发过的持久化项重启后不重复
        Assert.Equal(0, reloaded.CheckDue(new DateTime(2026, 12, 26, 15, 40, 30)));
        Assert.Equal(1, cap.Requests.Count);
    }

    [ClassPilotTest]
    public static void V116定时传旨_旧数据缺字段与坏数据容错()
    {
        using var ws = new TempWorkspace();
        var file = ws.File("scheduled-decrees.json");
        var now = new DateTime(2026, 12, 26, 7, 0, 0);
        var cap = new Capture();

        // 旧/最小数据：只有 id/text/time/repeat 与模板的 id/title/content，缺 SenderName/ToAll/Enabled/DaysOfWeek/RecipientIds 等
        File.WriteAllText(file,
            "{\"version\":1,\"decrees\":[{\"id\":\"old1\",\"text\":\"旧数据传旨\",\"time\":\"07:30\",\"repeat\":\"daily\"}," +
            "{\"id\":\"badtime\",\"text\":\"非法时间\",\"time\":\"not-a-time\",\"repeat\":\"daily\",\"enabled\":true}]," +
            "\"templates\":[{\"id\":\"t1\",\"title\":\"旧模板\",\"content\":\"旧内容\"}]}",
            Encoding.UTF8);
        using var svc = new ScheduledDecreeService(file, () => now, null, cap.Send);
        Assert.Equal(2, svc.Decrees.Count, "两条定时传旨都应能读出");
        var old = svc.GetDecree("old1")!;
        Assert.Equal("", old.SenderName, "缺 senderName → 空（显示回退“主端”）");
        Assert.True(old.ToAll, "缺 toAll → 默认所有人");
        Assert.True(old.Enabled, "缺 enabled → 默认启用");
        Assert.Equal("", old.Name);
        Assert.Equal(0, old.RecipientIds.Count);
        Assert.Equal(DecreeRepeatMode.Daily, old.Repeat);
        Assert.Null(old.LastFiredDate);
        Assert.Equal(1, svc.Templates.Count);
        Assert.Equal("旧模板", svc.Templates[0].Title);
        Assert.Equal("旧内容", svc.Templates[0].Content);

        // 非法时间项被安全跳过，不影响其它项到点触发
        Assert.Null(DecreeSchedule.NextOccurrence(svc.GetDecree("badtime")!, now));
        now = new DateTime(2026, 12, 26, 7, 30, 5);
        Assert.Equal(1, svc.CheckDue(now), "旧数据项到点应触发；非法时间项被跳过");
        Assert.Equal(1, cap.Requests.Count);
        Assert.Equal("旧数据传旨", cap.Requests[0].Text);
        Assert.Equal("", cap.Requests[0].SenderName);
        Assert.True(cap.Requests[0].ToAll);
        Assert.Equal("old1", svc.Decrees.First(d => d.LastFiredDate != null).Id);

        // 损坏 JSON：不抛异常，从空数据开始；之后仍可保存
        using var ws2 = new TempWorkspace();
        var badFile = ws2.File("scheduled-decrees.json");
        File.WriteAllText(badFile, "{ not valid json !!!", Encoding.UTF8);
        using var fromCorrupt = new ScheduledDecreeService(badFile, () => now, null, cap.Send);
        Assert.Equal(0, fromCorrupt.Decrees.Count);
        Assert.Equal(0, fromCorrupt.Templates.Count);
        Assert.Equal(0, fromCorrupt.CheckDue(now));
        fromCorrupt.SaveDecree(Daily("损坏后新建", "08:00"));
        Assert.Equal(1, fromCorrupt.Decrees.Count);
        var repaired = new ScheduledDecreeService(badFile, () => now, null, cap.Send);
        Assert.Equal(1, repaired.Decrees.Count, "重新保存后应可从有效 JSON 重新读取");

        // null 列表 / 文件不存在：不抛异常
        using var ws3 = new TempWorkspace();
        var nullFile = ws3.File("scheduled-decrees.json");
        File.WriteAllText(nullFile, "{\"decrees\":null,\"templates\":null}", Encoding.UTF8);
        using var fromNull = new ScheduledDecreeService(nullFile, () => now, null, cap.Send);
        Assert.Equal(0, fromNull.Decrees.Count);
        Assert.Equal(0, fromNull.Templates.Count);
        using var fromMissing = new ScheduledDecreeService(ws3.File("missing.json"), () => now, null, cap.Send);
        Assert.Equal(0, fromMissing.Decrees.Count);
        Assert.Equal(0, fromMissing.Templates.Count);
    }

    [ClassPilotTest]
    public static void V116定时传旨_默认时间与常量_定时器周期在20到30秒()
    {
        Assert.True(ScheduledDecreeService.CheckInterval >= TimeSpan.FromSeconds(20) && ScheduledDecreeService.CheckInterval <= TimeSpan.FromSeconds(30),
            "轻量定时器检查间隔应在 20–30 秒之间");
        var d = new ScheduledDecree();
        Assert.True(d.Enabled);
        Assert.True(d.ToAll);
        Assert.Equal(0, d.RecipientIds.Count);
        Assert.Equal("", d.SenderName);
        Assert.Equal(DecreeRepeatMode.Daily, d.Repeat);
        Assert.Equal(DecreeRepeatMode.Once, (DecreeRepeatMode)0);
        Assert.Equal(DecreeRepeatMode.Daily, (DecreeRepeatMode)1);
        Assert.Equal(DecreeRepeatMode.Weekly, (DecreeRepeatMode)2);
        Assert.Equal(DecreeRepeatMode.Weekdays, (DecreeRepeatMode)3);

        // Clone 深拷贝：改副本不影响原对象
        var src = new ScheduledDecree { RecipientIds = new List<string> { "a" }, DaysOfWeek = new List<DayOfWeek> { DayOfWeek.Monday }, RecipientNames = new List<string> { "A" } };
        var copy = src.Clone();
        copy.RecipientIds.Add("b"); copy.DaysOfWeek.Add(DayOfWeek.Tuesday); copy.RecipientNames.Add("B"); copy.Text = "changed";
        Assert.Equal(1, src.RecipientIds.Count);
        Assert.Equal(1, src.DaysOfWeek.Count);
        Assert.Equal(1, src.RecipientNames.Count);
        Assert.Equal("", src.Text);

        // Start/Stop/Dispose 可重复调用不抛异常（不实际等待定时器）
        using var ws = new TempWorkspace();
        var svc = new ScheduledDecreeService(ws.File("scheduled-decrees.json"), () => Xmas2026, null, new Capture().Send);
        svc.Start();
        Assert.True(svc.IsStarted);
        svc.Start();
        svc.Stop();
        Assert.False(svc.IsStarted);
        svc.Dispose();
        svc.Dispose();
    }
}
