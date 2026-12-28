using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClassPilot.Core.Boot;
using ClassPilot.Core.ClassSite;

namespace ClassPilot.Views;

/// <summary>
/// v1.16.0 设置窗口「班级小站」分区（独立 partial 文件，避免改动大型的 SettingsWindow.Sections.cs）。
/// 内容：生成/打开离线网页、输出目录、在线地址（局域网 / 现有中继）、作业录入（按日期增删改，只做展示）。
/// </summary>
public partial class SettingsWindow
{
    /// <summary>作业录入当前编辑的日期（跨分区重建保留；null = 今天）。</summary>
    private DateTime? _classSiteHomeworkDate;

    private FrameworkElement BuildClassSiteSection()
    {
        if (!AppServices.IsInitialized)
            return SectionFrame("班级小站", "服务尚未初始化，无法读取班级小站设置。");

        var app = AppServices.Current;
        var site = app.ClassSite;
        var filePath = site.GetSiteFilePath();
        var fileExists = false;
        long fileSize = 0;
        DateTime? lastWrite = null;
        try
        {
            var fi = new FileInfo(filePath);
            fileExists = fi.Exists;
            if (fileExists) { fileSize = fi.Length; lastWrite = fi.LastWriteTime; }
        }
        catch { /* 仅影响状态文案 */ }
        var generatedText = lastWrite is { } lw ? $"{lw:yyyy-MM-dd HH:mm}（约 {Math.Max(1, fileSize / 1024)} KB）" : "尚未生成";
        var lastGenerated = site.Store.Current.LastGeneratedAt is { } lg ? $"{lg:yyyy-MM-dd HH:mm:ss}" : "—";

        // ---------------------------------------------------------------- 打开与生成
        var openCard = Card(
            Row("离线网页", $"单文件 index.html：样式、脚本和数据全部内联，不加载任何外部字体/图片/脚本，双击即可离线浏览。课表、名单、值日、老师、作业等数据变化后会自动刷新已生成的离线网页；点击“打开离线网页”时也会先重建再打开。当前文件：{(fileExists ? generatedText : "尚未生成")}；上次记录：{lastGenerated}。",
                ButtonRow(
                    ActionButton("重新生成", () =>
                    {
                        var path = site.Regenerate();
                        Info("离线班级小站已重新生成：\n" + path);
                        RebuildSection("classsite");
                    }),
                    ActionButton("打开离线网页", () =>
                    {
                        site.OpenSite();
                        RebuildSection("classsite");
                    }, primary: true))),
            Divider(),
            Row("输出位置", filePath, ActionButton("打开所在文件夹", () => OpenClassSiteFolder(filePath))));

        // ---------------------------------------------------------------- 在线与传旨开关（v1.16 安全加固：默认关闭）
        var onlineSwitch = Toggle(site.Store.Current.OnlineSiteEnabled, v =>
        {
            site.Store.SetOnlineSiteEnabled(v);
            RebuildSection("classsite");
        });
        var decreeSwitch = Toggle(site.Store.Current.SiteDecreeEnabled, v =>
        {
            site.Store.SetSiteDecreeEnabled(v);
            RebuildSection("classsite");
        });
        var securityCard = Card(
            Row("开启在线班级小站", "默认关闭（推荐先保持关闭，只使用离线网页）。开启后：同一局域网（以及已启用的现有中继）可访问 http://<本机局域网IP>:<端口>/site 浏览在线版，页面包含班名、完整课表、全班同学与老师的姓名/学号/生日/积分/座位、值日、作业、徽章等班级公开信息（不含出生年份）。关闭后 /site 返回 403、在线地址显示为空；离线网页的生成与打开完全不受影响。",
                onlineSwitch),
            Divider(),
            Row("允许小站传旨（需登录 + 老师审核）", "默认关闭。开启后：已在「手机遥控」用配对码登录的同学/老师可以在小站提交传旨，发送人一律以服务端登录身份为准（不能自填或冒充）。提交不会直接弹全屏：消息进入「远端消息 → 待审核小站传旨」，老师点「通过并全屏传旨」后才提醒（发件人、收件人一并显示）；点「忽略」不提醒并标记已忽略；通过的传旨长期保留。待审核消息不响铃、不朗读、不下发给远端。限额：同一登录会话每分钟最多 5 条、每天 30 条；待审核满 50 条时暂停接收。需同时开启上面的「开启在线班级小站」。",
                decreeSwitch),
            Divider(),
            FullRow("当前状态", null, new TextBlock
            {
                Text = $"在线班级小站：{(site.Store.Current.OnlineSiteEnabled ? "已开启（/site 可访问）" : "已关闭（/site 返回 403）")} · 小站传旨：{(site.Store.Current.SiteDecreeEnabled ? "已开启（需登录 + 老师审核）" : "已关闭（提交返回 403）")}。两个开关立即生效并保存到 class-site-settings.json。",
                FontFamily = FontRegular, FontSize = 12, Foreground = TextSecondary, TextWrapping = TextWrapping.Wrap
            }));

        // ---------------------------------------------------------------- 输出目录
        var dirBox = new TextBox
        {
            Text = site.OutputDirectory,
            Style = StyleRes("Input.TextBox"),
            Width = 430,
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "离线网页输出目录（完整路径，例如 D:\\ClassPilotSite）"
        };
        var saveDirButton = ActionButton("保存目录", () =>
        {
            var text = (dirBox.Text ?? "").Trim();
            var effective = site.SetOutputDirectory(text);
            Info("输出目录已保存：\n" + effective + (File.Exists(site.GetSiteFilePath()) ? "\n离线网页已在新目录重新生成。" : "\n下次点击“打开离线网页”时会生成到新目录。"));
            RebuildSection("classsite");
        }, primary: true);
        saveDirButton.Margin = new Thickness(10, 0, 8, 0);
        var dirStack = new StackPanel();
        var dirInputRow = new StackPanel { Orientation = Orientation.Horizontal };
        dirInputRow.Children.Add(dirBox);
        dirInputRow.Children.Add(saveDirButton);
        var defaultDirButton = ActionButton("使用默认目录", () => { dirBox.Text = site.Store.DefaultOutputDirectory; });
        var openDirButton = ActionButton("打开当前目录", () => OpenClassSiteFolder(filePath));
        var dirHintRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        dirHintRow.Children.Add(defaultDirButton);
        dirHintRow.Children.Add(openDirButton);
        dirStack.Children.Add(dirInputRow);
        dirStack.Children.Add(dirHintRow);
        var dirCard = Card(FullRow("输出目录",
            $"默认目录：{site.Store.DefaultOutputDirectory}（在 %APPDATA%\\ClassPilot 下，随主数据目录；设置单独保存在 class-site-settings.json）。" +
            "可改到 D 盘等空间充足的位置（直接填写完整路径后点“保存目录”，不存在会自动创建）。输出目录只放 index.html 与上一版备份 index.html.bak，都是小文件。",
            dirStack));

        // ---------------------------------------------------------------- 在线版
        var url = site.GetSiteUrl();
        var urlBox = new TextBox
        {
            Text = url.Length > 0 ? url : "（在线服务未开启）",
            IsReadOnly = true,
            Style = StyleRes("Input.TextBox"),
            Width = 360,
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "在线版地址：需要先在“手机遥控”里开启服务"
        };
        var copyButton = ActionButton("复制地址", () =>
        {
            var current = site.GetSiteUrl();
            if (current.Length == 0) { Info("在线地址当前不可用：请先开启「手机遥控」服务，并打开上方「开启在线班级小站」开关，再复制地址。"); return; }
            try { Clipboard.SetText(current); Info("已复制在线地址：\n" + current); }
            catch (Exception ex) { throw new InvalidOperationException("复制失败：" + ex.Message, ex); }
        });
        copyButton.Margin = new Thickness(10, 0, 8, 0);
        // 注意：copyButton 只属于 urlRow（紧挨在线地址输入框），不要把它再作为 ButtonRow 的实参——同一个 Button 被加到两个父容器时，
        // 打开「班级小站」分区会抛 “指定的元素已经是另一个元素的逻辑子元素”（v1.16.0 实机冒烟缺陷，2026-12-28 修复）。
        var onlineButtons = ButtonRow(
            ActionButton("在浏览器打开在线版", () =>
            {
                var current = site.GetSiteUrl();
                if (current.Length == 0) { Info("在线地址当前不可用：请先开启「手机遥控」服务，并打开上方「开启在线班级小站」开关。"); return; }
                Process.Start(new ProcessStartInfo { FileName = current, UseShellExecute = true });
            }),
            ActionButton("打开手机遥控设置", () => app.ShowRemoteControlWindow()));
        var onlineStack = new StackPanel();
        var urlRow = new StackPanel { Orientation = Orientation.Horizontal };
        urlRow.Children.Add(urlBox);
        urlRow.Children.Add(copyButton);
        onlineStack.Children.Add(urlRow);
        var onlineHint = new TextBlock
        {
            Text = url.Length > 0
                ? "在线班级小站已开启且服务正在运行：同一 Wi-Fi 下的手机/电脑打开上面的地址（或扫码进入手机遥控后把地址末尾改成 /site）即可；已启用中继时也可经现有中继访问同一路径。不登录可浏览（只读）；传旨需先登录手机遥控。"
                : "当前未显示在线地址：需要先在「手机遥控」开启并启动服务，并打开上方「开启在线班级小站」开关（默认关闭）。在线版每次打开都实时生成；不登录可浏览，传旨需先登录手机遥控并经老师审核。",
            FontFamily = FontRegular,
            FontSize = 11.5,
            Foreground = TextSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0)
        };
        onlineStack.Children.Add(onlineHint);
        onlineStack.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0), Children = { (UIElement)onlineButtons } });
        var onlineCard = Card(FullRow("在线版（班级局域网 / 现有中继）",
            "在线版由主端现有本地 HTTP 服务提供：GET /site 每次实时生成页面（需先开启上方「开启在线班级小站」，默认关闭，未开启返回 403）；POST /api/site/decree 接收传旨（需开启小站传旨 + 有效登录会话 + 非只读角色 + 老师审核，未登录返回 401）。服务只在班级局域网内网卡与回环上监听，沿用现有 Host/Origin/Content-Type 校验、每 IP 限流与每会话限额，不依赖也不额外占用 gy7 服务器。页面与离线版内容一致，区别是：在线版数据实时，登录后可以提交传旨；离线文件只能浏览。",
            onlineStack));

        // ---------------------------------------------------------------- 作业录入
        var today = DateOnly.FromDateTime(DateTime.Now);
        var initialDate = _classSiteHomeworkDate is { } picked ? DateOnly.FromDateTime(picked) : today;
        _classSiteHomeworkDate = initialDate.ToDateTime(TimeOnly.MinValue);
        var hwRows = new List<(TextBox Subject, TextBox Content, Grid Row)>();
        var rowsHost = new StackPanel();
        var datePicker = new DatePicker
        {
            SelectedDate = _classSiteHomeworkDate,
            Width = 150,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "选择要录入/修改作业的日期（默认今天，可编辑昨天或任意一天）"
        };
        var dateHint = new TextBlock
        {
            FontFamily = FontRegular,
            FontSize = 11.5,
            Foreground = TextSecondary,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        var dateRow = new StackPanel { Orientation = Orientation.Horizontal };
        dateRow.Children.Add(new TextBlock { Text = "日期", FontFamily = FontMedium, FontSize = 13, Foreground = TextPrimary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        dateRow.Children.Add(datePicker);
        dateRow.Children.Add(dateHint);
        var quickRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 10) };

        void UpdateDateHint()
        {
            var date = _classSiteHomeworkDate is { } d ? DateOnly.FromDateTime(d) : today;
            var now = DateOnly.FromDateTime(DateTime.Now);
            var label = date == now ? "今天" : date == now.AddDays(-1) ? "昨天" : date < now ? "过去" : "未来";
            dateHint.Text = $"正在编辑：{date:yyyy年M月d日}（{label}）· 共 {hwRows.Count} 条";
        }

        void AddHomeworkRow(string subject, string content)
        {
            var subjectBox = new TextBox
            {
                Text = subject ?? "", Width = 118, MaxLength = HomeworkStore.MaxSubjectLength,
                Style = StyleRes("Input.TextBox"), VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = "科目（例如：语文、数学、英语；留空时自动记为“作业”）",
                Margin = new Thickness(0, 0, 8, 0)
            };
            var contentBox = new TextBox
            {
                Text = content ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                MinHeight = 54, MaxHeight = 120, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Style = StyleRes("Input.TextBox"),
                ToolTip = "作业内容（可换行，最多 1000 字）",
                Margin = new Thickness(0, 0, 8, 0)
            };
            var deleteButton = new Button
            {
                Content = "删除", Style = StyleRes("SettingGhostButton"), VerticalAlignment = VerticalAlignment.Top,
                Padding = new Thickness(12, 6, 12, 6)
            };
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(subjectBox, 0);
            Grid.SetColumn(contentBox, 1);
            Grid.SetColumn(deleteButton, 2);
            grid.Children.Add(subjectBox);
            grid.Children.Add(contentBox);
            grid.Children.Add(deleteButton);
            deleteButton.Click += (_, _) =>
            {
                rowsHost.Children.Remove(grid);
                hwRows.RemoveAll(r => ReferenceEquals(r.Row, grid));
                UpdateDateHint();
            };
            rowsHost.Children.Add(grid);
            hwRows.Add((subjectBox, contentBox, grid));
            UpdateDateHint();
        }

        void ReloadRows(DateOnly date)
        {
            rowsHost.Children.Clear();
            hwRows.Clear();
            var entries = site.Homework.Get(date);
            foreach (var e in entries) AddHomeworkRow(e.Subject, e.Content);
            if (entries.Count == 0) AddHomeworkRow("", "");
            UpdateDateHint();
        }

        void SelectDate(DateOnly date)
        {
            _classSiteHomeworkDate = date.ToDateTime(TimeOnly.MinValue);
            datePicker.SelectedDate = _classSiteHomeworkDate;
            ReloadRows(date);
        }

        void SaveHomework()
        {
            var date = _classSiteHomeworkDate is { } d ? DateOnly.FromDateTime(d) : DateOnly.FromDateTime(DateTime.Now);
            var entries = hwRows.Select(r => new SiteHomeworkEntry { Subject = r.Subject.Text ?? "", Content = r.Content.Text ?? "" }).ToList();
            var count = site.Homework.Set(date, entries);
            _classSiteHomeworkDate = date.ToDateTime(TimeOnly.MinValue);
            Info(count > 0
                ? $"已保存 {date:yyyy-MM-dd} 的 {count} 条作业；班级小站已自动刷新，首页“今日作业 / 昨日作业”会立即显示。"
                : $"已清空 {date:yyyy-MM-dd} 的作业；班级小站首页会显示“暂无作业”。");
            RebuildSection("classsite");
        }

        datePicker.SelectedDateChanged += (_, _) =>
        {
            if (datePicker.SelectedDate is { } d)
            {
                _classSiteHomeworkDate = d.Date;
                ReloadRows(DateOnly.FromDateTime(d));
            }
        };
        quickRow.Children.Add(ActionButton("今天", () => SelectDate(DateOnly.FromDateTime(DateTime.Now))));
        quickRow.Children.Add(ActionButton("昨天", () => SelectDate(DateOnly.FromDateTime(DateTime.Now).AddDays(-1))));
        var addRowButton = ActionButton("+ 添加一条", () => { AddHomeworkRow("", ""); });
        addRowButton.Margin = new Thickness(0, 0, 8, 0);
        quickRow.Children.Add(addRowButton);

        var saveRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        var saveButton = ActionButton("保存作业", SaveHomework, primary: true);
        saveButton.Margin = new Thickness(0, 0, 8, 0);
        var reloadButton = ActionButton("放弃修改并重新载入", () => SelectDate(_classSiteHomeworkDate is { } d ? DateOnly.FromDateTime(d) : DateOnly.FromDateTime(DateTime.Now)));
        saveRow.Children.Add(saveButton);
        saveRow.Children.Add(reloadButton);

        var hwEditor = new StackPanel();
        hwEditor.Children.Add(dateRow);
        hwEditor.Children.Add(quickRow);
        hwEditor.Children.Add(rowsHost);
        hwEditor.Children.Add(saveRow);
        var hwNote = new TextBlock
        {
            Text = "说明：每行 = 一个科目的作业（科目 + 内容）。左侧“今天 / 昨天”只是快速切换日期；首页始终展示“今天”和“昨天”两栏（按当天日期计算），无记录时显示“暂无作业”。本功能只做展示，不收集学生提交，也不做任何缺交追踪。",
            FontFamily = FontRegular, FontSize = 11.5, Foreground = TextSecondary, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 0), LineHeight = 19, LineStackingStrategy = LineStackingStrategy.BlockLineHeight
        };
        hwEditor.Children.Add(hwNote);
        var homeworkCard = Card(FullRow("作业录入", "按日期录入/修改各科作业；保存后立即写入 class-site-homework.json，并自动刷新班级小站。", hwEditor));
        ReloadRows(initialDate);

        // ---------------------------------------------------------------- 使用说明
        var helpCard = Card(
            FullRow("怎么用", null, new TextBlock
            {
                Text = "1. 打开离线网页：点上方“打开离线网页”，浏览器会打开生成的 index.html（file:// 离线模式，只能浏览：完整课表、今日/昨日作业、换课计划、值日、全班同学与老师、生日墙、荣誉墙）。离线网页始终可用，不受在线开关影响。\n" +
                       "2. 进入个人主页：在“全班同学与老师”里点任意姓名，或在“生日墙 / 值日 / 荣誉墙”里点名字，即可查看 TA 的生日倒计时、值日安排、座位与同桌、学期徽章等；老师主页还会显示简介与任教学科对应的课程。\n" +
                       "3. 传旨（默认关闭，需老师开启）：先打开上方“开启在线班级小站”和“允许小站传旨”两个开关；学生/老师在手机或电脑上打开在线版并先在「手机遥控」页输入配对码登录。之后在个人主页右上角“给 TA 传旨”或页面顶部“传旨”按钮里：发送人显示当前登录身份（只读，不可自填），勾选一位或多位收件人（可搜索、可全选），写内容或用快捷祝福，点“提交传旨（待老师审核）”。\n" +
                       "4. 老师审核：提交后不会直接弹全屏。老师在主端「手机遥控 → 远端消息」顶部看到“⏳ 待审核小站传旨”条：选中某条后点“通过并全屏传旨”，才会按登录身份（发送人）与收件人立即全屏提醒并长期保留；点“忽略”则只在列表标记“已忽略”，不响铃、不朗读。待审核与已忽略的消息不会下发给远端。\n" +
                       "5. 未登录 / 离线 / 只读 / 开关关闭：都不允许传旨——在线版未登录或登录过期时提交按钮禁用并提示“请先在手机遥控页输入配对码登录，再来小站发传旨”；离线 file:// 只读；只读角色返回 403；开关关闭返回 403。\n" +
                       "6. 数据来源：班名/学科/学生/生日/积分/职务来自当前激活花名册与值日配置；课表/调课/临时时间表来自课表服务；老师、纪念日、徽章来自“生日与纪念日 / 学期奖状”；倒计时来自“考试倒计时”；作业来自本页录入。修改任一项后，已生成的离线网页会自动重新生成（约 1 秒防抖）。",
                FontFamily = FontRegular, FontSize = 12.5, Foreground = TextSecondary, TextWrapping = TextWrapping.Wrap,
                LineHeight = 21, LineStackingStrategy = LineStackingStrategy.BlockLineHeight
            }));

        return SectionFrame("班级小站",
            "离线班级小站 = 一个能双击打开的全家福式班级首页：班名、全班人数、完整课表、实时课程、今日/昨日作业、换课计划、值日与轮值、全班同学和老师（可点进个人主页）、生日墙、纪念日、倒计时与学期荣誉墙。在线版还能给任意一位或多位同学/老师传旨。",
            openCard, securityCard, dirCard, onlineCard, homeworkCard, helpCard);
    }

    /// <summary>在资源管理器里打开班级小站输出目录（文件或目录皆可）。</summary>
    private static void OpenClassSiteFolder(string fileOrDirectory)
    {
        var dir = Directory.Exists(fileOrDirectory) ? fileOrDirectory : Path.GetDirectoryName(fileOrDirectory);
        if (string.IsNullOrWhiteSpace(dir)) throw new InvalidOperationException("找不到输出目录。");
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
    }
}
