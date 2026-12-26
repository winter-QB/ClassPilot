using System.Net;
using System.Text;
using ClassPilot.Core.Boot;
using ClassPilot.Core.IO;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;

namespace ClassPilot.Core.Community;

/// <summary>一枚正面鼓励型学期徽章。Description 写明获得口径。</summary>
public sealed class SemesterBadge
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    /// <summary>可选图标（emoji）。</summary>
    public string Icon { get; init; } = "";
    /// <summary>获得口径/说明（正向表述）。</summary>
    public string Description { get; init; } = "";
    public string Category { get; init; } = "";
}

/// <summary>一名学生的学期成长档案（不包含排名）。</summary>
public sealed class SemesterAwardProfile
{
    public string RosterId { get; init; } = "";
    public string StudentKey { get; init; } = "";
    public string StudentName { get; init; } = "";
    public string StudentId { get; init; } = "";
    /// <summary>本学期值日打卡次数（按打卡记录中出现的天数计）。</summary>
    public int DutyCount { get; init; }
    /// <summary>抽签历史中抽中次数（抽签历史仅保留最近 30 天，因此是“近 30 天抽中次数”口径）。</summary>
    public int PickCount { get; init; }
    /// <summary>当前课堂积分（累计值）。</summary>
    public int Points { get; init; }
    /// <summary>成长值 = 值日次数×2 + 抽签次数 + 正积分（负积分不计入）。纯鼓励口径，不用于排名。</summary>
    public int GrowthValue { get; init; }
    /// <summary>成长等级 1–5。</summary>
    public int GrowthLevel { get; init; }
    public string GrowthLevelTitle { get; init; } = "";
    public IReadOnlyList<SemesterBadge> Badges { get; init; } = Array.Empty<SemesterBadge>();

    public string BadgeSummary => string.Join("  ", Badges.Select(b => $"{b.Icon}{b.Title}"));
}

/// <summary>
/// v1.16 学期奖状/徽章服务（轻量、正面鼓励、不公开排名）。
/// 口径：
/// • 值日徽章：DutyConfig.CheckIns 中包含该学生的打卡记录数（值日小达人 ≥1、值日小能手 ≥3、值日金牌管家 ≥6）；
/// • 抽签/发言徽章：pick-history.json 中该花名册该学生的抽中次数（勇敢发言星 ≥1、课堂活跃星 ≥3、幸运之星 ≥5）；
///   抽签历史由抽签服务只保留最近 30 天，故为“近 30 天”口径；
/// • 积分徽章：学生当前累计课堂积分（积极进取星 ≥1、积分达人 ≥10、积分之星 ≥20；负积分不扣徽章）；
/// • 成长等级：成长值 = 值日次数×2 + 抽签次数 + 正积分；Lv.1 新星(0–2)、Lv.2 启航星(3–7)、Lv.3 闪耀星(8–14)、
///   Lv.4 璀璨星(15–24)、Lv.5 星耀(≥25)；
/// • 全面发展星：值日、抽签、积分三项都有参与；温暖同行星：本学期暂无以上记录的学生也会获得，保证每人都有正向肯定。
/// 支持导出可打印的自包含 HTML 奖状（红金风格、内联样式、无外部资源）。
/// </summary>
public sealed class SemesterAwardService
{
    public const int DutyTier1 = 1;
    public const int DutyTier2 = 3;
    public const int DutyTier3 = 6;
    public const int PickTier1 = 1;
    public const int PickTier2 = 3;
    public const int PickTier3 = 5;
    public const int PointsTier1 = 1;
    public const int PointsTier2 = 10;
    public const int PointsTier3 = 20;

    private readonly Func<IReadOnlyList<Roster>> _rosters;
    private readonly Func<IReadOnlyList<DutyCheckInItem>> _dutyCheckIns;
    private readonly Func<IReadOnlyList<PickRecord>> _pickHistory;
    private readonly Func<DateOnly> _today;

    /// <summary>宿主默认构造：读取 AppServices 当前花名册、值日打卡、抽签历史文件。</summary>
    public SemesterAwardService()
        : this(null, null, null, null)
    {
    }

    /// <summary>可测试构造：可注入花名册、值日打卡记录、抽签历史与“今天”。为 null 的项回退到宿主/磁盘数据。</summary>
    public SemesterAwardService(
        Func<IReadOnlyList<Roster>>? rosterProvider,
        Func<IReadOnlyList<DutyCheckInItem>>? dutyCheckInsProvider = null,
        Func<IReadOnlyList<PickRecord>>? pickHistoryProvider = null,
        Func<DateOnly>? today = null)
    {
        _rosters = rosterProvider ?? DefaultRosters;
        _dutyCheckIns = dutyCheckInsProvider ?? DefaultDutyCheckIns;
        _pickHistory = pickHistoryProvider ?? DefaultPickHistory;
        _today = today ?? (() => DateOnly.FromDateTime(DateTime.Now));
    }

    /// <summary>成长等级（1–5）与称号。</summary>
    public static (int Level, string Title) LevelFor(int growthValue)
    {
        if (growthValue >= 25) return (5, "星耀");
        if (growthValue >= 15) return (4, "璀璨星");
        if (growthValue >= 8) return (3, "闪耀星");
        if (growthValue >= 3) return (2, "启航星");
        return (1, "新星");
    }

    /// <summary>计算某个学生的完整学期成长档案；找不到返回 null。</summary>
    public SemesterAwardProfile? GetStudentAwards(string rosterId, string studentKey)
    {
        if (string.IsNullOrWhiteSpace(rosterId) || string.IsNullOrWhiteSpace(studentKey)) return null;
        var roster = _rosters().FirstOrDefault(r => string.Equals(r.Id, rosterId, StringComparison.Ordinal));
        if (roster is null) return null;
        var key = studentKey.Trim();
        var student = roster.Students.FirstOrDefault(s => s is not null && string.Equals(s.Key, key, StringComparison.Ordinal));
        if (student is null) return null;
        return BuildProfile(roster, student, ReadDuty(), ReadPicks());
    }

    /// <summary>某花名册全部学生的成长档案（按花名册原始顺序，不排名）。</summary>
    public IReadOnlyList<SemesterAwardProfile> GetAllStudentAwards(string rosterId)
    {
        if (string.IsNullOrWhiteSpace(rosterId)) return Array.Empty<SemesterAwardProfile>();
        var roster = _rosters().FirstOrDefault(r => string.Equals(r.Id, rosterId, StringComparison.Ordinal));
        if (roster is null) return Array.Empty<SemesterAwardProfile>();
        var duty = ReadDuty();
        var picks = ReadPicks();
        return roster.Students
            .Where(s => s is not null && s.IsValid)
            .Select(s => BuildProfile(roster, s, duty, picks))
            .ToList();
    }

    /// <summary>供班级小站学生个人页使用：返回某学生的徽章列表（找不到返回空列表，不抛异常）。</summary>
    public IReadOnlyList<SemesterBadge> GetStudentBadges(string rosterId, string studentKey)
        => GetStudentAwards(rosterId, studentKey)?.Badges ?? Array.Empty<SemesterBadge>();

    // =========================================================================
    // 导出
    // =========================================================================

    /// <summary>默认导出目录：%APPDATA%\ClassPilot\awards（找不到时回退到数据目录）。</summary>
    public static string DefaultExportDirectory => Path.Combine(AppPaths.Root, "awards");

    /// <summary>导出单个学生的 HTML 奖状；outputPath 为空时写到默认目录。返回写入的完整路径。</summary>
    public string ExportStudentHtml(string rosterId, string studentKey, string? outputPath = null)
    {
        var profile = GetStudentAwards(rosterId, studentKey)
                      ?? throw new InvalidOperationException("找不到该学生，可能花名册已被修改。");
        var roster = _rosters().FirstOrDefault(r => string.Equals(r.Id, rosterId, StringComparison.Ordinal));
        var rosterName = roster?.Name ?? "班级";
        var date = _today();
        var path = string.IsNullOrWhiteSpace(outputPath)
            ? Path.Combine(DefaultExportDirectory, $"学期奖状-{SafeFileName(profile.StudentName)}-{date:yyyyMMdd}.html")
            : outputPath!;
        var html = BuildHtml(rosterName, new[] { profile }, date);
        WriteHtml(path, html);
        return Path.GetFullPath(path);
    }

    /// <summary>把某花名册全部学生的奖状导出为一个可打印的 HTML（每页一张奖状）；outputPath 为空时写到默认目录。返回完整路径。</summary>
    public string ExportAllHtml(string rosterId, string? outputPath = null)
    {
        var roster = _rosters().FirstOrDefault(r => string.Equals(r.Id, rosterId, StringComparison.Ordinal))
                     ?? throw new InvalidOperationException("找不到要导出奖状的花名册。");
        var profiles = GetAllStudentAwards(rosterId);
        if (profiles.Count == 0) throw new InvalidOperationException("这份花名册里还没有学生，无法导出奖状。");
        var date = _today();
        var path = string.IsNullOrWhiteSpace(outputPath)
            ? Path.Combine(DefaultExportDirectory, $"学期奖状-{SafeFileName(roster.Name)}-全部-{date:yyyyMMdd}.html")
            : outputPath!;
        var html = BuildHtml(roster.Name, profiles, date);
        WriteHtml(path, html);
        return Path.GetFullPath(path);
    }

    /// <summary>生成完整的自包含可打印 HTML（内联 CSS、无外部资源；学生姓名等已做 HTML 转义）。</summary>
    public static string BuildHtml(string rosterName, IReadOnlyList<SemesterAwardProfile> profiles, DateOnly date)
    {
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html>\n<html lang=\"zh-CN\">\n<head>\n<meta charset=\"utf-8\">\n");
        sb.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
        sb.Append("<title>").Append(Enc($"学期奖状 - {rosterName}")).Append("</title>\n");
        sb.Append("<style>\n").Append(BuildCss()).Append("</style>\n</head>\n<body>\n");
        foreach (var p in profiles) sb.Append(BuildCertificateHtml(p, rosterName, date));
        sb.Append("</body>\n</html>\n");
        return sb.ToString();
    }

    private static string BuildCss()
    {
        return """
* { box-sizing: border-box; }
html, body { margin: 0; padding: 0; }
body { background: #E9EEF6; font-family: "Microsoft YaHei", "PingFang SC", "Noto Sans CJK SC", "SimHei", sans-serif; color: #3A2A12; }
.cert { width: 297mm; height: 210mm; padding: 9mm; margin: 0 auto 8mm; background: #FFFBF1; position: relative; page-break-after: always; break-after: page; overflow: hidden; }
.cert:last-child { page-break-after: auto; break-after: auto; }
.outer { width: 100%; height: 100%; border: 1.6mm solid #B4232A; border-radius: 4mm; padding: 1.6mm; }
.inner { width: 100%; height: 100%; border: 0.5mm solid #C9A227; border-radius: 2.6mm; padding: 10mm 16mm 8mm; position: relative; background: #FFFBF1; display: flex; flex-direction: column; align-items: center; text-align: center; }
.corner { position: absolute; width: 16mm; height: 16mm; border-color: #C9A227; border-style: solid; border-width: 0; }
.corner.tl { left: 4mm; top: 4mm; border-left-width: 1mm; border-top-width: 1mm; border-top-left-radius: 3mm; }
.corner.tr { right: 4mm; top: 4mm; border-right-width: 1mm; border-top-width: 1mm; border-top-right-radius: 3mm; }
.corner.bl { left: 4mm; bottom: 4mm; border-left-width: 1mm; border-bottom-width: 1mm; border-bottom-left-radius: 3mm; }
.corner.br { right: 4mm; bottom: 4mm; border-right-width: 1mm; border-bottom-width: 1mm; border-bottom-right-radius: 3mm; }
.eyebrow { font-size: 4.2mm; letter-spacing: 1.2mm; color: #9A6B1E; margin-top: 1mm; }
h1 { margin: 2mm 0 1mm; font-size: 15mm; letter-spacing: 4mm; color: #B4232A; font-weight: 900; font-family: "KaiTi", "STKaiti", "Microsoft YaHei", serif; text-indent: 4mm; }
.rule { width: 70mm; height: 0.8mm; background: linear-gradient(90deg, transparent, #C9A227, transparent); margin: 1mm 0 3mm; }
.name { font-size: 11mm; font-weight: 800; color: #8E1B21; margin: 1mm 0 2mm; padding: 0 8mm 1.2mm; border-bottom: 0.5mm dashed #C9A227; letter-spacing: 1mm; }
.lead { font-size: 4.6mm; color: #4A3A22; line-height: 1.7; max-width: 235mm; margin: 1mm 0 3mm; }
.badges { display: flex; flex-wrap: wrap; justify-content: center; gap: 3mm 4mm; max-width: 245mm; margin-bottom: 3mm; }
.badge { display: inline-flex; align-items: center; gap: 2mm; background: #FFF4DA; border: 0.45mm solid #D9B452; border-radius: 6mm; padding: 1.8mm 4mm; }
.badge .ico { font-size: 6.5mm; line-height: 1; }
.badge .bt { font-size: 5mm; font-weight: 800; color: #8E1B21; white-space: nowrap; }
.badge .bd { font-size: 3.4mm; color: #7A6237; }
.stats { font-size: 4mm; color: #5C4A2A; background: #FBF1DD; border-radius: 2mm; padding: 1.6mm 5mm; margin-bottom: 2mm; }
.note { font-size: 3.3mm; color: #8A7650; margin-bottom: auto; }
.foot { width: 100%; display: flex; justify-content: space-between; align-items: flex-end; font-size: 4.2mm; color: #5C4A2A; margin-top: 2mm; }
.sign { min-width: 70mm; text-align: right; }
.sign b { color: #B4232A; letter-spacing: 0.8mm; }
@media print {
  body { background: #FFFFFF; }
  .cert { margin: 0; box-shadow: none; }
  * { -webkit-print-color-adjust: exact; print-color-adjust: exact; }
}
@page { size: A4 landscape; margin: 0; }
""";
    }

    private static string BuildCertificateHtml(SemesterAwardProfile p, string rosterName, DateOnly date)
    {
        var sb = new StringBuilder();
        sb.Append("<div class=\"cert\"><div class=\"outer\"><div class=\"inner\">");
        sb.Append("<span class=\"corner tl\"></span><span class=\"corner tr\"></span><span class=\"corner bl\"></span><span class=\"corner br\"></span>");
        sb.Append("<div class=\"eyebrow\">").Append(Enc(rosterName)).Append(" · 学期成长记录</div>");
        sb.Append("<h1>学期奖状</h1><div class=\"rule\"></div>");
        sb.Append("<div class=\"name\">").Append(Enc(p.StudentName)).Append("</div>");
        sb.Append("<div class=\"lead\">在本学期的学习生活中，你认真参与、不断进步，用自己的方式为班级增添了光彩。特发此状，记录属于你的成长与徽章：</div>");
        sb.Append("<div class=\"badges\">");
        foreach (var b in p.Badges)
        {
            sb.Append("<span class=\"badge\"><span class=\"ico\">").Append(Enc(string.IsNullOrWhiteSpace(b.Icon) ? "🏅" : b.Icon))
              .Append("</span><span class=\"bt\">").Append(Enc(b.Title)).Append("</span><span class=\"bd\">")
              .Append(Enc(b.Description)).Append("</span></span>");
        }
        sb.Append("</div>");
        sb.Append("<div class=\"stats\">值日打卡 ").Append(p.DutyCount).Append(" 次 · 课堂抽签 ").Append(p.PickCount)
          .Append(" 次 · 课堂积分 ").Append(p.Points).Append(" 分 · 成长等级 Lv.").Append(p.GrowthLevel).Append(" ")
          .Append(Enc(p.GrowthLevelTitle)).Append("</div>");
        sb.Append("<div class=\"note\">每一点认真都值得被看见，愿你继续保持好奇与热情，在接下来的日子里闪闪发光。</div>");
        sb.Append("<div class=\"foot\"><span>ClassPilot 班级成长记录 · ").Append(date.Year).Append("年").Append(date.Month).Append("月").Append(date.Day).Append("日</span>");
        sb.Append("<span class=\"sign\"><b>班主任签名：</b>__________________</span></div>");
        sb.Append("</div></div></div>\n");
        return sb.ToString();
    }

    private static void WriteHtml(string path, string html)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(full, html, new UTF8Encoding(false));
    }

    private static string SafeFileName(string? name)
    {
        var text = string.IsNullOrWhiteSpace(name) ? "学生" : name.Trim();
        foreach (var c in Path.GetInvalidFileNameChars()) text = text.Replace(c, '_');
        text = text.Replace('/', '_').Replace('\\', '_').Replace(':', '_').Replace('*', '_').Replace('?', '_')
            .Replace('"', '_').Replace('<', '_').Replace('>', '_').Replace('|', '_');
        if (text.Length > 40) text = text[..40];
        return text.Length == 0 ? "学生" : text;
    }

    private static string Enc(string? text) => WebUtility.HtmlEncode(text ?? "");

    // =========================================================================
    // 计算
    // =========================================================================

    private static SemesterAwardProfile BuildProfile(
        Roster roster,
        Student student,
        IReadOnlyList<DutyCheckInItem> checkIns,
        IReadOnlyList<PickRecord> picks)
    {
        var key = student.Key;
        var id = student.HasId ? student.Id.Trim() : "";
        var name = student.HasName ? student.Name.Trim() : "";
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (key.Length > 0) keys.Add(key);
        if (id.Length > 0) keys.Add(id);
        if (name.Length > 0) keys.Add(name);

        // 值日：有该学生的打卡记录（同一天重复记录不会出现；按记录条数计）
        var dutyCount = 0;
        foreach (var c in checkIns)
        {
            if (c is null || c.StudentIds is null) continue;
            if (c.StudentIds.Any(sid => !string.IsNullOrWhiteSpace(sid) && keys.Contains(sid.Trim()))) dutyCount++;
        }

        // 抽签：该花名册该学生的抽中次数
        var pickCount = 0;
        foreach (var r in picks)
        {
            if (r is null || !string.Equals(r.RosterId, roster.Id, StringComparison.Ordinal)) continue;
            var rk = (r.StudentKey ?? "").Trim();
            if (rk.Length == 0) rk = (r.StudentId ?? "").Trim();
            if (rk.Length > 0 && keys.Contains(rk)) pickCount++;
        }

        var points = student.Points;
        var growthValue = dutyCount * 2 + pickCount + Math.Max(points, 0);
        var (level, levelTitle) = LevelFor(growthValue);
        var badges = BuildBadges(dutyCount, pickCount, points, level);

        return new SemesterAwardProfile
        {
            RosterId = roster.Id,
            StudentKey = key,
            StudentName = student.DisplayName,
            StudentId = student.HasId ? student.Id.Trim() : "",
            DutyCount = dutyCount,
            PickCount = pickCount,
            Points = points,
            GrowthValue = growthValue,
            GrowthLevel = level,
            GrowthLevelTitle = levelTitle,
            Badges = badges
        };
    }

    /// <summary>按口径生成徽章（每个类别只取最高一档；空记录也有“温暖同行星”）。</summary>
    public static IReadOnlyList<SemesterBadge> BuildBadges(int dutyCount, int pickCount, int points, int growthLevel)
    {
        var list = new List<SemesterBadge>();

        // 值日（只取最高一档）
        if (dutyCount >= DutyTier3)
            list.Add(new SemesterBadge { Id = "duty_master", Title = "值日金牌管家", Icon = "🏅", Description = $"值日打卡达到 {DutyTier3} 次", Category = "值日" });
        else if (dutyCount >= DutyTier2)
            list.Add(new SemesterBadge { Id = "duty_helper", Title = "值日小能手", Icon = "🧽", Description = $"值日打卡达到 {DutyTier2} 次", Category = "值日" });
        else if (dutyCount >= DutyTier1)
            list.Add(new SemesterBadge { Id = "duty_star", Title = "值日小达人", Icon = "🧹", Description = "本学期参与过值日打卡", Category = "值日" });

        // 抽签/课堂参与（只取最高一档）
        if (pickCount >= PickTier3)
            list.Add(new SemesterBadge { Id = "pick_star", Title = "幸运之星", Icon = "🍀", Description = $"课堂抽签被抽中达到 {PickTier3} 次", Category = "课堂参与" });
        else if (pickCount >= PickTier2)
            list.Add(new SemesterBadge { Id = "pick_active", Title = "课堂活跃星", Icon = "✨", Description = $"课堂抽签被抽中达到 {PickTier2} 次", Category = "课堂参与" });
        else if (pickCount >= PickTier1)
            list.Add(new SemesterBadge { Id = "pick_brave", Title = "勇敢发言星", Icon = "🙋", Description = "本学期被抽中参与课堂问答", Category = "课堂参与" });

        // 积分（只取最高一档；负积分不扣徽章）
        if (points >= PointsTier3)
            list.Add(new SemesterBadge { Id = "points_star", Title = "积分之星", Icon = "🌠", Description = $"课堂积分达到 {PointsTier3} 分", Category = "课堂积分" });
        else if (points >= PointsTier2)
            list.Add(new SemesterBadge { Id = "points_expert", Title = "积分达人", Icon = "⭐", Description = $"课堂积分达到 {PointsTier2} 分", Category = "课堂积分" });
        else if (points >= PointsTier1)
            list.Add(new SemesterBadge { Id = "points_positive", Title = "积极进取星", Icon = "💪", Description = "本学期获得了课堂积分", Category = "课堂积分" });

        // 成长等级
        if (growthLevel >= 4)
            list.Add(new SemesterBadge { Id = "growth_star", Title = "成长璀璨星", Icon = "🌱", Description = $"成长等级达到 Lv.{growthLevel}（成长值 = 值日×2 + 抽签 + 正积分）", Category = "成长" });
        else if (growthLevel >= 3)
            list.Add(new SemesterBadge { Id = "growth_shining", Title = "成长闪耀星", Icon = "🌱", Description = "成长等级达到 Lv.3 闪耀星（成长值 = 值日×2 + 抽签 + 正积分）", Category = "成长" });

        // 全面发展
        if (dutyCount >= 1 && pickCount >= 1 && points >= 1)
            list.Add(new SemesterBadge { Id = "all_round", Title = "全面发展星", Icon = "🌈", Description = "值日、课堂参与和课堂积分都有收获", Category = "综合" });

        // 保底：每位学生至少一枚正向徽章
        if (list.Count == 0)
            list.Add(new SemesterBadge { Id = "warm_peers", Title = "温暖同行星", Icon = "🤝", Description = "本学期在班级中认真学习、与同学相伴成长", Category = "综合" });

        return list;
    }

    private IReadOnlyList<DutyCheckInItem> ReadDuty()
    {
        try { return _dutyCheckIns() ?? Array.Empty<DutyCheckInItem>(); }
        catch { return Array.Empty<DutyCheckInItem>(); }
    }

    private IReadOnlyList<PickRecord> ReadPicks()
    {
        try { return _pickHistory() ?? Array.Empty<PickRecord>(); }
        catch { return Array.Empty<PickRecord>(); }
    }

    private static IReadOnlyList<Roster> DefaultRosters()
    {
        try { return AppServices.IsInitialized ? AppServices.Current.Rosters.Rosters : Array.Empty<Roster>(); }
        catch { return Array.Empty<Roster>(); }
    }

    private static IReadOnlyList<DutyCheckInItem> DefaultDutyCheckIns()
    {
        if (!AppServices.IsInitialized) return Array.Empty<DutyCheckInItem>();
        var cfg = AppServices.Current.Duty.Config;
        return cfg.CheckIns ?? new List<DutyCheckInItem>();
    }

    private static IReadOnlyList<PickRecord> DefaultPickHistory()
    {
        try
        {
            var path = AppPaths.PickHistoryFile;
            if (!File.Exists(path)) return Array.Empty<PickRecord>();
            return SafeJsonStore.Load(path, () => new List<PickRecord>());
        }
        catch
        {
            return Array.Empty<PickRecord>();
        }
    }
}
