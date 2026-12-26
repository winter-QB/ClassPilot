using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ClassPilot.Core.ClassSite;

/// <summary>
/// v1.16.0：离线班级小站 HTML 生成器。
/// 输出完全自包含的单文件（CSS/JS/数据全部内联；不引用任何外部 URL、字体、脚本、图片）。
/// 首页主要内容由服务端直接渲染（无 JS 也能看全），个人主页与传旨弹窗、实时课程倒计时由内联 JS 驱动。
/// </summary>
public static class ClassSiteHtmlBuilder
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.Default,
        WriteIndented = false
    };

    private static readonly string[][] AvatarPairs =
    {
        new[] { "#2563EB", "#1D4ED8" }, new[] { "#0EA5A4", "#0F766E" }, new[] { "#7C3AED", "#5B21B6" }, new[] { "#DB2777", "#9D174D" },
        new[] { "#4F46E5", "#3730A3" }, new[] { "#0891B2", "#0E7490" }, new[] { "#C2410C", "#9A3412" }, new[] { "#15803D", "#166534" },
        new[] { "#B91C1C", "#7F1D1D" }, new[] { "#0369A1", "#075985" }
    };

    private sealed class LiveInit
    {
        public bool IsBreak { get; set; }
        public string Label { get; set; } = "";
        public string Course { get; set; } = "";
        public string Meta { get; set; } = "";
        public string Count { get; set; } = "--:--";
        public string CountLabel { get; set; } = "";
        public string ProgressText { get; set; } = "0";
    }

    /// <summary>生成整页 HTML。online=true 为在线版（页面走 HTTP 模式可传旨）；false 为离线文件版。</summary>
    public static string Build(ClassSiteData data, bool online)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        var sb = new StringBuilder(96 * 1024);
        sb.Append("<!DOCTYPE html>\n<html lang=\"zh-CN\" data-online=\"").Append(online ? "true" : "false").Append("\">\n<head>\n");
        sb.Append("<meta charset=\"utf-8\">\n<meta name=\"viewport\" content=\"width=device-width, initial-scale=1, viewport-fit=cover\">\n");
        sb.Append("<meta name=\"color-scheme\" content=\"dark\">\n<meta name=\"generator\" content=\"ClassPilot ClassSite\">\n");
        sb.Append("<title>").Append(E(data.ClassName)).Append(" · 班级小站</title>\n");
        sb.Append("<style>\n").Append(ClassSiteAssets.Css).Append("\n</style>\n</head>\n<body>\n");
        sb.Append(RenderTopbar(data));
        sb.Append("<main id=\"homeView\">\n");
        sb.Append(RenderHero(data));
        sb.Append(RenderTimetable(data));
        sb.Append(RenderHomework(data));
        sb.Append(RenderOverrides(data));
        sb.Append(RenderDuty(data));
        sb.Append(RenderPeople(data));
        sb.Append(RenderBirthdays(data));
        sb.Append(RenderExtras(data));
        sb.Append(RenderFooter(data));
        sb.Append("</main>\n");
        sb.Append("<div id=\"personView\" class=\"person-view\" hidden></div>\n");
        sb.Append(RenderDecreeModal());
        sb.Append("<script id=\"site-data\" type=\"application/json\">").Append(JsonSerializer.Serialize(data, JsonOptions)).Append("</script>\n");
        sb.Append("<script>\n").Append(ClassSiteAssets.Js).Append("\n</script>\n</body>\n</html>\n");
        return sb.ToString();
    }

    // =========================================================================
    // 顶部导航
    // =========================================================================

    private static string RenderTopbar(ClassSiteData d)
    {
        var sb = new StringBuilder();
        sb.Append("<header class=\"topbar\"><div class=\"wrap bar\">");
        sb.Append("<a class=\"brand\" href=\"#/\" aria-label=\"班级小站首页\"><span class=\"brand-dot\" aria-hidden=\"true\">🏫</span><span class=\"brand-text\"><b>班级小站</b><small>").Append(E(d.ClassName)).Append("</small></span></a>");
        sb.Append("<nav class=\"navlinks\" aria-label=\"页面导航\"><a href=\"#sec-today\">今日</a><a href=\"#sec-timetable\">课表</a><a href=\"#sec-homework\">作业</a><a href=\"#sec-override\">调课</a><a href=\"#sec-duty\">值日</a><a href=\"#sec-people\">名单</a>");
        if (d.BirthdayWall.Count > 0) sb.Append("<a href=\"#sec-birthday\">生日</a>");
        if (d.Anniversaries.Count > 0 || d.Countdowns.Count > 0 || d.BadgeWall.Count > 0) sb.Append("<a href=\"#sec-extras\">更多</a>");
        sb.Append("</nav>");
        sb.Append("<div class=\"top-right\"><span class=\"clock\" id=\"liveClock\">").Append(E(d.GeneratedAt)).Append("</span><button class=\"btn btn-primary btn-sm\" id=\"topDecreeBtn\" type=\"button\">✉️ 传旨</button></div>");
        sb.Append("</div></header>\n");
        return sb.ToString();
    }

    // =========================================================================
    // Hero（班名 / 人数 / 实时课程）
    // =========================================================================

    private static LiveInit InitialLive(ClassSiteData d)
    {
        var init = new LiveInit();
        var nowMin = -1.0;
        if (DateTime.TryParseExact(d.GeneratedAt, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
            nowMin = at.Hour * 60 + at.Minute;
        var list = d.Today;
        if (list.Count == 0)
        {
            init.IsBreak = true;
            init.Label = "今日无课";
            init.Course = d.TimetableAvailable ? "今天没有课程安排" : "尚未导入课表";
            init.Meta = d.TodayEmptyNote;
            init.Count = "--";
            init.CountLabel = "休息日";
            return init;
        }
        SiteOccurrence? cur = null, next = null;
        if (nowMin >= 0)
        {
            foreach (var it in list)
            {
                if (it.StartMinutes <= nowMin && nowMin < it.EndMinutes) cur = it;
                if (next is null && it.StartMinutes > nowMin) next = it;
            }
        }
        static string Mmss(double seconds)
        {
            var sec = (int)Math.Max(0, Math.Floor(seconds));
            return $"{sec / 60:00}:{sec % 60:00}";
        }
        if (cur is not null)
        {
            init.Label = "正在上课";
            init.Course = cur.Course;
            init.Meta = $"{cur.PeriodName} · {cur.Start} – {cur.End}";
            init.Count = nowMin >= 0 ? Mmss((cur.EndMinutes - nowMin) * 60) : "--:--";
            init.CountLabel = "距下课";
            init.ProgressText = nowMin >= 0
                ? Math.Max(0, Math.Min(100, (nowMin - cur.StartMinutes) / Math.Max(1, cur.EndMinutes - cur.StartMinutes) * 100)).ToString("0.0", CultureInfo.InvariantCulture)
                : "0";
        }
        else if (next is not null)
        {
            init.IsBreak = true;
            init.Label = "下一节";
            init.Course = next.Course;
            init.Meta = $"{next.PeriodName} · {next.Start} – {next.End}";
            init.Count = nowMin >= 0 ? Mmss((next.StartMinutes - nowMin) * 60) : "--:--";
            init.CountLabel = "距上课";
        }
        else if (nowMin >= 0)
        {
            init.IsBreak = true;
            init.Label = "已放学";
            init.Course = "今天的课程都结束啦 🎉";
            init.Meta = "好好休息，明天见！";
            init.Count = "--:--";
            init.CountLabel = "今日结束";
            init.ProgressText = "100";
        }
        else
        {
            init.Label = "今日课程";
            init.Course = list[0].Course;
            init.Meta = "打开页面后显示实时课程与倒计时";
            init.CountLabel = "课程";
        }
        return init;
    }

    private static string RenderHero(ClassSiteData d)
    {
        var sb = new StringBuilder();
        var live = InitialLive(d);
        sb.Append("<section class=\"hero wrap\" id=\"sec-today\">");
        sb.Append("<div class=\"hero-main card\">");
        sb.Append("<div class=\"hero-kicker\">").Append(E(d.TodayLabel));
        if (d.WeekInfoText.Length > 0) sb.Append(" · ").Append(E(d.WeekInfoText));
        sb.Append("</div>");
        sb.Append("<h1 class=\"hero-title\">").Append(E(d.ClassName)).Append("</h1>");
        sb.Append("<p class=\"hero-sub\">");
        if (d.Subject.Length > 0) sb.Append("<span class=\"chip gold\">").Append(E(d.Subject)).Append("</span>");
        sb.Append("欢迎来到我们班的班级小站，这里记录着每一位同学和老师。</p>");
        sb.Append("<div class=\"hero-chips\">");
        sb.Append("<span class=\"chip\">👥 全班 ").Append(d.StudentCount).Append(" 人</span>");
        sb.Append("<span class=\"chip\">🧑‍🎓 学生 ").Append(d.Students.Count).Append(" 人</span>");
        sb.Append("<span class=\"chip\">👩‍🏫 老师 ").Append(d.Teachers.Count).Append(" 位</span>");
        if (d.WeekParityText.Length > 0) sb.Append("<span class=\"chip mint\">").Append(E(d.WeekInfoText.Length > 0 ? d.WeekInfoText : d.WeekParityText)).Append("</span>");
        if (d.TodayBirthdays.Count > 0) sb.Append("<span class=\"chip pink\">🎂 今天有 ").Append(d.TodayBirthdays.Count).Append(" 位寿星</span>");
        sb.Append("</div>");
        sb.Append("<div class=\"live-box").Append(live.IsBreak ? " is-break" : "").Append("\" id=\"liveBox\">");
        sb.Append("<div class=\"live-left\"><div class=\"live-label\" id=\"liveLabel\">").Append(E(live.Label)).Append("</div>");
        sb.Append("<div class=\"live-course\" id=\"liveCourse\">").Append(E(live.Course)).Append("</div>");
        sb.Append("<div class=\"live-meta\" id=\"liveMeta\">").Append(E(live.Meta)).Append("</div></div>");
        sb.Append("<div class=\"live-right\"><div class=\"live-count\" id=\"liveCount\">").Append(E(live.Count)).Append("</div><div class=\"live-count-label\" id=\"liveCountLabel\">").Append(E(live.CountLabel)).Append("</div></div>");
        sb.Append("<div class=\"live-progress\"><i id=\"liveProgress\" style=\"width:").Append(live.ProgressText).Append("%\"></i></div></div>");
        sb.Append("<div class=\"hero-actions\"><button class=\"btn btn-primary\" id=\"heroDecreeBtn\" type=\"button\">✉️ 写一封传旨</button><a class=\"btn\" href=\"#sec-timetable\">📅 查看完整课表</a><a class=\"btn\" href=\"#sec-people\">👥 认识全班</a></div>");
        sb.Append("</div>");

        sb.Append("<aside class=\"hero-side card\"><div class=\"side-head\"><h3>📋 今日课表</h3><span class=\"chip\">").Append(E(d.WeekdayName)).Append("</span></div>");
        if (d.Today.Count == 0)
        {
            sb.Append("<div class=\"today-empty\">").Append(E(d.TodayEmptyNote)).Append("</div>");
        }
        else
        {
            sb.Append("<ol class=\"today-list\" id=\"todayList\">");
            for (var i = 0; i < d.Today.Count; i++)
            {
                var o = d.Today[i];
                sb.Append("<li class=\"today-item\" data-idx=\"").Append(i).Append("\"><span class=\"t-time\">").Append(E(o.Start)).Append("–").Append(E(o.End))
                  .Append("</span><span class=\"t-course\">").Append(E(o.Course)).Append("</span><span class=\"dim\" style=\"font-size:11.5px;flex-shrink:0\">").Append(E(o.PeriodName))
                  .Append("</span><span class=\"t-state\"></span></li>");
            }
            sb.Append("</ol>");
        }
        sb.Append("</aside>");
        sb.Append("<div class=\"tip-bar\"><b>💡 今日小贴士</b><span>").Append(E(d.TipOfDay)).Append("</span></div>");
        sb.Append("<div class=\"tip-bar\" id=\"staleNotice\" hidden style=\"background:rgba(255,209,102,.16);border-color:rgba(255,209,102,.42)\"><b>⏰ 提示</b><span>这份网页不是今天生成的：实时课程与倒计时已暂停。打开在线版或重新生成离线网页，就能看到今天的课程。</span></div>");
        sb.Append("</section>\n");
        return sb.ToString();
    }

    // =========================================================================
    // 完整课表
    // =========================================================================

    private static string RenderTimetable(ClassSiteData d)
    {
        var sb = new StringBuilder();
        sb.Append("<section class=\"wrap sec\" id=\"sec-timetable\"><div class=\"sec-head\"><div><h2>📅 完整课表</h2><p>");
        if (d.WeekParityText.Length > 0) sb.Append("本周为").Append(E(d.WeekParityText)).Append("，课表里同时标注另一周的课程 · ");
        sb.Append("高亮列是今天；调课、取消与临时时间表均已标注。</p></div></div>");
        sb.Append("<div class=\"card tt-card\">");
        if (!d.TimetableAvailable)
        {
            sb.Append("<div class=\"empty\">尚未导入课表。请在 ClassPilot 主端导入课表后重新生成班级小站。</div></div></section>\n");
            return sb.ToString();
        }
        sb.Append("<div class=\"tt-wrap\"><table class=\"tt\"><thead><tr><th class=\"tt-corner\">节次 / 时间</th>");
        foreach (var day in d.Days)
            sb.Append("<th class=\"").Append(day.IsToday ? "is-today" : "").Append("\"><span class=\"d-name\">").Append(E(day.Name)).Append("</span><span class=\"d-date\">").Append(E(day.DateText)).Append("</span></th>");
        sb.Append("</tr></thead><tbody>");
        for (var r = 0; r < d.Periods.Count; r++)
        {
            var row = d.Periods[r];
            sb.Append("<tr><th class=\"tt-period\"><span class=\"p-name\">").Append(E(row.Name)).Append("</span>");
            if (row.TimeText.Length > 0) sb.Append("<span class=\"p-time\">").Append(E(row.TimeText)).Append("</span>");
            if (row.TimeChanged) sb.Append("<span class=\"p-temp\">今日 ").Append(E(row.TodayTimeText)).Append("</span>");
            sb.Append("</th>");
            foreach (var day in d.Days)
            {
                var cell = r < day.Cells.Count ? day.Cells[r] : new SiteCell();
                var cls = new List<string>();
                if (day.IsToday) cls.Add("is-today");
                if (day.IsToday && row.TodayCancelled) cls.Add("row-off");
                sb.Append("<td class=\"").Append(string.Join(" ", cls)).Append("\">").Append(RenderCell(cell)).Append("</td>");
            }
            sb.Append("</tr>");
        }
        sb.Append("</tbody></table></div>");
        sb.Append("<div class=\"tt-legend\"><span><i class=\"lg-today\"></i>今天</span><span><i class=\"lg-replaced\"></i>调课</span><span><i class=\"lg-cancel\"></i>取消 / 今日不上</span><span><i class=\"lg-alt\"></i>另一周课程</span></div>");
        sb.Append("</div></section>\n");
        return sb.ToString();
    }

    private static string RenderCell(SiteCell c)
    {
        var sb = new StringBuilder();
        if (c.NoteKind.Length > 0)
        {
            if (c.Course.Length > 0) sb.Append("<span class=\"cell-course\">").Append(E(c.Course)).Append("</span>");
            sb.Append("<span class=\"cell-note ").Append(E(c.NoteKind)).Append("\">").Append(E(c.Note)).Append("</span>");
            if (c.Original.Length > 0) sb.Append("<span class=\"cell-orig\">").Append(E(c.Original)).Append("</span>");
            return sb.ToString();
        }
        if (c.Course.Length > 0)
        {
            sb.Append("<span class=\"cell-course\">").Append(E(c.Course));
            if (c.Label.Length > 0) sb.Append("<small class=\"cell-tag\">").Append(E(c.Label)).Append("</small>");
            sb.Append("</span>");
        }
        else if (c.Label.Length > 0)
        {
            sb.Append("<span class=\"cell-alt\">").Append(E(c.Label)).Append("：无课</span>");
        }
        if (c.Alt.Length > 0) sb.Append("<span class=\"cell-alt\">").Append(E(c.AltLabel)).Append("：").Append(E(c.Alt)).Append("</span>");
        return sb.ToString();
    }

    // =========================================================================
    // 今日作业 / 昨日作业（只做展示）
    // =========================================================================

    private static string RenderHomework(ClassSiteData d)
    {
        var sb = new StringBuilder();
        sb.Append("<section class=\"wrap sec\" id=\"sec-homework\"><div class=\"sec-head\"><div><h2>📝 今日作业 · 昨日作业</h2><p>由老师在主端「设置 → 班级小站 → 作业录入」填写，这里只做展示，不收集提交。</p></div></div>");
        sb.Append("<div class=\"grid g-2\">");
        sb.Append(RenderHomeworkCard(d.Homework.Today, true));
        sb.Append(RenderHomeworkCard(d.Homework.Yesterday, false));
        sb.Append("</div></section>\n");
        return sb.ToString();
    }

    private static string RenderHomeworkCard(SiteHomeworkDay day, bool today)
    {
        var sb = new StringBuilder();
        sb.Append("<div class=\"card hw-card\"><div class=\"hw-head\"><span class=\"hw-label").Append(today ? "" : " yesterday").Append("\">").Append(E(day.Label)).Append("</span><span class=\"hw-date\">").Append(E(day.DateText)).Append("</span></div>");
        if (day.Entries.Count == 0)
        {
            sb.Append("<div class=\"empty\">").Append(E(day.EmptyText)).Append("</div>");
        }
        else
        {
            foreach (var e in day.Entries)
            {
                sb.Append("<div class=\"hw-item\"><span class=\"hw-subject\">").Append(E(e.Subject)).Append("</span><div class=\"hw-content\">").Append(E(e.Content).Replace("\n", "<br>")).Append("</div></div>");
            }
        }
        sb.Append("</div>");
        return sb.ToString();
    }

    // =========================================================================
    // 换课计划
    // =========================================================================

    private static string RenderOverrides(ClassSiteData d)
    {
        var sb = new StringBuilder();
        sb.Append("<section class=\"wrap sec\" id=\"sec-override\"><div class=\"sec-head\"><div><h2>🔁 换课计划</h2><p>今天与近期的临时调课、取消、临时时间表和备注（来自主端课表的临时调整）。</p></div></div><div class=\"card\">");
        if (d.Overrides.Count == 0)
        {
            sb.Append("<div class=\"empty\">").Append(E(d.OverrideEmptyText)).Append("</div>");
        }
        else
        {
            foreach (var g in d.Overrides)
            {
                sb.Append("<div class=\"ov-day\"><div class=\"ov-date\">");
                if (g.IsToday) sb.Append("<span class=\"chip gold\">今天</span>");
                sb.Append("<span>").Append(E(g.DateText)).Append("</span>");
                if (g.Weekday.Length > 0) sb.Append("<small>").Append(E(g.Weekday)).Append("</small>");
                sb.Append("</div>");
                foreach (var it in g.Items)
                {
                    sb.Append("<div class=\"ov-item\"><span class=\"ov-badge ").Append(E(it.Kind)).Append("\">").Append(E(it.Badge)).Append("</span><div class=\"ov-main\">");
                    if (it.PeriodText.Length > 0) sb.Append("<span class=\"ov-period\">").Append(E(it.PeriodText)).Append("</span>");
                    sb.Append("<b>").Append(E(it.Text)).Append("</b>");
                    if (it.Detail.Length > 0) sb.Append("<span class=\"ov-detail\">").Append(E(it.Detail)).Append("</span>");
                    sb.Append("</div></div>");
                }
                sb.Append("</div>");
            }
        }
        sb.Append("</div></section>\n");
        return sb.ToString();
    }

    // =========================================================================
    // 值日与轮值
    // =========================================================================

    private static string RenderDuty(ClassSiteData d)
    {
        var sb = new StringBuilder();
        var duty = d.Duty;
        sb.Append("<section class=\"wrap sec\" id=\"sec-duty\"><div class=\"sec-head\"><div><h2>🧹 值日与轮值</h2><p>今天的值日岗位与近期轮换安排。每一位为班级付出的同学都值得感谢。</p></div></div>");
        if (!duty.Available)
        {
            sb.Append("<div class=\"card\"><div class=\"empty\">值日安排尚未配置。老师可以在主端「值日与轮值」里设置，保存后这里会自动更新。</div></div></section>\n");
            return sb.ToString();
        }
        sb.Append("<div class=\"grid g-2\"><div class=\"card\"><div class=\"duty-title\"><span class=\"chip gold\">").Append(E(duty.ModeText)).Append("</span><span class=\"duty-group\">")
          .Append(E(duty.Paused ? "轮值暂停" : (duty.GroupName.Length > 0 ? duty.GroupName : "未安排"))).Append("</span>");
        if (duty.Paused && duty.PausedText.Length > 0) sb.Append("<span class=\"chip pink\">").Append(E(duty.PausedText)).Append("</span>");
        sb.Append("</div>");
        if (duty.TodayTasks.Count == 0)
        {
            sb.Append("<div class=\"empty\">今天没有需要展示的值日岗位。</div>");
        }
        else
        {
            sb.Append("<div class=\"duty-tasks\" style=\"margin-top:14px\">");
            foreach (var t in duty.TodayTasks)
            {
                sb.Append("<div class=\"duty-task\"><div class=\"task-name\">").Append(E(t.TaskName));
                if (t.Category.Length > 0) sb.Append("<small>").Append(E(t.Category)).Append("</small>");
                sb.Append("</div><div class=\"task-members\">");
                if (t.Members.Count == 0)
                {
                    sb.Append("<span class=\"dim\">未安排</span>");
                }
                else
                {
                    foreach (var m in t.Members)
                        sb.Append("<a class=\"chip-link\" href=\"").Append(HrefStudent(m.Key)).Append("\">").Append(E(m.Name)).Append("</a>");
                }
                sb.Append("</div></div>");
            }
            sb.Append("</div>");
        }
        sb.Append("</div>");
        sb.Append("<div class=\"card\"><h3 style=\"font-size:16.5px;font-weight:800;letter-spacing:.5px\">🔭 轮换预告</h3>");
        if (duty.Preview.Count == 0)
        {
            sb.Append("<div class=\"empty\" style=\"margin-top:10px\">暂无轮换预告</div>");
        }
        else
        {
            sb.Append("<div class=\"preview-list\">");
            foreach (var p in duty.Preview)
            {
                sb.Append("<div class=\"preview-item").Append(p.Label is "今天" or "本周" ? " is-now" : "").Append("\"><span class=\"pv-label\">").Append(E(p.Label)).Append("</span><span class=\"pv-group\">")
                  .Append(E(p.Paused ? "暂停" : (p.GroupName.Length > 0 ? p.GroupName : "未安排"))).Append("</span>");
                if (p.Note.Length > 0) sb.Append("<span class=\"dim\">· ").Append(E(p.Note)).Append("</span>");
                sb.Append("</div>");
            }
            sb.Append("</div>");
        }
        sb.Append("</div></div></section>\n");
        return sb.ToString();
    }

    // =========================================================================
    // 全班同学与老师
    // =========================================================================

    private static string RenderPeople(ClassSiteData d)
    {
        var sb = new StringBuilder();
        sb.Append("<section class=\"wrap sec\" id=\"sec-people\"><div class=\"sec-head\"><div><h2>👥 全班同学与老师</h2><p>点一下任意一位同学或老师的名字，进入 TA 的个人主页：生日、值日、徽章、座位，还可以给 TA 传旨。</p></div><span class=\"sec-more\">学生 ")
          .Append(d.Students.Count).Append(" 人 · 老师 ").Append(d.Teachers.Count).Append(" 位</span></div>");

        sb.Append("<div class=\"subhead\">🧑‍🎓 同学们 <small>").Append(d.Students.Count).Append(" 人</small></div>");
        if (d.Students.Count == 0)
        {
            sb.Append("<div class=\"card\"><div class=\"people-empty\">还没有花名册。请老师先在主端导入或创建花名册，再重新生成班级小站。</div></div>");
        }
        else
        {
            sb.Append("<div class=\"people-grid\">");
            foreach (var s in d.Students)
            {
                sb.Append("<a class=\"person-card\" href=\"").Append(HrefStudent(s.Key)).Append("\" title=\"查看 ").Append(E(s.Name)).Append(" 的主页\">");
                if (s.HasBirthday && s.DaysToBirthday == 0) sb.Append("<span class=\"p-bday\" title=\"今天生日\">🎂</span>");
                sb.Append(Avatar(s.Name, s.Initial, "av-lg"));
                sb.Append("<span class=\"p-name\">").Append(E(s.Name)).Append("</span>");
                sb.Append("<span class=\"p-sub\">").Append(E(s.StudentId.Length > 0 ? "学号 " + s.StudentId : "同学")).Append("</span>");
                var tags = new List<string>();
                foreach (var r in s.Roles.Take(2)) tags.Add("<span class=\"chip mint\">" + E(r) + "</span>");
                if (s.GrowthLevel > 0) tags.Add("<span class=\"chip gold\">Lv." + s.GrowthLevel + " " + E(s.GrowthLevelTitle) + "</span>");
                if (s.DutyToday.Count > 0) tags.Add("<span class=\"chip pink\">今日值日</span>");
                if (tags.Count > 0) sb.Append("<span class=\"p-tags\">").Append(string.Join("", tags)).Append("</span>");
                sb.Append("</a>");
            }
            sb.Append("</div>");
        }

        sb.Append("<div class=\"subhead\">👩‍🏫 老师们 <small>").Append(d.Teachers.Count).Append(" 位</small></div>");
        if (d.Teachers.Count == 0)
        {
            sb.Append("<div class=\"card\"><div class=\"people-empty\">还没有录入老师信息。老师可以在主端「生日与纪念日」里添加。</div></div>");
        }
        else
        {
            sb.Append("<div class=\"people-grid\">");
            foreach (var t in d.Teachers)
            {
                sb.Append("<a class=\"person-card teacher-card\" href=\"").Append(HrefTeacher(t.Id)).Append("\" title=\"查看 ").Append(E(t.Name)).Append(" 老师的主页\">");
                sb.Append(Avatar(t.Name, t.Initial, "av-md"));
                sb.Append("<span class=\"t-info\"><span class=\"p-name\">").Append(E(t.Name));
                if (t.HasBirthday && t.DaysToBirthday == 0) sb.Append(" 🎂");
                sb.Append("</span><span class=\"p-sub\">").Append(E(JoinNonEmpty(" · ", t.Subject, t.Role) is { Length: > 0 } sub ? sub : "老师")).Append("</span>");
                var bio = t.Bio.Length > 34 ? t.Bio[..34] + "…" : t.Bio;
                if (bio.Length > 0) sb.Append("<span class=\"p-tags\"><span class=\"chip\">").Append(E(bio)).Append("</span></span>");
                sb.Append("</span></a>");
            }
            sb.Append("</div>");
        }
        sb.Append("</section>\n");
        return sb.ToString();
    }

    // =========================================================================
    // 生日墙
    // =========================================================================

    private static string RenderBirthdays(ClassSiteData d)
    {
        if (d.BirthdayWall.Count == 0) return "";
        var sb = new StringBuilder();
        sb.Append("<section class=\"wrap sec\" id=\"sec-birthday\"><div class=\"sec-head\"><div><h2>🎂 班级生日墙</h2><p>全班同学与老师的生日都在这儿（只显示月日，不显示出生年份）。今天生日的小寿星，记得送上一句祝福。</p></div></div>");
        if (d.TodayBirthdays.Count > 0)
        {
            sb.Append("<div class=\"bday-banner\"><span class=\"bb-title\">🎉 今天是 TA 的生日</span><span class=\"bb-names\">");
            foreach (var b in d.TodayBirthdays)
                sb.Append("<a class=\"chip-link\" href=\"").Append(PersonHref(b)).Append("\">").Append(E(b.Name)).Append(" · ").Append(E(b.Role)).Append("</a>");
            sb.Append("</span><span class=\"dim\" style=\"font-size:13px\">一起祝 TA 生日快乐吧！点名字进入 TA 的主页送祝福。</span></div>");
        }
        sb.Append("<div class=\"card\"><div class=\"bday-wall\">");
        foreach (var b in d.BirthdayWall)
        {
            var href = PersonHref(b);
            var tag = href.Length > 0 ? "a" : "div";
            sb.Append('<').Append(tag).Append(" class=\"bday-item").Append(b.IsToday ? " is-today" : "").Append('"');
            if (href.Length > 0) sb.Append(" href=\"").Append(href).Append('"');
            sb.Append("><span class=\"bd-info\"><span class=\"bd-name\">").Append(E(b.Name))
              .Append("<span class=\"chip ").Append(b.Role == "老师" ? "mint" : "").Append("\" style=\"padding:0 7px;font-size:10.5px\">").Append(E(b.Role)).Append("</span></span><span class=\"bd-meta\">");
            if (b.Detail.Length > 0) sb.Append(E(b.Detail)).Append(" · ");
            sb.Append(E(b.DateText)).Append("</span></span><span class=\"bd-days\">").Append(E(b.DaysText));
            if (b.IsToday) sb.Append("<small>生日快乐 🎉</small>");
            sb.Append("</span></").Append(tag).Append('>');
        }
        sb.Append("</div></div></section>\n");
        return sb.ToString();
    }

    // =========================================================================
    // 更多看板：纪念日 / 倒计时 / 荣誉墙
    // =========================================================================

    private static string RenderExtras(ClassSiteData d)
    {
        if (d.Anniversaries.Count == 0 && d.Countdowns.Count == 0 && d.BadgeWall.Count == 0) return "";
        var sb = new StringBuilder();
        sb.Append("<section class=\"wrap sec\" id=\"sec-extras\"><div class=\"sec-head\"><div><h2>✨ 更多班级看板</h2><p>纪念日、重要日子倒计时与学期荣誉墙。</p></div></div>");
        var hasAnn = d.Anniversaries.Count > 0;
        var hasCnt = d.Countdowns.Count > 0;
        if (hasAnn || hasCnt)
        {
            sb.Append(hasAnn && hasCnt ? "<div class=\"grid g-2\">" : "");
            if (hasAnn)
            {
                sb.Append("<div class=\"card\"><h3 style=\"font-size:16.5px;font-weight:800;margin-bottom:10px\">📌 纪念日与特别的日子</h3><div class=\"col-list\">");
                foreach (var a in d.Anniversaries)
                {
                    sb.Append("<div class=\"col-item\"><span class=\"ci-icon\" aria-hidden=\"true\">").Append(E(a.Icon)).Append("</span><span class=\"ci-main\"><span class=\"ci-title\">").Append(E(a.Name)).Append("</span>");
                    if (a.Note.Length > 0) sb.Append("<span class=\"ci-sub\">").Append(E(a.Note)).Append("</span>");
                    sb.Append("</span><span class=\"ci-right\"><span class=\"ci-days\">").Append(E(a.IsToday ? "就是今天" : a.DaysText)).Append("</span><span class=\"ci-date\">").Append(E(a.DateText)).Append("</span></span></div>");
                }
                sb.Append("</div></div>");
            }
            if (hasCnt)
            {
                sb.Append("<div class=\"card\"><h3 style=\"font-size:16.5px;font-weight:800;margin-bottom:10px\">⏳ 重要日子倒计时</h3><div class=\"col-list\">");
                foreach (var c in d.Countdowns)
                {
                    sb.Append("<div class=\"col-item\"><span class=\"ci-icon\" aria-hidden=\"true\">⏳</span><span class=\"ci-main\"><span class=\"ci-title\">").Append(E(c.Name)).Append("</span></span><span class=\"ci-right\"><span class=\"ci-days\">").Append(E(c.DaysText)).Append("</span><span class=\"ci-date\">").Append(E(c.DateText)).Append("</span></span></div>");
                }
                sb.Append("</div></div>");
            }
            sb.Append(hasAnn && hasCnt ? "</div>" : "");
        }
        if (d.BadgeWall.Count > 0)
        {
            sb.Append("<div class=\"subhead\" style=\"margin-top:20px\">🏅 学期荣誉墙 <small>正面鼓励 · 不排名</small></div><div class=\"card\"><div class=\"badge-wall\">");
            foreach (var b in d.BadgeWall)
            {
                sb.Append("<div class=\"badge-card\"><div class=\"bc-head\"><span class=\"bc-icon\" aria-hidden=\"true\">").Append(E(b.Icon.Length > 0 ? b.Icon : "🏅")).Append("</span><span>").Append(E(b.Title)).Append("</span>");
                if (b.Category.Length > 0) sb.Append("<span class=\"bc-cat\">").Append(E(b.Category)).Append("</span>");
                sb.Append("</div>");
                if (b.Description.Length > 0) sb.Append("<div class=\"bc-desc\">").Append(E(b.Description)).Append("</div>");
                sb.Append("<div class=\"bc-holders\">");
                foreach (var h in b.Holders)
                    sb.Append("<a class=\"chip-link\" href=\"").Append(HrefStudent(h.Key)).Append("\">").Append(E(h.Name)).Append("</a>");
                sb.Append("</div></div>");
            }
            sb.Append("</div></div>");
        }
        sb.Append("</section>\n");
        return sb.ToString();
    }

    private static string RenderFooter(ClassSiteData d)
    {
        var ver = d.Version.Length > 0 ? " v" + E(d.Version) : "";
        var sb = new StringBuilder();
        sb.Append("<footer class=\"footer wrap\"><p><b>离线班级小站</b> · 由 ClassPilot").Append(ver).Append(" 在本机生成于 ").Append(E(d.GeneratedAt)).Append(" · 数据仅来自本机班级数据，页面不加载任何外部字体、脚本或图片。</p>");
        sb.Append("<p class=\"dim\">首页点人名可进入个人主页；传旨需要在线版并先登录手机遥控，发送人以登录身份为准，提交后需老师审核通过才会送达。离线文件可随时重新生成，数据变化后也会自动刷新。</p></footer>\n");
        return sb.ToString();
    }

    // =========================================================================
    // 传旨弹窗（静态骨架；收件人列表 / 模板 / 在线判定由 JS 填充）
    // =========================================================================

    private static string RenderDecreeModal()
    {
        return "<div class=\"modal-mask\" id=\"decreeModal\" hidden>\n" +
               "<div class=\"modal\" role=\"dialog\" aria-modal=\"true\" aria-labelledby=\"decreeTitle\">\n" +
               "<div class=\"modal-head\"><h3 id=\"decreeTitle\">✉️ 传旨</h3><button class=\"icon-btn\" id=\"decreeClose\" type=\"button\" aria-label=\"关闭\">✕</button></div>\n" +
               "<p class=\"modal-sub\">登录手机遥控后，可以给一位或多位同学/老师写一句话。发送人以当前登录身份为准；提交后进入主端「待审核」，老师点「通过并全屏传旨」后才会送达。</p>\n" +
               "<div class=\"mode-note\" id=\"decreeOfflineNote\" hidden></div>\n" +
               "<div class=\"field\"><label for=\"decreeSender\">发送人（当前登录身份） <span class=\"req\">*</span></label><input type=\"text\" id=\"decreeSender\" maxlength=\"20\" placeholder=\"未登录（请先在手机遥控页登录）\" readonly autocomplete=\"off\"><div class=\"hint\" id=\"senderHint\"></div></div>\n" +
               "<div class=\"field\"><label for=\"recipientSearch\">收件人 <span class=\"req\">*</span> <span class=\"hint\" id=\"recipientCount\" style=\"margin:0 0 0 4px;font-weight:500;font-size:12px\"></span></label>\n" +
               "<div class=\"pick-tools\"><input type=\"text\" id=\"recipientSearch\" placeholder=\"搜索同学或老师…\" aria-label=\"搜索收件人\"><button type=\"button\" class=\"mini-btn\" id=\"pickAll\">全选</button><button type=\"button\" class=\"mini-btn\" id=\"pickClear\">清空</button></div>\n" +
               "<div class=\"pick-grid\" id=\"recipientGrid\"></div>\n<div class=\"picked-summary\" id=\"pickedSummary\"></div></div>\n" +
               "<div class=\"field\"><label for=\"decreeText\">传旨内容 <span class=\"req\">*</span></label>\n<div class=\"template-row\" id=\"templateRow\"></div>\n" +
               "<textarea id=\"decreeText\" maxlength=\"500\" rows=\"4\" placeholder=\"写下你想说的话…（最多 500 字）\"></textarea>\n<div class=\"hint\" style=\"text-align:right\"><span id=\"textCount\">0</span>/500</div></div>\n" +
               "<div class=\"modal-foot\"><span class=\"hint\" id=\"decreeHint\"></span><button type=\"button\" class=\"btn\" id=\"decreeCancel\">取消</button><button type=\"button\" class=\"btn btn-primary\" id=\"decreeSubmit\">提交传旨（待老师审核）</button></div>\n" +
               "</div>\n</div>\n<div class=\"toast\" id=\"toast\" hidden role=\"status\" aria-live=\"polite\"></div>\n";
    }

    // =========================================================================
    // 小工具
    // =========================================================================

    private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

    private static string HrefStudent(string? key) => "#/student/" + Uri.EscapeDataString(key ?? "");

    private static string HrefTeacher(string? id) => "#/teacher/" + Uri.EscapeDataString(id ?? "");

    private static string PersonHref(SiteBirthdayItem b) => b.TargetKind switch
    {
        "student" => HrefStudent(b.TargetKey),
        "teacher" => HrefTeacher(b.TargetKey),
        _ => ""
    };

    private static string Avatar(string? name, string? initial, string size)
    {
        var hash = 0;
        foreach (var ch in name ?? "") hash = (hash * 31 + ch) % 9973;
        var pair = AvatarPairs[hash % AvatarPairs.Length];
        return "<span class=\"avatar " + size + "\" style=\"background:linear-gradient(135deg," + pair[0] + "," + pair[1] + ")\" aria-hidden=\"true\">" + E(initial ?? "") + "</span>";
    }

    private static string JoinNonEmpty(string sep, params string?[] parts)
        => string.Join(sep, parts.Where(p => !string.IsNullOrWhiteSpace(p)));
}
