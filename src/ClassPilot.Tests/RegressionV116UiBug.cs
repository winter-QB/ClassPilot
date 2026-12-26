using System.IO.Compression;
using System.Xml.Linq;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Seating;

namespace ClassPilot.Tests;

/// <summary>
/// v1.16 dev-pet-seat 回归测试：
/// 1) 宠物窗启动定位（175% DPI 屏可见、旧配置坏边距/旧 DPI 语义夹回工作区、副屏负坐标、超大窗口）；
/// 2) 座位表“讲台在纸张下方”倒转 = 整表旋转 180°（行/列/护法/过道镜像、讲台在最底行、文字始终正向），与用户示例 Sheet2 逐格对照；
/// 3) 捐赠素材文件夹文案与入口（静态源码回归）。
/// 只测纯函数与导出 XML / 源码，不弹窗口、不依赖多显示器硬件与真实用户目录。
/// </summary>
public static class RegressionV116UiBug
{
    private const double Tol = 1e-6;
    private static readonly XNamespace Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    // =========================================================================
    // 1) 宠物窗定位
    // =========================================================================

    private static void AssertPetBodyVisible(
        NativeMethods.MonitorWorkArea work, double bodyW, double bodyH,
        double rawRightMargin, double rawBottomMargin, string label)
    {
        var (left, top) = NativeMethods.ComputePetWindowDipPosition(bodyW, bodyH, rawRightMargin, rawBottomMargin, work);
        Assert.True(double.IsFinite(left) && double.IsFinite(top), $"{label}：位置必须是有限数，实际 ({left},{top})");
        // DIP 口径：宠物主体（左上角在窗口 (24,24)，右/下缘在窗口内 bodyW/bodyH）完整落在显示器 DIP 工作区内。
        Assert.InRange(left + bodyW, work.DipLeft - Tol, work.DipRight + 1e-3, $"{label}：窗口右缘超出工作区右缘");
        Assert.InRange(top + bodyH, work.DipTop - Tol, work.DipBottom + 1e-3, $"{label}：窗口下缘超出工作区下缘");
        Assert.InRange(left + 24, work.DipLeft - 1e-3, work.DipRight, $"{label}：宠物左上角 x 不可见");
        Assert.InRange(top + 24, work.DipTop - 1e-3, work.DipBottom, $"{label}：宠物左上角 y 不可见");
        // 物理口径（WPF 把 DIP 乘以窗口所在显示器缩放）：与 Win32 GetWindowRect 同一坐标系。
        var physLeft = left * work.ScaleX;
        var physTop = top * work.ScaleY;
        var physRight = physLeft + bodyW * work.ScaleX;
        var physBottom = physTop + bodyH * work.ScaleY;
        Assert.InRange(physLeft + 24 * work.ScaleX, work.PhysLeft - 1e-3, work.PhysRight, $"{label}：物理 x 越界");
        Assert.InRange(physTop + 24 * work.ScaleY, work.PhysTop - 1e-3, work.PhysBottom, $"{label}：物理 y 越界");
        Assert.True(physRight <= work.PhysRight + 0.01 && physBottom <= work.PhysBottom + 0.01, $"{label}：物理右下越界");
    }

    [ClassPilotTest]
    public static void V116_宠物定位_175缩放新配置默认出现在右下工作区内()
    {
        // 本机真实参数：2520×1680 物理屏，任务栏后工作区 2520×1596，DPI 168（175%）。
        var work = NativeMethods.CreateMonitorWorkArea(new IntPtr(1), true, 0, 0, 2520, 1596, 168.0 / 96.0, 168.0 / 96.0);
        Assert.InRange(work.DipRight, 1440 - Tol, 1440 + Tol, "DIP 工作区宽应为 1440");
        Assert.InRange(work.DipBottom, 912 - Tol, 912 + Tol, "DIP 工作区高应为 912");

        // 默认新配置：PetScale=1、功能区收起 → 窗口 160×182 DIP，周围 24 DIP 透明留白，主体右/下缘偏移 136/158。
        var (left, top) = NativeMethods.ComputePetWindowDipPosition(136, 158, 0, 0, work);
        Assert.InRange(Math.Abs(left - 1304), 0, Tol, "右边距 0 → 宠物右缘应贴 1440 DIP 工作区右缘（1304+136=1440）");
        Assert.InRange(Math.Abs(top - 754), 0, Tol, "下边距 0 → 宠物下缘应贴 912 DIP 工作区下缘（754+158=912）");
        // 物理矩形应落在 2520×1596 内：2282..2520 × 1319.5..1596（修复前实际是 4172..4452 × 2517..2836，完全在屏外）。
        Assert.InRange(left * 1.75, 2282 - 0.01, 2282 + 0.01);
        Assert.InRange((left + 136) * 1.75, 2519.99, 2520.01);
        Assert.InRange(top * 1.75, 1319.4, 1319.6);
        Assert.InRange((top + 158) * 1.75, 1595.99, 1596.01);
        // 旧回归路径：GetDpiForMonitor 入口名写错 → 缩放被当成 1.0 → left=2520-136=2384 DIP → 物理 4172，屏外。
        Assert.True(left * 1.75 + 136 * 1.75 <= 2520.01, "修复后不得再按 1.0 缩放计算位置");
        // 非默认边距：右下各留 40 DIP。
        var (left40, top40) = NativeMethods.ComputePetWindowDipPosition(136, 158, 40, 40, work);
        Assert.InRange(Math.Abs(left40 - 1264), 0, Tol);
        Assert.InRange(Math.Abs(top40 - 714), 0, Tol);
        AssertPetBodyVisible(work, 136, 158, 0, 0, "175% 默认");
        AssertPetBodyVisible(work, 136, 158, 40, 40, "175% 边距 40");
        // 功能区展开（窗口宽 282*PetScale → 主体右缘 24+282=306）：仍必须可见。
        AssertPetBodyVisible(work, 306, 158, 0, 0, "175% 功能区展开");
    }

    [ClassPilotTest]
    public static void V116_宠物定位_旧配置坏边距与旧DPI语义启动时夹回可见工作区()
    {
        var work = NativeMethods.CreateMonitorWorkArea(new IntPtr(1), true, 0, 0, 2520, 1596, 1.75, 1.75);
        var cases = new (double Right, double Bottom, string Label)[]
        {
            (4000, 4000, "边距上限（手改/坏配置）"),
            (double.NaN, double.NaN, "NaN 边距"),
            (double.PositiveInfinity, double.NegativeInfinity, "无穷边距"),
            (-320, -80, "负边距"),
            (double.MaxValue, 1e300, "极大值"),
            (1104, 708, "v1.15 坏 DPI 语义下保存的边距（2520-DIP 空间）"),
            (2000, 500, "超过当前屏宽度的旧边距"),
            (999.9, 911.9, "接近工作区大小的边距"),
            (24, 24, "托盘拉回屏幕后的边距"),
        };
        foreach (var c in cases)
        {
            AssertPetBodyVisible(work, 136, 158, c.Right, c.Bottom, c.Label);
            AssertPetBodyVisible(work, 306, 158, c.Right, c.Bottom, c.Label + "（功能区展开）");
        }

        // 坏边距不再把宠物推到屏外：NaN/无穷按默认 0 处理 → 回到右下角。
        var (nanLeft, nanTop) = NativeMethods.ComputePetWindowDipPosition(136, 158, double.NaN, double.NaN, work);
        Assert.InRange(Math.Abs(nanLeft - 1304), 0, Tol, "NaN 边距应回退为默认右下角");
        Assert.InRange(Math.Abs(nanTop - 754), 0, Tol);
        // 超大边距（旧 DPI 语义/换屏残留）：视为坏值按 0 处理 → 仍贴右下角，而不是跑到左上或被推出屏外。
        var (bigLeft, bigTop) = NativeMethods.ComputePetWindowDipPosition(136, 158, 4000, 4000, work);
        Assert.InRange(Math.Abs(bigLeft - 1304), 0, Tol, "超大边距应回退为默认右下角");
        Assert.InRange(Math.Abs(bigTop - 754), 0, Tol);
        // 仍在合法范围内的大边距（如 1104,708）保留语义但夹回工作区：left=1440-1104-136=200，top=912-708-158=46。
        var (legacyLeft, legacyTop) = NativeMethods.ComputePetWindowDipPosition(136, 158, 1104, 708, work);
        Assert.InRange(Math.Abs(legacyLeft - 200), 0, Tol);
        Assert.InRange(Math.Abs(legacyTop - 46), 0, Tol);
    }

    [ClassPilotTest]
    public static void V116_宠物定位_副屏负坐标与不同缩放()
    {
        // 主屏左侧的副屏：物理 (-2560,0)-(0,1440)，150% 缩放 → DIP (-1706.667,0)-(0,960)。
        var leftSecondary = NativeMethods.CreateMonitorWorkArea(new IntPtr(2), false, -2560, 0, 0, 1440, 1.5, 1.5);
        Assert.InRange(leftSecondary.DipRight, 0 - Tol, 0 + Tol);
        var (l0, t0) = NativeMethods.ComputePetWindowDipPosition(136, 158, 0, 0, leftSecondary);
        Assert.InRange(Math.Abs(l0 - (-136)), 0, Tol, "副屏默认右边距 0 → 右缘贴副屏 DIP 右缘 0");
        Assert.InRange(Math.Abs(t0 - (960 - 158)), 0, Tol, "副屏默认下边距 0 → 下缘贴副屏 DIP 下缘 960");
        AssertPetBodyVisible(leftSecondary, 136, 158, 0, 0, "左侧 150% 副屏默认");
        AssertPetBodyVisible(leftSecondary, 136, 158, 50, 60, "左侧 150% 副屏边距");
        var (l50, t60) = NativeMethods.ComputePetWindowDipPosition(136, 158, 50, 60, leftSecondary);
        Assert.InRange(Math.Abs(l50 - (-186)), 0, Tol, "副屏右边距 50 → -136-50");
        Assert.InRange(Math.Abs(t60 - (960 - 158 - 60)), 0, Tol);
        // 超出副屏 DIP 宽度的边距视为坏值 → 回默认右下角。
        var (lBig, _) = NativeMethods.ComputePetWindowDipPosition(136, 158, 3000, 0, leftSecondary);
        Assert.InRange(Math.Abs(lBig - (-136)), 0, Tol);
        // 主屏上方的副屏：物理 (0,-1080)-(1920,0)，125% → DIP (0,-864)-(1536,0)。
        var upperSecondary = NativeMethods.CreateMonitorWorkArea(new IntPtr(3), false, 0, -1080, 1920, 0, 1.25, 1.25);
        var (lu, tu) = NativeMethods.ComputePetWindowDipPosition(136, 158, 0, 0, upperSecondary);
        Assert.InRange(Math.Abs(lu - (1536 - 136)), 0, Tol);
        Assert.InRange(Math.Abs(tu - (-158)), 0, Tol);
        AssertPetBodyVisible(upperSecondary, 136, 158, 0, 0, "上方 125% 副屏默认");
        AssertPetBodyVisible(upperSecondary, 136, 158, 4000, 4000, "上方 125% 副屏坏边距");
        // 100% 旧式主屏对照（1920×1040 DIP 工作区）：与原 U13 公式一致。
        var classic = NativeMethods.CreateMonitorWorkArea(new IntPtr(4), true, 0, 0, 1920, 1040, 1.0, 1.0);
        var (lc, tc) = NativeMethods.ComputePetWindowDipPosition(136, 158, 0, 0, classic);
        Assert.InRange(Math.Abs(lc - (1920 - 136)), 0, Tol);
        Assert.InRange(Math.Abs(tc - (1040 - 158)), 0, Tol);
    }

    [ClassPilotTest]
    public static void V116_宠物定位_窗口比工作区还大时仍保留可见部分()
    {
        var tiny = NativeMethods.CreateMonitorWorkArea(new IntPtr(5), true, 0, 0, 100, 100, 1.0, 1.0);
        var (left, top) = NativeMethods.ComputePetWindowDipPosition(136, 158, 0, 0, tiny);
        Assert.InRange(Math.Abs(left - (100 - 136)), 0, Tol, "主体比工作区宽 → 贴右缘（左侧 -36，可见部分 0..100）");
        Assert.InRange(Math.Abs(top - (100 - 158)), 0, Tol, "主体比工作区高 → 贴下缘");
        // 非法工作区（未初始化）：返回 (0,0) 而不是 NaN/抛异常。
        var (il, it) = NativeMethods.ComputePetWindowDipPosition(136, 158, 0, 0, default);
        Assert.Equal(0.0, il);
        Assert.Equal(0.0, it);
    }

    [ClassPilotTest]
    public static void V116_边距清洗_NaN无穷与越界()
    {
        Assert.Equal(0.0, NativeMethods.SanitizeMarginDip(double.NaN));
        Assert.Equal(0.0, NativeMethods.SanitizeMarginDip(double.PositiveInfinity));
        Assert.Equal(0.0, NativeMethods.SanitizeMarginDip(double.NegativeInfinity));
        Assert.Equal(24.0, NativeMethods.SanitizeMarginDip(double.NaN, 24));
        Assert.Equal(0.0, NativeMethods.SanitizeMarginDip(double.NaN, double.NaN));
        Assert.Equal(24.0, NativeMethods.SanitizeMarginDip(double.PositiveInfinity, 24), "非法值应回退到调用方给的 fallback");
        Assert.Equal(0.0, NativeMethods.SanitizeMarginDip(double.PositiveInfinity));
        Assert.Equal(0.0, NativeMethods.SanitizeMarginDip(-5));
        Assert.Equal(0.0, NativeMethods.SanitizeMarginDip(-0.1));
        Assert.Equal(4000.0, NativeMethods.SanitizeMarginDip(5000));
        Assert.Equal(4000.0, NativeMethods.SanitizeMarginDip(double.MaxValue));
        Assert.Equal(123.4, NativeMethods.SanitizeMarginDip(123.4));
        Assert.Equal(0.0, NativeMethods.SanitizeMarginDip(-0.0));
    }

    // =========================================================================
    // 2) 座位表倒转（讲台在纸张下方）
    // =========================================================================

    [ClassPilotTest]
    public static void V116_座位倒转_坐标映射为整表旋转180度()
    {
        // 不倒转：原样返回。
        Assert.Equal(0, SeatChartLogic.MapDisplayRow(0, 9, false));
        Assert.Equal(8, SeatChartLogic.MapDisplayRow(8, 9, false));
        Assert.Equal(4, SeatChartLogic.MapDisplayCol(4, 7, false));
        // 倒转：行 r → totalRows-1-r，列 c → totalCols-1-c。
        for (var r = 0; r < 9; r++)
        {
            var mapped = SeatChartLogic.MapDisplayRow(r, 9, true);
            Assert.Equal(8 - r, mapped);
            Assert.Equal(r, SeatChartLogic.MapDisplayRow(mapped, 9, true), "再映射一次应还原（对合）");
        }
        for (var c = 0; c < 7; c++)
        {
            var mapped = SeatChartLogic.MapDisplayCol(c, 7, true);
            Assert.Equal(6 - c, mapped);
            Assert.Equal(c, SeatChartLogic.MapDisplayCol(mapped, 7, true));
        }
        // 讲台行（正常坐标系第 0 行）倒转后落到最后一行；离讲台最近的正常第 podiumRows 行落到紧邻讲台的物理行。
        Assert.Equal(8, SeatChartLogic.MapDisplayRow(0, 9, true));
        Assert.Equal(7, SeatChartLogic.MapDisplayRow(1, 9, true));
        // 行：正常第 8 行（最靠后）→ 物理第 0 行；列：正常第 0 列 → 物理第 6 列（最右），即左上角 (0,0) → 右下角 (8,6)。
        Assert.Equal(0, SeatChartLogic.MapDisplayRow(8, 9, true));
        Assert.Equal(6, SeatChartLogic.MapDisplayCol(0, 7, true));
        Assert.Equal(0, SeatChartLogic.MapDisplayCol(6, 7, true));
    }

    private sealed class SeatExport
    {
        public required XDocument Sheet { get; init; }
        public required string SheetXml { get; init; }
        public required string StylesXml { get; init; }
        public required XDocument Styles { get; init; }
        public List<XElement> Rows => Sheet.Root!.Element(Ns + "sheetData")!.Elements(Ns + "row").ToList();
        public List<string> Merges => Sheet.Root!.Element(Ns + "mergeCells")?.Elements(Ns + "mergeCell").Select(m => m.Attribute("ref")!.Value).ToList() ?? new List<string>();
    }

    private static SeatExport ExportAndLoad(SeatChartSettings cfg)
    {
        using var ws = new TempWorkspace();
        var path = ws.File("seat-" + Guid.NewGuid().ToString("N") + ".xlsx");
        SeatChartExporter.Export(cfg, path);
        using var zip = ZipFile.OpenRead(path);
        string Read(string name)
        {
            using var s = zip.GetEntry(name)!.Open();
            using var reader = new StreamReader(s);
            return reader.ReadToEnd();
        }
        var sheetXml = Read("xl/worksheets/sheet1.xml");
        var stylesXml = Read("xl/styles.xml");
        return new SeatExport
        {
            Sheet = XDocument.Parse(sheetXml),
            SheetXml = sheetXml,
            StylesXml = stylesXml,
            Styles = XDocument.Parse(stylesXml)
        };
    }

    private static string? CellText(XElement row, string reference)
    {
        var c = row.Elements(Ns + "c").FirstOrDefault(x => x.Attribute("r")?.Value == reference);
        return c?.Element(Ns + "is")?.Element(Ns + "t")?.Value;
    }

    private static string? CellStyle(XElement row, string reference)
        => row.Elements(Ns + "c").FirstOrDefault(x => x.Attribute("r")?.Value == reference)?.Attribute("s")?.Value;

    private static string ColLetter(int index)
    {
        var sb = new System.Text.StringBuilder();
        while (index > 0)
        {
            index--;
            sb.Insert(0, (char)('A' + index % 26));
            index /= 26;
        }
        return sb.ToString();
    }

    private static SeatChartSettings MakeNumberedExample(bool podiumAtBottom)
    {
        // 用户示例 课表倒转样式示例.xlsx：7 列无过道、6 排学生 42 人，Sheet1 讲台在上，第 1 排 1..7 紧挨讲台，
        // 第 6 排 36..42 在最下；Sheet2 为倒转后样式（讲台在底行、42..36 在首行、7..1 在末排、文字均正向）。
        var cfg = new SeatChartSettings
        {
            LayoutPattern = "1234567",
            RowCount = 6,
            PodiumAtBottom = podiumAtBottom,
            Seats = new List<SeatAssignment>()
        };
        for (var r = 0; r < 6; r++)
            for (var c = 0; c < 7; c++)
                cfg.Seats.Add(new SeatAssignment { Column = c, Row = r, StudentKey = "S" + (r * 7 + c + 1), StudentName = (r * 7 + c + 1).ToString() });
        return cfg;
    }

    private static void AssertNoTextRotation(SeatExport exp)
    {
        Assert.False(exp.SheetXml.Contains("textRotation", StringComparison.OrdinalIgnoreCase), "sheet1.xml 不应出现 textRotation");
        Assert.False(exp.StylesXml.Contains("textRotation", StringComparison.OrdinalIgnoreCase), "styles.xml 不应出现 textRotation（不得再旋转姓名）");
        Assert.False(exp.StylesXml.Contains("rotate", StringComparison.OrdinalIgnoreCase), "styles.xml 不应出现任何旋转相关属性");
        var xfs = exp.Styles.Root!.Element(Ns + "cellXfs")!.Elements(Ns + "xf").ToList();
        foreach (var xf in xfs)
        {
            var align = xf.Element(Ns + "alignment");
            if (align is null) continue;
            Assert.Null(align.Attribute("textRotation"), "单元格对齐不得设置 textRotation");
            Assert.Equal("0", align.Attribute("textRotation")?.Value ?? "0", "文字旋转角度应为 0");
        }
    }

    [ClassPilotTest]
    public static void V116_座位导出_讲台在下与示例Sheet2逐格一致且无文字旋转()
    {
        var exp = ExportAndLoad(MakeNumberedExample(podiumAtBottom: true));
        var rows = exp.Rows;
        Assert.Equal(7, rows.Count, "6 排学生 + 1 行讲台");
        // 行高按物理行：讲台在最后一行（第 7 行）高 42，其余学生行 50。
        for (var i = 0; i < 6; i++) Assert.Equal("50.0", rows[i].Attribute("ht")!.Value, $"物理第 {i + 1} 行是学生行，行高 50");
        Assert.Equal("42.0", rows[6].Attribute("ht")!.Value, "物理第 7 行是讲台行，行高 42");

        // 逐格对照示例 Sheet2（忽略示例里代表“后面还有更多排”的省略号行）：
        // 物理第 1 行 = 42 41 40 39 38 37 36；第 2 行 = 35..29；…；第 6 行 = 7 6 5 4 3 2 1；第 7 行 = 讲台（A7:G7 合并）。
        for (var r = 0; r < 6; r++)
        {
            for (var c = 0; c < 7; c++)
            {
                var expected = ((5 - r) * 7 + (6 - c) + 1).ToString();
                var reference = ColLetter(c + 1) + (r + 1);
                Assert.Equal(expected, CellText(rows[r], reference), $"倒转后 {reference} 应为此学生（整表 180° 旋转）");
                Assert.Equal("2", CellStyle(rows[r], reference), "学生单元格应为正向样式 s=2");
            }
        }
        // 抽查若干关键格，和用户示例 Sheet2 完全一致。
        Assert.Equal("42", CellText(rows[0], "A1"));
        Assert.Equal("36", CellText(rows[0], "G1"));
        Assert.Equal("7", CellText(rows[5], "A6"));
        Assert.Equal("1", CellText(rows[5], "G6"), "1 号学生仍在讲台正前方最近的位置（右下角）");
        // 讲台在最后一行，横跨 A..G。
        Assert.Equal("讲 台", CellText(rows[6], "A7"));
        Assert.Equal("1", CellStyle(rows[6], "A7"), "讲台单元格样式 s=1");
        Assert.True(exp.Merges.Contains("A7:G7"), "讲台应合并 A7:G7，实际合并：" + string.Join(",", exp.Merges));
        // 除讲台外，物理第 7 行不得有学生；第 1..6 行不得出现“讲 台”。
        for (var r = 0; r < 6; r++)
            for (var c = 0; c < 7; c++)
                Assert.False(CellText(rows[r], ColLetter(c + 1) + (r + 1)) == "讲 台", "讲台不应出现在学生行");
        AssertNoTextRotation(exp);
        Assert.False(exp.SheetXml.Contains("rotate", StringComparison.OrdinalIgnoreCase), "sheet1.xml 不应有旋转");
    }

    [ClassPilotTest]
    public static void V116_座位导出_讲台在上保持原顺序且无文字旋转()
    {
        var exp = ExportAndLoad(MakeNumberedExample(podiumAtBottom: false));
        var rows = exp.Rows;
        Assert.Equal(7, rows.Count);
        Assert.Equal("42.0", rows[0].Attribute("ht")!.Value, "讲台在上时第 1 行是讲台行，高 42");
        for (var i = 1; i < 7; i++) Assert.Equal("50.0", rows[i].Attribute("ht")!.Value, $"第 {i + 1} 行是学生行，高 50");
        Assert.Equal("讲 台", CellText(rows[0], "A1"));
        Assert.Equal("1", CellStyle(rows[0], "A1"));
        Assert.True(exp.Merges.Contains("A1:G1"));
        // 第 1 排（1..7）紧挨讲台在 Excel 第 2 行；第 6 排（36..42）在 Excel 第 7 行。
        for (var r = 0; r < 6; r++)
        {
            for (var c = 0; c < 7; c++)
            {
                var expected = (r * 7 + c + 1).ToString();
                var reference = ColLetter(c + 1) + (r + 2);
                Assert.Equal(expected, CellText(rows[r + 1], reference), $"讲台在上时 {reference} 应保持原顺序");
                Assert.Equal("2", CellStyle(rows[r + 1], reference));
            }
        }
        AssertNoTextRotation(exp);
    }

    [ClassPilotTest]
    public static void V116_座位导出_倒转时护法位与过道列随整表镜像()
    {
        SeatChartSettings Build(bool bottom) => new()
        {
            LayoutPattern = "12|3",
            RowCount = 3,
            PodiumAtBottom = bottom,
            LeftGuardianEnabled = true,
            LeftGuardianCount = 1,
            RightGuardianEnabled = true,
            RightGuardianCount = 1,
            GuardianSeats = new List<GuardianSeatAssignment>
            {
                new() { Side = "left", Slot = 0, StudentKey = "GL", StudentName = "左护" },
                new() { Side = "right", Slot = 0, StudentKey = "GR", StudentName = "右护" }
            },
            Seats = new List<SeatAssignment>
            {
                new() { Column = 0, Row = 0, StudentKey = "A", StudentName = "甲" },
                new() { Column = 1, Row = 0, StudentKey = "B", StudentName = "乙" },
                new() { Column = 2, Row = 2, StudentKey = "C", StudentName = "丙" }
            }
        };

        // 正常坐标系（讲台在上，6 列）：A=左护, B=数据列0, C=数据列1, D=过道, E=数据列2, F=右护；讲台合并 B1:E1。
        var top = ExportAndLoad(Build(false));
        var topRows = top.Rows;
        Assert.Equal(4, topRows.Count);
        Assert.Equal("讲 台", CellText(topRows[0], "B1"));
        Assert.Equal("左护", CellText(topRows[0], "A1"));
        Assert.Equal("右护", CellText(topRows[0], "F1"));
        Assert.True(top.Merges.Contains("B1:E1"), "讲台在上应合并 B1:E1，实际：" + string.Join(",", top.Merges));
        Assert.Equal("甲", CellText(topRows[1], "B2"));
        Assert.Equal("乙", CellText(topRows[1], "C2"));
        Assert.Equal("丙", CellText(topRows[3], "E4"));
        Assert.Null(CellText(topRows[3], "D4"), "过道列 D 不写学生");
        var topWidths = string.Join(",", top.Sheet.Root!.Element(Ns + "cols")!.Elements(Ns + "col").Select(c => c.Attribute("width")!.Value));
        Assert.Equal("11.0,15.0,15.0,3.0,15.0,11.0", topWidths, "讲台在上时的列宽：护法 11 / 主座位 15 / 过道 3");
        AssertNoTextRotation(top);

        // 倒转（整表 180°）：A↔F、B↔E、C↔D；行 0↔3、1↔2。
        var bottom = ExportAndLoad(Build(true));
        var rows = bottom.Rows;
        Assert.Equal(4, rows.Count);
        for (var i = 0; i < 3; i++) Assert.Equal("50.0", rows[i].Attribute("ht")!.Value, "倒转后前 3 行是学生行，行高 50");
        Assert.Equal("42.0", rows[3].Attribute("ht")!.Value, "倒转后第 4 行是讲台行，行高 42");
        // 讲台：正常 B..E → 镜像 E..B → 仍合并 B4:E4，文字在 B4。
        Assert.Equal("讲 台", CellText(rows[3], "B4"));
        Assert.True(bottom.Merges.Contains("B4:E4"), "倒转后讲台应合并 B4:E4，实际：" + string.Join(",", bottom.Merges));
        // 护法位随整表旋转：原右护法列 F 镜到 A 列（第 4 行）；原左护法列 A 镜到 F 列（第 4 行）。
        Assert.Equal("右护", CellText(rows[3], "A4"));
        Assert.Equal("左护", CellText(rows[3], "F4"));
        // 甲（列0,第1排）正常 B2 → 镜像 E3；乙 正常 C2 → 镜像 D3；丙（列2,第3排）正常 E4 → 镜像 B1。
        Assert.Equal("甲", CellText(rows[2], "E3"));
        Assert.Equal("乙", CellText(rows[2], "D3"));
        Assert.Equal("丙", CellText(rows[0], "B1"));
        // 过道列随整表镜像到物理 C 列（正常第 3 列 D → 镜像 C）。
        for (var r = 0; r < 4; r++)
            Assert.Null(CellText(rows[r], "C" + (r + 1)), $"C{r + 1} 是过道列，不应写任何学生");
        Assert.Null(CellText(rows[2], "A3"), "第 3 行 A 列不应有人（右护法列已镜像到 F）");
        Assert.Null(CellText(rows[2], "F3"));
        // 列宽随整列镜像：正常 [11,15,15,3,15,11] → 倒转 [11,15,3,15,15,11]。
        var bottomWidths = string.Join(",", bottom.Sheet.Root!.Element(Ns + "cols")!.Elements(Ns + "col").Select(c => c.Attribute("width")!.Value));
        Assert.Equal("11.0,15.0,3.0,15.0,15.0,11.0", bottomWidths, "倒转后过道列应镜像到 C 列（宽 3.0），护法列仍在两端（宽 11.0）");
        // 样式：所有有名字的座位/护法都是正向样式 2，讲台样式 1，且无任何旋转。
        Assert.Equal("1", CellStyle(rows[3], "B4"));
        foreach (var (row, cell) in new[] { (rows[3], "A4"), (rows[3], "F4"), (rows[2], "E3"), (rows[2], "D3"), (rows[0], "B1") })
            Assert.Equal("2", CellStyle(row, cell), $"{cell} 应为正向样式 s=2");
        AssertNoTextRotation(bottom);
    }

    [ClassPilotTest]
    public static void V116_座位预览与导出共用倒转映射且不再旋转文字()
    {
        var windowSource = ReadSource("Views", "SeatChartWindow.xaml.cs");
        var xaml = ReadSource("Views", "SeatChartWindow.xaml");
        var exporterSource = ReadSource("Core", "Seating", "SeatChartExporter.cs");
        var logicSource = ReadSource("Core", "Seating", "SeatChart.cs");
        // 预览：行、列都走 SeatChartLogic 的公共映射；不再给文字加 RotateTransform(180)。
        Assert.True(windowSource.Contains("SeatChartLogic.MapDisplayRow(normalRow, totalRows, flip)", StringComparison.Ordinal), "预览行映射应调用公共 MapDisplayRow");
        Assert.True(windowSource.Contains("SeatChartLogic.MapDisplayCol(normalCol, totalCols, flip)", StringComparison.Ordinal), "预览列映射应调用公共 MapDisplayCol");
        Assert.False(windowSource.Contains("new RotateTransform(180)", StringComparison.Ordinal), "预览不得再旋转文字 180°");
        Assert.False(windowSource.Contains("LayoutTransform", StringComparison.Ordinal), "预览座位文字不应设置 LayoutTransform 翻转");
        Assert.True(windowSource.Contains("MapRow(podiumRows - 1)", StringComparison.Ordinal), "预览讲台行应随整表映射到最底行");
        // 导出：复用同一映射；不再输出 textRotation="180"，也没有任何旋转样式。
        Assert.True(exporterSource.Contains("SeatChartLogic.MapDisplayRow(normalRow, totalRows, cfg.PodiumAtBottom)", StringComparison.Ordinal), "导出应复用公共 MapDisplayRow");
        Assert.True(exporterSource.Contains("SeatChartLogic.MapDisplayCol(normalCol, totalCols, cfg.PodiumAtBottom)", StringComparison.Ordinal), "导出应复用公共 MapDisplayCol");
        Assert.False(exporterSource.Contains("textRotation", StringComparison.Ordinal), "导出器源码不应再包含 textRotation");
        Assert.True(logicSource.Contains("public static int MapDisplayRow(int normalRow, int totalRows, bool rotated)", StringComparison.Ordinal));
        Assert.True(logicSource.Contains("public static int MapDisplayCol(int normalCol, int totalCols, bool rotated)", StringComparison.Ordinal));
        // 选项文案不再声称“姓名倒转”，明确是整表倒转且文字保持正向。
        Assert.False(xaml.Contains("姓名倒转", StringComparison.Ordinal), "座位表选项不应再写“姓名倒转”");
        Assert.True(xaml.Contains("讲台在纸张下方（整表倒转 180°，文字保持正向）", StringComparison.Ordinal), "选项文案应说明整表倒转、文字正向");
        // 座位表设置项的持久化字段不变（旧配置仍可读取，PodiumAtBottom 默认 false）。
        Assert.True(logicSource.Contains("public bool PodiumAtBottom { get; set; } = false;", StringComparison.Ordinal), "PodiumAtBottom 字段名与默认值不可变，保证旧 settings.json 兼容");
    }

    // =========================================================================
    // 3) 捐赠素材文件夹：入口与说明
    // =========================================================================

    [ClassPilotTest]
    public static void V116_捐赠素材文件夹_入口文案清晰且不再出现旧误导说明()
    {
        var sections = ReadSource("Views", "SettingsWindow.Sections.cs");
        var donateXaml = ReadSource("Views", "DonateWindow.xaml");
        var donateCs = ReadSource("Views", "DonateWindow.xaml.cs");

        // 设置页“支持开发”分区：标题/说明/按钮都讲清楚这是可选的“支持页素材”文件夹。
        Assert.True(sections.Contains("FullRow(\"支持页素材（可选，可忽略）\",", StringComparison.Ordinal), "设置页应把“收款码配置”改为更易懂的“支持页素材（可选，可忽略）”");
        Assert.True(sections.Contains("ActionButton(\"打开捐赠素材文件夹\", () => DonateWindow.OpenDonateFolder(this))", StringComparison.Ordinal), "设置页按钮应改名为“打开捐赠素材文件夹”并复用 DonateWindow.OpenDonateFolder");
        Assert.True(sections.Contains("wechat.png / alipay.png（收款码图片）", StringComparison.Ordinal), "说明应列出 wechat.png / alipay.png 的用途");
        Assert.True(sections.Contains("message.txt（自定义留言）", StringComparison.Ordinal), "说明应提到 message.txt 自定义留言");
        Assert.True(sections.Contains("文件夹为空时自动使用内置素材，对软件功能没有任何影响", StringComparison.Ordinal), "说明应告知为空时使用内置素材、不影响功能");
        Assert.False(sections.Contains("ActionButton(\"打开捐赠文件夹\"", StringComparison.Ordinal), "不应再出现含糊的旧按钮名“打开捐赠文件夹”");
        Assert.False(sections.Contains("作者可以把收款码放到数据目录的 donate 文件夹", StringComparison.Ordinal), "不应再使用面向作者的旧误导说明");
        Assert.True(sections.Contains("private void OpenDonateFolder() => DonateWindow.OpenDonateFolder(this);", StringComparison.Ordinal), "设置页打开文件夹应走统一实现（自动补说明文件）");
        // 设置页“支持开发”分区里不再保留自行拼路径的旧实现。
        var start = sections.IndexOf("private FrameworkElement BuildSupportSection", StringComparison.Ordinal);
        Assert.True(start > 0, "应能找到 BuildSupportSection");
        var tail = sections.Substring(start);
        Assert.False(tail.Contains("System.IO.Path.Combine(AppPaths.Root, \"donate\")", StringComparison.Ordinal), "BuildSupportSection 之后不应再有旧的自建路径实现");

        // 支持页（DonateWindow）：按钮改名、补充说明与提示，但仍使用 U4 要求的自定义幽灵/主按钮样式。
        Assert.True(donateXaml.Contains("Content=\"打开捐赠素材文件夹\"", StringComparison.Ordinal), "支持页按钮应改名为“打开捐赠素材文件夹”");
        Assert.False(donateXaml.Contains("Content=\"打开捐赠文件夹\"", StringComparison.Ordinal), "支持页不应再使用含糊的旧按钮名");
        Assert.True(donateXaml.Contains("ToolTip=\"查看或放置支持页使用的收款码图片（wechat.png / alipay.png）、留言（message.txt）和配图\"", StringComparison.Ordinal), "按钮应有用途提示");
        Assert.True(donateXaml.Contains("放进“捐赠素材文件夹”后重新打开本窗口即可显示（文件夹为空时使用程序内置收款码）", StringComparison.Ordinal), "未配置收款码的提示应指向捐赠素材文件夹并说明内置回退");
        var buttonStart = donateXaml.IndexOf("<StackPanel Orientation=\"Horizontal\" Margin=\"0,16,0,0\">", StringComparison.Ordinal);
        Assert.True(buttonStart > 0, "应能找到支持页底部按钮栏");
        var buttonEnd = donateXaml.IndexOf("</StackPanel>", buttonStart, StringComparison.Ordinal);
        var buttons = donateXaml.Substring(buttonStart, buttonEnd - buttonStart);
        Assert.True(buttons.Contains("Donate.Ghost", StringComparison.Ordinal), "打开捐赠素材文件夹应保持 Donate.Ghost 样式（U4 回归）");
        Assert.True(buttons.Contains("Donate.Primary", StringComparison.Ordinal), "关闭按钮应保持 Donate.Primary 样式（U4 回归）");

        // 代码：目录仍是 %APPDATA%\ClassPilot\donate；首次打开写入说明文件，不覆盖已有文件；设置页与支持页共用入口。
        Assert.True(donateCs.Contains("public static string DonateDir => Path.Combine(AppPaths.Root, \"donate\");", StringComparison.Ordinal), "捐赠素材文件夹路径应保持 <Root>\\donate");
        Assert.True(donateCs.Contains("public const string ReadmeFileName = \"说明.txt\";", StringComparison.Ordinal), "应在文件夹内提供 说明.txt");
        Assert.True(donateCs.Contains("public static string EnsureDonateFolder()", StringComparison.Ordinal), "应有 EnsureDonateFolder 确保目录与说明文件存在");
        Assert.True(donateCs.Contains("if (!File.Exists(readme))", StringComparison.Ordinal), "说明文件已存在时不得覆盖用户文件");
        Assert.True(donateCs.Contains("new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)", StringComparison.Ordinal), "说明文件应以带 BOM 的 UTF-8 写入，避免旧版记事本乱码");
        Assert.True(donateCs.Contains("public static void OpenDonateFolder(Window? owner = null)", StringComparison.Ordinal), "应提供共用的 OpenDonateFolder 静态入口");
        Assert.True(donateCs.Contains("wechat.png", StringComparison.Ordinal) && donateCs.Contains("alipay.png", StringComparison.Ordinal) && donateCs.Contains("message.txt", StringComparison.Ordinal), "说明文件内容应列出 wechat.png / alipay.png / message.txt 的用途");
        Assert.True(donateCs.Contains("EnsureDonateFolder();", StringComparison.Ordinal), "打开支持页时应确保素材文件夹与说明文件存在");
        // LoadMemes 只枚举图片，说明.txt 不会污染支持页配图。
        Assert.True(donateCs.Contains("private static bool IsImage(string path)", StringComparison.Ordinal), "IsImage 过滤应保留");
        Assert.True(donateCs.Contains("path.EndsWith(\".png\", StringComparison.OrdinalIgnoreCase)", StringComparison.Ordinal), "配图只识别 png/jpg/jpeg，说明.txt 不会被当作配图");
    }

    // =========================================================================
    // 工具
    // =========================================================================

    private static string ReadSource(params string[] relativeParts)
    {
        var root = TestFileBuilder.TryFindRepoRoot()
                   ?? throw new Exception("找不到仓库根目录（ClassPilot.sln）");
        var path = Path.Combine(new[] { root, "src", "ClassPilot" }.Concat(relativeParts).ToArray());
        if (!File.Exists(path)) throw new Exception("找不到源文件：" + path);
        return File.ReadAllText(path);
    }
}
