using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using ClassPilot.Controls.Pet;
using ClassPilot.Core.Countdown;
using ClassPilot.Core.IO;
using ClassPilot.Core.Models;
using ClassPilot.Core.Quips;
using ClassPilot.Core.Settings;

namespace ClassPilot.Tests;

/// <summary>
/// v1.16：课表展开形态同时显示多个重要日子倒计时（每个事件一行、数量不限、用户自选“课表显示”）。
/// 覆盖：选择过滤（Enabled/ShowOnTimetable 组合：多选、全选、全不选、单选）、顺序（剩余天数/日期、同天稳定）、
/// 数量 &gt; 5 不截断、逐行文本/字号/加粗/颜色、D-Day/过期口径、旧 JSON 缺字段默认为 true、
/// Clone/Normalize/JSON 往返、纯函数行构建器，以及 TimetablePanelWindow / SettingsWindow 源码静态回归。
/// 只测纯逻辑与反射可取的方法，不创建/显示任何窗口，不读写用户设置文件。
/// </summary>
public static class RegressionV116Countdown
{
    private static readonly DateOnly Today = new DateOnly(2026, 12, 26);

    private static CountdownEventItem Ev(
        string name, int daysFromToday, bool enabled = true, bool showOnTimetable = true, string color = "#FF6B6B")
        => new()
        {
            Id = "id-" + name,
            Name = name,
            Date = Today.AddDays(daysFromToday),
            Enabled = enabled,
            ShowOnTimetable = showOnTimetable,
            Color = color
        };

    private static List<string> Names(IEnumerable<CountdownLine> lines) => lines.Select(l => l.Name).ToList();

    private static void AssertNames(IReadOnlyList<CountdownLine> lines, params string[] expected)
    {
        var actual = Names(lines);
        Assert.Equal(expected.Length, actual.Count, "显示行数不符");
        for (var i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i], actual[i], $"第 {i + 1} 行事件不符");
    }

    private static Type TimetablePanelType()
    {
        var type = typeof(ClassPilot.Core.Infrastructure.NativeMethods).Assembly.GetType("ClassPilot.Views.TimetablePanelWindow");
        Assert.NotNull(type, "找不到 ClassPilot.Views.TimetablePanelWindow");
        return type!;
    }

    // =========================================================================
    // 数据模型：字段默认值 / Clone / Normalize / JSON 往返
    // =========================================================================

    [ClassPilotTest(Name = "v1.16 倒计时：ShowOnTimetable 默认 true 且不影响旧字段语义")]
    public static void 选择字段默认值与旧字段独立()
    {
        var item = new CountdownEventItem { Name = "期末考试", Date = Today.AddDays(10) };
        Assert.True(item.ShowOnTimetable, "新建事件默认应在课表显示");
        Assert.True(item.Enabled, "Enabled 默认仍为 true");
        Assert.Equal("#FF6B6B", item.Color, "Color 默认不变");

        // 两个开关互相独立
        var hidden = new CountdownEventItem { Name = "隐藏但启用", Enabled = true, ShowOnTimetable = false };
        Assert.True(hidden.Enabled, "课表隐藏不应改动 Enabled");
        Assert.False(hidden.ShowOnTimetable);
        var disabledButShown = new CountdownEventItem { Name = "显示但停用", Enabled = false, ShowOnTimetable = true };
        Assert.False(disabledButShown.Enabled, "课表显示不应改动 Enabled");
        Assert.True(disabledButShown.ShowOnTimetable);
    }

    [ClassPilotTest(Name = "v1.16 倒计时：Clone 与 Normalize 保留课表显示选择")]
    public static void Clone与Normalize保留选择()
    {
        var hidden = Ev("校运会", 5, enabled: true, showOnTimetable: false, color: "#22C55E");
        var copy = hidden.Clone();
        Assert.False(copy.ShowOnTimetable, "Clone 必须保留 ShowOnTimetable=false");
        Assert.Equal(hidden.Id, copy.Id);
        Assert.Equal(hidden.Enabled, copy.Enabled);
        Assert.Equal(hidden.Color, copy.Color);
        copy.ShowOnTimetable = true;
        copy.Enabled = false;
        Assert.False(hidden.ShowOnTimetable, "修改副本不应影响原对象");
        Assert.True(hidden.Enabled, "修改副本的 Enabled 不应影响原对象");

        var shown = Ev("期末考试", 10, enabled: true, showOnTimetable: true);
        Assert.True(shown.Clone().ShowOnTimetable, "Clone 必须保留 ShowOnTimetable=true");

        var settings = new AppSettings
        {
            CountdownEvents = new List<CountdownEventItem>
            {
                Ev("隐藏项", 3, enabled: true, showOnTimetable: false),
                Ev("显示项", 4, enabled: true, showOnTimetable: true),
                Ev("缺井号颜色", 5, enabled: true, showOnTimetable: false, color: "22C55E")
            }
        };
        settings.Normalize();
        Assert.Equal(3, settings.CountdownEvents.Count, "Normalize 不应丢弃有效事件");
        Assert.False(settings.CountdownEvents[0].ShowOnTimetable, "Normalize 必须保留 false");
        Assert.True(settings.CountdownEvents[1].ShowOnTimetable, "Normalize 必须保留 true");
        Assert.False(settings.CountdownEvents[2].ShowOnTimetable, "Normalize 修颜色时不应重建对象/丢选择");
        Assert.Equal("#22C55E", settings.CountdownEvents[2].Color, "Normalize 仍应补齐颜色 # 前缀");

        // Normalize 幂等：再次归一化选择不变
        settings.Normalize();
        Assert.False(settings.CountdownEvents[0].ShowOnTimetable);
        Assert.True(settings.CountdownEvents[1].ShowOnTimetable);
        Assert.False(settings.CountdownEvents[2].ShowOnTimetable);

        var clone = settings.Clone();
        Assert.Equal(3, clone.CountdownEvents.Count);
        Assert.False(clone.CountdownEvents[0].ShowOnTimetable, "AppSettings.Clone 深拷贝应保留 false");
        Assert.True(clone.CountdownEvents[1].ShowOnTimetable);
        clone.CountdownEvents[1].ShowOnTimetable = false;
        Assert.True(settings.CountdownEvents[1].ShowOnTimetable, "修改克隆列表不应影响原设置");
    }

    [ClassPilotTest(Name = "v1.16 倒计时：旧 JSON 缺少 ShowOnTimetable 反序列化后为 true")]
    public static void 旧JSON缺少字段默认为True()
    {
        // 旧版（v1.15.0 及以前）settings.json 中倒计时项的字段只有 id/name/date/enabled/color。
        const string oldSettingsJson = """
        {
          "showCountdownOnPet": true,
          "countdownEvents": [
            { "id": "old-1", "name": "期末考试", "date": "2027-01-10", "enabled": true, "color": "#FF6B6B" },
            { "id": "old-2", "name": "校运会", "date": "2027-01-05", "enabled": false, "color": "#22C55E" }
          ]
        }
        """;
        var fromOld = JsonSerializer.Deserialize<AppSettings>(oldSettingsJson, SafeJsonStore.Options);
        Assert.NotNull(fromOld, "旧 settings.json 应可反序列化");
        Assert.Equal(2, fromOld!.CountdownEvents.Count);
        Assert.True(fromOld.CountdownEvents[0].ShowOnTimetable, "旧 JSON 缺少 showOnTimetable 时应默认为 true");
        Assert.True(fromOld.CountdownEvents[0].Enabled, "旧字段 Enabled 语义不变");
        Assert.Equal("期末考试", fromOld.CountdownEvents[0].Name);
        Assert.Equal(new DateOnly(2027, 1, 10), fromOld.CountdownEvents[0].Date);
        Assert.Equal("#FF6B6B", fromOld.CountdownEvents[0].Color);
        Assert.True(fromOld.CountdownEvents[1].ShowOnTimetable, "停用的旧事件缺少字段也应为 true（但与 Enabled 相与后不显示）");
        Assert.False(fromOld.CountdownEvents[1].Enabled, "旧字段 Enabled=false 仍生效");

        fromOld.Normalize();
        Assert.True(fromOld.CountdownEvents[0].ShowOnTimetable, "Normalize 后旧事件仍在课表显示");
        Assert.True(fromOld.CountdownEvents[1].ShowOnTimetable);
        // 启用的旧事件（期末考试，2027-01-10）保持显示；停用的旧事件（校运会）即使 ShowOnTimetable=true 也不显示
        AssertNames(CountdownDisplay.BuildTimetableLines(fromOld.CountdownEvents, Today), "期末考试");
    }

    [ClassPilotTest(Name = "v1.16 倒计时：ShowOnTimetable 参与 JSON 往返（true/false 均保留）")]
    public static void JSON往返保留选择()
    {
        var settings = new AppSettings
        {
            CountdownEvents = new List<CountdownEventItem>
            {
                Ev("显示一", 1, enabled: true, showOnTimetable: true, color: "#317FFF"),
                Ev("隐藏一", 2, enabled: true, showOnTimetable: false, color: "#22C55E"),
                Ev("隐藏二", 3, enabled: false, showOnTimetable: false, color: "#FF6B6B"),
                Ev("显示二", 4, enabled: true, showOnTimetable: true, color: "#F59E0B")
            }
        };

        var json = JsonSerializer.Serialize(settings, SafeJsonStore.Options);
        using (var doc = JsonDocument.Parse(json))
        {
            var events = doc.RootElement.GetProperty("countdownEvents");
            Assert.Equal(4, events.GetArrayLength());
            Assert.True(events[0].GetProperty("showOnTimetable").GetBoolean(), "序列化必须写出 showOnTimetable=true");
            Assert.False(events[1].GetProperty("showOnTimetable").GetBoolean(), "序列化必须写出 showOnTimetable=false");
            Assert.True(events[0].GetProperty("enabled").GetBoolean(), "旧字段 enabled 仍照常写出");
        }

        var back = JsonSerializer.Deserialize<AppSettings>(json, SafeJsonStore.Options);
        Assert.NotNull(back);
        back!.Normalize();
        Assert.Equal(4, back.CountdownEvents.Count);
        Assert.True(back.CountdownEvents[0].ShowOnTimetable);
        Assert.False(back.CountdownEvents[1].ShowOnTimetable, "JSON 往返后 false 必须保留");
        Assert.False(back.CountdownEvents[2].ShowOnTimetable, "JSON 往返后停用+隐藏仍保留");
        Assert.False(back.CountdownEvents[2].Enabled);
        Assert.True(back.CountdownEvents[3].ShowOnTimetable);
        Assert.Equal("#317FFF", back.CountdownEvents[0].Color);
        Assert.Equal("#F59E0B", back.CountdownEvents[3].Color);

        // 单项旧式 JSON（无 showOnTimetable）→ true；显式 false 的单项 JSON → false
        var oldItem = JsonSerializer.Deserialize<CountdownEventItem>(
            """{ "name": "单项旧数据", "date": "2027-01-01", "enabled": true, "color": "#123456" }""", SafeJsonStore.Options);
        Assert.NotNull(oldItem);
        Assert.True(oldItem!.ShowOnTimetable, "单项旧 JSON 缺字段应为 true");
        var falseItem = JsonSerializer.Deserialize<CountdownEventItem>(
            """{ "name": "单项隐藏", "date": "2027-01-01", "enabled": true, "showOnTimetable": false, "color": "#123456" }""", SafeJsonStore.Options);
        Assert.NotNull(falseItem);
        Assert.False(falseItem!.ShowOnTimetable, "显式 false 反序列化后应为 false");
        AssertNames(CountdownDisplay.BuildTimetableLines(back.CountdownEvents, Today), "显示一", "显示二");
    }

    // =========================================================================
    // 选择过滤：Enabled × ShowOnTimetable 组合
    // =========================================================================

    [ClassPilotTest(Name = "v1.16 倒计时：过滤组合（启用×课表显示）——多选")]
    public static void 选择过滤_多选()
    {
        var events = new List<CountdownEventItem>
        {
            Ev("启用且显示A", 10, enabled: true, showOnTimetable: true),
            Ev("启用但隐藏", 1, enabled: true, showOnTimetable: false),
            Ev("停用但显示", 2, enabled: false, showOnTimetable: true),
            Ev("停用且隐藏", 3, enabled: false, showOnTimetable: false),
            Ev("启用且显示B", 20, enabled: true, showOnTimetable: true)
        };
        AssertNames(CountdownDisplay.BuildTimetableLines(events, Today), "启用且显示A", "启用且显示B");
        Assert.Equal(2, CountdownDisplay.BuildTimetableLines(events, Today).Count, "只有 启用 && 课表显示 的事件出现");
    }

    [ClassPilotTest(Name = "v1.16 倒计时：过滤组合——全选 / 全不选 / 单选")]
    public static void 选择过滤_全选全不选单选()
    {
        var events = new List<CountdownEventItem>
        {
            Ev("一", 3, true, true),
            Ev("二", 1, true, true),
            Ev("三", 2, true, true)
        };

        // 全选：即使配置顺序是 一/二/三，也按剩余天数升序输出
        AssertNames(CountdownDisplay.BuildTimetableLines(events, Today), "二", "三", "一");

        // 全不选：全部取消“课表显示”，但启用不变 → 一条不显示
        foreach (var e in events) e.ShowOnTimetable = false;
        Assert.Equal(0, CountdownDisplay.BuildTimetableLines(events, Today).Count, "全不选时不应显示任何行");
        Assert.True(events.All(e => e.Enabled), "取消课表显示不应改动 Enabled");

        // 单选：只勾选“三”
        events[2].ShowOnTimetable = true;
        AssertNames(CountdownDisplay.BuildTimetableLines(events, Today), "三");

        // 再单选另一项：只显示“一”
        events[2].ShowOnTimetable = false;
        events[0].ShowOnTimetable = true;
        AssertNames(CountdownDisplay.BuildTimetableLines(events, Today), "一");

        // 空列表 / null 事件列表 / 列表内 null 项 / 空名项安全忽略
        Assert.Equal(0, CountdownDisplay.BuildTimetableLines(null, Today).Count);
        Assert.Equal(0, CountdownDisplay.BuildTimetableLines(new List<CountdownEventItem>(), Today).Count);
        var withNulls = new List<CountdownEventItem?>
        {
            null,
            Ev("   ", 1, true, true),
            Ev("正常", 2, true, true)
        };
        AssertNames(CountdownDisplay.BuildTimetableLines(withNulls!, Today), "正常");
    }

    [ClassPilotTest(Name = "v1.16 倒计时：全局开关关闭时全部不显示，开启时全部显示")]
    public static void 全局开关关闭全部不显示()
    {
        var events = new List<CountdownEventItem>
        {
            Ev("一", 1, true, true),
            Ev("二", 2, true, true),
            Ev("三", 3, true, true)
        };
        AssertNames(CountdownDisplay.BuildTimetableLines(events, Today, showOnTimetable: true), "一", "二", "三");
        Assert.Equal(0, CountdownDisplay.BuildTimetableLines(events, Today, showOnTimetable: false).Count,
            "全局 ShowCountdownOnPet 关闭时，即使事件勾选了课表显示也应全部不显示");
        Assert.Equal(0, CountdownDisplay.BuildTimetableLines(events, Today, false).Count);
        // 默认参数等价于全局开启
        Assert.Equal(3, CountdownDisplay.BuildTimetableLines(events, Today).Count);
    }

    [ClassPilotTest(Name = "v1.16 倒计时：未过期/D-Day/空名过滤与 IsVisibleOnTimetable 单条口径")]
    public static void 未过期与DDay过滤()
    {
        var events = new List<CountdownEventItem>
        {
            Ev("昨天", -1, true, true),
            Ev("很久以前", -30, true, true),
            Ev("今天", 0, true, true),
            Ev("明天", 1, true, true),
            Ev("后天", 2, true, true),
            Ev("过期但隐藏", -2, true, false),
            Ev("过去且停用", -3, false, true)
        };
        AssertNames(CountdownDisplay.BuildTimetableLines(events, Today), "今天", "明天", "后天");

        Assert.False(CountdownDisplay.IsVisibleOnTimetable(Ev("过期", -1), Today), "已过期（包括昨天）不显示");
        Assert.False(CountdownDisplay.IsVisibleOnTimetable(Ev("过期且隐藏", -1, true, false), Today));
        Assert.True(CountdownDisplay.IsVisibleOnTimetable(Ev("今天", 0), Today), "D-Day（今天）应显示");
        Assert.True(CountdownDisplay.IsVisibleOnTimetable(Ev("明天", 1), Today));
        Assert.False(CountdownDisplay.IsVisibleOnTimetable(Ev("停用", 3, false, true), Today));
        Assert.False(CountdownDisplay.IsVisibleOnTimetable(Ev("隐藏", 3, true, false), Today));
        Assert.False(CountdownDisplay.IsVisibleOnTimetable(Ev(" ", 3, true, true), Today));
        Assert.False(CountdownDisplay.IsVisibleOnTimetable(null, Today));

        // 全部过期或全被过滤 → 隐藏
        Assert.Equal(0, CountdownDisplay.BuildTimetableLines(new[] { Ev("过期A", -5), Ev("过期B", -1) }, Today).Count);
        Assert.Equal(0, CountdownDisplay.BuildTimetableLines(new[] { Ev("隐藏A", 3, true, false), Ev("停用B", 4, false, true) }, Today).Count);

        // 跨天口径：同一事件前一天不显示（已过期），当天变成 D-Day，后一天变成“距… 1 天”
        var exam = new[] { Ev("期末考试", 10) };
        Assert.Equal(0, CountdownDisplay.BuildTimetableLines(exam, Today.AddDays(11)).Count, "考试次日已过期，不再显示");
        var dday = CountdownDisplay.BuildTimetableLines(exam, Today.AddDays(10));
        Assert.Equal(1, dday.Count, "考试当天应显示 D-Day");
        Assert.True(dday[0].IsToday, "考试当天 IsToday 应为 true");
        Assert.Equal(0, dday[0].DaysLeft);
        Assert.Equal("期末考试就是今天！", dday[0].Text);
        var nextDay = CountdownDisplay.BuildTimetableLines(exam, Today.AddDays(9));
        Assert.Equal(1, nextDay.Count);
        Assert.False(nextDay[0].IsToday);
        Assert.Equal("距期末考试 1 天", nextDay[0].Text);
    }

    // =========================================================================
    // 顺序 / 数量 / 文本 / 颜色
    // =========================================================================

    [ClassPilotTest(Name = "v1.16 倒计时：按剩余天数/日期升序，同一天保持配置顺序且稳定")]
    public static void 顺序按剩余天数日期升序()
    {
        var events = new List<CountdownEventItem>
        {
            Ev("十月后", 300),
            Ev("五天后A", 5),
            Ev("明天", 1),
            Ev("今天", 0),
            Ev("五天后B", 5),
            Ev("十二天后", 12),
            Ev("三天后", 3)
        };
        var lines = CountdownDisplay.BuildTimetableLines(events, Today);
        AssertNames(lines, "今天", "明天", "三天后", "五天后A", "五天后B", "十二天后", "十月后");
        for (var i = 1; i < lines.Count; i++)
            Assert.True(lines[i - 1].DaysLeft <= lines[i].DaysLeft, "剩余天数必须非递减");

        // 日期升序与 DaysLeft 升序等价
        var dates = lines.Select(l => Today.AddDays(l.DaysLeft)).ToList();
        for (var i = 1; i < dates.Count; i++)
            Assert.True(dates[i - 1] <= dates[i], "日期必须非递减");

        // 同一天：无论输入顺序如何，都保持配置里的相对顺序（“五天后A”在“五天后B”之前）
        var reversedSameDay = new List<CountdownEventItem> { Ev("五天后B", 5), Ev("五天后A", 5) };
        AssertNames(CountdownDisplay.BuildTimetableLines(reversedSameDay, Today), "五天后B", "五天后A");

        // 稳定可复现：同一输入多次调用输出完全一致
        var first = CountdownDisplay.BuildTimetableLines(events, Today);
        var second = CountdownDisplay.BuildTimetableLines(events, Today);
        Assert.Equal(string.Join("|", first.Select(l => l.Text + l.Color)), string.Join("|", second.Select(l => l.Text + l.Color)));
    }

    [ClassPilotTest(Name = "v1.16 倒计时：数量 > 5（10 条、30 条）全部显示不截断")]
    public static void 数量超过五条不截断()
    {
        // 故意打乱配置顺序：事件1 最远、事件10 最近
        var ten = Enumerable.Range(1, 10).Select(i => Ev($"事件{i}", 11 - i, true, true, i % 2 == 0 ? "#22C55E" : "#317FFF")).ToList();
        var lines = CountdownDisplay.BuildTimetableLines(ten, Today);
        Assert.Equal(10, lines.Count, "10 个事件必须全部显示，不能只取最近一个或截断到 5 条");
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal($"事件{10 - i}", lines[i].Name, $"第 {i + 1} 行应为最近的第 {10 - i} 个事件");
            Assert.Equal(i + 1, lines[i].DaysLeft);
            Assert.Equal($"距事件{10 - i} {i + 1} 天", lines[i].Text);
            Assert.Equal($"距事件{10 - i} {i + 1} 天", CountdownDisplay.BuildLineText(lines[i]));
            // lines[i] 对应事件(10-i)：偶数号事件为绿色 #22C55E，奇数号为蓝色 #317FFF
            Assert.Equal((10 - i) % 2 == 0 ? "#22C55E" : "#317FFF", lines[i].Color, "每行保留自己的颜色");
            Assert.False(lines[i].IsToday);
        }

        // 混合停用/隐藏时其余仍全部保留（不因条数多而丢行）
        var mixed = new List<CountdownEventItem>();
        for (var i = 1; i <= 30; i++)
            mixed.Add(Ev($"混合{i}", i, enabled: i % 3 != 0, showOnTimetable: i % 4 != 0));
        var expected = Enumerable.Range(1, 30).Where(i => i % 3 != 0 && i % 4 != 0).Select(i => $"混合{i}").ToArray();
        var mixedLines = CountdownDisplay.BuildTimetableLines(mixed, Today);
        Assert.Equal(expected.Length, mixedLines.Count, "30 条中符合条件的事件必须全部显示");
        Assert.True(expected.Length > 10);
        AssertNames(mixedLines, expected);

        // 上限只受输入列表大小影响：再追加到 60 条也全部显示
        for (var i = 31; i <= 60; i++) mixed.Add(Ev($"混合{i}", i));
        var allLines = CountdownDisplay.BuildTimetableLines(mixed, Today);
        Assert.Equal(45, allLines.Count, "60 条中符合 启用 && 课表显示 的 45 条必须全部显示");
        Assert.Equal("混合60", allLines[^1].Name, "最后一行应是剩余天数最多的可见事件（未截断）");
        Assert.Equal(mixed.Count(e => e.Enabled && e.ShowOnTimetable), allLines.Count);
    }

    [ClassPilotTest(Name = "v1.16 倒计时：逐行文本格式、名字去空格、颜色规范化与默认色回退")]
    public static void 逐行文本与颜色()
    {
        var todayEvent = Ev("  期末考试  ", 0, true, true, "#22C55E");
        var normalEvent = Ev("  校运会  ", 12, true, true, "#317FFF");
        var blankColor = Ev("没有颜色", 3, true, true, "   ");
        var nullColor = Ev("空颜色", 4, true, true, null!);
        var invalidColor = Ev("非法颜色", 5, true, true, "not-a-color");
        var lines = CountdownDisplay.BuildTimetableLines(new[] { todayEvent, normalEvent, blankColor, nullColor, invalidColor }, Today);
        Assert.Equal(5, lines.Count);

        // 今天（D-Day）：整行“XX就是今天！”
        var dday = lines.Single(l => l.Name == "期末考试");
        Assert.True(dday.IsToday);
        Assert.Equal(0, dday.DaysLeft);
        Assert.Equal("期末考试就是今天！", dday.Text, "D-Day 文案与现有单条一致");
        Assert.Equal("期末考试", dday.Name, "名称应去掉首尾空白");
        Assert.Equal("#22C55E", dday.Color, "颜色取事件自己的 Color");

        // 非今天：“距XX N 天”
        var normal = lines.Single(l => l.Name == "校运会");
        Assert.False(normal.IsToday);
        Assert.Equal(12, normal.DaysLeft);
        Assert.Equal("距校运会 12 天", normal.Text);
        Assert.Equal("#317FFF", normal.Color);

        // 未填/空白颜色回退默认 #FF6B6B；非法颜色字符串本身保留（WPF CountdownBrush 解析失败时回退默认色）
        Assert.Equal("#FF6B6B", lines.Single(l => l.Name == "没有颜色").Color, "空白颜色应回退默认 #FF6B6B");
        Assert.Equal("#FF6B6B", lines.Single(l => l.Name == "空颜色").Color, "null 颜色应回退默认 #FF6B6B");
        Assert.Equal("not-a-color", lines.Single(l => l.Name == "非法颜色").Color, "非法颜色字符串交由 WPF CountdownBrush 回退默认色");

        Assert.Equal("#FF6B6B", CountdownDisplay.NormalizeColor(null));
        Assert.Equal("#FF6B6B", CountdownDisplay.NormalizeColor(""));
        Assert.Equal("#FF6B6B", CountdownDisplay.NormalizeColor("   "));
        Assert.Equal("#FF6B6B", CountdownDisplay.NormalizeColor(" \t "));
        Assert.Equal("#12AB34", CountdownDisplay.NormalizeColor("  #12AB34  "));
        Assert.Equal(CountdownDisplay.DefaultColor, CountdownDisplay.NormalizeColor(null));
    }

    [ClassPilotTest(Name = "v1.16 倒计时：纯函数行构建器（分段/整行文本）与现有单条口径一致")]
    public static void 纯函数行构建器()
    {
        var todaySegments = CountdownDisplay.BuildLineSegments(new CountdownLine("期末考试", 0, "期末考试就是今天！", true, "#22C55E"));
        Assert.Equal(1, todaySegments.Count, "D-Day 沿用现有单条：只有一段强调文本");
        Assert.Equal("期末考试就是今天！", todaySegments[0].Text);
        Assert.True(todaySegments[0].IsEmphasis, "D-Day 整行强调（事件颜色加粗）");
        Assert.True(todaySegments[0].IsToday);
        Assert.Equal("#22C55E", todaySegments[0].Color);
        Assert.Equal("期末考试就是今天！", CountdownDisplay.BuildLineText(new CountdownLine("期末考试", 0, "期末考试就是今天！", true, "#22C55E")));

        var soon = new CountdownLine("期末考试", 12, "距期末考试 12 天", false, "#317FFF");
        var segments = CountdownDisplay.BuildLineSegments(soon);
        Assert.Equal(2, segments.Count, "非今天沿用现有单条：名称普通段 + 天数强调段");
        Assert.Equal("距期末考试 ", segments[0].Text);
        Assert.False(segments[0].IsEmphasis, "名称段为普通样式");
        Assert.False(segments[0].IsToday);
        Assert.Equal("#317FFF", segments[0].Color, "事件颜色同样带到名称段（供统一样式使用）");
        Assert.Equal("12 天", segments[1].Text);
        Assert.True(segments[1].IsEmphasis, "天数段强调（事件颜色加粗）");
        Assert.False(segments[1].IsToday);
        Assert.Equal("#317FFF", segments[1].Color);
        Assert.Equal("距期末考试 12 天", CountdownDisplay.BuildLineText(soon), "分段拼接必须等于整行文本");
        Assert.Equal(soon.Text, CountdownDisplay.BuildLineText(soon));

        // 1 天：单数也沿用现有“N 天”格式
        var one = new CountdownLine("校运会", 1, "距校运会 1 天", false, "#FF6B6B");
        var oneSeg = CountdownDisplay.BuildLineSegments(one);
        Assert.Equal("距校运会 ", oneSeg[0].Text);
        Assert.Equal("1 天", oneSeg[1].Text);
        Assert.Equal("距校运会 1 天", CountdownDisplay.BuildLineText(one));

        // 颜色空白 → 每段都回退默认色
        var fallback = CountdownDisplay.BuildLineSegments(new CountdownLine("考试", 2, "距考试 2 天", false, "  "));
        Assert.Equal("#FF6B6B", fallback[0].Color);
        Assert.Equal("#FF6B6B", fallback[1].Color);
    }

    [ClassPilotTest(Name = "v1.16 倒计时：课表显示行与现有最近单条 NextCountdown 口径一致（最近一条 = 第一行）")]
    public static void 与现有NextCountdown口径一致()
    {
        var events = new List<CountdownEventItem>
        {
            Ev("已过去", -3),
            Ev("隐藏的更近", 1, true, false, "#22C55E"),
            Ev("停用的更近", 2, false, true),
            Ev("期末考试", 12, true, true, "#317FFF"),
            Ev("校运会", 5, true, true, "#F59E0B"),
            Ev("今天", 0, true, true, "#22C55E")
        };
        var nearest = PetUiFormatter.NextCountdown(events, Today);
        Assert.NotNull(nearest);
        var lines = CountdownDisplay.BuildTimetableLines(events, Today);
        Assert.True(lines.Count >= 2);
        Assert.Equal(nearest!.Value.Name, lines[0].Name, "第一行必须是剩余天数最少的可见事件（今天）");
        Assert.Equal(nearest.Value.DaysLeft, lines[0].DaysLeft);
        Assert.Equal(nearest.Value.Text, lines[0].Text);
        Assert.Equal(nearest.Value.IsToday, lines[0].IsToday);
        Assert.Equal(nearest.Value.Color, lines[0].Color);
        Assert.Equal("今天就是今天！", lines[0].Text);

        // 若没有“今天”：最近一场启用事件（即使它没勾课表显示）仍是 NextCountdown 的结果（彩蛋口径不变）
        var noToday = events.Where(e => e.Name != "今天").ToList();
        var nearest2 = PetUiFormatter.NextCountdown(noToday, Today);
        Assert.Equal("隐藏的更近", nearest2!.Value.Name, "现有 NextCountdown 口径不应被改变（仅看 Enabled）");
        // 课表显示第一行是实际勾选了“课表显示”的最近事件
        Assert.Equal("校运会", CountdownDisplay.BuildTimetableLines(noToday, Today)[0].Name);

        // 兼容性：原有 PetUiFormatter.NextCountdown 在无任何可见事件时仍返回 null
        Assert.Null(PetUiFormatter.NextCountdown(new List<CountdownEventItem>(), Today));
    }

    // =========================================================================
    // WPF 样式（反射验证，不创建窗口）：BuildCountdownLine / BuildCountdownDaysLine / CountdownBrush
    // =========================================================================

    [ClassPilotTest(Name = "v1.16 倒计时：WPF BuildCountdownLine 逐行复用——字号/加粗/事件颜色/默认色回退")]
    public static void WPF逐行样式沿用BuildCountdownLine()
    {
        var type = TimetablePanelType();
        var brushMethod = type.GetMethod("CountdownBrush", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(brushMethod, "找不到 TimetablePanelWindow.CountdownBrush");
        var buildLine = type.GetMethod("BuildCountdownLine", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(buildLine, "找不到 TimetablePanelWindow.BuildCountdownLine（应继续复用现有单条逻辑）");
        var buildDays = type.GetMethod("BuildCountdownDaysLine", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(buildDays, "找不到 TimetablePanelWindow.BuildCountdownDaysLine（彩蛋与正常行共用）");

        // CountdownBrush：事件颜色生效，空白/非法回退 #FF6B6B
        SolidColorBrush Brush(string? hex) => (SolidColorBrush)brushMethod!.Invoke(null, new object?[] { hex })!;
        Assert.Equal(Color.FromRgb(0x31, 0x7F, 0xFF), Brush("#317FFF").Color, "应使用事件 A 自己的颜色");
        Assert.Equal(Color.FromRgb(0x22, 0xC5, 0x5E), Brush("#22C55E").Color, "应使用事件 B 自己的颜色");
        Assert.Equal(Color.FromRgb(0xF5, 0x9E, 0x0B), Brush("#F59E0B").Color, "应使用事件 C 自己的颜色");
        Assert.Equal(Color.FromRgb(0xFF, 0x6B, 0x6B), Brush(null).Color, "未填颜色回退默认 #FF6B6B");
        Assert.Equal(Color.FromRgb(0xFF, 0x6B, 0x6B), Brush("   ").Color, "空白颜色回退默认 #FF6B6B");
        Assert.Equal(Color.FromRgb(0xFF, 0x6B, 0x6B), Brush("not-a-color").Color, "非法颜色回退默认 #FF6B6B");

        // 用未初始化实例调用纯构建方法（不运行构造函数、不创建窗口句柄/句柄资源）
        var panel = (Window)RuntimeHelpers.GetUninitializedObject(type);
        var events = new List<CountdownEventItem>
        {
            Ev("期末考试", 12, true, true, "#317FFF"),
            Ev("校运会", 5, true, true, "#22C55E"),
            Ev("今天", 0, true, true, "#F59E0B")
        };
        var lines = CountdownDisplay.BuildTimetableLines(events, Today);
        Assert.Equal(3, lines.Count);
        // 升序排列：今天(0) → 校运会(5) → 期末考试(12)；按名称取行后逐行验证，避免依赖下标
        AssertNames(lines, "今天", "校运会", "期末考试");
        var examLine = lines.Single(l => l.Name == "期末考试");
        var sportsLine = lines.Single(l => l.Name == "校运会");
        var ddayLine = lines.Single(l => l.Name == "今天");

        // 第 1 行：距期末考试 12 天 → 名称普通段(10.5) + 天数强调段(13, Bold, 事件颜色)
        var examSegments = (IReadOnlyList<HaloSegment>)buildLine!.Invoke(panel, new object[] { examLine })!;
        Assert.Equal(2, examSegments.Count);
        Assert.Equal("距期末考试 ", examSegments[0].Text);
        Assert.Equal(10.5, examSegments[0].FontSize, "普通段字号沿用现有 10.5");
        Assert.Equal(FontWeights.Normal, examSegments[0].Weight ?? FontWeights.Normal, "名称段不加粗");
        // 沿用现有单条样式：名称普通段用正文色 PanelNormal(#1F2329)，只有强调段（天数）才用事件自己的颜色
        Assert.Equal(Color.FromRgb(0x1F, 0x23, 0x29), ((SolidColorBrush)examSegments[0].Brush).Color, "名称段沿用现有普通正文色（不改动原有单条样式）");
        Assert.Equal("12 天", examSegments[1].Text);
        Assert.Equal(13.0, examSegments[1].FontSize, "强调段字号沿用现有 13");
        Assert.Equal(FontWeights.Bold, examSegments[1].Weight ?? FontWeights.Normal, "强调段加粗");
        Assert.Equal(Color.FromRgb(0x31, 0x7F, 0xFF), ((SolidColorBrush)examSegments[1].Brush).Color, "强调段使用该事件自己的颜色");
        Assert.Equal("距期末考试 12 天", string.Concat(examSegments.Select(s => s.Text)));

        // 第 2 行：距校运会 5 天 → 颜色是校运会自己的绿色，不与上一行串色
        var sportsSegments = (IReadOnlyList<HaloSegment>)buildLine.Invoke(panel, new object[] { sportsLine })!;
        Assert.Equal(2, sportsSegments.Count);
        Assert.Equal("距校运会 ", sportsSegments[0].Text);
        Assert.Equal("5 天", sportsSegments[1].Text);
        Assert.Equal(FontWeights.Bold, sportsSegments[1].Weight ?? FontWeights.Normal);
        Assert.Equal(13.0, sportsSegments[1].FontSize);
        Assert.Equal(Color.FromRgb(0x22, 0xC5, 0x5E), ((SolidColorBrush)sportsSegments[1].Brush).Color, "第二行必须用第二个事件自己的颜色");

        // 第 3 行：今天就是今天！ → 单段强调，整行事件颜色加粗 13
        var ddaySegments = (IReadOnlyList<HaloSegment>)buildLine.Invoke(panel, new object[] { ddayLine })!;
        Assert.Equal(1, ddaySegments.Count);
        Assert.Equal("今天就是今天！", ddaySegments[0].Text);
        Assert.Equal(13.0, ddaySegments[0].FontSize);
        Assert.Equal(FontWeights.Bold, ddaySegments[0].Weight ?? FontWeights.Normal, "D-Day 整行加粗");
        Assert.Equal(Color.FromRgb(0xF5, 0x9E, 0x0B), ((SolidColorBrush)ddaySegments[0].Brush).Color, "D-Day 使用该事件自己的颜色");

        // 未填颜色的事件同样走 CountdownBrush 回退默认色（不是黑/透明）
        var fallbackSegments = (IReadOnlyList<HaloSegment>)buildLine.Invoke(panel, new object[] { new CountdownLine("默认色", 2, "距默认色 2 天", false, "") })!;
        Assert.Equal(Color.FromRgb(0xFF, 0x6B, 0x6B), ((SolidColorBrush)fallbackSegments[1].Brush).Color);

        // 彩蛋共用的 BuildCountdownDaysLine 签名保持（彩蛋动画仍走它，按事件颜色/字号）
        var eggSegments = (IReadOnlyList<HaloSegment>)buildDays!.Invoke(panel, new object?[] { "期末考试", 6, "#317FFF" })!;
        Assert.Equal(2, eggSegments.Count);
        Assert.Equal("距期末考试 ", eggSegments[0].Text);
        Assert.Equal("6 天", eggSegments[1].Text);
        Assert.Equal(13.0, eggSegments[1].FontSize);
        Assert.Equal(FontWeights.Bold, eggSegments[1].Weight ?? FontWeights.Normal);
        Assert.Equal(Color.FromRgb(0x31, 0x7F, 0xFF), ((SolidColorBrush)eggSegments[1].Brush).Color);
    }

    // =========================================================================
    // 源码静态回归：课表展开形态多行 + 生日行顺序 + 设置页“课表显示”列
    // =========================================================================

    [ClassPilotTest(Name = "v1.16 倒计时：RefreshInfo 逐行输出全部可见事件，生日行/纪念日行顺序与位置不变")]
    public static void 源码_RefreshInfo多行与生日行顺序()
    {
        var source = ReadSource("Views", "TimetablePanelWindow.xaml.cs");
        var refreshInfo = Slice(source, "private void RefreshInfo(", "private void RefreshTimetable(");

        // 不再只取最近一条：循环输出 BuildTimetableLines 的全部行，并传入全局开关 ShowCountdownOnPet
        Assert.False(refreshInfo.Contains("NextCountdown", StringComparison.Ordinal), "RefreshInfo 不应再只取最近一条 NextCountdown");
        Assert.True(refreshInfo.Contains("CountdownDisplay.BuildTimetableLines(", StringComparison.Ordinal), "RefreshInfo 应调用多行纯逻辑 CountdownDisplay.BuildTimetableLines");
        Assert.True(refreshInfo.Contains("settings.ShowCountdownOnPet", StringComparison.Ordinal), "必须传入全局开关 ShowCountdownOnPet（关闭时全部不显示）");
        Assert.True(refreshInfo.Contains("foreach (var dday in countdowns)", StringComparison.Ordinal), "必须遍历所有可见倒计时逐行输出");
        Assert.True(refreshInfo.Contains("lines.Add(BuildCountdownLine(dday));", StringComparison.Ordinal), "每行必须沿用现有 BuildCountdownLine（每事件各自的颜色/字号/加粗）");
        Assert.False(refreshInfo.Contains(".Take(", StringComparison.Ordinal), "不得对倒计时行数做截断（数量无上限）");
        Assert.False(refreshInfo.Contains("FirstOrDefault", StringComparison.Ordinal), "不得只取第一条");

        // 顺序：重要日子多行 → 生日行（当天有）→ 纪念日行（其它）
        var countdownLoop = refreshInfo.IndexOf("foreach (var dday in countdowns)", StringComparison.Ordinal);
        var birthday = refreshInfo.IndexOf("if (_todayBirthdayCount > 0)", StringComparison.Ordinal);
        var birthdayText = refreshInfo.IndexOf("今天有{_todayBirthdayCount}人过生日", StringComparison.Ordinal);
        var anniversary = refreshInfo.IndexOf("if (_anniversaryLineText.Length > 0)", StringComparison.Ordinal);
        Assert.True(countdownLoop >= 0 && birthday > countdownLoop, "生日行必须排在重要日子多行之后（保留 dev-celebration 的生日行）");
        Assert.True(birthdayText > birthday, "生日行文案必须保留");
        Assert.True(anniversary > birthdayText, "纪念日行（其它）必须在生日行之后");
        Assert.True(refreshInfo.Contains("InfoBody.ToolTip = _todayBirthdayCount > 0 ? _todayBirthdayTooltip : null;", StringComparison.Ordinal), "生日行 ToolTip 逻辑不应被回退");

        // 折叠态/专注便签保持简短：RefreshFoldedCard 与 ApplyNoteText 不应改用多行倒计时
        var folded = Slice(source, "private void RefreshFoldedCard(", "private static bool HasTemporaryPeriodsToday(");
        Assert.False(folded.Contains("BuildTimetableLines", StringComparison.Ordinal), "折叠态保持现有简短显示，不因多行倒计时撑高");
        var note = Slice(source, "private void ApplyNoteText(", "private void RelayoutNoteAfterTextChanged(");
        Assert.False(note.Contains("BuildTimetableLines", StringComparison.Ordinal), "专注便签保持现有简短显示");
        Assert.True(note.Contains("birthdayMark", StringComparison.Ordinal), "专注便签的生日小标记不应被回退");

        // 时间彩蛋：仍以 NextCountdown 决定跳动的那一场（口径不变），其余事件行照常列在下方；彩蛋结束后恢复 RefreshInfo + 尺寸重算
        var egg = Slice(source, "private void RefreshEggInfo(", "private static SolidColorBrush CountdownBrush(");
        Assert.True(egg.Contains("_eggHasDday", StringComparison.Ordinal), "彩蛋 D-Day 分支不应被删除");
        Assert.True(egg.Contains("BuildCountdownDaysLine(_eggDdayName, ddayDays, _eggDdayColor)", StringComparison.Ordinal), "彩蛋仍应使用彩蛋行（天数取彩蛋当前值）");
        Assert.True(egg.Contains("BuildTimetableLines", StringComparison.Ordinal), "彩蛋期间其余课表显示事件仍应逐行列在下方（卡片高度不跳变）");
        Assert.True(egg.Contains("RefreshInfo(_snapshot, ResolveOverrunElapsed());", StringComparison.Ordinal), "彩蛋结束后应恢复 RefreshInfo");
        Assert.True(egg.Contains("UpdateCardSizeIfNeeded();", StringComparison.Ordinal), "彩蛋结束后应重算卡片尺寸");
        Assert.True(source.Contains("private void StartCountdownEgg()", StringComparison.Ordinal) && source.Contains("_eggHasDday = dday is { } ddayValue && !ddayValue.IsToday && ddayValue.DaysLeft > 0;", StringComparison.Ordinal), "时间彩蛋触发逻辑不应改动");

        // 高度自适应：PanelCard.Measure(280, +∞) 后按内容重算窗口尺寸；内容变高时底边锚定，避免压到宠物或被屏幕下缘裁剪
        var layout = Slice(source, "private void ApplyCardLayout(", "internal static bool ShouldPersistCardPosition(");
        Assert.True(layout.Contains("PanelCard.Measure(new Size(280, double.PositiveInfinity));", StringComparison.Ordinal), "卡片必须按内容无限高度测量（多行自动撑高）");
        Assert.True(layout.Contains("var windowH = Math.Ceiling(designH * scale) + CardMargin * 2;", StringComparison.Ordinal), "窗口高度必须随设计高度增长");
        Assert.True(layout.Contains("_lastLaidOutWindowHeight - windowH", StringComparison.Ordinal), "内容高度变化时应保持底边锚定（向上撑/收回）");
        Assert.True(layout.Contains("ClampCardPhysicalPosition(_windowLeft, _windowTop, windowW, windowH)", StringComparison.Ordinal), "最终仍应把整个窗口夹回工作区");
        var updateSize = Slice(source, "private void UpdateCardSizeIfNeeded()", "// v1.15 U13：多显示器 / DPI 定位辅助");
        Assert.True(updateSize.Contains("PanelCard.Measure(new Size(280, double.PositiveInfinity));", StringComparison.Ordinal), "UpdateCardSizeIfNeeded 仍按内容测高");
        Assert.True(updateSize.Contains("ApplyCardLayout(Settings);", StringComparison.Ordinal), "内容高度变化时必须重新应用卡片布局");
        // 每行自然行高（InfoBody 未设置 RowHeight 固定值），多行不会被压扁/裁剪
        var xaml = ReadSource("Views", "TimetablePanelWindow.xaml");
        Assert.True(xaml.Contains("<pet:HaloTextStack x:Name=\"InfoBody\" LineSpacing=\"2\" Margin=\"0,9,0,0\" />", StringComparison.Ordinal), "InfoBody 应保持自然行高、不设固定高度");
        Assert.True(source.Contains("settings.CountdownEvents,", StringComparison.Ordinal) && source.Contains("DateOnly.FromDateTime(_previewTime ?? DateTime.Now),", StringComparison.Ordinal), "课表行使用当前日期口径（含 QA 预览时间）");
    }

    [ClassPilotTest(Name = "v1.16 倒计时：设置页考试倒计时列表每行有独立‘课表显示’勾选 + 全部显示/全部隐藏 + 实时保存")]
    public static void 源码_设置页课表显示列与快捷按钮()
    {
        var source = ReadSource("Views", "SettingsWindow.Sections.cs");
        // 考试倒计时专属区域：BuildCountdownSection 起，到 AddCountdownEvent 之前（含 SetCountdownEnabled / SetCountdownShowOnTimetable / SetAllCountdownShowOnTimetable / SaveCountdownDraft）
        var section = Slice(source, "private FrameworkElement BuildCountdownSection()", "private void AddCountdownEvent()");

        // 每行独立勾选
        Assert.True(section.Contains("Content = \"课表显示\"", StringComparison.Ordinal), "每个倒计时事件行必须有“课表显示”勾选项");
        Assert.True(section.Contains("IsChecked = item.ShowOnTimetable", StringComparison.Ordinal), "勾选状态必须绑定到事件自己的 ShowOnTimetable");
        Assert.True(section.Contains("SetCountdownShowOnTimetable(item, true)", StringComparison.Ordinal), "勾选应独立保存为 true");
        Assert.True(section.Contains("SetCountdownShowOnTimetable(item, false)", StringComparison.Ordinal), "取消勾选应独立保存为 false");
        Assert.True(section.Contains("SetCountdownEnabled(item, true)", StringComparison.Ordinal) && section.Contains("SetCountdownEnabled(item, false)", StringComparison.Ordinal), "原有“启用”开关必须保留");
        Assert.True(section.Contains("Grid.SetColumn(showOnTimetable, 4);", StringComparison.Ordinal), "“课表显示”应位于独立的第 5 列（索引 4）");
        Assert.True(section.Contains("Grid.SetColumn(delete, 5);", StringComparison.Ordinal), "“删除”应右移到第 6 列，避免与新勾选重叠");
        Assert.True(section.Contains("AddHeaderCell(header, \"课表显示\", 4, double.NaN);", StringComparison.Ordinal), "表头应有“课表显示”列");

        // 保存路径：只写 ShowOnTimetable 再走原有 SaveCountdownDraft（Settings.Update → Changed → 课表刷新）
        var setter = Slice(section, "private void SetCountdownShowOnTimetable(", "private void SetAllCountdownShowOnTimetable(");
        Assert.True(setter.Contains("if (item.ShowOnTimetable == value) return;", StringComparison.Ordinal));
        Assert.True(setter.Contains("item.ShowOnTimetable = value;", StringComparison.Ordinal));
        Assert.True(setter.Contains("SaveCountdownDraft();", StringComparison.Ordinal), "切换后必须立即保存");
        Assert.False(setter.Contains("item.Enabled", StringComparison.Ordinal), "切换课表显示不得改动 Enabled");
        Assert.False(setter.Contains("item.Color", StringComparison.Ordinal) || setter.Contains("item.Name", StringComparison.Ordinal), "切换课表显示不得改动颜色/名称");

        var save = Slice(source, "private void SaveCountdownDraft()", "private void AddCountdownEvent()");
        Assert.True(save.Contains("Settings.Update(x => x.CountdownEvents = _countdownDraft.Select(e => e.Clone()).ToList());", StringComparison.Ordinal), "必须走原有 Settings.Update 保存（触发 Settings.Changed → 课表即时刷新）");

        // 可选快捷按钮：全部显示 / 全部隐藏，只改 ShowOnTimetable，不设数量上限
        Assert.True(section.Contains("Content = \"全部显示\"", StringComparison.Ordinal), "应提供“全部显示”快捷按钮");
        Assert.True(section.Contains("Content = \"全部隐藏\"", StringComparison.Ordinal), "应提供“全部隐藏”快捷按钮");
        Assert.True(section.Contains("SetAllCountdownShowOnTimetable(true)", StringComparison.Ordinal));
        Assert.True(section.Contains("SetAllCountdownShowOnTimetable(false)", StringComparison.Ordinal));
        var setAll = Slice(section, "private void SetAllCountdownShowOnTimetable(bool value)", "private void SaveCountdownDraft()");
        Assert.True(setAll.Contains("foreach (var ev in _countdownDraft) ev.ShowOnTimetable = value;", StringComparison.Ordinal), "全部显示/隐藏只改 ShowOnTimetable");
        Assert.False(setAll.Contains("ev.Enabled", StringComparison.Ordinal), "全部显示/隐藏不得改动启用状态");
        Assert.False(setAll.Contains(".Take(", StringComparison.Ordinal) || setAll.Contains("Max", StringComparison.Ordinal), "不应对数量设上限");
        Assert.True(setAll.Contains("SaveCountdownDraft();", StringComparison.Ordinal) && setAll.Contains("RebuildCountdownList();", StringComparison.Ordinal), "批量修改后应立即保存并重建列表");
        // AddCountdownEvent 紧跟在 section 末尾之后，单独从完整源码里取它的方法体
        var add = Slice(source, "private void AddCountdownEvent()", "private void DeleteCountdownEvent(");
        Assert.True(add.Contains("ShowOnTimetable = true", StringComparison.Ordinal), "新增事件默认勾选课表显示");

        // 保存路径上的 Settings.Changed 订阅仍在课表窗（即时刷新链路未被本改动破坏）
        var timetable = ReadSource("Views", "TimetablePanelWindow.xaml.cs");
        Assert.True(timetable.Contains("services.Settings.Changed += OnSettingsChanged;", StringComparison.Ordinal), "课表窗应继续订阅 Settings.Changed");
        Assert.True(Slice(timetable, "private void OnSettingsChanged(", "private void OnDutyChanged(").Contains("RefreshAll(force: true);", StringComparison.Ordinal), "Settings.Changed 后应强制刷新（含 RefreshInfo 多行）");
    }

    private static string ReadSource(params string[] relativeParts)
    {
        var root = TestFileBuilder.TryFindRepoRoot()
                   ?? throw new Exception("找不到仓库根目录（ClassPilot.sln）");
        var path = Path.Combine(new[] { root, "src", "ClassPilot" }.Concat(relativeParts).ToArray());
        if (!File.Exists(path)) throw new Exception("找不到源文件：" + path);
        return File.ReadAllText(path);
    }

    private static string Slice(string text, string startMarker, string endMarker)
    {
        var start = text.IndexOf(startMarker, StringComparison.Ordinal);
        if (start < 0) throw new Exception("找不到起始标记：" + startMarker);
        var end = text.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        if (end < 0) throw new Exception("找不到结束标记：" + endMarker);
        return text.Substring(start, end - start);
    }
}
