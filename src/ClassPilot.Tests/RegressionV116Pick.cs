using System.Text;
using ClassPilot.Core.Models;
using ClassPilot.Core.Picker;
using ClassPilot.Core.Rosters;

namespace ClassPilot.Tests;

/// <summary>
/// v1.16 抽签 2.0：全班不重复轮转池（一轮抽完再开）。
/// 覆盖：一轮内不重复且全员覆盖、下一轮重开、开关关闭走旧算法、持久化续池、花名册增删/切换重置、小班与空名单边界、旧文件/损坏文件容错。
/// </summary>
public static class RegressionV116Pick
{
    private static readonly DateTime BaseTime = new(2026, 12, 26, 9, 0, 0);

    private static List<Student> MakeStudents(int count, string prefix = "学生")
        => Enumerable.Range(0, count)
            .Select(i => new Student { Id = (20260101 + i).ToString(), Name = $"{prefix}{i + 1:00}" })
            .ToList();

    private static (RosterService Rosters, PickService Picker, FakeSettingsService Settings, TempWorkspace Ws) Create(
        int count, DateTime? now = null, bool persistHistory = false, bool? rotation = null, string rosterName = "测试班")
    {
        var ws = new TempWorkspace();
        var settings = new FakeSettingsService();
        if (rotation is not null) settings.Current.PickRotationPoolEnabled = rotation.Value;
        var clock = now ?? BaseTime;
        var rosters = new RosterService(settings, ws.File("rosters.json"), () => clock);
        var roster = rosters.CreateManual(rosterName, MakeStudents(count));
        rosters.SetActive(roster.Id);
        var picker = new PickService(rosters, settings, () => clock, () => null, ws.File("pick-history.json"), persistHistory);
        return (rosters, picker, settings, ws);
    }

    [ClassPilotTest]
    public static void V116轮转池_默认开启且N人连续抽N次不重复_第N加1次重开新一轮()
    {
        var (rosters, picker, settings, ws) = Create(8);
        using var _ = ws;
        Assert.True(settings.Current.PickRotationPoolEnabled, "v1.16：不重复轮转池默认应开启");
        var roster = rosters.Active!;
        Assert.Equal(1, picker.CycleNumber, "新名单轮次应为 1");
        Assert.Equal(8, picker.CycleRemainingCount);

        // 第 1 轮：连续抽 8 次，无重复、全员覆盖
        var round1 = new List<string>();
        for (var i = 0; i < 8; i++)
        {
            var result = picker.Pick();
            round1.Add(result.Student.Key);
            Assert.True(roster.Students.Any(s => s.Key == result.Student.Key), "抽中的学生必须来自当前花名册");
            Assert.Equal(1, picker.CycleNumber, $"第 1 轮内轮次不应变化（第 {i + 1} 次）");
            Assert.Equal(7 - i, picker.CycleRemainingCount, $"第 {i + 1} 次抽完后本轮剩余人数");
        }
        Assert.Equal(8, round1.Distinct(StringComparer.Ordinal).Count(), "一轮内 8 次抽签不能有重复");
        Assert.True(round1.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(
            roster.Students.Select(s => s.Key).OrderBy(k => k, StringComparer.Ordinal)), "一轮应恰好覆盖全部学生");
        Assert.Equal(0, picker.CycleRemainingCount, "第 N 次抽完后本轮剩余 0 人，等待下一次开启新一轮");

        // 第 N+1 次：开启第 2 轮
        var firstOfRound2 = picker.Pick();
        Assert.Equal(2, picker.CycleNumber, "第 N+1 次应开启第 2 轮");
        Assert.Equal(7, picker.CycleRemainingCount);
        var round2 = new List<string> { firstOfRound2.Student.Key };
        for (var i = 0; i < 7; i++)
        {
            round2.Add(picker.Pick().Student.Key);
            Assert.Equal(2, picker.CycleNumber);
        }
        Assert.Equal(8, round2.Distinct(StringComparer.Ordinal).Count(), "新一轮内仍不能重复");
        Assert.Equal(0, picker.CycleRemainingCount);
        Assert.Equal(2, picker.CycleNumber);

        // 第 3 轮：再次重开
        picker.Pick();
        Assert.Equal(3, picker.CycleNumber);
        Assert.Equal(7, picker.CycleRemainingCount);
        // 内部历史仍记录（不提供导出，仅保留必要数据）
        Assert.Equal(17, picker.RecentPicks.Count);
    }

    [ClassPilotTest]
    public static void V116轮转池_多轮统计每轮每人恰好一次()
    {
        var (_, picker, _, ws) = Create(7);
        using var _ = ws;
        var perCycle = new Dictionary<int, List<string>>();
        for (var i = 0; i < 7 * 10 + 1; i++)
        {
            var r = picker.Pick();
            var cycle = picker.CycleNumber;
            if (!perCycle.TryGetValue(cycle, out var list)) perCycle[cycle] = list = new List<string>();
            list.Add(r.Student.Key);
        }
        Assert.Equal(11, picker.CycleNumber, "抽 71 次 = 10 整轮 + 第 11 轮第 1 人");
        for (var c = 1; c <= 10; c++)
            Assert.Equal(7, perCycle[c].Distinct(StringComparer.Ordinal).Count(), $"第 {c} 轮应每人恰好一次");
        Assert.Equal(1, perCycle[11].Count);
        Assert.Equal(6, picker.CycleRemainingCount);
    }

    [ClassPilotTest]
    public static void V116轮转池_开关关闭走旧间隔逻辑且不写池文件()
    {
        using var ws = new TempWorkspace();
        var settings = new FakeSettingsService();
        settings.Current.PickRotationPoolEnabled = false;
        Assert.False(settings.Current.PickRotationPoolEnabled);
        var now = BaseTime;
        var rosters = new RosterService(settings, ws.File("rosters.json"), () => now);
        var roster = rosters.CreateManual("测试班", MakeStudents(30));
        rosters.SetActive(roster.Id);
        var picker = new PickService(rosters, settings, () => now, () => null, ws.File("pick-history.json"), persistHistory: true);
        var lastIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < 400; i++)
        {
            now = now.AddSeconds(2);
            var result = picker.Pick();
            var key = result.Student.Key;
            if (lastIndex.TryGetValue(key, out var last))
            {
                var between = i - last - 1;
                Assert.True(between >= 4, $"关闭轮转池后应走旧间隔逻辑：{key} 两次之间只隔了 {between} 次");
            }
            lastIndex[key] = i;
        }
        Assert.False(File.Exists(ws.File("pick-cycle.json")), "关闭轮转池时不应写入 pick-cycle.json");
        // 访问器在未启用时仍如实反映“本轮=第 1 轮、全员在池”，供 UI 决定是否展示
        Assert.Equal(1, picker.CycleNumber);
        Assert.Equal(30, picker.CycleRemainingCount);
    }

    [ClassPilotTest]
    public static void V116轮转池_持久化重开续池()
    {
        using var ws = new TempWorkspace();
        var settings = new FakeSettingsService();
        var now = BaseTime;
        var rosters = new RosterService(settings, ws.File("rosters.json"), () => now);
        var roster = rosters.CreateManual("测试班", MakeStudents(6));
        rosters.SetActive(roster.Id);
        var historyFile = ws.File("pick-history.json");
        var picker = new PickService(rosters, settings, () => now, () => null, historyFile);
        var drawn = new List<string>();
        for (var i = 0; i < 2; i++) { now = now.AddMinutes(1); drawn.Add(picker.Pick().Student.Key); }
        Assert.Equal(4, picker.CycleRemainingCount);
        Assert.True(File.Exists(ws.File("pick-cycle.json")), "轮转池状态应持久化到 pick-cycle.json");

        // 模拟重启：重新创建服务（同一数据文件）
        var reloaded = new PickService(rosters, settings, () => now, () => null, historyFile);
        Assert.Equal(1, reloaded.CycleNumber, "重启后仍应在第 1 轮");
        Assert.Equal(4, reloaded.CycleRemainingCount, "重启后本轮剩余 4 人");
        Assert.Equal(2, reloaded.RecentPicks.Count, "历史不受影响");

        // 继续抽完本轮：剩余 4 次应恰好补齐没被抽过的 4 人
        var rest = new List<string>();
        for (var i = 0; i < 4; i++) { now = now.AddMinutes(1); rest.Add(reloaded.Pick().Student.Key); }
        Assert.Equal(4, rest.Distinct(StringComparer.Ordinal).Count(), "续池后本轮剩余 4 人仍不重复");
        var all = drawn.Concat(rest).ToList();
        Assert.Equal(6, all.Distinct(StringComparer.Ordinal).Count(), "重启前后合计恰好覆盖全班 6 人");
        Assert.Equal(1, reloaded.CycleNumber);
        Assert.Equal(0, reloaded.CycleRemainingCount);

        // 重启后第一次抽签开启第 2 轮
        var reopened = new PickService(rosters, settings, () => now, () => null, historyFile);
        now = now.AddMinutes(1);
        reopened.Pick();
        Assert.Equal(2, reopened.CycleNumber);
        Assert.Equal(5, reopened.CycleRemainingCount);
        Assert.True(File.ReadAllText(ws.File("pick-cycle.json"), Encoding.UTF8).Contains("remainingKeys", StringComparison.Ordinal));
    }

    [ClassPilotTest]
    public static void V116轮转池_花名册增删重置该名单池()
    {
        var (rosters, picker, _, ws) = Create(5);
        using var _ = ws;
        var roster = rosters.Active!;
        picker.Pick();
        picker.Pick();
        Assert.Equal(3, picker.CycleRemainingCount);
        Assert.Equal(1, picker.CycleNumber);

        // 新增 1 名学生 -> 池重置为第 1 轮、6 人全部在池
        var withNew = rosters.Get(roster.Id)!;
        withNew.Students.Add(new Student { Id = "20260199", Name = "新同学" });
        rosters.Update(withNew);
        Assert.Equal(1, picker.CycleNumber, "花名册新增学生后轮次应重置为 1");
        Assert.Equal(6, picker.CycleRemainingCount, "新增后池应包含全部 6 人");
        var roundAfterAdd = new List<string>();
        for (var i = 0; i < 6; i++) roundAfterAdd.Add(picker.Pick().Student.Key);
        Assert.Equal(6, roundAfterAdd.Distinct(StringComparer.Ordinal).Count(), "重置后的新一轮应覆盖含新同学在内的 6 人且不重复");
        Assert.Equal(0, picker.CycleRemainingCount);

        // 开始第 2 轮并抽 1 人，然后删除 1 名学生 -> 池重置
        var firstOfRound2 = picker.Pick().Student.Key;
        Assert.Equal(2, picker.CycleNumber);
        Assert.Equal(5, picker.CycleRemainingCount);
        var withRemoved = rosters.Get(roster.Id)!;
        var removed = withRemoved.Students.First(s => s.Key != firstOfRound2);
        withRemoved.Students.Remove(removed);
        rosters.Update(withRemoved);
        Assert.Equal(1, picker.CycleNumber, "花名册删除学生后轮次应重置为 1");
        Assert.Equal(5, picker.CycleRemainingCount, "删除后池应为当前剩余 5 人全员在池");
        var afterRemove = new List<string>();
        for (var i = 0; i < 5; i++) afterRemove.Add(picker.Pick().Student.Key);
        Assert.Equal(5, afterRemove.Distinct(StringComparer.Ordinal).Count(), "删除后新一轮应对当前 5 人覆盖且不重复");
        Assert.False(afterRemove.Contains(removed.Key), "已删除的学生不能再被抽到");
        Assert.True(rosters.Active!.Students.Count == 5);
        Assert.Equal(0, picker.CycleRemainingCount);
    }

    [ClassPilotTest]
    public static void V116轮转池_切换花名册重置该名单池()
    {
        using var ws = new TempWorkspace();
        var settings = new FakeSettingsService();
        var now = BaseTime;
        var rosters = new RosterService(settings, ws.File("rosters.json"), () => now);
        var a = rosters.CreateManual("A班", MakeStudents(4, "甲"));
        var b = rosters.CreateManual("B班", MakeStudents(3, "乙"));
        rosters.SetActive(a.Id);
        var picker = new PickService(rosters, settings, () => now, () => null, ws.File("pick-history.json"));

        var a1 = picker.Pick();
        var a2 = picker.Pick();
        Assert.Equal(2, picker.CycleRemainingCount);
        Assert.Equal(1, picker.CycleNumber);

        // 切到 B 班：B 班从第 1 轮、全员 3 人在池开始
        rosters.SetActive(b.Id);
        Assert.Equal(1, picker.CycleNumber, "切换名单后轮次应从 1 开始");
        Assert.Equal(3, picker.CycleRemainingCount, "切换后应按新名单全员入池");
        var bPicks = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            var r = picker.Pick();
            Assert.True(r.Roster.Id == b.Id, "应只抽 B 班学生");
            bPicks.Add(r.Student.Key);
            Assert.Equal(1, picker.CycleNumber, "B 班第 1 轮内轮次不变");
        }
        Assert.Equal(3, bPicks.Distinct(StringComparer.Ordinal).Count(), "B 班一轮内 3 人无重复");

        // 再切回 A 班：A 班的池已重置（不保留切换前的剩余池）
        rosters.SetActive(a.Id);
        Assert.Equal(1, picker.CycleNumber, "切回 A 班应重置为第 1 轮");
        Assert.Equal(4, picker.CycleRemainingCount, "切回 A 班应全员重新入池");
        var aPicks = new List<string> { picker.Pick().Student.Key, picker.Pick().Student.Key, picker.Pick().Student.Key, picker.Pick().Student.Key };
        Assert.Equal(4, aPicks.Distinct(StringComparer.Ordinal).Count(), "A 班重置后一轮内 4 人无重复");
        Assert.True(aPicks.Contains(a1.Student.Key) || aPicks.Contains(a2.Student.Key), "重置后可以再次抽到之前抽过的学生");
    }

    [ClassPilotTest]
    public static void V116轮转池_一人班与两人班边界()
    {
        // 1 人：每次都是他，但每抽一次就是完整的一轮
        var (_, solo, _, ws1) = Create(1);
        using (ws1)
        {
            for (var i = 0; i < 5; i++)
            {
                var r = solo.Pick();
                Assert.Equal("20260101", r.Student.Id);
                Assert.Equal(i + 1, solo.CycleNumber, "一人班每抽一次都应开启/处于新的一轮");
                Assert.Equal(0, solo.CycleRemainingCount);
            }
        }

        // 2 人：每 2 次为一轮，同一轮内不重复，一轮抽完才重开
        var (_, duo, _, ws2) = Create(2);
        using (ws2)
        {
            for (var cycle = 1; cycle <= 10; cycle++)
            {
                var first = duo.Pick();
                Assert.Equal(cycle, duo.CycleNumber);
                Assert.Equal(1, duo.CycleRemainingCount);
                var second = duo.Pick();
                Assert.Equal(cycle, duo.CycleNumber);
                Assert.Equal(0, duo.CycleRemainingCount);
                Assert.True(first.Student.Key != second.Student.Key, $"第 {cycle} 轮内两人不能重复");
            }
            Assert.Equal(10, duo.CycleNumber, "第 10 轮刚抽完（剩余 0），第 11 轮还没开始");
            var nextRoundFirst = duo.Pick();
            Assert.Equal(11, duo.CycleNumber, "第 10 轮抽完后的下一次抽签才开启第 11 轮");
            Assert.Equal(1, duo.CycleRemainingCount);
            Assert.True(nextRoundFirst.Student.Id is "20260101" or "20260102", "第 11 轮第 1 人应仍是班内两名学生之一");
        }
    }

    [ClassPilotTest]
    public static void V116轮转池_空名单抛友好异常且不破坏状态()
    {
        using var ws = new TempWorkspace();
        var settings = new FakeSettingsService();
        var now = BaseTime;
        var rosters = new RosterService(settings, ws.File("rosters.json"), () => now);
        var empty = rosters.CreateManual("空班", new List<Student>());
        rosters.SetActive(empty.Id);
        var picker = new PickService(rosters, settings, () => now, () => null, ws.File("pick-history.json"));
        Assert.Equal(0, picker.CycleNumber);
        Assert.Equal(0, picker.CycleRemainingCount);
        var ex = Assert.Throws<InvalidOperationException>(() => picker.Pick());
        Assert.True(ex.Message.Contains("花名册") && ex.Message.Contains("学生"), "空名单应给出友好中文提示");
        Assert.False(File.Exists(ws.File("pick-cycle.json")), "空名单抽签失败不应写入池文件");

        // 只有无效空行也视为空名单
        var blank = rosters.CreateManual("空白行", new List<Student> { new() { Id = " ", Name = "" } });
        rosters.SetActive(blank.Id);
        Assert.Equal(0, picker.CycleRemainingCount);
        Assert.Throws<InvalidOperationException>(() => picker.Pick());

        // 没有花名册时访问器返回 Empty，不抛异常
        var emptyService = new PickService(new RosterService(settings, ws.File("empty-rosters.json"), () => now), settings, () => now, () => null, ws.File("empty-history.json"));
        Assert.Equal(0, emptyService.CycleNumber);
        Assert.Equal(0, emptyService.CycleRemainingCount);
        Assert.Equal(0, emptyService.GetCycleInfo().TotalCount);
        Assert.Throws<InvalidOperationException>(() => emptyService.Pick());
    }

    [ClassPilotTest]
    public static void V116轮转池_损坏文件与旧格式容错_兼容手工写入的旧状态()
    {
        using var ws = new TempWorkspace();
        var settings = new FakeSettingsService();
        var now = BaseTime;
        var rosters = new RosterService(settings, ws.File("rosters.json"), () => now);
        var roster = rosters.CreateManual("测试班", MakeStudents(5));
        rosters.SetActive(roster.Id);
        var historyFile = ws.File("pick-history.json");
        var cycleFile = ws.File("pick-cycle.json");

        // 1) 损坏 JSON：不抛异常，从第 1 轮全员在池开始
        File.WriteAllText(cycleFile, "{ this is not valid json", Encoding.UTF8);
        var fromCorrupt = new PickService(rosters, settings, () => now, () => null, historyFile);
        Assert.Equal(1, fromCorrupt.CycleNumber);
        Assert.Equal(5, fromCorrupt.CycleRemainingCount);
        var first = fromCorrupt.Pick();
        Assert.Equal(1, fromCorrupt.CycleNumber);
        Assert.Equal(4, fromCorrupt.CycleRemainingCount);
        Assert.True(File.Exists(cycleFile), "抽签后应以有效 JSON 重新写出池文件");

        // 2) 旧/缺字段状态（没有 allKeys，无法证明与当前名单一致）：视为失效，从第 1 轮全员在池开始
        File.WriteAllText(cycleFile, "{\"rosterId\":\"" + roster.Id + "\",\"cycleNumber\":3,\"remainingKeys\":[\"20260101\"]}", Encoding.UTF8);
        var fromOld = new PickService(rosters, settings, () => now + TimeSpan.FromMinutes(1), () => null, historyFile);
        Assert.Equal(1, fromOld.CycleNumber);
        Assert.Equal(5, fromOld.CycleRemainingCount);

        // 3) 手工写入的合法状态（模拟旧版本/其它来源写出的兼容格式，含未知字段）：正确续池，只从剩余键里抽
        var keys = roster.Students.Select(s => s.Key).ToList();
        var remaining = new[] { keys[3], keys[1] };
        var json = "{\"rosterId\":\"" + roster.Id + "\",\"cycleNumber\":2,\"allKeys\":[" + string.Join(",", keys.Select(k => "\"" + k + "\"")) +
                   "],\"remainingKeys\":[\"" + remaining[0] + "\",\"" + remaining[1] + "\"],\"updatedAt\":\"2026-12-26T08:00:00\",\"someFutureField\":123}";
        File.WriteAllText(cycleFile, json, Encoding.UTF8);
        var resumed = new PickService(rosters, settings, () => now + TimeSpan.FromMinutes(2), () => null, historyFile);
        Assert.Equal(2, resumed.CycleNumber, "兼容旧状态：应续第 2 轮");
        Assert.Equal(2, resumed.CycleRemainingCount);
        var p1 = resumed.Pick();
        var p2 = resumed.Pick();
        Assert.True(remaining.Contains(p1.Student.Key) && remaining.Contains(p2.Student.Key) && p1.Student.Key != p2.Student.Key,
            "续池后两次抽签应恰好抽完手工写入的剩余 2 人");
        Assert.Equal(0, resumed.CycleRemainingCount);
        Assert.Equal(2, resumed.CycleNumber);
        resumed.Pick();
        Assert.Equal(3, resumed.CycleNumber, "剩余池抽完后下一次开启下一轮");
        Assert.Equal(4, resumed.CycleRemainingCount);
    }

    [ClassPilotTest]
    public static void V116轮转池_持久化文件是原子写且Roundtrip字段完整()
    {
        var (rosters, picker, _, ws) = Create(4, persistHistory: true);
        using var _ = ws;
        picker.Pick();
        var path = ws.File("pick-cycle.json");
        var state = System.Text.Json.JsonSerializer.Deserialize<PickCycleState>(File.ReadAllText(path, Encoding.UTF8),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true });
        Assert.NotNull(state);
        Assert.Equal(rosters.Active!.Id, state!.RosterId);
        Assert.Equal(1, state.CycleNumber);
        Assert.Equal(4, state.AllKeys.Count);
        Assert.Equal(3, state.RemainingKeys.Count);
        Assert.Equal(3, state.RemainingKeys.Distinct(StringComparer.Ordinal).Count());
        Assert.True(state.AllKeys.All(k => rosters.Active!.Students.Any(s => s.Key == k)));
        var drawn = rosters.Active!.Students.Where(s => !state.RemainingKeys.Contains(s.Key)).ToList();
        Assert.Equal(1, drawn.Count, "抽了 1 次后应恰好 1 人不在剩余池");
        Assert.False(File.Exists(path + ".tmp"), "原子写完成后不应遗留 .tmp");
    }
}
