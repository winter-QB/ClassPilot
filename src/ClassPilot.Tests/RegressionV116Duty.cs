using System.Reflection;
using System.Text;
using System.Text.Json;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Duty;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;
using ClassPilot.Core.Remote;
using ClassPilot.Core.Rosters;
using ClassPilot.Core.Settings;

namespace ClassPilot.Tests;

/// <summary>
/// ClassPilot v1.16 值日 2.0 回归测试：
/// 临时换组 vs 永久轮换、值日检查清单（勾选/全部勾选撤销/零点重置/自动显示判定）、
/// 本学期值日统计、缺值/替值/次日还值记录、拍照留档（路径安全化/目录设置/大小与格式/权限）、手机网页入口。
/// </summary>
public static class RegressionV116Duty
{
    private static readonly DateOnly Anchor = new(2026, 9, 7); // 周一
    private static readonly DateTime Now = new(2026, 9, 25, 16, 40, 0); // 周五 16:40（放学后）

    // =========================================================================
    // 1) 换组：临时换组 vs 永久轮换
    // =========================================================================

    [ClassPilotTest]
    public static void 临时换组_只影响本周_下周仍按原基准()
    {
        using var ws = new TempWorkspace();
        var (settings, rosters) = CreateEnv(ws);
        var duty = Create(ws, settings, rosters);
        duty.Save(CreateConfig(DutyMode.Weekly, Anchor, 4, 2));

        var week2 = Anchor.AddDays(7);
        // 临时换组：第 2 周临时显示第 4 组
        duty.SetWeekOverride(week2, "g4", false, "临时换组");
        Assert.Equal("第4组", duty.GetSchedule(week2).GroupName, "临时换组当周应显示所选组");
        Assert.Equal("第4组", duty.GetSchedule(week2.AddDays(2)).GroupName, "当周内任意一天都是所选组");
        Assert.Equal("第1组", duty.GetSchedule(Anchor).GroupName, "上一周不受影响");
        Assert.Equal("第3组", duty.GetSchedule(week2.AddDays(7)).GroupName, "临时换组后下周仍按原基准（第 3 周 = 第 3 组）");
        Assert.Equal("第4组", duty.GetSchedule(week2.AddDays(14)).GroupName, "再下周仍按原基准（第 4 周 = 第 4 组）");

        // 不改变永久基准配置
        var cfg = duty.Config;
        Assert.Null(cfg.RotationBaseMonday, "临时换组不应写入永久轮换基准");
        Assert.Null(cfg.RotationBaseGroupId);

        // 重载后依然：临时覆盖仅当周
        var reloaded = Create(ws, settings, rosters);
        Assert.Equal("第4组", reloaded.GetSchedule(week2).GroupName);
        Assert.Equal("第3组", reloaded.GetSchedule(week2.AddDays(7)).GroupName);

        // 撤销临时换组 → 回到原基准
        reloaded.SetWeekOverride(week2, null, false, null);
        Assert.Equal("第2组", reloaded.GetSchedule(week2).GroupName);
    }

    [ClassPilotTest]
    public static void 临时换组_值日模式_只改当天_明天仍按原基准()
    {
        using var ws = new TempWorkspace();
        var (settings, rosters) = CreateEnv(ws);
        var duty = Create(ws, settings, rosters);
        duty.Save(CreateConfig(DutyMode.Daily, Anchor, 4, 2));

        var day = Anchor.AddDays(1); // 原第 2 组
        duty.SetWeekOverride(day, "g4", false, "临时换组（当天）");
        Assert.Equal("第4组", duty.GetSchedule(day).GroupName);
        Assert.Equal("第3组", duty.GetSchedule(day.AddDays(1)).GroupName, "明天仍按原基准 = 第 3 组");
        Assert.Equal("第1组", duty.GetSchedule(Anchor).GroupName, "昨天不受影响");
        Assert.Null(duty.Config.RotationBaseGroupId);
    }

    [ClassPilotTest]
    public static void 永久轮换_值周_当前周设为G后下周为G下一组_再下周继续_并持久化()
    {
        using var ws = new TempWorkspace();
        var (settings, rosters) = CreateEnv(ws);
        var duty = Create(ws, settings, rosters);
        duty.Save(CreateConfig(DutyMode.Weekly, Anchor, 4, 2));

        // 以“第 2 周（原本是第 2 组）”为当前周，永久轮换到第 4 组 G=g4
        var current = Anchor.AddDays(7);
        duty.SetPermanentRotation(current, "g4");

        Assert.Equal("第4组", duty.GetSchedule(current).GroupName, "当前周期 = G");
        Assert.Equal("第1组", duty.GetSchedule(current.AddDays(7)).GroupName, "下周 = G 的下一组（g4 → g1，循环）");
        Assert.Equal("第2组", duty.GetSchedule(current.AddDays(14)).GroupName, "再下周继续下一组");
        Assert.Equal("第3组", duty.GetSchedule(current.AddDays(21)).GroupName, "继续按顺序轮换");
        Assert.Equal("第4组", duty.GetSchedule(current.AddDays(28)).GroupName, "一圈后回到 G");

        // G = g2：下周 = g3，再下周 = g4
        var week1 = Anchor;
        var duty2 = Create(ws, settings, rosters);
        duty2.Save(CreateConfig(DutyMode.Weekly, Anchor, 4, 2));
        duty2.SetPermanentRotation(week1, "g2");
        Assert.Equal("第2组", duty2.GetSchedule(week1).GroupName);
        Assert.Equal("第3组", duty2.GetSchedule(week1.AddDays(7)).GroupName, "永久换组到 G=g2 后下周 = g3");
        Assert.Equal("第4组", duty2.GetSchedule(week1.AddDays(14)).GroupName, "再下周 = g4");
        Assert.Equal("第1组", duty2.GetSchedule(week1.AddDays(21)).GroupName, "之后回到 g1");

        // 持久化：重新加载仍生效
        var reloaded = Create(ws, settings, rosters);
        Assert.Equal("第2组", reloaded.GetSchedule(week1).GroupName);
        Assert.Equal("第3组", reloaded.GetSchedule(week1.AddDays(7)).GroupName);
        Assert.Equal("第4组", reloaded.GetSchedule(week1.AddDays(14)).GroupName);
        var cfg = reloaded.Config;
        Assert.Equal(Anchor, cfg.RotationBaseMonday);
        Assert.Equal("g2", cfg.RotationBaseGroupId);
        Assert.True(cfg.RotationBaseSetAt is not null, "应记录永久基准设置时间");

        // 预览也走永久基准
        var preview = reloaded.GetRotationPreview(week1, 4);
        Assert.Equal("第2组,第3组,第4组,第1组", string.Join(",", preview.Select(p => p.GroupName)), "预览也应走永久基准");
    }

    [ClassPilotTest]
    public static void 永久轮换_值日模式_当天设为G后明天为G下一组_再明天继续()
    {
        using var ws = new TempWorkspace();
        var (settings, rosters) = CreateEnv(ws);
        var duty = Create(ws, settings, rosters);
        duty.Save(CreateConfig(DutyMode.Daily, Anchor, 4, 2));

        var day = Anchor.AddDays(1); // 原本第 2 组
        duty.SetPermanentRotation(day, "g4");
        Assert.Equal("第4组", duty.GetSchedule(day).GroupName, "当天 = G");
        Assert.Equal("第1组", duty.GetSchedule(day.AddDays(1)).GroupName, "明天 = G 的下一组");
        Assert.Equal("第2组", duty.GetSchedule(day.AddDays(2)).GroupName, "再明天继续下一组");
        Assert.Equal("第3组", duty.GetSchedule(day.AddDays(3)).GroupName);
        Assert.Equal("第1组", duty.GetSchedule(Anchor).GroupName, "基准之前的历史日期仍按原轮换（第 1 天 = 第 1 组）");

        // 预览：从当天起 g4, g1, g2, g3
        var preview = duty.GetRotationPreview(day, 4);
        Assert.Equal("第4组,第1组,第2组,第3组", string.Join(",", preview.Select(p => p.GroupName)), "预览应从当天起按新基准轮换");

        // 持久化
        var reloaded = Create(ws, settings, rosters);
        Assert.Equal("第4组", reloaded.GetSchedule(day).GroupName);
        Assert.Equal("第1组", reloaded.GetSchedule(day.AddDays(1)).GroupName);
        Assert.Equal("第2组", reloaded.GetSchedule(day.AddDays(2)).GroupName);
        Assert.Equal(new DateOnly?(day), reloaded.Config.RotationBaseMonday);
    }

    [ClassPilotTest]
    public static void 永久轮换_所选组不是当前组_本周期改为所选组且后续按序()
    {
        using var ws = new TempWorkspace();
        var (settings, rosters) = CreateEnv(ws);
        var duty = Create(ws, settings, rosters);
        duty.Save(CreateConfig(DutyMode.Weekly, Anchor, 4, 2));

        // 第 1 周原本是 g1；选 g3 做永久轮换
        duty.SetPermanentRotation(Anchor, "g3");
        Assert.Equal("第3组", duty.GetSchedule(Anchor).GroupName, "当前周期（本周）改为所选组 G");
        Assert.Equal("第4组", duty.GetSchedule(Anchor.AddDays(7)).GroupName, "下一周期 = G 的下一组");
        Assert.Equal("第1组", duty.GetSchedule(Anchor.AddDays(14)).GroupName);
        Assert.Equal("第2组", duty.GetSchedule(Anchor.AddDays(21)).GroupName);
    }

    [ClassPilotTest]
    public static void 永久轮换_与临时覆盖和暂停兼容_清除后恢复原基准()
    {
        using var ws = new TempWorkspace();
        var (settings, rosters) = CreateEnv(ws);
        var duty = Create(ws, settings, rosters);
        duty.Save(CreateConfig(DutyMode.Weekly, Anchor, 4, 2));

        var week2 = Anchor.AddDays(7);
        // 第 2 周先临时换组到 g3，再永久轮换到 g4：本周期临时覆盖被新基准取代 → 显示 g4
        duty.SetWeekOverride(week2, "g3", false, "临时");
        duty.SetPermanentRotation(week2, "g4");
        Assert.Equal("第4组", duty.GetSchedule(week2).GroupName, "永久轮换后本周期以新基准为准（临时指定组覆盖被取代）");
        Assert.False(duty.Config.WeekOverrides.Any(w => w.WeekMonday == week2), "本周期临时换组记录应被移除");
        Assert.Equal("第1组", duty.GetSchedule(week2.AddDays(7)).GroupName, "下一周 = g4 的下一组");

        // 未来的临时覆盖仍保留并优先生效
        var week4 = Anchor.AddDays(21); // 无覆盖时应为 g2（g4→g1→g2）
        duty.SetWeekOverride(week4, "g3", false, "活动调换");
        Assert.Equal("第3组", duty.GetSchedule(week4).GroupName, "未来周的手动覆盖仍优先");
        Assert.Equal("第3组", duty.GetSchedule(week4.AddDays(7)).GroupName, "覆盖不改变之后的轮换基准（week2=g4 → week3=g1 → week4=g2 → week5=g3）");

        // 暂停周：暂停仍占一个周期，下一周 = G 的下一组
        var duty2 = Create(ws, settings, rosters);
        duty2.Save(CreateConfig(DutyMode.Weekly, Anchor, 4, 2));
        var week3 = Anchor.AddDays(14);
        duty2.SetWeekOverride(week3, null, true, "期中考试");
        duty2.SetPermanentRotation(week3, "g2");
        Assert.True(duty2.GetSchedule(week3).IsPaused, "已暂停的本周期保持暂停");
        Assert.Equal("第3组", duty2.GetSchedule(week3.AddDays(7)).GroupName, "暂停周之后 = G 的下一组");
        Assert.Equal("第4组", duty2.GetSchedule(week3.AddDays(14)).GroupName);

        // 历史记录（打卡）不受永久轮换影响
        duty2.CheckIn(Anchor);
        var before = duty2.Config.CheckIns.Count;
        duty2.ClearPermanentRotation();
        Assert.Equal(before, duty2.Config.CheckIns.Count, "清除永久基准不应影响打卡历史");
        Assert.Equal("第4组", duty2.GetSchedule(week3.AddDays(7)).GroupName, "清除后恢复原基准：第 3 周暂停仍占周期，第 4 周 = 第 4 组");
    }

    [ClassPilotTest]
    public static void 永久轮换_清除后恢复按开学第一周轮换()
    {
        using var ws = new TempWorkspace();
        var (settings, rosters) = CreateEnv(ws);
        var duty = Create(ws, settings, rosters);
        duty.Save(CreateConfig(DutyMode.Weekly, Anchor, 4, 2));

        duty.SetPermanentRotation(Anchor.AddDays(14), "g4");
        Assert.Equal("第4组", duty.GetSchedule(Anchor.AddDays(14)).GroupName);
        Assert.Equal("第1组", duty.GetSchedule(Anchor.AddDays(21)).GroupName);

        duty.ClearPermanentRotation();
        Assert.Null(duty.Config.RotationBaseMonday);
        Assert.Null(duty.Config.RotationBaseGroupId);
        Assert.Null(duty.Config.RotationBaseSetAt);
        Assert.Equal("第3组", duty.GetSchedule(Anchor.AddDays(14)).GroupName, "清除后恢复原基准：第 3 周 = 第 3 组");
        Assert.Equal("第4组", duty.GetSchedule(Anchor.AddDays(21)).GroupName);

        // 重载后也是清除状态
        var reloaded = Create(ws, settings, rosters);
        Assert.Null(reloaded.Config.RotationBaseGroupId);
        Assert.Equal("第3组", reloaded.GetSchedule(Anchor.AddDays(14)).GroupName);

        // 非法组被拒绝
        Assert.Throws<InvalidOperationException>(() => duty.SetPermanentRotation(Anchor, "not-exist"));
        Assert.Throws<ArgumentException>(() => duty.SetPermanentRotation(Anchor, "  "));
    }

    // =========================================================================
    // 2) 值日检查清单
    // =========================================================================

    [ClassPilotTest]
    public static void 清单_勾选与全部勾选撤销_按日期持久化()
    {
        using var ws = new TempWorkspace();
        var (settings, rosters) = CreateEnv(ws);
        var duty = Create(ws, settings, rosters);
        duty.Save(CreateConfig(DutyMode.Daily, Anchor, 3, 2));

        var day = Anchor; // 第 1 组
        var view = duty.GetChecklist(day);
        Assert.Equal("第1组", view.GroupName);
        Assert.Equal(3, view.TotalCount, "清单内容 = 当天全部岗位（擦黑板/扫地/倒垃圾）");
        Assert.Equal(0, view.DoneCount);
        Assert.False(view.IsComplete);
        Assert.True(view.Items.Where(i => i.TaskId is "t-blackboard" or "t-sweep").All(i => i.StudentIds.Count == 1 && i.StudentNames.Count == 1), "每个已分配岗位带成员名单");
        Assert.Equal("未安排", view.Items.First(i => i.TaskId == "t-trash").MembersText, "未分配岗位显示“未安排”");

        Assert.True(duty.SetChecklistItem(day, "t-sweep", true), "勾选“扫地”应返回 true");
        Assert.False(duty.SetChecklistItem(day, "t-sweep", true), "重复勾选同一状态返回 false");
        view = duty.GetChecklist(day);
        Assert.Equal(1, view.DoneCount);
        Assert.False(view.IsComplete, "只勾选部分岗位不算完成");
        Assert.True(view.Items.First(i => i.TaskId == "t-sweep").Done);
        Assert.False(duty.SetChecklistItem(day, "t-not-exist", true), "不在当天安排的岗位不能被勾选");
        Assert.Equal(1, duty.GetChecklist(day).DoneCount);

        // 持久化
        var reloaded = Create(ws, settings, rosters);
        Assert.Equal(1, reloaded.GetChecklist(day).DoneCount);
        Assert.True(reloaded.GetChecklist(day).Items.First(i => i.TaskId == "t-sweep").Done);

        // 全部勾选
        var changed = reloaded.SetChecklistAll(day, true);
        Assert.Equal(2, changed, "只统计状态变化的岗位数");
        Assert.True(reloaded.GetChecklist(day).IsComplete);
        Assert.Equal(3, reloaded.GetChecklist(day).DoneCount);
        Assert.Equal(0, reloaded.SetChecklistAll(day, true), "已全部勾选时再全部勾选无变化");

        // 全部撤销
        var undone = reloaded.SetChecklistAll(day, false);
        Assert.Equal(3, undone);
        Assert.Equal(0, reloaded.GetChecklist(day).DoneCount);
        Assert.False(reloaded.GetChecklist(day).IsComplete);

        // 重新勾选部分，之后临时换组 → 当天清单按新组重建（旧勾选不串组）
        reloaded.SetChecklistAll(day, true);
        reloaded.SetWeekOverride(day, "g2", false, "临时换组");
        var afterSwap = reloaded.GetChecklist(day);
        Assert.Equal("第2组", afterSwap.GroupName);
        Assert.Equal(0, afterSwap.DoneCount, "换组后清单属于新组，旧组的勾选不应保留");
        Assert.Equal("t-blackboard", afterSwap.Items[0].TaskId);
        Assert.True(afterSwap.Items[0].StudentIds.Contains("20260111"), "新组岗位成员来自第 2 组");
    }

    [ClassPilotTest]
    public static void 清单_按日期隔离_过了零点自动重置()
    {
        using var ws = new TempWorkspace();
        var (settings, rosters) = CreateEnv(ws);
        var duty = Create(ws, settings, rosters);
        duty.Save(CreateConfig(DutyMode.Daily, Anchor, 3, 2));

        var today = Anchor;
        var tomorrow = Anchor.AddDays(1);
        duty.SetChecklistAll(today, true);
        Assert.True(duty.GetChecklist(today).IsComplete);

        // 次日零点后：同一天的清单状态互不影响 → 次日从 0 开始（零点重置）
        var next = duty.GetChecklist(tomorrow);
        Assert.Equal(0, next.DoneCount, "次日清单应全部未勾选");
        Assert.False(next.IsComplete);
        Assert.Equal("第2组", next.GroupName, "次日按轮换为下一组");

        // 再勾选次日部分岗位，不影响前一天
        duty.SetChecklistItem(tomorrow, "t-sweep", true);
        Assert.True(duty.GetChecklist(today).IsComplete, "前一天的完成状态仍保留（历史统计要用）");
        Assert.Equal(1, duty.GetChecklist(tomorrow).DoneCount);

        // 持久化后依旧按日期隔离
        var reloaded = Create(ws, settings, rosters);
        Assert.True(reloaded.GetChecklist(today).IsComplete);
        Assert.Equal(1, reloaded.GetChecklist(tomorrow).DoneCount);
        Assert.Equal(2, reloaded.Config.Checklists.Count);
    }

    [ClassPilotTest]
    public static void 清单_自动显示判定_只在放学后且每天最多一次()
    {
        using var ws = new TempWorkspace();
        var (settings, rosters) = CreateEnv(ws);
        var duty = Create(ws, settings, rosters);
        duty.Save(CreateConfig(DutyMode.Daily, Anchor, 3, 2));

        var today = Anchor;
        // 午休 / 普通课间 / 上课 / 放学前：isAfterSchool=false → 不弹
        Assert.False(duty.ShouldAutoShowChecklist(today, isAfterSchool: false), "非放学后（午休/课间/上课）不得自动弹出");
        Assert.True(duty.TryBeginChecklistAutoShow(today), "放学后首次应允许自动弹出");

        // TryBegin 已占用今天 → 不再自动弹（用户手动关闭后不反复弹）
        Assert.False(duty.ShouldAutoShowChecklist(today, isAfterSchool: true), "当天已自动弹过一次，不再弹");
        Assert.False(duty.TryBeginChecklistAutoShow(today), "同一天第二次占用应失败");

        // “今天已自动弹过”持久化：重启应用后同一天不重复弹
        var reloaded1 = Create(ws, settings, rosters);
        Assert.False(reloaded1.ShouldAutoShowChecklist(today, isAfterSchool: true), "重启后同一天不再重复弹");
        Assert.False(reloaded1.TryBeginChecklistAutoShow(today), "重启后同一天第二次占用仍失败");
        Assert.Equal(today, reloaded1.Config.ChecklistAutoShownDate);

        // 次日：非放学后不能弹；放学后重新允许自动弹出一次
        var tomorrow = Anchor.AddDays(1);
        Assert.False(reloaded1.ShouldAutoShowChecklist(tomorrow, isAfterSchool: false), "次日午休/课间仍不弹");
        Assert.True(reloaded1.ShouldAutoShowChecklist(tomorrow, isAfterSchool: true), "次日放学后重新允许自动弹出");
        Assert.True(reloaded1.TryBeginChecklistAutoShow(tomorrow));
        var reloaded = Create(ws, settings, rosters);
        Assert.False(reloaded.ShouldAutoShowChecklist(tomorrow, isAfterSchool: true), "次日自动弹过后重启也不再弹");
        Assert.Equal(tomorrow, reloaded.Config.ChecklistAutoShownDate);
        // 后天（还没弹过）放学后仍可自动弹
        Assert.True(reloaded.ShouldAutoShowChecklist(Anchor.AddDays(2), isAfterSchool: true));

        // 暂停日不自动弹；未配置也不弹
        var pausedDay = Anchor.AddDays(3);
        reloaded.SetWeekOverride(pausedDay, null, true, "暂停");
        Assert.False(reloaded.ShouldAutoShowChecklist(pausedDay, isAfterSchool: true), "暂停日没有值日安排，不自动弹");
        Assert.False(reloaded.TryBeginChecklistAutoShow(pausedDay));

        var empty = Create(ws, settings, rosters, "duty-empty.json");
        Assert.False(empty.ShouldAutoShowChecklist(Anchor, isAfterSchool: true), "未配置值日时不自动弹");
        Assert.False(empty.TryBeginChecklistAutoShow(Anchor));

        // 周末/没有课表（ClassClock 不会进入 AfterSchool）由调用方只在 AfterSchool 阶段调用；这里验证 isAfterSchool=false 恒不弹
        Assert.False(reloaded.ShouldAutoShowChecklist(Anchor, isAfterSchool: false));
    }

    // =========================================================================
    // 3) 缺值日 / 替值 / 次日还值记录
    // =========================================================================

    [ClassPilotTest]
    public static void 缺值替值还值_创建_次日标记还值_未还_编辑删除_持久化()
    {
        using var ws = new TempWorkspace();
        var (settings, rosters) = CreateEnv(ws);
        var duty = Create(ws, settings, rosters);
        duty.Save(CreateConfig(DutyMode.Daily, Anchor, 3, 2));

        var day = Anchor; // 第 1 组值日
        // 缺值学生：第 2 组的 20260111（李思远? 见 CreateEnv 姓名表）；替值：第 1 组的 20260101
        var record = duty.AddSubstitution(new DutySubstitutionRecord
        {
            Date = day,
            AbsentStudentId = "20260111",
            SubstituteStudentId = "20260101",
            TaskIds = new List<string> { "t-sweep" },
            Note = "家里有事"
        });
        Assert.True(record.Id.Length > 0, "应生成记录 Id");
        Assert.Equal("20260111", record.AbsentStudentId);
        Assert.Equal("王浩然", record.SubstituteStudentName, "替值学生姓名按激活花名册解析");
        Assert.Equal("孙悦然", record.AbsentStudentName, "20260111 是花名册第 11 位学生");
        Assert.Equal("扫地", string.Join(",", record.TaskNames), "岗位名按配置解析");
        Assert.False(record.Repaid, "新记录默认未还值");
        Assert.Null(record.RepaidDate);
        Assert.Equal(day, record.Date);

        // 次日标记已还值
        var repaidDay = day.AddDays(1);
        Assert.True(duty.MarkSubstitutionRepaid(record.Id, repaidDay, "第二天替回扫地"));
        var stored = duty.GetSubstitutions().Single();
        Assert.True(stored.Repaid);
        Assert.Equal(new DateOnly?(repaidDay), stored.RepaidDate);
        Assert.Equal("第二天替回扫地", stored.RepaidNote);

        // 持久化
        var reloaded = Create(ws, settings, rosters);
        var persisted = reloaded.GetSubstitutions().Single();
        Assert.True(persisted.Repaid);
        Assert.Equal(new DateOnly?(repaidDay), persisted.RepaidDate);
        Assert.Equal("扫地", persisted.TaskNames.Single());

        // 改回未还值
        Assert.True(reloaded.MarkSubstitutionUnrepaid(record.Id));
        var unrepaid = reloaded.GetSubstitutions().Single();
        Assert.False(unrepaid.Repaid);
        Assert.Null(unrepaid.RepaidDate);
        Assert.Equal("", unrepaid.RepaidNote);
        Assert.False(reloaded.MarkSubstitutionUnrepaid("no-such-id"));
        // 纠错后重新标记已还值（后续统计按已还值计）
        Assert.True(reloaded.MarkSubstitutionRepaid(record.Id, repaidDay, "已还值"));

        // 无人替的记录：允许保存；不能标记已还值
        var noSub = reloaded.AddSubstitution(new DutySubstitutionRecord
        {
            Date = day.AddDays(1),
            AbsentStudentId = "20260121", // 第 3 组
            SubstituteStudentId = "",
            TaskIds = new List<string>()
        });
        Assert.Equal("", noSub.SubstituteStudentId);
        Assert.Equal("", noSub.SubstituteStudentName);
        Assert.Equal("第2组", noSub.GroupName, "未指定组时按当天值日组补齐（第 2 天 = 第 2 组）");
        Assert.Throws<InvalidOperationException>(() => reloaded.MarkSubstitutionRepaid(noSub.Id, day.AddDays(3)), "无人替的记录不能标记已还值");
        Assert.False(reloaded.GetSubstitutions().First(r => r.Id == noSub.Id).Repaid);

        // 之后都用重载后的同一个服务实例继续操作（避免两个实例各自持有旧内存状态）
        // 统计口径：缺值/替值/已还值
        var stats = reloaded.GetSemesterDutyStats(asOf: day.AddDays(5));
        var absentStat = stats.Students.First(s => s.StudentId == "20260111");
        Assert.Equal(1, absentStat.AbsentCount, "缺值次数");
        Assert.Equal(1, absentStat.RepaidCount, "已还值次数（前面已标记）");
        Assert.Equal(0, absentStat.SubstituteCount);
        var subStat = stats.Students.First(s => s.StudentId == "20260101");
        Assert.Equal(1, subStat.SubstituteCount, "替值次数");
        Assert.Equal(0, subStat.AbsentCount);

        // 编辑纠错：把替值学生换成 20260102，缺值学生改为同一个人应被拒绝
        var edit = stored.Clone();
        edit.Id = stored.Id;
        edit.SubstituteStudentId = "20260102";
        edit.SubstituteStudentName = "";
        edit.Note = "改：实际是 20260102 替的";
        Assert.True(reloaded.UpdateSubstitution(edit), "编辑已存在记录应成功");
        var edited = reloaded.GetSubstitutions().First(r => r.Id == stored.Id);
        Assert.Equal("20260102", edited.SubstituteStudentId);
        Assert.Equal("李思远", edited.SubstituteStudentName, "改了替值学生后姓名应按花名册重新解析（20260102 = 李思远）");
        Assert.Equal(stored.RecordedAt, edited.RecordedAt, "编辑不改变原记录时间");
        Assert.Equal("改：实际是 20260102 替的", edited.Note);
        Assert.False(reloaded.UpdateSubstitution(new DutySubstitutionRecord { Id = "no-such", Date = day, AbsentStudentId = "20260101" }));

        // 编辑成同一人 → 拒绝
        var bad = edited.Clone();
        bad.SubstituteStudentId = bad.AbsentStudentId;
        Assert.Throws<InvalidOperationException>(() => reloaded.UpdateSubstitution(bad));

        // 非法新建：缺学生 / 同一个人替自己
        Assert.Throws<InvalidOperationException>(() => reloaded.AddSubstitution(new DutySubstitutionRecord { Date = day, AbsentStudentId = "" }));
        Assert.Throws<InvalidOperationException>(() => reloaded.AddSubstitution(new DutySubstitutionRecord { Date = day, AbsentStudentId = "20260101", SubstituteStudentId = "20260101" }));

        // 删除纠错
        var countBefore = reloaded.GetSubstitutions().Count;
        Assert.True(reloaded.DeleteSubstitution(noSub.Id));
        Assert.False(reloaded.DeleteSubstitution(noSub.Id), "重复删除返回 false");
        Assert.Equal(countBefore - 1, reloaded.GetSubstitutions().Count);
        Assert.True(reloaded.GetSubstitutions(from: day.AddDays(1), to: day.AddDays(1)).Count == 0);

        // 删除后统计同步减少
        reloaded.DeleteSubstitution(stored.Id);
        var statsAfter = reloaded.GetSemesterDutyStats(asOf: day.AddDays(5));
        Assert.Equal(0, statsAfter.Students.First(s => s.StudentId == "20260111").AbsentCount);
        Assert.Equal(0, statsAfter.Students.First(s => s.StudentId == "20260102").SubstituteCount);
    }

    // =========================================================================
    // 4) 本学期每人值日统计
    // =========================================================================

    [ClassPilotTest]
    public static void 学期统计_完成次数_打卡_替值缺值_按当前激活花名册()
    {
        using var ws = new TempWorkspace();
        var (settings, rosters) = CreateEnv(ws, 24);
        settings.Update(s => s.SemesterFirstWeekMonday = Anchor);
        var duty = Create(ws, settings, rosters);
        var cfg = CreateConfig(DutyMode.Daily, Anchor, 3, 2);
        cfg.AwardPointsOnCheckIn = false;
        duty.Save(cfg);

        // 第 1 天（g1）：清单全部勾选 → 第 1 组全员完成 1 次
        duty.SetChecklistAll(Anchor, true);
        // 第 2 天（g2）：只勾选 2/3 岗位 → 不算完成
        duty.SetChecklistItem(Anchor.AddDays(1), "t-blackboard", true);
        duty.SetChecklistItem(Anchor.AddDays(1), "t-sweep", true);
        // 第 3 天（g3）：值日打卡 → 第 3 组全员完成 1 次
        duty.CheckIn(Anchor.AddDays(2));
        // 第 4 天（g1）：同时清单全部勾选 + 打卡 → 同一人同一天只计 1 次
        duty.SetChecklistAll(Anchor.AddDays(3), true);
        duty.CheckIn(Anchor.AddDays(3));

        // 缺值/替值：第 2 天 g2 的 20260111 缺值，由 g1 的 20260101 替；次日已还值
        var rec = duty.AddSubstitution(new DutySubstitutionRecord
        {
            Date = Anchor.AddDays(1), AbsentStudentId = "20260111", SubstituteStudentId = "20260101",
            TaskIds = new List<string> { "t-sweep", "t-trash" }
        });
        duty.MarkSubstitutionRepaid(rec.Id, Anchor.AddDays(2), "已还值");

        var stats = duty.GetSemesterDutyStats(asOf: Anchor.AddDays(3));
        Assert.True(stats.HasRange);
        Assert.Equal(Anchor, stats.From, "统计区间从开学第一周周一开始");
        Assert.Equal(Anchor.AddDays(3), stats.To);
        Assert.Equal("高一(3)班", stats.RosterName);
        Assert.Equal(24, stats.Students.Count, "按当前激活花名册列出每人（含 0 次）");
        Assert.True(stats.Note.Contains("清单"), "统计口径说明应包含清单全部勾选");
        Assert.True(stats.Note.Contains("打卡"), "统计口径说明应包含值日打卡");

        var s01 = stats.Students.First(s => s.StudentId == "20260101"); // g1
        Assert.Equal(2, s01.ScheduledCount, "g1 在第 1、4 天值日 → 已排班 2 次");
        Assert.Equal(2, s01.CompletedCount, "第 1 天清单完成 + 第 4 天清单/打卡（同一天只计 1 次）");
        Assert.Equal(1, s01.SubstituteCount, "替 20260111 值日 1 次");
        Assert.Equal(0, s01.AbsentCount);

        var s11 = stats.Students.First(s => s.StudentId == "20260111"); // g2
        Assert.Equal(1, s11.ScheduledCount);
        Assert.Equal(0, s11.CompletedCount, "清单只勾选 2/3 岗位不算完成，也没打卡");
        Assert.Equal(1, s11.AbsentCount);
        Assert.Equal(1, s11.RepaidCount);

        var s21 = stats.Students.First(s => s.StudentId == "20260121"); // g3
        Assert.Equal(1, s21.ScheduledCount);
        Assert.Equal(1, s21.CompletedCount, "第 3 天值日打卡完成");
        Assert.Equal(0, s21.SubstituteCount);

        // 统计截止到某天（asOf）：第 4 天之前 g1 只完成 1 次
        var earlier = duty.GetSemesterDutyStats(asOf: Anchor.AddDays(2));
        Assert.Equal(Anchor, earlier.From);
        Assert.Equal(1, earlier.Students.First(s => s.StudentId == "20260101").CompletedCount, "第 4 天的完成不计入 asOf=第 3 天");
        Assert.Equal(1, earlier.Students.First(s => s.StudentId == "20260111").AbsentCount, "第 2 天缺值记录在区间内");
        Assert.Equal(1, earlier.Students.First(s => s.StudentId == "20260111").RepaidCount, "第 3 天已还值");

        // 开学前：没有区间
        var before = duty.GetSemesterDutyStats(asOf: Anchor.AddDays(-3));
        Assert.False(before.HasRange);
        Assert.Equal(24, before.Students.Count);

        // 换激活花名册后统计只列新花名册的人（不串班）
        var second = rosters.CreateManual("高一(4)班", new[]
        {
            new Student { Id = "20260101", Name = "新班级同名同学", Score = 80 },
            new Student { Id = "20260999", Name = "新班级其他同学", Score = 70 }
        });
        rosters.SetActive(second.Id);
        var stats2 = duty.GetSemesterDutyStats(asOf: Anchor.AddDays(3));
        Assert.Equal("高一(4)班", stats2.RosterName);
        Assert.Equal(2, stats2.Students.Count);
        Assert.Equal("新班级同名同学", stats2.Students.First(s => s.StudentId == "20260101").StudentName);
    }

    [ClassPilotTest]
    public static void 学期统计_值周制按周计算排班_暂停与临时覆盖按实际()
    {
        using var ws = new TempWorkspace();
        var (settings, rosters) = CreateEnv(ws, 24);
        settings.Update(s => s.SemesterFirstWeekMonday = Anchor);
        var duty = Create(ws, settings, rosters);
        duty.Save(CreateConfig(DutyMode.Weekly, Anchor, 3, 2));

        // 第 1 周：g1（周一~周日任意一天清单全部勾选 → 计完成）
        duty.SetChecklistAll(Anchor, true);
        duty.SetChecklistAll(Anchor.AddDays(2), true); // 同一周另一天再完成：按天计，各 +1
        // 第 2 周：暂停
        duty.SetWeekOverride(Anchor.AddDays(7), null, true, "考试周");
        // 第 3 周：临时换组到 g2
        duty.SetWeekOverride(Anchor.AddDays(14), "g2", false, "临时换组");
        // 第 4 周还没到（asOf = 第 3 周周五）
        var stats = duty.GetSemesterDutyStats(asOf: Anchor.AddDays(18));
        var s01 = stats.Students.First(s => s.StudentId == "20260101");
        Assert.Equal(1, s01.ScheduledCount, "值周制：g1 只在第 1 周被排到（按周计 1 次）");
        Assert.Equal(2, s01.CompletedCount, "第 1 周有两天清单全部勾选 → 完成 2 次（按天计）");
        var s11 = stats.Students.First(s => s.StudentId == "20260111");
        Assert.Equal(1, s11.ScheduledCount, "g2：第 2 周被暂停不计；第 3 周临时换组到 g2，实际值日 1 周");
        var s21 = stats.Students.First(s => s.StudentId == "20260121");
        Assert.Equal(0, s21.ScheduledCount, "g3 原定第 3 周被临时换走，尚未实际排到");
    }

    // =========================================================================
    // 5) 值日拍照留档
    // =========================================================================

    [ClassPilotTest]
    public static void 照片留档_文件名与上传人安全化_防路径穿越()
    {
        // 路径穿越、非法字符、空白、扩展名、空值
        var evil = DutyPhotoStore.SanitizeFileName("..\\..\\Windows\\System32\\evil<script>.jpg");
        Assert.False(evil.Contains('/') || evil.Contains('\\'), "不得包含路径分隔符：" + evil);
        Assert.False(evil.Contains('<') || evil.Contains('>'), "不得包含尖括号：" + evil);
        Assert.False(evil.StartsWith('.'), "不得以点开头：" + evil);
        Assert.False(evil.Contains(".."), "不得包含 ..：" + evil);
        Assert.Equal("evilscript", evil);

        Assert.Equal("照片", DutyPhotoStore.SanitizeFileName(""));
        Assert.Equal("照片", DutyPhotoStore.SanitizeFileName(null));
        Assert.Equal("照片", DutyPhotoStore.SanitizeFileName("..."));
        Assert.Equal("照片", DutyPhotoStore.SanitizeFileName("   . .  "));
        Assert.Equal("值日_第3组", DutyPhotoStore.SanitizeFileName("值日 第3组.png"));
        Assert.Equal("abc", DutyPhotoStore.SanitizeFileName("a:b*c?"));
        Assert.True(DutyPhotoStore.SanitizeFileName(new string('长', 100)).Length <= 40, "超长文件名应截断到 40 字符内");
        Assert.Equal("照片", DutyPhotoStore.SanitizeFileName("😀😀😀"));
        var person = DutyPhotoStore.SanitizePersonName("张三/..\\李四：老师");
        Assert.False(person.Contains('/') || person.Contains('\\') || person.Contains('：'), "上传人昵称也要安全化：" + person);
        Assert.Equal("同学", DutyPhotoStore.SanitizePersonName(""));
        Assert.Equal("同学", DutyPhotoStore.SanitizePersonName(null));
        Assert.Equal("同学", DutyPhotoStore.SanitizePersonName("../../"));
    }

    [ClassPilotTest]
    public static void 照片留档_格式嗅探_命名规则_按日期子目录_重名不覆盖()
    {
        using var ws = new TempWorkspace();
        var root = ws.File("duty-photos");
        var time = new DateTime(2026, 12, 26, 12, 30, 45, DateTimeKind.Local);
        var jpg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4 };
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 9, 9 };
        var webp = Encoding.ASCII.GetBytes("RIFF1234WEBPVP8 ");

        Assert.Equal("jpg", DutyPhotoStore.DetectFormat(jpg));
        Assert.Equal("png", DutyPhotoStore.DetectFormat(png));
        Assert.Equal("webp", DutyPhotoStore.DetectFormat(webp));
        Assert.Null(DutyPhotoStore.DetectFormat(Encoding.ASCII.GetBytes("not an image")));
        Assert.Null(DutyPhotoStore.DetectFormat(Array.Empty<byte>()));

        // 保存 jpg：2026-12-26/123045_张三_值日.jpg
        var r1 = DutyPhotoStore.SavePhoto(root, time, "张三", "值日.jpg", jpg);
        Assert.True(r1.Ok, r1.Message);
        Assert.Equal(200, r1.StatusCode);
        Assert.Equal("jpg", r1.Format);
        Assert.Equal("2026-12-26/123045_张三_值日.jpg", r1.RelativePath);
        Assert.Equal(Path.Combine(root, "2026-12-26", "123045_张三_值日.jpg"), r1.FullPath);
        Assert.True(File.Exists(r1.FullPath!), "文件应真实落盘");
        Assert.True(File.ReadAllBytes(r1.FullPath!).SequenceEqual(jpg), "保存内容应与上传字节一致");
        Assert.Equal(jpg.Length, r1.Size);
        Assert.True(r1.Message.Contains("已保存"), "成功信息应为中文：" + r1.Message);

        // 同名同秒再传：不覆盖，追加 _2、_3
        var r2 = DutyPhotoStore.SavePhoto(root, time, "张三", "值日.jpg", jpg);
        Assert.Equal("2026-12-26/123045_张三_值日_2.jpg", r2.RelativePath);
        var r3 = DutyPhotoStore.SavePhoto(root, time, "张三", "值日", png);
        Assert.Equal("2026-12-26/123045_张三_值日.png", r3.RelativePath, "扩展名按嗅探到的真实格式（png 与 jpg 不同名，不冲突）");
        Assert.False(File.ReadAllBytes(r1.FullPath!).SequenceEqual(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 0 }), "原文件不应被覆盖");

        // png 保存为 .png；webp 保存为 .webp
        var r4 = DutyPhotoStore.SavePhoto(root, time.AddDays(1), "李老师", "黑板.png", png);
        Assert.Equal("2026-12-27/123045_李老师_黑板.png", r4.RelativePath);
        var r5 = DutyPhotoStore.SavePhoto(root, time, "王同学", "photo", webp);
        Assert.Equal("webp", r5.Format);
        Assert.True(r5.RelativePath!.EndsWith(".webp", StringComparison.Ordinal), "webp 扩展名：" + r5.RelativePath);

        // 恶意原文件名 + 上传人：仍落在 root/日期 下，不穿越
        var evil = DutyPhotoStore.SavePhoto(root, time, "../../管理员", "..\\..\\boot.ini", jpg);
        Assert.True(evil.Ok, evil.Message);
        var rootFull = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        Assert.True(Path.GetFullPath(evil.FullPath!).StartsWith(rootFull, StringComparison.OrdinalIgnoreCase), "保存路径必须仍在留档根目录内：" + evil.FullPath);
        Assert.True(Path.GetDirectoryName(evil.FullPath!)!.EndsWith("2026-12-26", StringComparison.Ordinal), "必须落在日期子目录");
        Assert.False(Path.GetFileName(evil.FullPath!).Contains("boot.ini"), "穿越片段不能成为文件名");

        // 失败分支：空内容 400、超 15MB 413、非图片 415，且不产生文件
        Assert.Equal(400, DutyPhotoStore.SavePhoto(root, time, "张三", "a.jpg", Array.Empty<byte>()).StatusCode);
        var tooBig = new byte[DutyPhotoStore.MaxPhotoBytes + 1];
        tooBig[0] = 0xFF; tooBig[1] = 0xD8; tooBig[2] = 0xFF;
        var rBig = DutyPhotoStore.SavePhoto(root, time, "张三", "big.jpg", tooBig);
        Assert.Equal(413, rBig.StatusCode);
        Assert.False(rBig.Ok);
        Assert.True(rBig.Message.Contains("过大"), "超限提示应为中文并说明过大：" + rBig.Message);
        var rBad = DutyPhotoStore.SavePhoto(root, time, "张三", "evil.exe", Encoding.UTF8.GetBytes("MZ not an image"));
        Assert.Equal(415, rBad.StatusCode);
        Assert.False(rBad.Ok);
        Assert.True(rBad.Message.Contains("JPG") && rBad.Message.Contains("PNG") && rBad.Message.Contains("WebP"));
        Assert.Equal(0, Directory.GetFiles(Path.Combine(root, "2026-12-26"), "123045_张三_big*").Length);
        Assert.Equal(0, Directory.GetFiles(Path.Combine(root, "2026-12-26"), "123045_张三_evil*").Length);
    }

    [ClassPilotTest]
    public static void 照片留档_上传JSON_角色权限与大小格式校验_目录设置()
    {
        using var ws = new TempWorkspace();
        var customDir = ws.File("custom-photos");
        var now = new DateTime(2026, 12, 26, 9, 8, 7, DateTimeKind.Local);
        var jpg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 10, 20, 30, 40, 50 };
        string Json(byte[] bytes, string name = "值日.jpg")
            => JsonSerializer.Serialize(new { name, data = Convert.ToBase64String(bytes) });

        // 角色权限：只读 403；同学 / 班主任（Manager，含永久密钥登录）允许
        var forbidden = DutyPhotoStore.HandleUploadJson(RemoteRole.ReadOnly, "只读同学", Json(jpg), customDir, now);
        Assert.Equal(403, forbidden.StatusCode);
        Assert.False(forbidden.Ok);
        Assert.True(forbidden.Message.Contains("只读"), "应明确提示只读账号不能上传：" + forbidden.Message);
        Assert.False(DutyPhotoStore.CanUpload(RemoteRole.ReadOnly));
        Assert.True(DutyPhotoStore.CanUpload(RemoteRole.Student), "同学角色允许上传");
        Assert.True(DutyPhotoStore.CanUpload(RemoteRole.Manager), "班主任/授权同学（Manager）允许上传");
        Assert.False(Directory.Exists(customDir), "被拒绝的请求不应创建目录或文件");

        // 同学上传成功 → 保存到用户设置的目录
        var okStudent = DutyPhotoStore.HandleUploadJson(RemoteRole.Student, "张三", Json(jpg, "值日.jpg"), customDir, now);
        Assert.True(okStudent.Ok, okStudent.Message);
        Assert.Equal(200, okStudent.StatusCode);
        Assert.Equal("2026-12-26/090807_张三_值日.jpg", okStudent.RelativePath);
        Assert.True(File.Exists(Path.Combine(customDir, "2026-12-26", "090807_张三_值日.jpg")), "应保存到设置的目录（按日期子目录）");

        // 班主任上传：上传人昵称进文件名；自定义目录空白 → 去空白
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1 };
        var okManager = DutyPhotoStore.HandleUploadJson(RemoteRole.Manager, "李老师", Json(png, "黑板.png"), "  " + customDir + "  ", now);
        Assert.True(okManager.Ok, okManager.Message);
        Assert.Equal("2026-12-26/090807_李老师_黑板.png", okManager.RelativePath);

        // data URL 前缀兼容
        var dataUrlJson = JsonSerializer.Serialize(new { name = "dataurl.jpg", data = "data:image/jpeg;base64," + Convert.ToBase64String(jpg) });
        Assert.True(DutyPhotoStore.HandleUploadJson(RemoteRole.Student, "张三", dataUrlJson, customDir, now).Ok);

        // 失败分支
        Assert.Equal(400, DutyPhotoStore.HandleUploadJson(RemoteRole.Student, "张三", "not-json", customDir, now).StatusCode);
        Assert.Equal(400, DutyPhotoStore.HandleUploadJson(RemoteRole.Student, "张三", "[]", customDir, now).StatusCode);
        Assert.Equal(400, DutyPhotoStore.HandleUploadJson(RemoteRole.Student, "张三", "{}", customDir, now).StatusCode);
        Assert.Equal(400, DutyPhotoStore.HandleUploadJson(RemoteRole.Student, "张三", JsonSerializer.Serialize(new { name = "a.jpg", data = "%%%not-base64%%%" }), customDir, now).StatusCode);
        var wrongFormat = DutyPhotoStore.HandleUploadJson(RemoteRole.Student, "张三", Json(Encoding.UTF8.GetBytes("GIF89a....."), "a.gif"), customDir, now);
        Assert.Equal(415, wrongFormat.StatusCode);
        Assert.False(wrongFormat.Ok);
        var empty = DutyPhotoStore.HandleUploadJson(RemoteRole.Student, "张三", Json(Array.Empty<byte>()), customDir, now);
        Assert.Equal(400, empty.StatusCode);
        var big = new byte[DutyPhotoStore.MaxPhotoBytes + 1];
        big[0] = 0xFF; big[1] = 0xD8; big[2] = 0xFF;
        var tooBig = DutyPhotoStore.HandleUploadJson(RemoteRole.Student, "张三", Json(big, "big.jpg"), customDir, now);
        Assert.Equal(413, tooBig.StatusCode);
        Assert.False(tooBig.Ok);
        Assert.True(tooBig.Message.Contains("过大"), "应返回中文 413 提示：" + tooBig.Message);

        // 目录解析：空 = 默认 %APPDATA%\ClassPilot\duty-photos；设置值去首尾空白
        Assert.Equal(Path.Combine(ClassPilot.Core.Infrastructure.AppPaths.Root, "duty-photos"), DutyPhotoStore.DefaultDirectory);
        Assert.Equal(DutyPhotoStore.DefaultDirectory, DutyPhotoStore.ResolveDirectory(null));
        Assert.Equal(DutyPhotoStore.DefaultDirectory, DutyPhotoStore.ResolveDirectory(""));
        Assert.Equal(DutyPhotoStore.DefaultDirectory, DutyPhotoStore.ResolveDirectory("   "));
        Assert.Equal(@"D:\Photos\Duty", DutyPhotoStore.ResolveDirectory("  D:\\Photos\\Duty  "));

        // AppSettings.DutyPhotoDirectory：默认空串；Normalize 去空白
        var settings = new AppSettings();
        Assert.Equal("", settings.DutyPhotoDirectory, "默认留空 = 使用默认目录");
        settings.DutyPhotoDirectory = "  D:\\Photos\\Duty  ";
        settings.Normalize();
        Assert.Equal(@"D:\Photos\Duty", settings.DutyPhotoDirectory);
        var tempSettings = new FakeSettingsService();
        tempSettings.Update(s => s.DutyPhotoDirectory = "  D:\\DutyPics  ");
        Assert.Equal(@"D:\DutyPics", tempSettings.Current.DutyPhotoDirectory, "通过设置服务保存时也会规范化");

        // v1.16 M1：留档目录总容量上限（默认 2048MB；Normalize 夹取 100–20480）
        var capSettings = new AppSettings();
        Assert.Equal(2048, capSettings.DutyPhotoMaxTotalMB, "默认留档容量上限应为 2048MB");
        capSettings.DutyPhotoMaxTotalMB = 50;
        capSettings.Normalize();
        Assert.Equal(100, capSettings.DutyPhotoMaxTotalMB, "低于 100 应夹取为 100");
        capSettings.DutyPhotoMaxTotalMB = 99999;
        capSettings.Normalize();
        Assert.Equal(20480, capSettings.DutyPhotoMaxTotalMB, "高于 20480 应夹取为 20480");
        capSettings.DutyPhotoMaxTotalMB = 4096;
        capSettings.Normalize();
        Assert.Equal(4096, capSettings.DutyPhotoMaxTotalMB, "区间内保持不变");
        capSettings.DutyPhotoMaxTotalMB = 0;
        capSettings.Normalize();
        Assert.Equal(2048, capSettings.DutyPhotoMaxTotalMB, "0/非法值回退默认 2048");
        var capViaService = new FakeSettingsService();
        capViaService.Update(s => s.DutyPhotoMaxTotalMB = 30000);
        Assert.Equal(20480, capViaService.Current.DutyPhotoMaxTotalMB, "通过设置服务保存时同样夹取");
        Assert.Equal(100, DutyPhotoStore.NormalizeMaxTotalMB(1));
        Assert.Equal(20480, DutyPhotoStore.NormalizeMaxTotalMB(int.MaxValue));
        Assert.Equal(2048, DutyPhotoStore.NormalizeMaxTotalMB(2048));
    }

    [ClassPilotTest]
    public static void 照片留档_限速_每会话10张每分钟_每IP30张每分钟_窗口滑过后恢复()
    {
        var limiter = new DutyPhotoRateLimiter();
        var t0 = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);

        // 每会话 10 张/分钟
        Assert.Equal(10, DutyPhotoRateLimiter.PerSessionPerMinute);
        Assert.Equal(30, DutyPhotoRateLimiter.PerIpPerMinute);
        for (var i = 0; i < 10; i++)
        {
            var ok = limiter.TryAcquire("token:aaa", "192.168.1.20", t0.AddSeconds(i));
            Assert.True(ok.Allowed, $"同一会话第 {i + 1} 张（窗口内前 10 张）应放行");
            Assert.Equal(0, ok.RetryAfterSeconds);
        }
        var denied = limiter.TryAcquire("token:aaa", "192.168.1.20", t0.AddSeconds(10));
        Assert.False(denied.Allowed, "同一会话第 11 张/分钟应被限速");
        Assert.True(denied.RetryAfterSeconds >= 1 && denied.RetryAfterSeconds <= 60, "Retry-After 应在 1–60 秒：" + denied.RetryAfterSeconds);
        Assert.True(denied.Message.Contains("频繁") && denied.Message.Contains("10"), "限速提示应为中文并说明每会话上限：" + denied.Message);

        // 其他会话不受影响（同一 IP 还没到 30）
        Assert.True(limiter.TryAcquire("token:bbb", "192.168.1.20", t0.AddSeconds(10)).Allowed, "另一会话仍有自己的配额");
        // 窗口未滑过前仍拒绝；滑过（60s）后恢复
        Assert.False(limiter.TryAcquire("token:aaa", "192.168.1.20", t0.AddSeconds(59)).Allowed, "59 秒时窗口尚未滑过仍限速");
        Assert.True(limiter.TryAcquire("token:aaa", "192.168.1.20", t0.AddSeconds(60)).Allowed, "60 秒后最早的一次（t0）滑出窗口，应恢复放行");
        // 滑动窗口：t0 滑出、t0+60 放入 → 窗口内仍是 10 张（t0+1..t0+9 + t0+60），再传应被拒
        Assert.False(limiter.TryAcquire("token:aaa", "192.168.1.20", t0.AddSeconds(60)).Allowed, "滑动窗口内仍满 10 张，应再次限速");
        Assert.True(limiter.TryAcquire("token:aaa", "192.168.1.20", t0.AddSeconds(61)).Allowed, "t0+1 的第二次滑出后恢复");

        // 每 IP 30 张/分钟：3 个会话 × 10 张用满同一 IP
        var ipLimiter = new DutyPhotoRateLimiter();
        for (var s = 0; s < 3; s++)
            for (var i = 0; i < 10; i++)
                Assert.True(ipLimiter.TryAcquire("token:s" + s, "10.0.0.8", t0.AddSeconds(i)).Allowed, $"IP 配额内第 {s * 10 + i + 1} 张应放行");
        var ipDenied = ipLimiter.TryAcquire("token:s3", "10.0.0.8", t0.AddSeconds(5));
        Assert.False(ipDenied.Allowed, "同一 IP 第 31 张/分钟应被限速（即使 s3 这个新会话还有自己的会话配额）");
        Assert.True(ipDenied.Message.Contains("30") && ipDenied.Message.Contains("频繁"), "IP 限速提示应为中文并说明 30 张上限：" + ipDenied.Message);
        Assert.True(ipDenied.RetryAfterSeconds >= 1 && ipDenied.RetryAfterSeconds <= 60, "IP 限速 Retry-After 应在 1–60 秒");
        Assert.True(ipLimiter.TryAcquire("token:s3", "10.0.0.9", t0.AddSeconds(5)).Allowed, "其他 IP 不受影响");
        Assert.True(ipLimiter.TryAcquire("token:s3", "10.0.0.8", t0.AddSeconds(60)).Allowed, "60 秒后该 IP 恢复（t0 的一次滑出，29+1=30 张）");
        Assert.False(ipLimiter.TryAcquire("token:s3", "10.0.0.8", t0.AddSeconds(60)).Allowed, "该 IP 窗口内已再次满 30 张，应再次限速");
    }

    [ClassPilotTest]
    public static void 照片留档_容量上限_边界_拒绝新上传且不删除已有照片()
    {
        using var ws = new TempWorkspace();
        var root = ws.File("cap-photos");
        var t = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Local);
        var jpg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 }; // 14 字节

        // 目录大小统计
        Assert.Equal(0L, DutyPhotoStore.GetDirectoryTotalBytes(root), "目录不存在时总大小为 0");
        var r1 = DutyPhotoStore.SavePhoto(root, t, "张三", "第一张.jpg", jpg, maxTotalBytes: 40);
        Assert.True(r1.Ok, r1.Message);
        Assert.Equal((long)jpg.Length, DutyPhotoStore.GetDirectoryTotalBytes(root), "目录总大小应等于文件字节数");
        var r2 = DutyPhotoStore.SavePhoto(root, t.AddSeconds(1), "张三", "第二张.jpg", jpg, maxTotalBytes: 40);
        Assert.True(r2.Ok, "14+14=28 <= 40 应放行：" + r2.Message);
        // 恰好等于上限：28 + 12 = 40 允许（边界）
        var twelve = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6, 7, 8 };
        var r3 = DutyPhotoStore.SavePhoto(root, t.AddSeconds(2), "李四", "第三张.jpg", twelve, maxTotalBytes: 40);
        Assert.True(r3.Ok, "总量恰好等于上限应放行（边界）：" + r3.Message);
        Assert.Equal(40L, DutyPhotoStore.GetDirectoryTotalBytes(root));

        // 再传就会超过上限 → 507 中文提示，不落盘、不删除已有照片
        var before = Directory.GetFiles(root, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var over = DutyPhotoStore.SavePhoto(root, t.AddSeconds(3), "张三", "第四张.jpg", jpg, maxTotalBytes: 40);
        Assert.Equal(507, over.StatusCode);
        Assert.False(over.Ok);
        Assert.True(over.Message.Contains("留档目录已达容量上限"), "应提示容量上限：" + over.Message);
        Assert.True(over.Message.Contains("清理旧照片") && over.Message.Contains("调大上限"), "应提示清理旧照片或调大上限：" + over.Message);
        var after = Directory.GetFiles(root, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.Equal(string.Join("|", before), string.Join("|", after), "被容量拒绝后不得新增或删除任何文件");
        Assert.Equal(40L, DutyPhotoStore.GetDirectoryTotalBytes(root), "已有照片总大小不变");

        // 非图片文件也计入目录总大小；总量已超上限（45 > 40）时即使只传 1 字节也拒绝
        File.WriteAllBytes(Path.Combine(root, "2026-12-26", "note.txt"), new byte[5]);
        Assert.Equal(45L, DutyPhotoStore.GetDirectoryTotalBytes(root), "统计目录全部文件（含非图片）");
        var tiny = new byte[] { 0xFF, 0xD8, 0xFF };
        var stillOver = DutyPhotoStore.SavePhoto(root, t.AddSeconds(4), "张三", "小图.jpg", tiny, maxTotalBytes: 40);
        Assert.Equal(507, stillOver.StatusCode);
        Assert.False(stillOver.Ok);

        // 手动清理一张照片 + 非图片文件释放空间（剩余 14+12=26，再传 14 → 恰好 40）后恢复可上传
        File.Delete(r1.FullPath!);
        File.Delete(Path.Combine(root, "2026-12-26", "note.txt"));
        Assert.Equal(26L, DutyPhotoStore.GetDirectoryTotalBytes(root));
        var again = DutyPhotoStore.SavePhoto(root, t.AddSeconds(5), "张三", "第五张.jpg", jpg, maxTotalBytes: 40);
        Assert.True(again.Ok, "清理旧照片释放空间后应恢复可上传：" + again.Message);
        Assert.Equal(40L, DutyPhotoStore.GetDirectoryTotalBytes(root));
        Assert.True(File.Exists(r2.FullPath!) && File.Exists(r3.FullPath!), "其它已有照片不受影响");

        // HandleUploadJson 按 maxTotalMB 传入容量上限：目录已有 100MB 文件时，上限 100MB → 507
        var capDir = ws.File("cap-mb");
        Directory.CreateDirectory(capDir);
        var bigFile = Path.Combine(capDir, "existing.bin");
        using (var fs = File.Create(bigFile)) fs.SetLength(100L * 1024 * 1024);
        Assert.Equal(100L * 1024 * 1024, DutyPhotoStore.GetDirectoryTotalBytes(capDir), "100MB 文件应计入总大小");
        var json = JsonSerializer.Serialize(new { name = "值日.jpg", data = Convert.ToBase64String(jpg) });
        var tooFull = DutyPhotoStore.HandleUploadJson(RemoteRole.Student, "张三", json, capDir, t, maxTotalMB: 100);
        Assert.Equal(507, tooFull.StatusCode);
        Assert.False(tooFull.Ok);
        Assert.True(tooFull.Message.Contains("留档目录已达容量上限") && tooFull.Message.Contains("调大上限"), "HandleUploadJson 应返回容量上限中文提示：" + tooFull.Message);
        Assert.True(File.Exists(bigFile), "容量拒绝不得删除已有文件");
        Assert.Equal(0, Directory.GetFiles(capDir, "*.jpg", SearchOption.AllDirectories).Length, "容量拒绝不得写入新照片");
        // 调大上限（101MB > 100MB + 14B）→ 放行
        var okBigger = DutyPhotoStore.HandleUploadJson(RemoteRole.Student, "张三", json, capDir, t, maxTotalMB: 101);
        Assert.True(okBigger.Ok, "调大上限后应可上传：" + okBigger.Message);
        Assert.True(File.Exists(bigFile), "旧文件仍在");
    }

    [ClassPilotTest]
    public static void 照片留档_列表按时间倒序_只列图片_目录不存在返回空()
    {
        using var ws = new TempWorkspace();
        var root = ws.File("photos");
        Assert.Equal(0, DutyPhotoStore.ListPhotos(root).Count, "目录不存在时应返回空列表而不是抛异常");
        var jpg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3 };
        var t1 = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Local);
        var t2 = new DateTime(2026, 12, 26, 12, 5, 0, DateTimeKind.Local);
        var a = DutyPhotoStore.SavePhoto(root, t1, "张三", "第一张.jpg", jpg);
        var b = DutyPhotoStore.SavePhoto(root, t2, "李四", "第二张.jpg", jpg);
        Assert.True(a.Ok && b.Ok);
        File.WriteAllText(Path.Combine(root, "2026-12-26", "说明.txt"), "not a photo");
        // 让修改时间可控
        File.SetLastWriteTime(a.FullPath!, t1);
        File.SetLastWriteTime(b.FullPath!, t2);

        var list = DutyPhotoStore.ListPhotos(root, 10);
        Assert.Equal(2, list.Count, "只列图片文件（忽略 txt）");
        Assert.Equal("120500_李四_第二张.jpg", list[0].FileName, "最新的排最前");
        Assert.Equal("120000_张三_第一张.jpg", list[1].FileName);
        Assert.Equal("2026-12-26", list[0].Date);
        Assert.True(list[0].RelativePath.StartsWith("2026-12-26/", StringComparison.Ordinal));
        Assert.Equal(1, DutyPhotoStore.ListPhotos(root, 1).Count, "max 参数生效");
    }

    // =========================================================================
    // 6) 手机网页入口 / 压缩参数 / 路由
    // =========================================================================

    [ClassPilotTest]
    public static void 手机网页_含值日拍照留档入口_摄像头与压缩参数_上传进度与结果()
    {
        var html = ReadRemotePageHtml();
        Assert.NotNull(html);
        Assert.True(html!.Contains("值日拍照留档"), "网页应有明显入口“值日拍照留档”");
        Assert.True(html.Contains("<input id=\"dutyPhotoInput\" type=\"file\" accept=\"image/*\" capture=\"environment\""), "应使用 accept=image/* + capture=environment 调用后置摄像头");
        Assert.True(html.Contains("pickDutyPhoto()") && html.Contains("uploadDutyPhoto()"), "应有拍照/选图与上传按钮");
        Assert.True(html.Contains("api/duty/photo"), "应上传到主端 /api/duty/photo 端点");
        Assert.True(html.Contains("X-ClassPilot-Token"), "上传请求应携带配对会话 token");
        Assert.True(html.Contains("compressDutyPhoto"), "上传前应先压缩图片（避免超过中继 8MB 请求上限）");
        Assert.True(html.Contains("max: 1600") && html.Contains("q: 0.8"), "默认压缩参数应为最长边 1600px、JPEG 0.8");
        Assert.True(html.Contains("toBlob") && html.Contains("image/jpeg"), "应通过 Canvas 转 JPEG 压缩");
        Assert.True(html.Contains("1536 * 1024"), "压缩后仍超过 1.5MB 时应继续降档，保证远低于中继 8MB 上限");
        Assert.True(html.Contains("xhr.upload.onprogress"), "应显示上传进度");
        Assert.True(html.Contains("上传失败") && html.Contains("上传留档"), "应显示上传结果（成功/失败中文信息）");
        Assert.True(html.Contains("readonly") || html.Contains("只读账号不能上传"), "网页应说明只读账号不能上传");
    }

    [ClassPilotTest]
    public static void 远程路由_值日照片端点路径与权限常量()
    {
        // 路由源码中必须注册 /api/duty/photo 并把会话角色交给 DutyPhotoStore 做权限校验（只读拒绝）
        var source = ReadProjectSource("Core", "Remote", "RemoteControlService.cs");
        Assert.NotNull(source);
        Assert.True(source!.Contains("path == \"/api/duty/photo\""), "RouteAsync 应注册 /api/duty/photo");
        Assert.True(source.Contains("HandleDutyPhotoAsync"), "应有值日照片上传处理函数");
        Assert.True(source.Contains("DutyPhotoStore.HandleUploadJson(session.Role"), "端点应使用会话角色（session.Role）做上传权限校验");
        Assert.True(source.Contains("result.StatusCode"), "端点应返回与校验结果对应的 HTTP 状态码（403/413/415 等）");
        Assert.True(source.Contains("DutyPhotoStore.MaxRequestBytes"), "上传路径应使用独立的请求体上限");
        Assert.True(source.Contains("TooLarge"), "超过请求体上限的请求应返回 413 JSON 而不是静默断开");
        // 端点只应接受 POST（GET 返回 405）
        var handlerStart = source.IndexOf("private async Task HandleDutyPhotoAsync", StringComparison.Ordinal);
        Assert.True(handlerStart >= 0);
        var handlerHead = source.Substring(handlerStart, Math.Min(400, source.Length - handlerStart));
        Assert.True(handlerHead.Contains("request.Method != \"POST\"") && handlerHead.Contains("405"), "非 POST 应返回 405");

        // v1.16 M1：限速（429 + Retry-After）与容量保护（507）也必须接入端点
        Assert.True(source.Contains("DutyPhotoRateLimiter _dutyPhotoLimiter"), "服务应持有值日照片限速器");
        Assert.True(source.Contains("_dutyPhotoLimiter.TryAcquire("), "端点应调用限速器 TryAcquire");
        Assert.True(source.Contains("session.HasPermanentKey ? \"key:\" + session.KeyId : \"token:\" + session.Token"), "会话限速键：永久密钥会话按 KeyId，普通会话按 token");
        Assert.True(source.Contains("request.RateKey"), "IP 限速键应使用真实来源 IP（request.RateKey）");
        Assert.True(source.Contains("429") && source.Contains("Retry-After") && source.Contains("rate_limited"), "超限应返回 429 JSON 并带 Retry-After 头与 rate_limited 原因");
        Assert.True(source.Contains("DutyPhotoMaxTotalMB"), "端点应读取 AppSettings.DutyPhotoMaxTotalMB 作为容量上限");
        Assert.True(source.Contains("storage_full") && source.Contains("507"), "容量超限应返回 507 JSON 并带 storage_full 原因");
        Assert.True(source.Contains("Insufficient Storage"), "WriteResponseAsync 应支持 507 原因短语");
        var handlerBody = source.Substring(handlerStart, Math.Min(2600, source.Length - handlerStart));
        Assert.True(handlerBody.Contains("429") && handlerBody.Contains("limit.RetryAfterSeconds") && handlerBody.Contains("limit.Message"), "Handler 内应返回限速中文信息与 Retry-After 秒数");
    }

    [ClassPilotTest]
    public static void 接口_IDutyService含清单自动显示方法_AppServices经接口调用()
    {
        using var ws = new TempWorkspace();
        var (settings, rosters) = CreateEnv(ws);
        IDutyService duty = Create(ws, settings, rosters);
        duty.Save(CreateConfig(DutyMode.Daily, Anchor, 3, 2));

        Assert.False(duty.ShouldAutoShowChecklist(Anchor, isAfterSchool: false), "经 IDutyService 调用：非放学后不自动弹");
        Assert.True(duty.ShouldAutoShowChecklist(Anchor, isAfterSchool: true));
        Assert.True(duty.TryBeginChecklistAutoShow(Anchor), "经 IDutyService 调用：首次占用成功");
        Assert.False(duty.TryBeginChecklistAutoShow(Anchor), "同一天第二次占用失败");
        Assert.False(duty.ShouldAutoShowChecklist(Anchor, isAfterSchool: true));
        Assert.True(duty.ShouldAutoShowChecklist(Anchor.AddDays(1), isAfterSchool: true), "次日重新允许");

        // L1：AppServices 不再强转具体 DutyService 类型
        var appSource = ReadProjectSource("Core", "Boot", "AppServices.cs");
        Assert.NotNull(appSource);
        Assert.True(appSource!.Contains("Duty.TryBeginChecklistAutoShow(today)"), "AppServices 应直接经 IDutyService 调用 TryBeginChecklistAutoShow");
        Assert.False(appSource.Contains("(ClassPilot.Core.Duty.DutyService)Duty"), "AppServices 不应再强转 DutyService");
    }

    // =========================================================================
    // 辅助
    // =========================================================================

    private static (FakeSettingsService Settings, RosterService Rosters) CreateEnv(TempWorkspace ws, int count = 24)
    {
        var settings = new FakeSettingsService();
        var rosters = new RosterService(settings, ws.File("rosters.json"), () => Now);
        var names = new[]
        {
            "王浩然", "李思远", "张雨桐", "刘一诺", "陈子轩", "杨若曦", "赵嘉怡", "周明远",
            "吴亦菲", "徐子墨", "孙悦然", "马晨曦", "朱婉清", "胡俊杰", "郭静怡", "何思源",
            "高子涵", "林雨欣", "罗天宇", "梁诗琪", "宋佳明", "谢雨萱", "唐子豪", "韩雪晴"
        };
        var roster = rosters.CreateManual("高一(3)班", Enumerable.Range(0, count).Select(i => new Student
        {
            Id = (20260101 + i).ToString(),
            Name = i < names.Length ? names[i] : $"学生{i + 1:00}",
            Score = 90 - i
        }));
        rosters.SetActive(roster.Id);
        settings.Update(s => s.SemesterFirstWeekMonday = Anchor);
        return (settings, rosters);
    }

    private static DutyService Create(TempWorkspace ws, FakeSettingsService settings, RosterService rosters, string fileName = "duty.json")
        => new(settings, rosters, ws.File(fileName), () => Now);

    /// <summary>3 个岗位 + N 个组（g1..gN，每组 membersPerGroup 人，按岗位顺序循环分配；成员 Id 规则：组 g 第 m 人 = 20260101 + (g-1)*10 + m）。</summary>
    private static DutyConfig CreateConfig(DutyMode mode, DateOnly anchor, int groupCount, int membersPerGroup)
    {
        var config = new DutyConfig
        {
            Mode = mode,
            AssignmentMode = DutyAssignmentMode.FixedPerGroup,
            AnchorMonday = anchor,
            Tasks = new List<DutyTask>
            {
                new() { Id = "t-blackboard", Name = "擦黑板", Category = "卫生", RequiredCount = 1, Sort = 0 },
                new() { Id = "t-sweep", Name = "扫地", Category = "卫生", RequiredCount = 1, Sort = 1 },
                new() { Id = "t-trash", Name = "倒垃圾", Category = "卫生", RequiredCount = 1, Sort = 2 }
            }
        };
        for (var g = 0; g < groupCount; g++)
        {
            var group = new DutyGroup { Id = $"g{g + 1}", Name = $"第{g + 1}组" };
            for (var m = 0; m < membersPerGroup; m++)
            {
                var studentId = (20260101 + g * 10 + m).ToString();
                group.MemberIds.Add(studentId);
                group.Assignments.Add(new DutyAssignment { StudentId = studentId, TaskId = config.Tasks[m % config.Tasks.Count].Id });
            }
            config.Groups.Add(group);
            config.Order.Add(group.Id);
        }
        return config;
    }

    private static string ReadRemotePageHtml()
    {
        var type = typeof(RemoteControlService).Assembly.GetType("ClassPilot.Core.Remote.RemotePage", throwOnError: false);
        Assert.NotNull(type, "应能找到 RemotePage 类型");
        var field = type!.GetField("Html", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(field, "RemotePage 应有 Html 常量");
        return (string)(field!.GetValue(null) ?? "");
    }

    /// <summary>从测试程序集所在目录向上查找源码文件（bin/Debug/net8.0-windows → src/ClassPilot/...）。</summary>
    private static string? ReadProjectSource(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(new[] { dir.FullName, "ClassPilot" }.Concat(parts).ToArray());
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            var candidate2 = Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
            if (File.Exists(candidate2)) return File.ReadAllText(candidate2);
        }
        return null;
    }
}
