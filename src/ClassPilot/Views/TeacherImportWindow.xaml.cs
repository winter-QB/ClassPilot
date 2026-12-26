using System.Windows;
using System.Windows.Controls;
using ClassPilot.Core.Community;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.IO;
using Microsoft.Win32;

namespace ClassPilot.Views;

/// <summary>
/// v1.16 审计 M2：从表格导入老师（设置 → 生日与纪念日 → 班级老师 → 从表格导入老师…）。
/// 选择表格 → 自动识别表头/推断列 → 预览解析到的新增/更新老师与警告 → 确认后按姓名合并到 community.json。
/// 取消/关闭窗口不会调用 Apply，因此不会修改任何老师数据。只导入老师名单，不碰学生花名册。
/// </summary>
public partial class TeacherImportWindow : Window
{
    private readonly CommunityService _community;
    private WorkbookData? _workbook;
    private TeacherImportPlan? _plan;
    private bool _suppress;

    public TeacherImportWindow(CommunityService community)
    {
        _community = community ?? throw new ArgumentNullException(nameof(community));
        InitializeComponent();
        PreviewGrid.ItemsSource = Array.Empty<PreviewRow>();
    }

    /// <summary>确认导入后为 true；取消/关闭为 false 或 null。</summary>
    public TeacherImportApplyResult? ApplyResult { get; private set; }

    /// <summary>QA/冒烟用：直接加载指定文件生成预览（等价于在“选择文件…”里选中它；仍需要用户点“确认导入”才会写入）。</summary>
    public void LoadFileForQa(string path)
    {
        if (!string.IsNullOrWhiteSpace(path)) LoadFile(path);
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择老师名单表格",
            Filter = "表格文件 (*.xlsx;*.xlsm;*.csv;*.tsv;*.txt)|*.xlsx;*.xlsm;*.csv;*.tsv;*.txt|Excel 工作簿 (*.xlsx;*.xlsm)|*.xlsx;*.xlsm|CSV / TSV / TXT (*.csv;*.tsv;*.txt)|*.csv;*.tsv;*.txt|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dlg.ShowDialog(this) == true) LoadFile(dlg.FileName);
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        _workbook = null;
        _plan = null;
        FilePathBox.Text = "";
        FilePathBox.ToolTip = null;
        _suppress = true;
        try { SheetCombo.Items.Clear(); } finally { _suppress = false; }
        HeaderInfoText.Text = "";
        SummaryText.Text = "请选择要导入的老师表格文件（.xlsx / .xlsm / .csv / .tsv / .txt）。";
        PreviewGrid.ItemsSource = Array.Empty<PreviewRow>();
        WarningText.Text = "";
        ErrorText.Visibility = Visibility.Collapsed;
        ConfirmButton.IsEnabled = false;
        StatusText.Text = "已清空，请重新选择文件。";
    }

    private void LoadFile(string path)
    {
        try
        {
            ErrorText.Visibility = Visibility.Collapsed;
            _workbook = TeacherImportService.LoadWorkbook(path);
            FilePathBox.Text = path;
            FilePathBox.ToolTip = path;
            _suppress = true;
            try
            {
                SheetCombo.Items.Clear();
                foreach (var sheet in _workbook.Sheets) SheetCombo.Items.Add(sheet.Name);
                if (SheetCombo.Items.Count > 0) SheetCombo.SelectedIndex = 0;
            }
            finally
            {
                _suppress = false;
            }
            RefreshPlan();
        }
        catch (Exception ex)
        {
            Log.Error("读取老师名单表格失败", ex);
            _workbook = null;
            _plan = null;
            ConfirmButton.IsEnabled = false;
            PreviewGrid.ItemsSource = Array.Empty<PreviewRow>();
            SummaryText.Text = "无法读取这个文件，请检查文件是否有效。";
            ShowError(ex.Message);
        }
    }

    private void OnSheetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        RefreshPlan();
    }

    private void RefreshPlan()
    {
        if (_workbook is null) return;
        try
        {
            ErrorText.Visibility = Visibility.Collapsed;
            var sheetName = SheetCombo.SelectedItem as string;
            _plan = TeacherImportService.BuildPlan(_workbook, sheetName, _community, FilePathBox.Text);
            SummaryText.Text = _plan.Summary;
            HeaderInfoText.Text = _plan.HeaderDetected
                ? $"表头：第 {_plan.HeaderRow + 1} 行 · {_plan.ColumnSummary} · 工作表“{_plan.SheetName}”"
                : $"未识别到表头 · 按列内容推断：{_plan.ColumnSummary} · 工作表“{_plan.SheetName}”";
            PreviewGrid.ItemsSource = _plan.Candidates.Take(12).Select(c => new PreviewRow
            {
                Line = c.FirstRow,
                Name = c.Teacher.Name,
                Subject = c.Teacher.Subject,
                Role = c.Teacher.Role,
                Birthday = c.Teacher.Birthday,
                Bio = c.Teacher.Bio,
                Action = c.ActionText
            }).ToList();
            WarningText.Text = _plan.Warnings.Count == 0 ? "" : string.Join("\n", _plan.Warnings.Select(w => "⚠ " + w));
            ConfirmButton.IsEnabled = _plan.Candidates.Count > 0;
            StatusText.Text = _plan.Candidates.Count > 0
                ? "核对预览无误后点“确认导入”；点“取消”不会修改任何老师数据。"
                : "没有可导入的老师，请检查文件内容或表头。";
        }
        catch (Exception ex)
        {
            Log.Error("生成老师导入预览失败", ex);
            _plan = null;
            ConfirmButton.IsEnabled = false;
            PreviewGrid.ItemsSource = Array.Empty<PreviewRow>();
            SummaryText.Text = "解析失败，请检查表格内容。";
            HeaderInfoText.Text = "";
            WarningText.Text = "";
            ShowError(ex.Message);
        }
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        if (_plan is null || _plan.Candidates.Count == 0)
        {
            ShowError("没有可导入的老师，请先选择包含老师名单的表格。");
            return;
        }
        try
        {
            var result = TeacherImportService.Apply(_community, _plan);
            ApplyResult = result;
            StatusText.Text = $"导入完成：新增 {result.Added} 位，更新 {result.Updated} 位。";
            MessageBox.Show(this,
                $"老师名单导入完成：\n\n新增 {result.Added} 位老师，更新 {result.Updated} 位老师" +
                (result.Unchanged > 0 ? $"，{result.Unchanged} 位与现有信息一致未改动" : "") +
                "。\n\n已保存到社区数据，老师生日当天会与同学们一起出现在“今天有 N 人过生日”和午间庆祝中。",
                "从表格导入老师", MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            Log.Error("导入老师名单失败", ex);
            ShowError("导入失败：" + ex.Message);
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _plan = null; // 取消：丢弃计划，不调用 Apply，不修改任何数据
        DialogResult = false;
        Close();
    }

    private void ShowError(string message)
    {
        ErrorText.Text = "⚠ " + message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private sealed class PreviewRow
    {
        public int Line { get; init; }
        public string Name { get; init; } = "";
        public string Subject { get; init; } = "";
        public string Role { get; init; } = "";
        public string Birthday { get; init; } = "";
        public string Bio { get; init; } = "";
        public string Action { get; init; } = "";
    }
}
