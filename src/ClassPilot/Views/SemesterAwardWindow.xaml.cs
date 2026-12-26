using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Community;
using ClassPilot.Core.Infrastructure;

namespace ClassPilot.Views;

/// <summary>v1.16 学期奖状与徽章窗口：左侧学生列表（徽章摘要，不排名），右侧选中学生的徽章详情与导出按钮。</summary>
public partial class SemesterAwardWindow : Window
{
    private bool _suppress;
    private AwardRow? _selected;

    public SemesterAwardWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => LoadRosters();
    }

    private void LoadRosters()
    {
        _suppress = true;
        try
        {
            RosterCombo.Items.Clear();
            IReadOnlyList<Core.Models.Roster> rosters;
            try { rosters = AppServices.Current.Rosters.Rosters; } catch { rosters = Array.Empty<Core.Models.Roster>(); }
            foreach (var r in rosters) RosterCombo.Items.Add(new ComboBoxItem { Content = r.Name, Tag = r.Id });
            if (RosterCombo.Items.Count == 0)
            {
                StatusText.Text = "还没有花名册，请先导入或新建花名册。";
                DetailHost.Children.Clear();
                return;
            }
            string? activeId = null;
            try { activeId = AppServices.Current.Rosters.Active?.Id; } catch { /* 回退第一份 */ }
            var index = 0;
            for (var i = 0; i < rosters.Count; i++)
            {
                if (string.Equals(rosters[i].Id, activeId, StringComparison.Ordinal)) { index = i; break; }
            }
            RosterCombo.SelectedIndex = index;
        }
        finally
        {
            _suppress = false;
        }
        LoadAwards();
    }

    private string? SelectedRosterId => (RosterCombo.SelectedItem as ComboBoxItem)?.Tag as string;

    private void OnRosterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        LoadAwards();
    }

    private void LoadAwards()
    {
        _selected = null;
        DetailHost.Children.Clear();
        var rosterId = SelectedRosterId;
        if (string.IsNullOrWhiteSpace(rosterId))
        {
            AwardGrid.ItemsSource = null;
            return;
        }
        try
        {
            var profiles = AppServices.Current.Awards.GetAllStudentAwards(rosterId);
            var rows = profiles.Select(p => new AwardRow(p)).ToList();
            AwardGrid.ItemsSource = rows;
            if (rows.Count > 0)
            {
                AwardGrid.SelectedIndex = 0;
                _selected = rows[0];
                ShowDetail(rows[0]);
                StatusText.Text = $"共 {rows.Count} 位学生；点击某一行查看徽章详情，可导出单个或全部奖状。";
            }
            else
            {
                StatusText.Text = "这份花名册里还没有学生。";
                ShowEmpty("这份花名册里还没有学生，先去花名册管理添加学生吧。");
            }
        }
        catch (Exception ex)
        {
            Log.Error("加载学期徽章失败", ex);
            StatusText.Text = "加载失败：" + ex.Message;
            ShowEmpty("加载徽章失败：" + ex.Message);
        }
    }

    private void OnAwardSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AwardGrid.SelectedItem is AwardRow row)
        {
            _selected = row;
            ShowDetail(row);
        }
    }

    private void ShowEmpty(string text)
    {
        DetailHost.Children.Clear();
        DetailHost.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, 8, 4, 8)
        });
    }

    private void ShowDetail(AwardRow row)
    {
        DetailHost.Children.Clear();
        var p = row.Profile;
        DetailHost.Children.Add(new TextBlock
        {
            Text = p.StudentName,
            FontFamily = (FontFamily)FindResource("Font.Bold"),
            FontWeight = FontWeights.Bold,
            FontSize = 24,
            Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x23, 0x29))
        });
        var metaParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(p.StudentId)) metaParts.Add("学号 " + p.StudentId);
        metaParts.Add($"成长等级 Lv.{p.GrowthLevel} {p.GrowthLevelTitle}");
        metaParts.Add($"成长值 {p.GrowthValue}");
        DetailHost.Children.Add(new TextBlock
        {
            Text = string.Join("  ·  ", metaParts),
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
            Margin = new Thickness(0, 6, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });

        // 数据小卡
        var stats = new UniformGrid { Columns = 3, Margin = new Thickness(0, 14, 0, 6) };
        stats.Children.Add(StatCard("值日打卡", p.DutyCount.ToString(), "次"));
        stats.Children.Add(StatCard("课堂抽签", p.PickCount.ToString(), "次"));
        stats.Children.Add(StatCard("课堂积分", p.Points.ToString(), "分"));
        DetailHost.Children.Add(stats);

        DetailHost.Children.Add(new TextBlock
        {
            Text = $"获得徽章（{p.Badges.Count} 枚）",
            FontFamily = (FontFamily)FindResource("Font.Medium"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x23, 0x29)),
            Margin = new Thickness(0, 16, 0, 6)
        });

        foreach (var badge in p.Badges)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var icon = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(badge.Icon) ? "🏅" : badge.Icon,
                FontSize = 28,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            Grid.SetColumn(icon, 0);
            grid.Children.Add(icon);
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(new TextBlock
            {
                Text = badge.Title,
                FontFamily = (FontFamily)FindResource("Font.Bold"),
                FontWeight = FontWeights.Bold,
                FontSize = 15,
                Foreground = new SolidColorBrush(Color.FromRgb(0x8E, 0x1B, 0x21))
            });
            texts.Children.Add(new TextBlock
            {
                Text = badge.Description + (string.IsNullOrWhiteSpace(badge.Category) ? "" : $"（{badge.Category}）"),
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            });
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);
            DetailHost.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xF7, 0xE6)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE8, 0xC5, 0x6B)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 8),
                Child = grid
            });
        }

        DetailHost.Children.Add(new TextBlock
        {
            Text = "奖状导出为自包含 HTML（内联样式、无外部资源），可直接用浏览器打开打印或另存为 PDF。",
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x93, 0xA3)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 0)
        });
    }

    private static Border StatCard(string label, string value, string unit)
    {
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 8) };
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
            HorizontalAlignment = HorizontalAlignment.Center
        });
        var line = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) };
        line.Children.Add(new TextBlock
        {
            Text = value,
            FontFamily = new FontFamily("Segoe UI"),
            FontWeight = FontWeights.Bold,
            FontSize = 24,
            Foreground = new SolidColorBrush(Color.FromRgb(0x31, 0x7F, 0xFF))
        });
        line.Children.Add(new TextBlock
        {
            Text = " " + unit,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 4)
        });
        panel.Children.Add(line);
        return new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0xF4, 0xF8, 0xFF)),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, 8, 0),
            Child = panel
        };
    }

    // =========================================================================
    // 导出
    // =========================================================================

    private void OnExportSelectedClick(object sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            StatusText.Text = "请先在左侧列表选中一名学生。";
            return;
        }
        var rosterId = SelectedRosterId;
        if (string.IsNullOrWhiteSpace(rosterId)) return;
        Directory.CreateDirectory(SemesterAwardService.DefaultExportDirectory);
        var dlg = new SaveFileDialog
        {
            Title = "导出学期奖状（HTML）",
            Filter = "HTML 网页 (*.html)|*.html",
            InitialDirectory = SemesterAwardService.DefaultExportDirectory,
            FileName = $"学期奖状-{SafeFileName(_selected.Name)}-{DateTime.Now:yyyyMMdd}.html",
            OverwritePrompt = true
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var path = AppServices.Current.Awards.ExportStudentHtml(rosterId, _selected.Profile.StudentKey, dlg.FileName);
            StatusText.Text = "已导出：" + path;
            AskOpen(path);
        }
        catch (Exception ex)
        {
            Log.Error("导出单个学生奖状失败", ex);
            MessageBox.Show(this, "导出失败：" + ex.Message, "学期奖状", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnExportAllClick(object sender, RoutedEventArgs e)
    {
        var rosterId = SelectedRosterId;
        if (string.IsNullOrWhiteSpace(rosterId))
        {
            StatusText.Text = "请先选择花名册。";
            return;
        }
        var rosterName = (RosterCombo.SelectedItem as ComboBoxItem)?.Content as string ?? "班级";
        Directory.CreateDirectory(SemesterAwardService.DefaultExportDirectory);
        var dlg = new SaveFileDialog
        {
            Title = "导出全部学期奖状（HTML）",
            Filter = "HTML 网页 (*.html)|*.html",
            InitialDirectory = SemesterAwardService.DefaultExportDirectory,
            FileName = $"学期奖状-{SafeFileName(rosterName)}-全部-{DateTime.Now:yyyyMMdd}.html",
            OverwritePrompt = true
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var path = AppServices.Current.Awards.ExportAllHtml(rosterId, dlg.FileName);
            StatusText.Text = "已导出全部奖状：" + path;
            AskOpen(path);
        }
        catch (Exception ex)
        {
            Log.Error("导出全部学生奖状失败", ex);
            MessageBox.Show(this, "导出失败：" + ex.Message, "学期奖状", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void AskOpen(string path)
    {
        var open = MessageBox.Show(this, $"已导出：\n{path}\n\n用浏览器打开即可打印或另存为 PDF。现在打开吗？", "导出成功",
            MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.Yes);
        if (open == MessageBoxResult.Yes)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { /* 忽略 */ }
        }
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(SemesterAwardService.DefaultExportDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", SemesterAwardService.DefaultExportDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            StatusText.Text = "打开文件夹失败：" + ex.Message;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private static string SafeFileName(string? name)
    {
        var text = string.IsNullOrWhiteSpace(name) ? "班级" : name.Trim();
        foreach (var c in Path.GetInvalidFileNameChars()) text = text.Replace(c, '_');
        return text.Replace('/', '_').Replace('\\', '_').Replace(':', '_').Replace('*', '_').Replace('?', '_')
            .Replace('"', '_').Replace('<', '_').Replace('>', '_').Replace('|', '_');
    }

    private sealed class AwardRow
    {
        public AwardRow(SemesterAwardProfile profile)
        {
            Profile = profile;
            Name = profile.StudentName;
            BadgeLine = profile.BadgeSummary;
            DutyCount = profile.DutyCount;
            PickCount = profile.PickCount;
            Points = profile.Points;
            GrowthLevelText = $"Lv.{profile.GrowthLevel} {profile.GrowthLevelTitle}";
        }

        public SemesterAwardProfile Profile { get; }
        public string Name { get; }
        public string BadgeLine { get; }
        public int DutyCount { get; }
        public int PickCount { get; }
        public int Points { get; }
        public string GrowthLevelText { get; }
    }
}
