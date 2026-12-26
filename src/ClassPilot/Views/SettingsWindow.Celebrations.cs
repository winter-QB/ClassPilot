using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Community;
using ClassPilot.Core.Infrastructure;

namespace ClassPilot.Views;

/// <summary>
/// v1.16 设置窗口“生日与纪念日”分区（独立 partial 文件，避免与其它分区编辑冲突）：
/// 午间生日庆祝开关/提示音/预览、班级老师名单 CRUD、班级纪念日 CRUD、学期奖状与徽章入口/快速导出。
/// </summary>
public partial class SettingsWindow
{
    private FrameworkElement BuildCelebrationsSection()
    {
        var s = Settings.Current;
        var community = AppServices.Current.Community;
        var lunchText = $"{LunchTime.NormalizeOne(s.LunchStartTime, LunchTime.DefaultStart)} – {LunchTime.NormalizeOne(s.LunchEndTime, LunchTime.DefaultEnd)}";

        // ---------------- 午间生日庆祝 ----------------
        var celebrationCard = Card(
            Row("开启午间生日庆祝",
                "当天有学生或老师过生日时，在午间时段内随机时刻全屏庆祝一次（一天一次，展示 15–30 秒；点击任意位置、按 Esc 或到点自动关闭）。只庆祝当天有生日的学生和老师，不做宠物送祝福。",
                Toggle(s.BirthdayCelebrationEnabled, v => Settings.Update(x => x.BirthdayCelebrationEnabled = v))),
            Divider(),
            Row("轻柔提示音",
                "庆祝出现时播放约 1 秒的低音量双音提示（程序内合成），不朗读、不放大系统音量；可随时关闭。",
                Toggle(s.BirthdayCelebrationSoundEnabled, v => Settings.Update(x => x.BirthdayCelebrationSoundEnabled = v))),
            Divider(),
            Row($"午间时段：{lunchText}",
                "生日庆祝与大屏模式共用这个午间时段（默认 12:05 – 12:50，在「课堂时段设置」里修改）。庆祝随机时刻不早于午间开始后 40%，若当天启动时已过随机点但午间尚未结束则立即庆祝；午间已结束不补。",
                ActionButton("打开课堂时段设置", () => AppServices.Current.ShowPeriodSettings())),
            Divider(),
            Row("预览庆祝效果",
                "立即用今天的寿星预览（今天没有寿星时使用示例名字）；不影响当天正式庆祝的“一天一次”计划。",
                ActionButton("预览", () => AppServices.Current.PreviewBirthdayCelebration())));

        // ---------------- 班级老师 ----------------
        var teacherPanel = new StackPanel();
        var teachers = community.Teachers;
        if (teachers.Count == 0)
        {
            teacherPanel.Children.Add(HintTextBlock("还没有添加老师。点下方“＋ 添加老师”，填写姓名、任教学科、职务/身份、生日和简介即可；老师生日当天会和过生日的同学一起被庆祝。"));
        }
        else
        {
            foreach (var teacher in teachers) teacherPanel.Children.Add(BuildTeacherRow(teacher));
        }
        var addTeacherButton = new Button
        {
            Content = "＋ 添加老师",
            Style = StyleRes("SettingGhostButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 0)
        };
        addTeacherButton.Click += (_, _) => Guard("添加老师", AddTeacher);
        // v1.16 审计 M2：老师名单也支持从表格导入（.xlsx/.xlsm/.csv/.tsv/.txt，先预览确认再合并）
        var importTeacherButton = new Button
        {
            Content = "从表格导入老师…",
            Style = StyleRes("SettingPrimaryButton"),
            Foreground = Brushes.White,
            Background = new SolidColorBrush(Color.FromRgb(0x31, 0x7F, 0xFF)),
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(10, 8, 0, 0),
            ToolTip = "从 .xlsx / .xlsm / .csv / .tsv / .txt 识别老师名单（姓名、学科、职务/身份、生日、简介），先预览确认再合并到现有老师名单"
        };
        importTeacherButton.Click += (_, _) => Guard("从表格导入老师", ImportTeachersFromTable);
        var teacherButtons = new StackPanel { Orientation = Orientation.Horizontal };
        teacherButtons.Children.Add(addTeacherButton);
        teacherButtons.Children.Add(importTeacherButton);
        teacherPanel.Children.Add(teacherButtons);

        var teacherCard = Card(FullRow("班级老师（可过生日）",
            "姓名必填；生日可写 1985-03-05（带年份）或 03-05（不带年份，每年提醒）。老师的任教学科、职务/身份与简介会显示在生日庆祝和班级小站里。除了逐个添加，也可以点“从表格导入老师…”批量识别：表头支持 姓名/老师/教师、学科/科目/任教、职务/身份/角色/职称、生日/出生日期、简介/备注；同名老师按姓名合并（只更新非空字段），先预览后确认。",
            teacherPanel));

        // ---------------- 班级纪念日 ----------------
        var anniversaryPanel = new StackPanel();
        var anniversaries = community.Anniversaries;
        if (anniversaries.Count == 0)
        {
            anniversaryPanel.Children.Add(HintTextBlock("还没有班级纪念日。点下方“＋ 添加纪念日”，例如：建班纪念日 09-01（每年重复）、校运会 2026-10-16（仅一次）。"));
        }
        else
        {
            foreach (var anniversary in anniversaries) anniversaryPanel.Children.Add(BuildAnniversaryRow(anniversary));
        }
        var addAnniversaryButton = new Button
        {
            Content = "＋ 添加纪念日",
            Style = StyleRes("SettingGhostButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 8, 0, 0)
        };
        addAnniversaryButton.Click += (_, _) => Guard("添加纪念日", AddAnniversary);
        anniversaryPanel.Children.Add(addAnniversaryButton);

        var anniversaryCard = Card(FullRow("班级纪念日",
            "每年重复：日期填“月-日”（如 09-01、06-01）；仅一次：取消勾选“每年重复”并填写带年份的日期（如 2026-10-16）。最近的一个纪念日会在课表信息区显示“距 XX 纪念日还有 N 天”，班级小站也会展示。备注与图标（emoji）可选。",
            anniversaryPanel));

        // ---------------- 学期奖状与徽章 ----------------
        var awardsCard = Card(
            Row("学期奖状与徽章",
                "基于当前激活花名册、值日打卡、抽签历史与课堂积分，为每位学生生成正面鼓励型徽章（值日/课堂参与/积分/成长等级/综合），不公开排名。可查看每人徽章，并导出可打印的自包含 HTML 奖状（红金风格、不依赖网络）。",
                ActionButton("打开奖状与徽章", () => AppServices.Current.ShowSemesterAwardWindow(), primary: true)),
            Divider(),
            Row("快速导出全部奖状",
                "把当前激活花名册全部学生的奖状导出为一个可打印的 HTML 文件（每页一张），默认保存到 ClassPilot 数据目录的 awards 文件夹。",
                ButtonRow(
                    ActionButton("导出全部奖状 HTML", QuickExportAllAwards),
                    ActionButton("打开导出文件夹", OpenAwardsFolder))));

        return SectionFrame("生日与纪念日",
            "学生生日在花名册里填写（支持导入表格自动识别）；老师生日与班级纪念日在这里管理。生日当天课表信息区会显示“今天有 N 人过生日”，午间随机时刻全班一起庆祝。",
            celebrationCard, teacherCard, anniversaryCard, awardsCard);
    }

    private TextBlock HintTextBlock(string text) => new()
    {
        Text = text,
        FontFamily = FontRegular,
        FontSize = 12.5,
        Foreground = TextTertiary,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 4, 0, 8)
    };

    private Border RowShell(UIElement child) => new()
    {
        Background = new SolidColorBrush(Color.FromRgb(0xF8, 0xFA, 0xFD)),
        BorderBrush = new SolidColorBrush(Color.FromRgb(0xE6, 0xEC, 0xF5)),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(10, 8, 10, 8),
        Margin = new Thickness(0, 5, 0, 5),
        Child = child
    };

    private TextBox CompactBox(string text, double width, string tip, bool multiline = false)
    {
        var box = new TextBox
        {
            Text = text ?? "",
            Style = StyleRes("Input.TextBox"),
            Width = width,
            FontSize = 12.5,
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = tip,
            VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center
        };
        if (!multiline) box.Padding = new Thickness(8, 5, 8, 5);
        return box;
    }

    private static TextBlock FieldLabel(string text, double width) => new()
    {
        Text = text,
        FontSize = 11,
        Width = width,
        Margin = new Thickness(0, 0, 6, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80))
    };

    private Button SmallPrimary(string text, Action onClick)
    {
        var button = new Button
        {
            Content = text,
            Style = StyleRes("SettingPrimaryButton"),
            FontSize = 12,
            Padding = new Thickness(12, 5, 12, 5),
            Margin = new Thickness(0, 0, 8, 0)
        };
        button.Click += (_, _) => Guard(text, onClick);
        return button;
    }

    private Button SmallGhost(string text, Action onClick)
    {
        var button = new Button
        {
            Content = text,
            Style = StyleRes("SettingGhostButton"),
            FontSize = 12,
            Padding = new Thickness(12, 5, 12, 5),
            Margin = new Thickness(0, 0, 8, 0)
        };
        button.Click += (_, _) => Guard(text, onClick);
        return button;
    }

    // =========================================================================
    // 老师行
    // =========================================================================

    private FrameworkElement BuildTeacherRow(Teacher teacher)
    {
        var panel = new StackPanel();
        var line1 = new StackPanel { Orientation = Orientation.Horizontal };
        var nameBox = CompactBox(teacher.Name, 104, "姓名（必填）");
        var subjectBox = CompactBox(teacher.Subject, 100, "任教学科，如 语文、数学");
        var roleBox = CompactBox(teacher.Role, 112, "职务/身份，如 班主任、年级组长");
        var birthdayBox = CompactBox(teacher.Birthday, 118, "生日：1985-03-05（带年份）或 03-05（不带年份）");
        var bioBox = CompactBox(teacher.Bio, 520, "简介（可选）");
        var saveButton = SmallPrimary("保存", () =>
        {
            var birthdayRaw = (birthdayBox.Text ?? "").Trim();
            string normalized;
            if (birthdayRaw.Length > 0 && !BirthdayParser.TryNormalize(birthdayRaw, out normalized))
            {
                MessageBox.Show(this, "生日格式无法识别。请填写 1985-03-05（带年份）或 03-05（不带年份）。", "保存老师", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            AppServices.Current.Community.AddOrUpdateTeacher(new Teacher
            {
                Id = teacher.Id,
                Name = nameBox.Text,
                Subject = subjectBox.Text,
                Role = roleBox.Text,
                Birthday = birthdayRaw,
                Bio = bioBox.Text
            });
            RebuildSection("celebrations");
        });
        var deleteButton = SmallGhost("删除", () =>
        {
            var confirm = MessageBox.Show(this, $"确定从班级老师名单中删除“{teacher.Name}”吗？", "删除老师",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes) return;
            AppServices.Current.Community.RemoveTeacher(teacher.Id);
            RebuildSection("celebrations");
        });
        line1.Children.Add(nameBox);
        line1.Children.Add(subjectBox);
        line1.Children.Add(roleBox);
        line1.Children.Add(birthdayBox);
        line1.Children.Add(saveButton);
        line1.Children.Add(deleteButton);
        panel.Children.Add(line1);

        var line2 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        bioBox.HorizontalAlignment = HorizontalAlignment.Stretch;
        line2.Children.Add(FieldLabel("简介", 30));
        line2.Children.Add(bioBox);
        panel.Children.Add(line2);

        return RowShell(panel);
    }

    private void AddTeacher()
    {
        AppServices.Current.Community.AddOrUpdateTeacher(new Teacher { Name = "新老师", Role = "老师" });
        RebuildSection("celebrations");
    }

    /// <summary>从表格导入老师：打开预览确认对话框；确认后社区数据已保存并广播 Changed，这里重建分区刷新列表；取消不改数据也不重建。</summary>
    private void ImportTeachersFromTable()
    {
        var community = AppServices.Current.Community;
        var dialog = new TeacherImportWindow(community) { Owner = this };
        var ok = dialog.ShowDialog();
        if (ok == true)
        {
            RebuildSection("celebrations");
        }
    }

    // =========================================================================
    // 纪念日行
    // =========================================================================

    private FrameworkElement BuildAnniversaryRow(Anniversary a)
    {
        var panel = new StackPanel();
        var line1 = new StackPanel { Orientation = Orientation.Horizontal };
        var iconBox = CompactBox(a.Icon, 46, "图标 emoji（可选），如 🎉、🏫");
        iconBox.TextAlignment = TextAlignment.Center;
        iconBox.FontSize = 15;
        var nameBox = CompactBox(a.Name, 170, "纪念日名称（必填）");
        var dateBox = CompactBox(a.Date, 116, "每年重复：09-01；仅一次：2026-10-16");
        var recurringCheck = new CheckBox
        {
            Content = "每年重复",
            IsChecked = a.Recurring,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
            FontFamily = FontRegular,
            FontSize = 12.5,
            Foreground = TextPrimary
        };
        var saveButton = SmallPrimary("保存", () =>
        {
            var name = (nameBox.Text ?? "").Trim();
            if (name.Length == 0)
            {
                MessageBox.Show(this, "请填写纪念日名称。", "保存纪念日", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!BirthdayParser.TryParse(dateBox.Text, out var parsed))
            {
                MessageBox.Show(this, "日期格式无法识别。请填写 09-01（月-日）或 2026-10-16（年-月-日）。", "保存纪念日", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var recurring = recurringCheck.IsChecked == true;
            if (!recurring && parsed.Year is null)
            {
                MessageBox.Show(this, "“仅一次”的纪念日请填写带年份的日期，例如 2026-10-16。", "保存纪念日", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try
            {
                AppServices.Current.Community.AddOrUpdateAnniversary(new Anniversary
                {
                    Id = a.Id,
                    Name = name,
                    Date = parsed.ToStored(),
                    Recurring = recurring,
                    Note = a.Note,
                    Icon = (iconBox.Text ?? "").Trim()
                });
            }
            catch (ArgumentException ex)
            {
                MessageBox.Show(this, ex.Message, "保存纪念日", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            RebuildSection("celebrations");
        });
        var deleteButton = SmallGhost("删除", () =>
        {
            var confirm = MessageBox.Show(this, $"确定删除纪念日“{a.Name}”吗？", "删除纪念日",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes) return;
            AppServices.Current.Community.RemoveAnniversary(a.Id);
            RebuildSection("celebrations");
        });
        line1.Children.Add(iconBox);
        line1.Children.Add(nameBox);
        line1.Children.Add(dateBox);
        line1.Children.Add(recurringCheck);
        line1.Children.Add(saveButton);
        line1.Children.Add(deleteButton);
        panel.Children.Add(line1);

        var line2 = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var noteBox = CompactBox(a.Note, 520, "备注（可选）");
        line2.Children.Add(FieldLabel("备注", 30));
        line2.Children.Add(noteBox);
        panel.Children.Add(line2);

        // 备注在第二行：编辑时同步到草稿对象 a.Note，保存时由上方闭包提交（a 是 Anniversaries 返回的副本，仅作草稿）。
        noteBox.TextChanged += (_, _) => a.Note = noteBox.Text ?? "";

        return RowShell(panel);
    }

    private void AddAnniversary()
    {
        var today = DateTime.Now;
        AppServices.Current.Community.AddOrUpdateAnniversary(new Anniversary
        {
            Name = "新纪念日",
            Date = new DateOnly(today.Year, today.Month, today.Day).ToString("yyyy-MM-dd"),
            Recurring = true,
            Icon = "📌"
        });
        RebuildSection("celebrations");
    }

    // =========================================================================
    // 学期奖状
    // =========================================================================

    private void QuickExportAllAwards()
    {
        var roster = AppServices.Current.Rosters.Active;
        if (roster is null)
        {
            MessageBox.Show(this, "还没有花名册，请先导入或新建一份花名册并设为当前。", "导出学期奖状", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Directory.CreateDirectory(SemesterAwardService.DefaultExportDirectory);
        var dlg = new SaveFileDialog
        {
            Title = "导出全部学期奖状（HTML）",
            Filter = "HTML 网页 (*.html)|*.html",
            InitialDirectory = SemesterAwardService.DefaultExportDirectory,
            FileName = $"学期奖状-{roster.Name}-全部-{DateTime.Now:yyyyMMdd}.html",
            OverwritePrompt = true
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var path = AppServices.Current.Awards.ExportAllHtml(roster.Id, dlg.FileName);
            var open = MessageBox.Show(this, $"已导出全部奖状：\n{path}\n\n用浏览器打开即可打印或另存为 PDF。现在打开吗？", "导出成功",
                MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.Yes);
            if (open == MessageBoxResult.Yes) OpenWithShell(path);
        }
        catch (Exception ex)
        {
            Log.Error("快速导出学期奖状失败", ex);
            MessageBox.Show(this, "导出失败：" + ex.Message, "导出学期奖状", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenAwardsFolder()
    {
        try
        {
            Directory.CreateDirectory(SemesterAwardService.DefaultExportDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", SemesterAwardService.DefaultExportDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("打开奖状导出文件夹失败：" + ex.Message);
            MessageBox.Show(this, "打开文件夹失败：" + ex.Message, "学期奖状", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static void OpenWithShell(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { /* 忽略 */ }
    }
}
