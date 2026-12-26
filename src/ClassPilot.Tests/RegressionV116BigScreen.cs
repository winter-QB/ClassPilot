using System.Reflection;
using System.Text;
using ClassPilot.Core.BigScreen;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Models;
using ClassPilot.Core.Remote;
using ClassPilot.Core.Settings;
using ClassPilot.Views;

namespace ClassPilot.Tests;

/// <summary>
/// v1.16.0 教室大屏（仪表盘 Pro Max）回归测试：
/// 时段解析/重叠、跨午夜、自动进入/退出状态机（手动退出本轮不重弹、下一时段恢复、午间字段读取）、
/// board-settings.json 持久化、IPC --cmd bigscreen 路由、窗口类与 XAML 必备要素、消息摘要/最近消息查找。
/// </summary>
public static class RegressionV116BigScreen
{
    private static readonly DateTime Day = new(2026, 12, 28, 0, 0, 0); // 周一

    private static DateTime At(int hour, int minute, int second = 0) => Day.AddHours(hour).AddMinutes(minute).AddSeconds(second);

    private static BigScreenSettings WithSlots(params BigScreenSlot[] slots) => new()
    {
        Enabled = true,
        LunchAuto = false,
        Slots = slots.ToList()
    };

    private static BigScreenSlot Slot(string name, string start, string end, bool enabled = true, string? id = null) => new()
    {
        Id = id ?? Guid.NewGuid().ToString("N"),
        Name = name,
        Start = start,
        End = end,
        Enabled = enabled
    };

    private static string TempDir(string tag)
    {
        var dir = Path.Combine(Path.GetTempPath(), "classpilot-v116-bigscreen-tests", tag + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    // =========================================================================
    // 1. 时间解析 / 格式化
    // =========================================================================

    [ClassPilotTest]
    public static void 大屏时间_解析合法与非法HHmm()
    {
        Assert.True(BigScreenTime.TryParse("07:20", out var a));
        Assert.Equal(new TimeSpan(7, 20, 0), a);
        Assert.True(BigScreenTime.TryParse("7:05", out var b));
        Assert.Equal(new TimeSpan(7, 5, 0), b);
        Assert.True(BigScreenTime.TryParse(" 23:59 ", out var c));
        Assert.Equal(new TimeSpan(23, 59, 0), c);
        // 全角冒号也接受
        Assert.True(BigScreenTime.TryParse("12：05", out var fullWidth));
        Assert.Equal(new TimeSpan(12, 5, 0), fullWidth);
        Assert.True(BigScreenTime.TryParse("00:00", out var zero));
        Assert.Equal(TimeSpan.Zero, zero);

        foreach (var bad in new[] { null, "", "  ", "24:00", "25:10", "12:60", "12:5:0", "abc", "12", ":30", "12:", "-1:00", "1 2:00", "1200" })
            Assert.False(BigScreenTime.TryParse(bad, out _), $"非法时间不应解析成功：{bad ?? "<null>"}");

        Assert.Equal("07:20", BigScreenTime.Format(new TimeSpan(7, 20, 0)));
        Assert.Equal("00:05", BigScreenTime.Format(new TimeSpan(0, 5, 59)));
        Assert.Equal("23:59", BigScreenTime.Format(new TimeSpan(23, 59, 0)));
        Assert.Equal("07:20", BigScreenTime.Normalize("7:20", "00:00"));
        Assert.Equal("09:30", BigScreenTime.Normalize("bad", "09:30"));
        Assert.Equal("09:30", BigScreenTime.Normalize(null, "09:30"));
    }

    // =========================================================================
    // 2. 设置模型 Normalize
    // =========================================================================

    [ClassPilotTest]
    public static void 大屏设置_默认值与Normalize收敛()
    {
        var defaults = new BigScreenSettings();
        Assert.True(defaults.Enabled, "自动进入总开关默认开启");
        Assert.True(defaults.LunchAuto, "午间自动默认开启");
        Assert.Equal(0, defaults.Slots.Count);

        var s = new BigScreenSettings
        {
            Slots = new List<BigScreenSlot>
            {
                new() { Id = "", Name = "  早读看板  ", Start = "7:20", End = "07:40", Enabled = true },
                new() { Id = "dup", Name = null!, Start = "bad", End = "25:00", Enabled = false },
                new() { Id = "dup", Name = new string('长', 60), Start = "12:05", End = "12:50", Enabled = true },
                new() { Id = null!, Name = "", Start = "17:25", End = "17:35", Enabled = true },
                null!
            }
        };
        s.Normalize();

        Assert.Equal(4, s.Slots.Count, "null 条目应被移除");
        Assert.Equal("早读看板", s.Slots[0].Name);
        Assert.Equal("07:20", s.Slots[0].Start);
        Assert.Equal("07:40", s.Slots[0].End);
        Assert.True(s.Slots[0].Id.Length > 0, "空 Id 应补齐");
        Assert.Equal("08:00", s.Slots[1].Start, "非法开始时间回退默认");
        Assert.Equal("08:40", s.Slots[1].End, "非法结束时间回退默认");
        Assert.Equal("", s.Slots[1].Name ?? "", "名称为 null 归一为空串（允许匿名时段）");
        Assert.Equal(40, s.Slots[2].Name.Length, "名称截断到 40 字");
        var ids = s.Slots.Select(x => x.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count(), "Id 去重");
        Assert.True(s.Slots[2].Id != s.Slots[1].Id, "重复 Id 只保留第一个，另一个重新生成");

        // 超过上限截断
        var many = new BigScreenSettings { Slots = Enumerable.Range(0, BigScreenSettings.MaxSlots + 5).Select(i => new BigScreenSlot { Name = "T" + i }).ToList() };
        many.Normalize();
        Assert.Equal(BigScreenSettings.MaxSlots, many.Slots.Count);

        // Clone 深拷贝
        var clone = s.Clone();
        clone.Slots[0].Name = "改";
        Assert.Equal("早读看板", s.Slots[0].Name);
    }

    // =========================================================================
    // 3. 午间字段读取（AppSettings.LunchStartTime / LunchEndTime）
    // =========================================================================

    [ClassPilotTest]
    public static void 大屏午间_读取AppSettings午间字段并随设置变化()
    {
        var app = new AppSettings();
        Assert.Equal("12:05", app.LunchStartTime, "午间开始默认 12:05");
        Assert.Equal("12:50", app.LunchEndTime, "午间结束默认 12:50");

        // 用户可自定义午间时段；Normalize 把非法值回退默认
        app.LunchStartTime = "11:55";
        app.LunchEndTime = "12:45";
        app.Normalize();
        Assert.Equal("11:55", app.LunchStartTime);
        Assert.Equal("12:45", app.LunchEndTime);

        app.LunchStartTime = "25:99";
        app.LunchEndTime = "abc";
        app.Normalize();
        Assert.Equal("12:05", app.LunchStartTime);
        Assert.Equal("12:50", app.LunchEndTime);

        var settings = new BigScreenSettings { LunchAuto = true };
        var windows = BigScreenSchedule.ResolveWindows(settings, app.LunchStartTime, app.LunchEndTime);
        Assert.Equal(1, windows.Count);
        Assert.True(windows[0].IsLunch);
        Assert.Equal("lunch", windows[0].Key);
        Assert.Equal(new TimeSpan(12, 5, 0), windows[0].Start);
        Assert.Equal(new TimeSpan(12, 50, 0), windows[0].End);
        Assert.True(windows[0].IsActiveAt(At(12, 5)));
        Assert.True(windows[0].IsActiveAt(At(12, 49, 59)));
        Assert.False(windows[0].IsActiveAt(At(12, 50)));
        Assert.False(windows[0].IsActiveAt(At(12, 4, 59)));

        // 应用设置变化后解析结果随之变化（服务用委托实时读取）
        app.LunchStartTime = "11:50";
        app.LunchEndTime = "12:10";
        var changed = BigScreenSchedule.ResolveWindows(settings, app.LunchStartTime, app.LunchEndTime);
        Assert.Equal(new TimeSpan(11, 50, 0), changed[0].Start);
        Assert.False(changed[0].IsActiveAt(At(12, 20)));

        // 午间自动关闭 → 不含午间时段
        settings.LunchAuto = false;
        Assert.Equal(0, BigScreenSchedule.ResolveWindows(settings, "12:05", "12:50").Count);

        // 午间字段非法/相同 → 不产生午间时段
        Assert.Equal(0, BigScreenSchedule.ResolveWindows(new BigScreenSettings { LunchAuto = true }, "bad", "12:50").Count);
        Assert.Equal(0, BigScreenSchedule.ResolveWindows(new BigScreenSettings { LunchAuto = true }, "12:05", "12:05").Count);
        // 跨午夜午间也可解析（结束早于开始）
        var cross = BigScreenSchedule.ResolveWindows(new BigScreenSettings { LunchAuto = true }, "23:30", "00:20");
        Assert.Equal(1, cross.Count);
        Assert.True(cross[0].WrapsMidnight);
    }

    // =========================================================================
    // 4. 自定义时段解析：名称为空、禁用、无效
    // =========================================================================

    [ClassPilotTest]
    public static void 大屏时段解析_空名称回退_禁用与无效时段被忽略()
    {
        var s = new BigScreenSettings
        {
            LunchAuto = true,
            Slots = new List<BigScreenSlot>
            {
                Slot("早读看板", "07:20", "07:40"),                 // 0：正常
                Slot("   ", "12:05", "12:50"),                      // 1：空白名称 → 自定义时段 2
                Slot("停用时段", "09:00", "09:30", enabled: false), // 2：停用 → 忽略（但它仍占条目序号）
                Slot("相同起止", "10:00", "10:00"),                 // 3：起止相同 → 忽略
                Slot("非法时间", "25:00", "26:00"),                 // 4：非法 → 忽略
                Slot("", "17:25", "17:35")                          // 5：空名称 → 自定义时段 6
            }
        };
        var windows = BigScreenSchedule.ResolveWindows(s, "12:05", "12:50");
        Assert.Equal(4, windows.Count); // 午间 + 早读 + 自定义2 + 自定义6
        Assert.True(windows[0].IsLunch);
        Assert.Equal("午间时段", windows[0].Name);
        Assert.Equal("早读看板", windows[1].Name);
        Assert.Equal("自定义时段 2", windows[2].Name, "名称为空按条目序号命名（从 1 开始）");
        Assert.Equal(new TimeSpan(12, 5, 0), windows[2].Start);
        Assert.Equal("自定义时段 6", windows[3].Name);
        Assert.Equal(new TimeSpan(17, 25, 0), windows[3].Start);
        Assert.Equal(4, windows.Select(w => w.Key).Distinct().Count(), "每个时段键唯一");

        // 午间与自定义同名时间：仍然只有午间一个 key=lunch
        Assert.Equal("lunch", windows[0].Key);

        // settings 为 null 安全
        Assert.Equal(0, BigScreenSchedule.ResolveWindows(null, "12:05", "12:50").Count);
        Assert.Null(BigScreenSchedule.ChooseActive(null, At(12, 10)));
        Assert.Equal(0, BigScreenSchedule.FindOverlaps(null).Count);
    }

    // =========================================================================
    // 5. 跨午夜归属
    // =========================================================================

    [ClassPilotTest]
    public static void 大屏时段_跨午夜归属同一轮()
    {
        var w = new BigScreenInterval("night", "晚自习", new TimeSpan(23, 0, 0), new TimeSpan(0, 30, 0), false, 100);
        Assert.True(w.WrapsMidnight);
        Assert.True(w.IsActiveAt(At(23, 30)));
        Assert.True(w.IsActiveAt(At(0, 15)));
        Assert.True(w.IsActiveAt(At(23, 0)));
        Assert.False(w.IsActiveAt(At(0, 30)));
        Assert.False(w.IsActiveAt(At(22, 59, 59)));
        Assert.False(w.IsActiveAt(At(12, 0)));

        var before = w.Occurrence(At(23, 30));
        var after = w.Occurrence(Day.AddDays(1).AddMinutes(15)); // 次日 00:15，属于前一天 23:00 开始的那一轮
        Assert.Equal(At(23, 0), before.Start);
        Assert.Equal(Day.AddDays(1).AddMinutes(30), before.End);
        Assert.Equal(before.Start, after.Start, "午夜前后属于同一轮");
        Assert.Equal(before.End, after.End);
        Assert.Equal(w.InstanceKey(At(23, 30)), w.InstanceKey(Day.AddDays(1).AddMinutes(15)), "跨午夜 InstanceKey 相同");
        // 当天 00:15 属于“昨天 23:00”开始的那一轮，而不是当天 23:00 的未来一轮
        Assert.Equal(Day.AddDays(-1).AddHours(23), w.Occurrence(At(0, 15)).Start);
        Assert.True(w.InstanceKey(At(0, 15)) != w.InstanceKey(At(23, 30)), "同一天凌晨与晚上分属不同轮次");
        Assert.True(w.InstanceKey(At(23, 30)) != w.InstanceKey(Day.AddDays(1).AddHours(23)), "第二天晚上是新一轮");

        // 非跨午夜时段
        var plain = new BigScreenInterval("a", "早读", new TimeSpan(7, 20, 0), new TimeSpan(7, 40, 0), false, 100);
        Assert.False(plain.WrapsMidnight);
        var occ = plain.Occurrence(At(7, 30));
        Assert.Equal(At(7, 20), occ.Start);
        Assert.Equal(At(7, 40), occ.End);
    }

    // =========================================================================
    // 6. 重叠检测 / 唯一选择
    // =========================================================================

    [ClassPilotTest]
    public static void 大屏时段_重叠检测与重叠时只选一个()
    {
        var a = new BigScreenInterval("a", "A", new TimeSpan(7, 0, 0), new TimeSpan(8, 0, 0), false, 100);
        var b = new BigScreenInterval("b", "B", new TimeSpan(7, 30, 0), new TimeSpan(8, 30, 0), false, 101);
        var adjacent = new BigScreenInterval("c", "C", new TimeSpan(8, 0, 0), new TimeSpan(9, 0, 0), false, 102);
        var wrap = new BigScreenInterval("w", "W", new TimeSpan(23, 0, 0), new TimeSpan(1, 0, 0), false, 103);
        var early = new BigScreenInterval("e", "E", new TimeSpan(0, 30, 0), new TimeSpan(2, 0, 0), false, 104);
        var sameAsWrap = new BigScreenInterval("s", "S", new TimeSpan(23, 0, 0), new TimeSpan(1, 0, 0), true, 0);

        Assert.True(BigScreenSchedule.Overlaps(a, b));
        Assert.False(BigScreenSchedule.Overlaps(a, adjacent), "首尾相接不算重叠");
        Assert.True(BigScreenSchedule.Overlaps(b, adjacent), "B(07:30–08:30) 与 C(08:00–09:00) 重叠");
        Assert.True(BigScreenSchedule.Overlaps(wrap, early), "跨午夜时段与凌晨时段重叠");
        Assert.True(BigScreenSchedule.Overlaps(wrap, sameAsWrap));
        Assert.True(BigScreenSchedule.Overlaps(early, wrap), "重叠检测对称");

        var list = new List<BigScreenInterval> { a, b, adjacent, wrap, early };
        var overlaps = BigScreenSchedule.FindOverlaps(list);
        Assert.True(overlaps.Contains((0, 1)), "A 与 B 重叠");
        Assert.False(overlaps.Contains((0, 2)), "A 与相邻 C 不重叠");
        Assert.True(overlaps.Contains((1, 2)), "B 与 C 重叠");
        Assert.True(overlaps.Contains((3, 4)), "跨午夜与凌晨重叠");

        // 重叠时只选开始最早的一个；同时开始午间优先
        Assert.Equal("a", BigScreenSchedule.ChooseActive(list, At(7, 45))!.Value.Key);
        Assert.Equal("b", BigScreenSchedule.ChooseActive(list, At(8, 15))!.Value.Key);
        Assert.Null(BigScreenSchedule.ChooseActive(list, At(12, 0)));
        var tie = new List<BigScreenInterval>
        {
            new("custom", "自定义", new TimeSpan(12, 0, 0), new TimeSpan(13, 0, 0), false, 100),
            new("lunch", "午间", new TimeSpan(12, 0, 0), new TimeSpan(12, 50, 0), true, 0)
        };
        Assert.Equal("lunch", BigScreenSchedule.ChooseActive(tie, At(12, 10))!.Value.Key, "同时开始午间优先");
    }

    // =========================================================================
    // 7. 自动逻辑：进入 / 保持 / 时段结束退出 / 去重
    // =========================================================================

    [ClassPilotTest]
    public static void 自动逻辑_进入_去重_时段结束退出()
    {
        var logic = new BigScreenAutoLogic();
        var windows = BigScreenSchedule.ResolveWindows(WithSlots(Slot("早读看板", "07:20", "07:40")), null, null);
        Assert.Equal(1, windows.Count);

        Assert.Equal(BigScreenTickAction.None, logic.Tick(At(7, 19, 59), windows, true).Action);
        Assert.False(logic.IsOpen);

        var enter = logic.Tick(At(7, 20, 0), windows, true);
        Assert.Equal(BigScreenTickAction.Enter, enter.Action, "开始时刻（含）进入");
        Assert.Equal("早读看板", enter.Window!.Value.Name);
        Assert.True(logic.IsOpen);
        Assert.True(logic.AutoOpened);

        Assert.Equal(BigScreenTickAction.None, logic.Tick(At(7, 20, 1), windows, true).Action, "已打开时不重复进入");
        Assert.Equal(BigScreenTickAction.None, logic.Tick(At(7, 30), windows, true).Action);
        Assert.True(logic.IsOpen);
        Assert.Equal(BigScreenTickAction.None, logic.Tick(At(7, 39, 59), windows, true).Action);

        var exit = logic.Tick(At(7, 40, 0), windows, true);
        Assert.Equal(BigScreenTickAction.Exit, exit.Action, "结束时刻（不含）自动退出");
        Assert.False(logic.IsOpen);
        Assert.False(logic.AutoOpened);

        Assert.Equal(BigScreenTickAction.None, logic.Tick(At(7, 40, 5), windows, true).Action, "退出后不重复退出/进入");
        Assert.Equal(BigScreenTickAction.None, logic.Tick(At(23, 0), windows, true).Action);
    }

    [ClassPilotTest]
    public static void 自动逻辑_总开关关闭只关闭自动窗口_手动窗口不受影响()
    {
        var windows = BigScreenSchedule.ResolveWindows(WithSlots(Slot("早读看板", "07:20", "07:40")), null, null);

        // 自动打开的窗口：关闭总开关 → 自动退出
        var auto = new BigScreenAutoLogic();
        Assert.Equal(BigScreenTickAction.Enter, auto.Tick(At(7, 25), windows, true).Action);
        var exit = auto.Tick(At(7, 26), windows, false);
        Assert.Equal(BigScreenTickAction.Exit, exit.Action);
        Assert.False(auto.IsOpen);
        // 总开关关闭期间不会再自动进入
        Assert.Equal(BigScreenTickAction.None, auto.Tick(At(7, 27), windows, false).Action);
        Assert.Equal(BigScreenTickAction.Enter, auto.Tick(At(7, 28), windows, true).Action, "总开关重新打开后可进入");

        // 手动打开的大屏：时段结束/总开关关闭都不应强制关闭
        var manual = new BigScreenAutoLogic();
        manual.NotifyManualOpen();
        Assert.True(manual.IsOpen);
        Assert.False(manual.AutoOpened);
        Assert.Equal(BigScreenTickAction.None, manual.Tick(At(7, 25), windows, true).Action, "手动打开不重复进入");
        Assert.Equal(BigScreenTickAction.None, manual.Tick(At(7, 41), windows, true).Action, "手动打开不随时段结束关闭");
        Assert.True(manual.IsOpen);
        Assert.Equal(BigScreenTickAction.None, manual.Tick(At(7, 42), windows, false).Action, "手动打开不因总开关关闭");
        Assert.True(manual.IsOpen);
        Assert.Equal(BigScreenTickAction.None, manual.Tick(At(8, 0), windows, true).Action, "手动大屏不会因之后时段而变自动");
        Assert.True(manual.IsOpen);
    }

    // =========================================================================
    // 8. 手动退出本轮不重弹 / 下一时段恢复
    // =========================================================================

    [ClassPilotTest]
    public static void 自动逻辑_手动退出本轮不重弹_下一时段重置()
    {
        var windows = BigScreenSchedule.ResolveWindows(WithSlots(
            Slot("早读看板", "07:20", "07:40"),
            Slot("放学前总结", "17:25", "17:35")), null, null);
        var logic = new BigScreenAutoLogic();

        Assert.Equal(BigScreenTickAction.Enter, logic.Tick(At(7, 20), windows, true).Action);
        // 用户 07:30 手动退出（Esc / 退出按钮）
        var closed = logic.NotifyClosed(At(7, 30), windows);
        Assert.False(logic.IsOpen);
        Assert.Equal(At(7, 40), logic.SuppressedUntil, "抑制到本轮时段结束");
        Assert.True(closed.Reason.Contains("07:40"), "给出抑制提示：" + closed.Reason);
        // 本轮剩余时间不再自动弹出
        for (var m = 31; m <= 39; m++)
            Assert.Equal(BigScreenTickAction.None, logic.Tick(At(7, m), windows, true).Action, $"07:{m} 不应重弹");
        Assert.Equal(BigScreenTickAction.None, logic.Tick(At(7, 40), windows, true).Action);
        Assert.Equal(BigScreenTickAction.None, logic.Tick(At(7, 41), windows, true).Action);

        // 下一个时段（不是同一轮）→ 正常自动进入
        Assert.Equal(BigScreenTickAction.None, logic.Tick(At(17, 24, 59), windows, true).Action);
        var next = logic.Tick(At(17, 25), windows, true);
        Assert.Equal(BigScreenTickAction.Enter, next.Action, "下一时段重置，正常进入");
        Assert.Equal("放学前总结", next.Window!.Value.Name);
        Assert.Equal(BigScreenTickAction.Exit, logic.Tick(At(17, 35), windows, true).Action);

        // 第二天同一时段重新允许
        var tomorrow = Day.AddDays(1);
        Assert.Equal(BigScreenTickAction.Enter, logic.Tick(tomorrow.AddHours(7).AddMinutes(20), windows, true).Action);
    }

    [ClassPilotTest]
    public static void 自动逻辑_未退出时时段结束退出不产生抑制_工具重复关闭为空操作()
    {
        var windows = BigScreenSchedule.ResolveWindows(WithSlots(Slot("早读看板", "07:20", "07:40")), null, null);
        var logic = new BigScreenAutoLogic();
        Assert.Equal(BigScreenTickAction.None, logic.NotifyClosed(At(7, 10), windows).Action);
        Assert.Equal(DateTime.MinValue, logic.SuppressedUntil, "未打开时关闭不记录抑制");

        Assert.Equal(BigScreenTickAction.Enter, logic.Tick(At(7, 20), windows, true).Action);
        Assert.Equal(BigScreenTickAction.Exit, logic.Tick(At(7, 40), windows, true).Action);
        // 自动退出后窗口 Closed 事件才到达（迟到的通知）不应被当成“手动退出”
        logic.NotifyClosed(At(7, 40), windows);
        Assert.Equal(DateTime.MinValue, logic.SuppressedUntil, "自动退出后不应记录手动退出");
    }

    // =========================================================================
    // 9. 跨午夜手动退出贯穿整轮
    // =========================================================================

    [ClassPilotTest]
    public static void 自动逻辑_跨午夜手动退出贯穿午夜前后()
    {
        var windows = BigScreenSchedule.ResolveWindows(WithSlots(Slot("晚自习", "23:00", "00:30")), null, null);
        var logic = new BigScreenAutoLogic();
        Assert.Equal(BigScreenTickAction.Enter, logic.Tick(At(23, 5), windows, true).Action);
        logic.NotifyClosed(At(23, 20), windows);
        Assert.Equal(Day.AddDays(1).AddMinutes(30), logic.SuppressedUntil, "抑制持续到次日 00:30");

        Assert.Equal(BigScreenTickAction.None, logic.Tick(At(23, 59), windows, true).Action);
        Assert.Equal(BigScreenTickAction.None, logic.Tick(Day.AddDays(1).AddMinutes(10), windows, true).Action, "午夜后仍在同一轮，不重弹");
        Assert.Equal(BigScreenTickAction.None, logic.Tick(Day.AddDays(1).AddMinutes(30), windows, true).Action);
        // 当天晚上新一轮
        Assert.Equal(BigScreenTickAction.Enter, logic.Tick(Day.AddDays(1).AddHours(23), windows, true).Action, "第二天晚上是新的一轮");

        // 在午夜后手动退出：同样抑制到 00:30
        var logic2 = new BigScreenAutoLogic();
        Assert.Equal(BigScreenTickAction.Enter, logic2.Tick(Day.AddDays(1).AddMinutes(5), windows, true).Action);
        logic2.NotifyClosed(Day.AddDays(1).AddMinutes(10), windows);
        Assert.Equal(Day.AddDays(1).AddMinutes(30), logic2.SuppressedUntil);
        Assert.Equal(BigScreenTickAction.None, logic2.Tick(Day.AddDays(1).AddMinutes(20), windows, true).Action);
    }

    // =========================================================================
    // 10. 重叠时段：只进一次；手动退出抑制到最晚结束时刻
    // =========================================================================

    [ClassPilotTest]
    public static void 自动逻辑_重叠时段只进一次_并持续到全部结束()
    {
        var s = new BigScreenSettings
        {
            LunchAuto = true,
            Slots = new List<BigScreenSlot> { Slot("午间延长", "12:30", "13:00") }
        };
        var windows = BigScreenSchedule.ResolveWindows(s, "12:05", "12:50");
        Assert.Equal(2, windows.Count);
        var logic = new BigScreenAutoLogic();
        Assert.Equal(BigScreenTickAction.Enter, logic.Tick(At(12, 5), windows, true).Action);
        Assert.Equal(BigScreenTickAction.None, logic.Tick(At(12, 30), windows, true).Action, "重叠时段开始时不再打开第二个");
        Assert.Equal(BigScreenTickAction.None, logic.Tick(At(12, 50), windows, true).Action, "第一个时段结束但仍有重叠时段生效 → 保持打开不闪烁");
        Assert.True(logic.IsOpen);
        Assert.Equal(BigScreenTickAction.Exit, logic.Tick(At(13, 0), windows, true).Action, "所有重叠时段都结束才退出");
        Assert.False(logic.IsOpen);
    }

    [ClassPilotTest]
    public static void 自动逻辑_重叠时段手动退出抑制到最晚结束()
    {
        var s = new BigScreenSettings
        {
            LunchAuto = true,
            Slots = new List<BigScreenSlot> { Slot("午间延长", "12:30", "13:00") }
        };
        var windows = BigScreenSchedule.ResolveWindows(s, "12:05", "12:50");

        // 情形一：在重叠期间退出 → 抑制到 13:00
        var logic = new BigScreenAutoLogic();
        Assert.Equal(BigScreenTickAction.Enter, logic.Tick(At(12, 10), windows, true).Action);
        logic.NotifyClosed(At(12, 35), windows);
        Assert.Equal(At(13, 0), logic.SuppressedUntil, "抑制到当前所有生效时段中最晚的结束时刻");
        Assert.Equal(BigScreenTickAction.None, logic.Tick(At(12, 45), windows, true).Action);
        Assert.Equal(BigScreenTickAction.None, logic.Tick(At(12, 55), windows, true).Action, "12:50 午间结束，但自定义时段仍在抑制期内不重弹");
        Assert.Equal(BigScreenTickAction.None, logic.Tick(At(13, 0), windows, true).Action);
        // 次日午间重新允许
        Assert.Equal(BigScreenTickAction.Enter, logic.Tick(Day.AddDays(1).AddHours(12).AddMinutes(5), windows, true).Action);

        // 情形二：仅在午间时段退出 → 抑制到 12:50；12:50 后自定义时段 12:30–13:00 仍生效 → 作为下一轮恢复自动进入
        var logic2 = new BigScreenAutoLogic();
        Assert.Equal(BigScreenTickAction.Enter, logic2.Tick(At(12, 6), windows, true).Action);
        logic2.NotifyClosed(At(12, 10), windows);
        Assert.Equal(At(12, 50), logic2.SuppressedUntil);
        Assert.Equal(BigScreenTickAction.None, logic2.Tick(At(12, 49), windows, true).Action);
        var resumed = logic2.Tick(At(12, 50), windows, true);
        Assert.Equal(BigScreenTickAction.Enter, resumed.Action, "重叠的下一轮在抑制结束后恢复自动进入");
        Assert.Equal("午间延长", resumed.Window!.Value.Name);
        Assert.Equal(BigScreenTickAction.Exit, logic2.Tick(At(13, 0), windows, true).Action);
    }

    [ClassPilotTest]
    public static void 自动逻辑_抑制期内可手动打开_关掉后仍不自动重弹()
    {
        var windows = BigScreenSchedule.ResolveWindows(WithSlots(Slot("早读看板", "07:20", "07:40")), null, null);
        var logic = new BigScreenAutoLogic();
        Assert.Equal(BigScreenTickAction.Enter, logic.Tick(At(7, 20), windows, true).Action);
        logic.NotifyClosed(At(7, 22), windows);

        logic.NotifyManualOpen();
        Assert.True(logic.IsOpen);
        Assert.False(logic.AutoOpened);
        Assert.Equal(BigScreenTickAction.None, logic.Tick(At(7, 25), windows, true).Action);
        Assert.True(logic.IsOpen, "手动打开期间不被自动逻辑关闭");

        logic.NotifyClosed(At(7, 26), windows);
        Assert.Equal(At(7, 40), logic.SuppressedUntil, "手动关闭仍在本轮抑制期内");
        Assert.Equal(BigScreenTickAction.None, logic.Tick(At(7, 27), windows, true).Action);
        Assert.Equal(BigScreenTickAction.None, logic.Tick(At(7, 39), windows, true).Action);

        // ClearSuppression 后立即恢复
        logic.ClearSuppression();
        Assert.Equal(BigScreenTickAction.Enter, logic.Tick(At(7, 39, 30), windows, true).Action);
    }

    [ClassPilotTest]
    public static void 自动逻辑_新会话无抑制记录_启动时已在时段内自动进入()
    {
        var s = new BigScreenSettings { LunchAuto = true };
        var windows = BigScreenSchedule.ResolveWindows(s, "12:05", "12:50");
        var logic = new BigScreenAutoLogic();
        var enter = logic.Tick(At(12, 20), windows, true);
        Assert.Equal(BigScreenTickAction.Enter, enter.Action, "应用启动时已在时段内 → 自动进入");
        Assert.Equal("午间时段", enter.Window!.Value.Name);
        Assert.True(logic.AutoOpened);

        // 启动时不在时段内
        var logic2 = new BigScreenAutoLogic();
        Assert.Equal(BigScreenTickAction.None, logic2.Tick(At(9, 0), windows, true).Action);
        Assert.False(logic2.IsOpen);
    }

    // =========================================================================
    // 11. 设置持久化（board-settings.json）
    // =========================================================================

    [ClassPilotTest]
    public static void 大屏设置持久化_保存读取_覆盖_损坏回退()
    {
        var dir = TempDir("store");
        try
        {
            var path = Path.Combine(dir, BigScreenSettingsStore.FileName);
            Assert.Equal("board-settings.json", BigScreenSettingsStore.FileName);

            var changed = 0;
            var store = new BigScreenSettingsStore(path);
            Assert.Equal(path, store.FilePath);
            Assert.True(store.Current.Enabled);
            Assert.True(store.Current.LunchAuto);
            Assert.Equal(0, store.Current.Slots.Count);
            store.Changed += (_, _) => changed++;

            store.Update(s =>
            {
                s.LunchAuto = false;
                s.Enabled = true;
                s.Slots.Add(new BigScreenSlot { Name = "早读看板", Start = "7:20", End = "07:40" });
                s.Slots.Add(new BigScreenSlot { Name = "  ", Start = "17:25", End = "17:35", Enabled = false });
            });

            Assert.Equal(1, changed);
            Assert.True(File.Exists(path), "应写入 board-settings.json");
            var json = File.ReadAllText(path, Encoding.UTF8);
            Assert.True(json.Contains("早读看板"), "文件包含时段名称");
            Assert.True(json.Contains("07:20"), "写入时已规范为 HH:mm");
            Assert.False(store.Current.LunchAuto);

            // 重新构造（模拟重启）读回
            var reloaded = new BigScreenSettingsStore(path);
            Assert.False(reloaded.Current.LunchAuto);
            Assert.True(reloaded.Current.Enabled);
            Assert.Equal(2, reloaded.Current.Slots.Count);
            Assert.Equal("早读看板", reloaded.Current.Slots[0].Name);
            Assert.Equal("07:20", reloaded.Current.Slots[0].Start);
            Assert.Equal("07:40", reloaded.Current.Slots[0].End);
            Assert.True(reloaded.Current.Slots[0].Enabled);
            Assert.Equal("", reloaded.Current.Slots[1].Name);
            Assert.False(reloaded.Current.Slots[1].Enabled);
            Assert.True(reloaded.Current.Slots[0].Id.Length > 0);

            // Replace 整体替换
            reloaded.Replace(new BigScreenSettings { Enabled = false, LunchAuto = true, Slots = new() { Slot("总结", "17:25", "17:35") } });
            var afterReplace = new BigScreenSettingsStore(path);
            Assert.False(afterReplace.Current.Enabled);
            Assert.Equal(1, afterReplace.Current.Slots.Count);
            Assert.Equal("总结", afterReplace.Current.Slots[0].Name);

            // 损坏文件且没有可用 .bak → 回退默认值，不抛异常（用全新路径避免读到上面保存产生的 .bak）
            var corruptPath = Path.Combine(dir, "corrupt-board-settings.json");
            File.WriteAllText(corruptPath, "{ this is not json !!!", Encoding.UTF8);
            var recovered = new BigScreenSettingsStore(corruptPath);
            Assert.True(recovered.Current.Enabled, "损坏回退默认：Enabled=true");
            Assert.True(recovered.Current.LunchAuto, "损坏回退默认：LunchAuto=true");
            Assert.Equal(0, recovered.Current.Slots.Count);
            // 带 .bak 的损坏文件：SafeJsonStore 优先从上一个有效备份恢复（不会因坏文件丢失设置）
            File.WriteAllText(path, "{ this is not json !!!", Encoding.UTF8);
            var fromBackup = new BigScreenSettingsStore(path);
            // 上一次 Replace 保存前的有效内容（第一次 Update）被 SafeJsonStore 保留在 .bak：2 个时段、LunchAuto=false
            Assert.Equal(2, fromBackup.Current.Slots.Count, "损坏时回退到上一个有效备份");
            Assert.Equal("早读看板", fromBackup.Current.Slots[0].Name);
            Assert.False(fromBackup.Current.LunchAuto, "备份内容是第一次 Update 保存的设置");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    [ClassPilotTest]
    public static void 大屏服务_设置更新触发事件并持久化_未到时段不打开()
    {
        var dir = TempDir("service");
        try
        {
            var path = Path.Combine(dir, BigScreenSettingsStore.FileName);
            var store = new BigScreenSettingsStore(path);
            var now = At(10, 0);
            var service = new BigScreenService(store, () => now, () => ("12:05", "12:50"), TimeSpan.FromSeconds(5));
            var settingsChanged = 0;
            var stateChanged = 0;
            service.SettingsChanged += (_, _) => settingsChanged++;
            service.StateChanged += (_, _) => stateChanged++;

            Assert.False(service.IsOpen, "未启动/未到时段时不应打开");
            Assert.Equal(BigScreenTickAction.None, service.CheckNow().Action, "10:00 不在任何时段 → 不打开");
            Assert.False(service.IsOpen);

            service.UpdateSettings(s =>
            {
                s.Enabled = false;
                s.Slots.Add(Slot("早读看板", "07:20", "07:40"));
            });
            Assert.Equal(1, settingsChanged);
            Assert.False(service.Settings.Enabled);
            Assert.Equal(1, service.Settings.Slots.Count);
            Assert.True(File.Exists(path), "UpdateSettings 立即落盘");
            Assert.True(new BigScreenSettingsStore(path).Current.Slots.Count == 1, "重新读取仍有 1 个时段");

            // 关闭总开关后，即使到了时段也不自动进入
            now = At(7, 30);
            Assert.Equal(BigScreenTickAction.None, service.CheckNow().Action);
            Assert.False(service.IsOpen);

            // GetLunchTimes 读取午间字段并把非法值回退默认
            Assert.Equal(("12:05", "12:50"), service.GetLunchTimes());
            var badLunch = new BigScreenService(new BigScreenSettingsStore(path), () => now, () => ("bad", null), TimeSpan.FromSeconds(5));
            Assert.Equal(("12:05", "12:50"), badLunch.GetLunchTimes());

            // 手动关闭未打开的大屏是安全的空操作，不会触发状态变化
            service.HideBigScreen();
            Assert.False(service.IsOpen);
            Assert.Equal(0, stateChanged);
            service.Dispose();
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }

    // =========================================================================
    // 12. IPC 路由 / 服务入口（反射 + IL）
    // =========================================================================

    private static List<string> ReadStringLiterals(MethodBase method)
    {
        var result = new List<string>();
        var il = method.GetMethodBody()?.GetILAsByteArray();
        if (il is null) return result;
        var module = method.Module;
        for (var i = 0; i + 4 < il.Length; i++)
        {
            if (il[i] != 0x72) continue; // ldstr
            var token = BitConverter.ToInt32(il, i + 1);
            try
            {
                var value = module.ResolveString(token);
                if (value is not null) result.Add(value);
            }
            catch { /* 不是字符串元数据标记 */ }
        }
        return result;
    }

    [ClassPilotTest]
    public static void 大屏IPC路由_bigscreen命令存在于DispatchCommand()
    {
        var method = typeof(ClassPilot.App).GetMethod("DispatchCommand",
            BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Public);
        Assert.NotNull(method, "应存在 App.DispatchCommand 命令分发方法");
        var literals = ReadStringLiterals(method!);
        Assert.True(literals.Contains("bigscreen"), "DispatchCommand 应包含 case \"bigscreen\"（IL ldstr 未找到）");
        Assert.True(literals.Contains("dashboard"), "现有 dashboard 命令应仍存在（防止误读方法）");

        // AppServices 入口
        foreach (var name in new[] { "ShowBigScreen", "HideBigScreen", "ToggleBigScreen" })
        {
            var m = typeof(AppServices).GetMethod(name, BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes);
            Assert.NotNull(m, $"AppServices.{name}() 应存在");
            Assert.Equal(typeof(void), m!.ReturnType);
        }
        var openProp = typeof(AppServices).GetProperty("IsBigScreenOpen", BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(openProp, "AppServices.IsBigScreenOpen 应存在");
        Assert.Equal(typeof(bool), openProp!.PropertyType);
        var svcProp = typeof(AppServices).GetProperty("BigScreen", BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(svcProp, "AppServices.BigScreen 应存在");
        Assert.Equal(typeof(BigScreenService), svcProp!.PropertyType);

        // BigScreenService 公开契约
        foreach (var name in new[] { "Start", "Stop", "CheckNow", "ShowBigScreen", "HideBigScreen", "ToggleBigScreen", "UpdateSettings", "Dispose" })
            Assert.NotNull(typeof(BigScreenService).GetMethod(name, BindingFlags.Public | BindingFlags.Instance), $"BigScreenService.{name} 应存在");
        Assert.NotNull(typeof(BigScreenService).GetProperty("IsOpen"), "BigScreenService.IsOpen 应存在");
        Assert.Equal(TimeSpan.FromSeconds(5), BigScreenService.DefaultCheckInterval);
        Assert.True(BigScreenService.DefaultCheckInterval >= TimeSpan.FromSeconds(5) && BigScreenService.DefaultCheckInterval <= TimeSpan.FromSeconds(10), "调度间隔应在 5–10 秒");

        // ClassSite / Community 契约被大屏使用
        Assert.NotNull(typeof(AppServices).GetProperty("ClassSite", BindingFlags.Public | BindingFlags.Instance), "AppServices.ClassSite 应存在");
        Assert.NotNull(typeof(AppServices).GetProperty("Community", BindingFlags.Public | BindingFlags.Instance), "AppServices.Community 应存在");
    }

    // =========================================================================
    // 13. 窗口类 / XAML 必备要素（不实例化窗口，空安全）
    // =========================================================================

    private static string? FindWindowXaml()
    {
        // 允许从独立输出目录运行测试时通过环境变量指向源码根（src 目录）
        var sourceRoot = Environment.GetEnvironmentVariable("CLASSPILOT_SOURCE_ROOT");
        if (!string.IsNullOrWhiteSpace(sourceRoot))
        {
            var direct = Path.Combine(sourceRoot!, "ClassPilot", "Views", "BigScreenWindow.xaml");
            if (File.Exists(direct)) return direct;
        }
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            foreach (var candidate in new[]
                     {
                         Path.Combine(dir.FullName, "ClassPilot", "Views", "BigScreenWindow.xaml"),
                         Path.Combine(dir.FullName, "src", "ClassPilot", "Views", "BigScreenWindow.xaml")
                     })
                if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    [ClassPilotTest]
    public static void 大屏窗口类存在_全屏置顶_可退出_蓝底白字()
    {
        var type = typeof(BigScreenWindow);
        Assert.True(type.IsPublic, "BigScreenWindow 应为 public");
        Assert.True(typeof(System.Windows.Window).IsAssignableFrom(type), "BigScreenWindow 应继承 Window");
        Assert.NotNull(type.GetConstructor(Type.EmptyTypes), "应有公共无参构造函数（XAML/服务使用）");
        Assert.NotNull(type.GetMethod("ReassertTopmost", BindingFlags.Public | BindingFlags.Instance), "应有公开 ReassertTopmost（重复触发入口时置顶）");

        // 背景辅助参数：0.5 缩放 + 高斯模糊 24
        Assert.Equal(0.5, BigScreenBackdrop.Scale);
        Assert.Equal(24.0, BigScreenBackdrop.BlurRadius);
        var blur = BigScreenBackdrop.CreateBlur();
        Assert.Equal(24.0, blur.Radius);
        Assert.Equal(System.Windows.Media.Effects.KernelType.Gaussian, blur.KernelType);

        // XAML 静态检查（不创建窗口，避免测试进程 STA/资源问题）
        var xamlPath = FindWindowXaml();
        Assert.NotNull(xamlPath, "应能找到 Views/BigScreenWindow.xaml 源文件");
        var xaml = File.ReadAllText(xamlPath!, Encoding.UTF8);
        Assert.True(xaml.Contains("x:Class=\"ClassPilot.Views.BigScreenWindow\""), "x:Class 正确");
        Assert.True(xaml.Contains("WindowStyle=\"None\""), "无边框全屏");
        Assert.True(xaml.Contains("ResizeMode=\"NoResize\""), "不可缩放");
        Assert.True(xaml.Contains("Topmost=\"True\""), "置顶");
        Assert.True(xaml.Contains("ShowInTaskbar=\"False\""), "不在任务栏显示（全屏覆盖）");
        Assert.False(xaml.Contains("CharacterSpacing"), "WPF TextBlock 不支持 CharacterSpacing（曾导致 MC3072）");
        Assert.True(xaml.Contains("Content=\"✕  退出大屏\""), "右上角应有显眼的「退出大屏」按钮");
        Assert.True(xaml.Contains("按 Esc 或点右上角「退出大屏」返回"), "底部应有退出提示");
        Assert.True(xaml.Contains("Click=\"OnExitClick\""), "退出按钮应绑定点击事件");
        Assert.True(xaml.Contains("BlurEffect") == false, "模糊效果由代码设置（BigScreenBackdrop.CreateBlur），XAML 不重复声明");
        // 蓝底白字：XAML 中所有 Foreground 只能是白色系（#FFF.../#E6FFFFFF 等）、命名资源或绑定，不得出现黑/深色文字
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(xaml, "Foreground=\"(#[0-9A-Fa-f]{6,8})\""))
        {
            var hex = m.Groups[1].Value;
            var rgb = hex.Length == 9 ? hex[3..] : hex[1..];
            var r = Convert.ToInt32(rgb[..2], 16);
            var g = Convert.ToInt32(rgb.Substring(2, 2), 16);
            var b = Convert.ToInt32(rgb.Substring(4, 2), 16);
            Assert.True(r >= 0xF0 && g >= 0xF0 && b >= 0xF0, $"大屏 XAML 字体颜色必须是白色系：{hex}");
        }
        Assert.False(System.Text.RegularExpressions.Regex.IsMatch(xaml, "Foreground=\"(Black|#FF000000|#000000|#1F2329|#2E69FF)\""), "不得使用深色/蓝色文字");

        // 代码内容静态检查：Esc / Ctrl+Shift+B / 全局热键 / 不退出应用
        var csPath = Path.Combine(Path.GetDirectoryName(xamlPath!)!, "BigScreenWindow.xaml.cs");
        Assert.True(File.Exists(csPath), "应存在 BigScreenWindow.xaml.cs");
        var cs = File.ReadAllText(csPath, Encoding.UTF8);
        Assert.True(cs.Contains("Key.Escape"), "应处理 Esc 键");
        Assert.True(cs.Contains("RegisterHotKey") && cs.Contains("VK_ESCAPE"), "应注册全局 Esc 热键（焦点被切走时也能退出）");
        Assert.True(cs.Contains("MOD_CONTROL | MOD_SHIFT") && cs.Contains("VK_B"), "应支持 Ctrl+Shift+B 退出");
        Assert.False(cs.Contains("Shutdown("), "关闭大屏窗口绝不能调用应用退出");
        Assert.True(cs.Contains("CapturePrimaryScreen"), "构造时（显示前）抓取主屏背景");
    }

    // =========================================================================
    // 14. 展示纯函数：抽签显示 / 消息摘要 / 最近消息
    // =========================================================================

    [ClassPilotTest]
    public static void 大屏数据_抽签显示名与消息摘要()
    {
        Assert.Equal("", BigScreenData.PickDisplayName(null));
        Assert.Equal("张雨桐（12）", BigScreenData.PickDisplayName(new PickRecord { StudentName = "张雨桐", StudentId = "12" }));
        Assert.Equal("张雨桐", BigScreenData.PickDisplayName(new PickRecord { StudentName = " 张雨桐 ", StudentId = "" }));
        Assert.Equal("12", BigScreenData.PickDisplayName(new PickRecord { StudentName = "", StudentId = "12" }));
        Assert.Equal("K1", BigScreenData.PickDisplayName(new PickRecord { StudentKey = "K1" }));

        var (nullText, nullMeta) = BigScreenData.SummarizeMessage(null);
        Assert.True(nullText.Contains("暂无"), "空消息应有占位文案");
        Assert.True(nullMeta.Contains("传旨"), "空消息应有入口提示");

        var incoming = new RemoteMessage { Id = 1, Direction = "in", Sender = "小明", Text = "老师，作业交到哪里？\n谢谢", Time = new DateTime(2026, 12, 28, 9, 5, 0) };
        var (inText, inMeta) = BigScreenData.SummarizeMessage(incoming);
        Assert.True(inText.StartsWith("小明：老师，作业交到哪里？"), "来信带发送者：" + inText);
        Assert.False(inText.Contains('\n'), "换行应压成一行");
        Assert.Equal("12月28日 09:05", inMeta);

        var (noSenderText, _) = BigScreenData.SummarizeMessage(new RemoteMessage { Direction = "in", Sender = "", Text = "你好" });
        Assert.True(noSenderText.StartsWith("学生来信："), "无发送者时用学生来信：" + noSenderText);

        var (outText, _) = BigScreenData.SummarizeMessage(new RemoteMessage { Direction = "out", Sender = "主端", Text = "请交作业" });
        Assert.True(outText.StartsWith("主端发送：请交作业"), "主端消息：" + outText);

        var (attachOnly, _) = BigScreenData.SummarizeMessage(new RemoteMessage { Direction = "in", Sender = "小红", Text = "", AttachmentName = "作业.png" });
        Assert.True(attachOnly.Contains("[附件] 作业.png"), "仅附件时显示附件名：" + attachOnly);

        var longText = new string('字', 50);
        var (cut, _) = BigScreenData.SummarizeMessage(new RemoteMessage { Direction = "in", Sender = "小明", Text = longText }, 10);
        Assert.True(cut.EndsWith("…"), "超长文本截断并加省略号");
        Assert.True(cut.Length <= "小明：".Length + 11, "截断长度受控：" + cut.Length);

        Assert.Equal("星期一", BigScreenData.WeekdayText(DayOfWeek.Monday));
        Assert.Equal("星期日", BigScreenData.WeekdayText(DayOfWeek.Sunday));
    }

    [ClassPilotTest]
    public static void 大屏数据_最近消息查找_空仓库与多条消息()
    {
        var dir = TempDir("messages");
        try
        {
            var store = new RemoteMessageStore(dir);
            Assert.Null(BigScreenData.FindLatestMessage(null), "null 仓库安全返回 null");
            Assert.Null(BigScreenData.FindLatestMessage(store), "空仓库返回 null");

            store.AddIncoming("第一条", "学生A");
            var first = BigScreenData.FindLatestMessage(store);
            Assert.NotNull(first);
            Assert.Equal("第一条", first!.Text);
            Assert.Equal("in", first.Direction);

            // 混合多条（来信/发信）后应返回 Id 最大的一条
            for (var i = 2; i <= 9; i++)
            {
                if (i % 2 == 0) store.AddIncoming("消息" + i, "学生" + i);
                else store.AddOutgoing("消息" + i, null, "主端", true);
            }
            var latest = BigScreenData.FindLatestMessage(store);
            Assert.NotNull(latest);
            Assert.Equal(9L, latest!.Id, "应取 Id 最大的消息");
            Assert.Equal("消息9", latest.Text);
            Assert.Equal("out", latest.Direction);
            var (text, _) = BigScreenData.SummarizeMessage(latest);
            Assert.True(text.StartsWith("主端发送：消息9"), "摘要来自最新消息：" + text);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
        }
    }
}
