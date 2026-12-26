using System.IO.Compression;
using ClassPilot.Core.Community;

namespace ClassPilot.Tests;

/// <summary>
/// v1.16 审计 M2：老师名单表格导入回归测试（纯逻辑/文件，不弹窗口、不依赖网络、不依赖真实时间）。
/// 临时文件只写 D 盘工作区运行目录。
/// </summary>
public static class RegressionV116TeacherImport
{
    private sealed class TestDir : IDisposable
    {
        public string Path { get; }

        public TestDir()
        {
            var root = Directory.Exists(@"D:\")
                ? @"D:\Program\workshop\.runtime\tmp\v116-celebration\tests"
                : System.IO.Path.Combine(System.IO.Path.GetTempPath(), "classpilot-v116-teacher-tests");
            Path = System.IO.Path.Combine(root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string File(string name) => System.IO.Path.Combine(Path, name);

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { /* ignore */ }
        }
    }

    // =========================================================================
    // 表头同义词
    // =========================================================================

    [ClassPilotTest(Name = "v1.16 老师导入：表头同义词（姓名/老师/教师、学科/科目/任教、职务/身份/角色/职称、生日/出生日期、简介/备注）")]
    public static void 老师导入_表头同义词识别()
    {
        // 姓名类
        foreach (var h in new[] { "姓名", "姓名（必填）", "姓名(必填)", "老师", "教师", "name", "teacher", "老师姓名", "教师姓名", "Name" })
            Assert.Equal(TeacherColumnKind.Name, TeacherImportAnalyzer.MatchHeaderCell(h), $"表头 {h} 应识别为姓名");
        // 学科类
        foreach (var h in new[] { "学科", "科目", "任教", "任教学科", "任教科目", "所教学科", "subject", "课程" })
            Assert.Equal(TeacherColumnKind.Subject, TeacherImportAnalyzer.MatchHeaderCell(h), $"表头 {h} 应识别为学科");
        // 职务/身份类
        foreach (var h in new[] { "职务", "身份", "角色", "职称", "职务/身份", "职位", "岗位", "role", "position", "title" })
            Assert.Equal(TeacherColumnKind.Role, TeacherImportAnalyzer.MatchHeaderCell(h), $"表头 {h} 应识别为职务/身份");
        // 生日类
        foreach (var h in new[] { "生日", "出生日期", "出生年月日", "出生日期(公历)", "出生日期（公历）", "birthday", "Birth Date", "date of birth", "dob" })
            Assert.Equal(TeacherColumnKind.Birthday, TeacherImportAnalyzer.MatchHeaderCell(h), $"表头 {h} 应识别为生日");
        // 简介类
        foreach (var h in new[] { "简介", "备注", "说明", "介绍", "个人简介", "教师简介", "备注（可选）", "bio", "note", "remark", "description" })
            Assert.Equal(TeacherColumnKind.Bio, TeacherImportAnalyzer.MatchHeaderCell(h), $"表头 {h} 应识别为简介");
        // 非老师列/出生地不误判
        foreach (var h in new[] { "", "  ", "学号", "成绩", "序号", "出生地", "籍贯", "birthplace", "手机号", "李老师", "班主任" })
            Assert.Equal(TeacherColumnKind.Unknown, TeacherImportAnalyzer.MatchHeaderCell(h), $"表头 {h} 不应识别为老师列");
    }

    // =========================================================================
    // CSV 带表头 + 生日多格式 + 合并 + 今日生日包含老师
    // =========================================================================

    [ClassPilotTest(Name = "v1.16 老师导入：CSV 带表头、同义词列、生日多格式、落盘与今日生日包含老师")]
    public static void 老师导入_CSV表头与生日多格式()
    {
        using var dir = new TestDir();
        var file = dir.File("community.json");
        var now = new DateTime(2026, 3, 5, 9, 0, 0);
        var community = new CommunityService(file, null, null, () => now);
        var changed = 0;
        community.Changed += (_, _) => changed++;

        var csv = dir.File("teachers.csv");
        File.WriteAllText(csv,
            "姓名,任教学科,职务/身份,出生日期,简介\r\n" +
            "李华,语文,班主任,1985-03-05,带过三届毕业班\r\n" +
            "王芳,数学,教师,07-08,青年教师\r\n" +
            "赵敏,英语,教研组长,1990.12.31,\r\n" +
            "周杰,物理,,1991年6月1日,物理实验室负责人\r\n",
            new UTF8Encoding(false));

        var plan = TeacherImportService.BuildPlan(csv, null, community);
        Assert.True(plan.HeaderDetected, "应识别到表头");
        Assert.Equal(0, plan.HeaderRow);
        Assert.Equal("teachers", plan.SheetName);
        Assert.True(plan.ColumnSummary.Contains("姓名=第1列"), plan.ColumnSummary);
        Assert.True(plan.ColumnSummary.Contains("学科=第2列"), plan.ColumnSummary);
        Assert.True(plan.ColumnSummary.Contains("职务/身份=第3列"), plan.ColumnSummary);
        Assert.True(plan.ColumnSummary.Contains("生日=第4列"), plan.ColumnSummary);
        Assert.True(plan.ColumnSummary.Contains("简介=第5列"), plan.ColumnSummary);
        Assert.Equal(4, plan.Candidates.Count);
        Assert.Equal(4, plan.NewCount);
        Assert.Equal(0, plan.UpdateCount);
        Assert.Equal(0, plan.SkippedRows);
        Assert.Equal(0, plan.InvalidBirthdayRows);
        Assert.Equal(0, plan.Warnings.Count, "无警告：" + string.Join("；", plan.Warnings));

        var li = plan.Candidates.First(c => c.Teacher.Name == "李华").Teacher;
        Assert.Equal("语文", li.Subject);
        Assert.Equal("班主任", li.Role);
        Assert.Equal("1985-03-05", li.Birthday);
        Assert.Equal("带过三届毕业班", li.Bio);
        Assert.Equal("07-08", plan.Candidates.First(c => c.Teacher.Name == "王芳").Teacher.Birthday);
        Assert.Equal("1990-12-31", plan.Candidates.First(c => c.Teacher.Name == "赵敏").Teacher.Birthday);
        Assert.Equal("1991-06-01", plan.Candidates.First(c => c.Teacher.Name == "周杰").Teacher.Birthday);
        Assert.Equal("教研组长", plan.Candidates.First(c => c.Teacher.Name == "赵敏").Teacher.Role);
        Assert.Equal("", plan.Candidates.First(c => c.Teacher.Name == "周杰").Teacher.Role);

        // 构建预览不写数据
        Assert.Equal(0, community.Teachers.Count);
        Assert.Equal(0, changed);

        var result = TeacherImportService.Apply(community, plan);
        Assert.Equal(4, result.Added);
        Assert.Equal(0, result.Updated);
        Assert.Equal(4, community.Teachers.Count);
        Assert.Equal(1, changed, "批量导入成功后只广播一次 Changed");
        Assert.True(File.Exists(file), "成功后应保存 community.json");

        // 重新加载：数据已持久化
        var reloaded = new CommunityService(file, null, null, () => now);
        Assert.Equal(4, reloaded.Teachers.Count);
        Assert.Equal("1985-03-05", reloaded.Teachers.First(t => t.Name == "李华").Birthday);
        Assert.Equal("07-08", reloaded.Teachers.First(t => t.Name == "王芳").Birthday);

        // 今日生日：包含当天过生日的老师（显式日期 + 注入“今天”的无参重载）
        var today = reloaded.GetTodayBirthdayPeople();
        Assert.Equal(1, today.Count, "2026-03-05 当天应只有李华老师过生日");
        Assert.Equal("李华", today[0].Name);
        Assert.True(today[0].IsTeacher);
        Assert.Equal("班主任", today[0].Role);
        Assert.Equal("语文", today[0].Detail);
        Assert.Equal(1, reloaded.GetTodayBirthdayCount());

        var jul8 = reloaded.GetTodayBirthdayPeople(new DateOnly(2026, 7, 8));
        Assert.Equal(1, jul8.Count);
        Assert.Equal("王芳", jul8[0].Name);
        Assert.True(jul8[0].IsTeacher);
        var jun1 = reloaded.GetTodayBirthdayPeople(new DateOnly(2026, 6, 1));
        Assert.Equal(1, jun1.Count);
        Assert.Equal("周杰", jun1[0].Name);
        // 即将到来的老师生日（从 3-01 起 10 天内应含 3-05 李华）
        var upcoming = reloaded.GetUpcomingBirthdays(new DateOnly(2026, 3, 1), 10);
        Assert.True(upcoming.Any(u => u.Name == "李华" && u.DaysUntil == 4 && u.IsTeacher));
    }

    // =========================================================================
    // XLSX 带表头 + 合并已有老师 + 非空字段更新规则
    // =========================================================================

    [ClassPilotTest(Name = "v1.16 老师导入：XLSX 带表头、按姓名合并已有老师（只更新非空字段）、新增其余、空姓名/无效生日/表内重复统计")]
    public static void 老师导入_XLSX合并已有老师()
    {
        using var dir = new TestDir();
        var file = dir.File("community.json");
        var community = new CommunityService(file);
        var old = community.AddOrUpdateTeacher(new Teacher
        {
            Name = "李华", Subject = "语文", Role = "班主任", Birthday = "1985-03-05", Bio = "旧简介"
        });
        var changed = 0;
        community.Changed += (_, _) => changed++;

        var xlsx = dir.File("teachers.xlsx");
        CreateXlsx(xlsx, ("老师名单", new[]
        {
            new[] { "教师姓名", "任教科目", "角色", "生日", "个人简介" },
            new[] { "李华", "语文", "", "03-06", "新简介" },          // 更新生日/简介；空职务保留原“班主任”
            new[] { "王芳", "数学", "教师", "1986/7/8", "青年教师" },  // 新增
            new[] { "", "历史", "教师", "1980-01-01", "空姓名应跳过" }, // 空姓名跳过
            new[] { "赵六", "化学", "教师", "不是日期", "" },          // 生日无效 → 留空仍导入；新增
            new[] { "李华", "", "班主任", "", "新简介2" }              // 表内重复：合并，非空补/覆盖（职务→班主任，简介→新简介2）
        }));

        var plan = TeacherImportService.BuildPlan(xlsx, "老师名单", community);
        Assert.True(plan.HeaderDetected);
        Assert.Equal(0, plan.HeaderRow);
        Assert.Equal("老师名单", plan.SheetName);
        Assert.Equal(3, plan.Candidates.Count, "表内重复姓名应合并 → 李华、王芳、赵六 共 3 位");
        Assert.Equal(2, plan.NewCount, "新增王芳、赵六");
        Assert.Equal(1, plan.UpdateCount, "更新李华");
        Assert.Equal(1, plan.SkippedEmptyName);
        Assert.Equal(0, plan.SkippedInvalidName);
        Assert.Equal(1, plan.DuplicateRows);
        Assert.Equal(1, plan.InvalidBirthdayRows);
        Assert.True(plan.Warnings.Any(w => w.Contains("空姓名")), "应有空姓名警告：" + string.Join("；", plan.Warnings));
        Assert.True(plan.Warnings.Any(w => w.Contains("重复姓名")), "应有重复姓名警告");
        Assert.True(plan.Warnings.Any(w => w.Contains("生日格式无法识别")), "应有生日无法识别警告");
        Assert.True(plan.Summary.Contains("解析到 3 位老师") && plan.Summary.Contains("新增 2 位") && plan.Summary.Contains("更新 1 位"), plan.Summary);

        var li = plan.Candidates.First(c => c.Teacher.Name == "李华");
        Assert.True(li.IsUpdate);
        Assert.Equal("更新", li.ActionText);
        Assert.Equal("03-06", li.Teacher.Birthday);
        Assert.Equal("新简介2", li.Teacher.Bio);
        Assert.Equal("班主任", li.Teacher.Role);
        Assert.Equal("语文", li.Teacher.Subject);
        Assert.Equal("新增", plan.Candidates.First(c => c.Teacher.Name == "王芳").ActionText);
        Assert.Equal("1986-07-08", plan.Candidates.First(c => c.Teacher.Name == "王芳").Teacher.Birthday);
        Assert.Equal("", plan.Candidates.First(c => c.Teacher.Name == "赵六").Teacher.Birthday);

        // 预览不写数据
        Assert.Equal(1, community.Teachers.Count);
        Assert.Equal(0, changed);

        var result = TeacherImportService.Apply(community, plan);
        Assert.Equal(2, result.Added);
        Assert.Equal(1, result.Updated);
        Assert.Equal(0, result.Unchanged);
        Assert.Equal(1, changed, "批量合并只广播一次 Changed");
        Assert.Equal(3, community.Teachers.Count);

        // 已有老师保留原 Id，只更新非空字段；空字段保留旧值
        var merged = community.Teachers.First(t => t.Name == "李华");
        Assert.Equal(old.Id, merged.Id, "已有老师应按姓名匹配并保留原 Id");
        Assert.Equal("语文", merged.Subject, "空学科不覆盖旧值");
        Assert.Equal("班主任", merged.Role, "空职务不覆盖旧值");
        Assert.Equal("1985-03-06", merged.Birthday, "生日更新为带年份的规范值");
        Assert.Equal("新简介2", merged.Bio, "后出现的非空简介覆盖前值");

        // 持久化并重载
        var reloaded = new CommunityService(file);
        Assert.Equal(3, reloaded.Teachers.Count);
        Assert.Equal("1986-07-08", reloaded.Teachers.First(t => t.Name == "王芳").Birthday);
        Assert.Equal("化学", reloaded.Teachers.First(t => t.Name == "赵六").Subject);
        Assert.Equal("", reloaded.Teachers.First(t => t.Name == "赵六").Birthday);

        // 导入后：当天生日的老师出现在 GetTodayBirthdayPeople
        var mar6 = reloaded.GetTodayBirthdayPeople(new DateOnly(2026, 3, 6));
        Assert.Equal(1, mar6.Count);
        Assert.Equal("李华", mar6[0].Name);
        Assert.True(mar6[0].IsTeacher);
        Assert.Equal("1985-03-06", mar6[0].Birthday);
        Assert.True(reloaded.GetTodayBirthdayPeople(new DateOnly(2026, 7, 8)).Any(p => p.Name == "王芳" && p.IsTeacher));

        // 再次导入同一份表格：信息一致 → 无变化、不写入、不广播
        var plan2 = TeacherImportService.BuildPlan(xlsx, "老师名单", community);
        Assert.Equal(0, plan2.NewCount);
        Assert.Equal(0, plan2.UpdateCount);
        Assert.Equal(3, plan2.UnchangedCount);
        Assert.True(plan2.Candidates.All(c => c.ActionText == "无变化"));
        var before = File.ReadAllText(file, Encoding.UTF8);
        var result2 = TeacherImportService.Apply(community, plan2);
        Assert.Equal(0, result2.Added);
        Assert.Equal(0, result2.Updated);
        Assert.Equal(3, result2.Unchanged);
        Assert.Equal(1, changed, "没有任何变化时不再广播 Changed");
        Assert.Equal(before, File.ReadAllText(file, Encoding.UTF8), "没有任何变化时不重写文件");
    }

    // =========================================================================
    // 无表头推断
    // =========================================================================

    [ClassPilotTest(Name = "v1.16 老师导入：无表头按列内容推断（姓名、学科、生日 / 姓名、学科、职务、生日、简介）")]
    public static void 老师导入_无表头推断()
    {
        using var dir = new TestDir();
        var community = new CommunityService(dir.File("community.json"));

        // 默认顺序：姓名,学科,生日
        var csv = dir.File("noheader.csv");
        File.WriteAllText(csv,
            "张老师,语文,1985-03-05\r\n" +
            "李老师,数学,1986-04-06\r\n" +
            "王老师,英语,1987-05-07\r\n",
            new UTF8Encoding(false));
        var plan = TeacherImportService.BuildPlan(csv, null, community);
        Assert.True(!plan.HeaderDetected, "无表头不应误识别为表头");
        Assert.Equal(-1, plan.HeaderRow);
        Assert.Equal(3, plan.Candidates.Count);
        Assert.True(plan.Warnings.Any(w => w.Contains("没有识别到表头") && w.Contains("推断")), "应提示无表头已推断：" + string.Join("；", plan.Warnings));
        var zhang = plan.Candidates.First(c => c.Teacher.Name == "张老师").Teacher;
        Assert.Equal("语文", zhang.Subject);
        Assert.Equal("1985-03-05", zhang.Birthday);
        Assert.Equal("", zhang.Role);
        Assert.Equal("", zhang.Bio);
        Assert.Equal("1986-04-06", plan.Candidates.First(c => c.Teacher.Name == "李老师").Teacher.Birthday);
        Assert.Equal("1987-05-07", plan.Candidates.First(c => c.Teacher.Name == "王老师").Teacher.Birthday);
        Assert.True(plan.ColumnSummary.Contains("姓名=第1列") && plan.ColumnSummary.Contains("学科=第2列") && plan.ColumnSummary.Contains("生日=第3列"), plan.ColumnSummary);

        // 更完整的顺序：姓名,学科,职务,生日,简介
        var csv2 = dir.File("noheader-full.csv");
        File.WriteAllText(csv2,
            "张三,语文,班主任,1990-01-01,这是一位非常认真负责且深受学生喜爱的语文老师\r\n" +
            "李四,数学,教研组长,1991-02-02,这是一位非常认真负责且深受学生喜爱的数学老师\r\n",
            new UTF8Encoding(false));
        var plan2 = TeacherImportService.BuildPlan(csv2, null, community);
        Assert.True(!plan2.HeaderDetected);
        Assert.Equal(2, plan2.Candidates.Count);
        var s1 = plan2.Candidates.First(c => c.Teacher.Name == "张三").Teacher;
        Assert.Equal("语文", s1.Subject);
        Assert.Equal("班主任", s1.Role);
        Assert.Equal("1990-01-01", s1.Birthday);
        Assert.True(s1.Bio.StartsWith("这是一位非常认真负责"), "长文本列应识别为简介：" + s1.Bio);

        // 只有一列姓名（无表头）
        var csv3 = dir.File("names-only.csv");
        File.WriteAllText(csv3, "张三\r\n李四\r\n王五\r\n", new UTF8Encoding(false));
        var plan3 = TeacherImportService.BuildPlan(csv3, null, community);
        Assert.Equal(3, plan3.Candidates.Count);
        Assert.Equal("张三|李四|王五", string.Join("|", plan3.Candidates.Select(c => c.Teacher.Name)));
        Assert.Equal("", plan3.Candidates[0].Teacher.Birthday);

        // 只有一个“姓名”表头的单列表格
        var csv4 = dir.File("single-header.csv");
        File.WriteAllText(csv4, "姓名\r\n张三\r\n李四\r\n", new UTF8Encoding(false));
        var plan4 = TeacherImportService.BuildPlan(csv4, null, community);
        Assert.True(plan4.HeaderDetected, "单列“姓名”应识别为表头");
        Assert.Equal(0, plan4.HeaderRow);
        Assert.Equal(2, plan4.Candidates.Count);
        Assert.Equal("张三|李四", string.Join("|", plan4.Candidates.Select(c => c.Teacher.Name)));
    }

    // =========================================================================
    // 无效行 / 重复表头 / 空姓名 / 非法姓名
    // =========================================================================

    [ClassPilotTest(Name = "v1.16 老师导入：空姓名、非法姓名（过长/纯数字）、重复表头行跳过并给出中文统计")]
    public static void 老师导入_无效行跳过()
    {
        using var dir = new TestDir();
        var community = new CommunityService(dir.File("community.json"));
        var longName = new string('长', 41);
        var csv = dir.File("invalid.csv");
        File.WriteAllText(csv,
            "姓名,学科,生日\r\n" +
            ",语文,1985-01-01\r\n" +          // 空姓名
            "   ,数学,1985-02-02\r\n" +       // 空白姓名
            "张老师,数学,1986-02-02\r\n" +    // 有效
            "姓名,学科,生日\r\n" +             // 分页重复表头
            longName + ",语文,\r\n" +          // 过长姓名
            "12345,英语,1987-03-03\r\n" +     // 纯数字姓名
            "李老师,物理,1988-04-04\r\n",      // 有效
            new UTF8Encoding(false));

        var plan = TeacherImportService.BuildPlan(csv, null, community);
        Assert.Equal(2, plan.Candidates.Count, "只应导入张老师、李老师");
        Assert.Equal("张老师|李老师", string.Join("|", plan.Candidates.Select(c => c.Teacher.Name)));
        Assert.Equal(2, plan.SkippedEmptyName);
        Assert.Equal(1, plan.SkippedHeaderRepeat);
        Assert.Equal(2, plan.SkippedInvalidName);
        Assert.Equal(5, plan.SkippedRows);
        Assert.True(plan.Warnings.Any(w => w.Contains("跳过 2 行空姓名")), "空姓名统计：" + string.Join("；", plan.Warnings));
        Assert.True(plan.Warnings.Any(w => w.Contains("跳过 1 行重复表头")), "重复表头统计");
        Assert.True(plan.Warnings.Any(w => w.Contains("跳过 2 行无效姓名")), "无效姓名统计");
        Assert.True(plan.Summary.Contains("空姓名 2 行") && plan.Summary.Contains("无效姓名 2 行") && plan.Summary.Contains("重复表头 1 行"), plan.Summary);

        var result = TeacherImportService.Apply(community, plan);
        Assert.Equal(2, result.Added);
        Assert.Equal(2, community.Teachers.Count);
        Assert.True(community.Teachers.All(t => t.Name == "张老师" || t.Name == "李老师"));

        // 空文件 / 只有表头 / 没有任何可识别姓名列 → 不崩溃，计划为空，Apply 不写入
        var empty = dir.File("empty.csv");
        File.WriteAllText(empty, "学号,成绩\r\n20260101,95\r\n20260102,88\r\n", new UTF8Encoding(false));
        var emptyPlan = TeacherImportService.BuildPlan(empty, null, community);
        Assert.True(emptyPlan.Warnings.Count > 0, "无法识别姓名列时应给出警告");
        Assert.Equal(0, emptyPlan.Candidates.Count);
        Assert.True(emptyPlan.Summary.Contains("没有解析到"), emptyPlan.Summary);
        var changed = 0;
        community.Changed += (_, _) => changed++;
        var emptyResult = TeacherImportService.Apply(community, emptyPlan);
        Assert.Equal(0, emptyResult.Added);
        Assert.Equal(0, changed);
        Assert.Equal(2, community.Teachers.Count);
    }

    // =========================================================================
    // 取消不写 / 预览不修改 / 日期序列号
    // =========================================================================

    [ClassPilotTest(Name = "v1.16 老师导入：预览与取消不写数据；确认后保存并广播；Excel 序列号/日期文本兼容")]
    public static void 老师导入_取消不写与序列号()
    {
        using var dir = new TestDir();
        var file = dir.File("community.json");
        var community = new CommunityService(file);
        community.AddOrUpdateTeacher(new Teacher { Name = "已有老师", Subject = "语文", Role = "班主任", Birthday = "1980-01-01" });
        var changed = 0;
        community.Changed += (_, _) => changed++;
        var beforeFile = File.ReadAllText(file, Encoding.UTF8);
        var beforeCount = community.Teachers.Count;

        var csv = dir.File("cancel.csv");
        File.WriteAllText(csv,
            "姓名,学科,生日\r\n" +
            "已有老师,数学,\r\n" +          // 匹配已有：只更新非空字段（学科→数学；空生日保留 1980-01-01）
            "钱老师,,45123\r\n" +          // Excel 序列号 45123 = 2023-07-16
            "孙老师,物理,2008-09-01 00:00:00\r\n",
            new UTF8Encoding(false));

        // 生成计划（预览）不写任何数据
        var plan = TeacherImportService.BuildPlan(csv, null, community);
        Assert.Equal(3, plan.Candidates.Count);
        Assert.Equal(2, plan.NewCount, "新增钱老师、孙老师");
        Assert.Equal(1, plan.UpdateCount, "更新已有老师");
        Assert.Equal(0, changed);
        Assert.Equal(beforeCount, community.Teachers.Count);
        Assert.Equal(beforeFile, File.ReadAllText(file, Encoding.UTF8), "生成预览不应修改 community.json");

        // 取消：不调用 Apply；数据与文件保持原样、无 Changed
        Assert.Equal(0, changed);
        Assert.Equal(beforeCount, community.Teachers.Count);
        Assert.Equal(beforeFile, File.ReadAllText(file, Encoding.UTF8), "取消不应修改 community.json");
        Assert.Equal("1980-01-01", community.Teachers.First(t => t.Name == "已有老师").Birthday);
        Assert.Equal("语文", community.Teachers.First(t => t.Name == "已有老师").Subject);

        // 确认导入
        var result = TeacherImportService.Apply(community, plan);
        Assert.Equal(2, result.Added);
        Assert.Equal(1, result.Updated);
        Assert.Equal(1, changed, "成功后广播 Changed 一次");
        Assert.Equal(3, community.Teachers.Count);
        Assert.True(beforeFile != File.ReadAllText(file, Encoding.UTF8), "确认后应保存 community.json");

        var updated = community.Teachers.First(t => t.Name == "已有老师");
        Assert.Equal("数学", updated.Subject, "非空学科应更新");
        Assert.Equal("班主任", updated.Role, "空职务保留旧值");
        Assert.Equal("1980-01-01", updated.Birthday, "空生日保留旧值");
        Assert.Equal("2023-07-16", community.Teachers.First(t => t.Name == "钱老师").Birthday, "Excel 序列号应换算为日期");
        Assert.Equal("2008-09-01", community.Teachers.First(t => t.Name == "孙老师").Birthday, "Excel 日期时间文本应归一化");

        // MergeTeachers 直接调用：非空更新、保留原值
        var r = community.MergeTeachers(new[]
        {
            new Teacher { Name = " 已有老师 ", Subject = "", Role = "年级组长", Birthday = "", Bio = "新增简介" }
        });
        Assert.Equal(0, r.Added);
        Assert.Equal(1, r.Updated);
        var direct = community.Teachers.First(t => t.Name == "已有老师");
        Assert.Equal("数学", direct.Subject, "空字段不覆盖");
        Assert.Equal("年级组长", direct.Role);
        Assert.Equal("1980-01-01", direct.Birthday);
        Assert.Equal("新增简介", direct.Bio);
        Assert.Equal(2, changed, "有更新时广播 Changed");
        // 无变化合并：不广播
        var r2 = community.MergeTeachers(new[] { new Teacher { Name = "已有老师", Role = "年级组长" } });
        Assert.Equal(0, r2.Added);
        Assert.Equal(0, r2.Updated);
        Assert.Equal(1, r2.Unchanged);
        Assert.Equal(2, changed);
    }

    // =========================================================================
    // XLSX 生成辅助（inlineStr，与花名册测试相同的极简工作簿结构）
    // =========================================================================

    private static void CreateXlsx(string path, params (string Name, string[][] Rows)[] sheets)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var contentTypes = new StringBuilder();
        contentTypes.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        contentTypes.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
        contentTypes.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
        contentTypes.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
        contentTypes.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
        var workbook = new StringBuilder();
        workbook.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        workbook.Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>");
        var workbookRels = new StringBuilder();
        workbookRels.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        workbookRels.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
        for (var i = 0; i < sheets.Length; i++)
        {
            var index = i + 1;
            contentTypes.Append($"<Override PartName=\"/xl/worksheets/sheet{index}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
            workbook.Append($"<sheet name=\"{EscapeXml(sheets[i].Name)}\" sheetId=\"{index}\" r:id=\"rId{index}\"/>");
            workbookRels.Append($"<Relationship Id=\"rId{index}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{index}.xml\"/>");
            AddEntry(zip, $"xl/worksheets/sheet{index}.xml", BuildSheetXml(sheets[i].Rows));
        }
        contentTypes.Append("</Types>");
        workbook.Append("</sheets></workbook>");
        workbookRels.Append("</Relationships>");
        AddEntry(zip, "[Content_Types].xml", contentTypes.ToString());
        AddEntry(zip, "_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
            "</Relationships>");
        AddEntry(zip, "xl/workbook.xml", workbook.ToString());
        AddEntry(zip, "xl/_rels/workbook.xml.rels", workbookRels.ToString());
    }

    private static string BuildSheetXml(string[][] rows)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
        for (var r = 0; r < rows.Length; r++)
        {
            sb.Append($"<row r=\"{r + 1}\">");
            for (var c = 0; c < rows[r].Length; c++)
            {
                var value = rows[r][c] ?? "";
                if (value.Length == 0) continue;
                sb.Append($"<c r=\"{ColumnName(c)}{r + 1}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{EscapeXml(value)}</t></is></c>");
            }
            sb.Append("</row>");
        }
        sb.Append("</sheetData></worksheet>");
        return sb.ToString();
    }

    private static string ColumnName(int columnIndex)
    {
        var name = "";
        var n = columnIndex + 1;
        while (n > 0)
        {
            var rem = (n - 1) % 26;
            name = (char)('A' + rem) + name;
            n = (n - 1) / 26;
        }
        return name;
    }

    private static string EscapeXml(string text) => text
        .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

    private static void AddEntry(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(content);
    }
}
