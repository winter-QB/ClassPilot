using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ClassPilot.Tests;

/// <summary>
/// v1.16 蓝底白字全仓静态审计回归（用户 debug #2：蓝色按钮/背景上的文字与图案一律白色，后续开发同样遵守）。
/// 纯静态：读取 XAML / 内嵌 CSS / 代码源，不实例化窗口、不依赖注册表或显示环境。
/// 覆盖：
///   1) Theme.xaml 的 Button.Form / Button.Blue 全程（常态 / 悬浮 / 按下 / 禁用）保持浅色前景；
///   2) 全仓 XAML（ClassPilot / ClassPilot.Remote / ClassPilot.Installer）中，凡处于蓝色系背景区域内的文本与控件前景必须为白色 / 半透明白 / 极浅蓝白；
///      蓝底区域内的 Button 必须使用带自定义模板的样式（WPF 默认模板会灰底黑字、悬浮变浅蓝、禁用变灰）；
///   3) 本轮新增窗口（大屏 / 生日庆祝 / 定时传旨 / 值日清单 / 仪表盘值日统计）与远端客户端深蓝标题区的蓝底白字；
///   4) 内嵌网页 CSS（班级小站、手机遥控新/旧页面）中蓝色背景规则的文字颜色为白色；金色主按钮等非蓝底保持原配色；
///   5) code-behind 动态创建的蓝底文字/按钮（大屏、仪表盘统计、聊天气泡+提供方切换、小组积分 +1、首次向导主选项）为白色前景。
/// 判定口径：白色系 = 相对亮度 ≥ 0.5 且 alpha ≥ 0xB0（#FFFFFF、#E6FFFFFF、#CCFFFFFF、#B3FFFFFF、#C7D8F5 等）；浅蓝底（#E8F0FF/#EEF3FF/#EAF1FF）不算“蓝底”，其深蓝字是正常配色。
/// </summary>
public static class RegressionV116BlueWhite
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static string? _srcRoot;

    private enum BgKind { None, Blue, Other }

    private sealed class StyleInfo
    {
        public Dictionary<string, string> Setters { get; } = new(StringComparer.Ordinal);
        public string? BasedOn { get; set; }
    }

    private sealed class WalkContext
    {
        public required Dictionary<string, StyleInfo> DocStyles { get; init; }
        public required Dictionary<string, StyleInfo> GlobalStyles { get; init; }
        public required Dictionary<string, string> Colors { get; init; }
        public List<string> Violations { get; } = new();
        public int TextOnBlue { get; set; }
    }

    // =========================================================================
    // 源文件定位与解析工具
    // =========================================================================

    private static string SrcRoot()
    {
        if (_srcRoot is not null) return _srcRoot;
        var candidates = new List<string>();
        var env = Environment.GetEnvironmentVariable("CLASSPILOT_SOURCE_ROOT");
        if (!string.IsNullOrWhiteSpace(env))
        {
            candidates.Add(env!);
            candidates.Add(Path.Combine(env!, "src"));
        }
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            candidates.Add(dir.FullName);
            candidates.Add(Path.Combine(dir.FullName, "src"));
        }
        foreach (var c in candidates)
        {
            if (File.Exists(Path.Combine(c, "ClassPilot", "Resources", "Theme.xaml")) &&
                Directory.Exists(Path.Combine(c, "ClassPilot.Tests")) &&
                Directory.Exists(Path.Combine(c, "ClassPilot.Remote")))
                return _srcRoot = c;
        }
        throw new InvalidOperationException("找不到 ClassPilot 源码根（src）");
    }

    private static string SrcPath(params string[] parts) => Path.Combine(new[] { SrcRoot() }.Concat(parts).ToArray());

    private static string ReadSource(params string[] parts) => File.ReadAllText(SrcPath(parts));

    private static List<string> XamlFiles()
    {
        var root = SrcRoot();
        var list = new List<string>();
        foreach (var proj in new[] { "ClassPilot", "ClassPilot.Remote", "ClassPilot.Installer" })
        {
            foreach (var f in Directory.EnumerateFiles(Path.Combine(root, proj), "*.xaml", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(root, f).Replace('\\', '/');
                if (rel.Contains("/bin/", StringComparison.Ordinal) || rel.Contains("/obj/", StringComparison.Ordinal)) continue;
                list.Add(f);
            }
        }
        list.Sort(StringComparer.Ordinal);
        return list;
    }

    private static int LineOf(XElement el)
    {
        var info = (IXmlLineInfo)el;
        return info.HasLineInfo() ? info.LineNumber : 0;
    }

    private static string? RefKey(string? markup)
    {
        if (string.IsNullOrWhiteSpace(markup)) return null;
        var m = Regex.Match(markup, @"(?:StaticResource|DynamicResource)\s+([^}\s]+)");
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    private static Dictionary<string, StyleInfo> CollectStyles(XDocument doc)
    {
        var map = new Dictionary<string, StyleInfo>(StringComparer.Ordinal);
        foreach (var st in doc.Descendants().Where(e => e.Name.LocalName == "Style"))
        {
            var key = st.Attribute(X + "Key")?.Value;
            if (string.IsNullOrWhiteSpace(key)) continue;
            var info = new StyleInfo { BasedOn = st.Attribute("BasedOn")?.Value };
            foreach (var setter in st.Elements().Where(e => e.Name.LocalName == "Setter"))
            {
                var p = setter.Attribute("Property")?.Value;
                if (p is null) continue;
                var v = setter.Attribute("Value")?.Value ?? "<element>";
                if (!info.Setters.ContainsKey(p)) info.Setters[p] = v;
            }
            map[key!] = info;
        }
        return map;
    }

    private static Dictionary<string, string> CollectColors(IEnumerable<XDocument> docs)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var doc in docs)
        {
            foreach (var el in doc.Descendants())
            {
                var key = el.Attribute(X + "Key")?.Value;
                if (string.IsNullOrWhiteSpace(key) || map.ContainsKey(key!)) continue;
                if (el.Name.LocalName == "SolidColorBrush")
                {
                    var c = el.Attribute("Color")?.Value;
                    if (!string.IsNullOrWhiteSpace(c)) map[key!] = c!;
                }
                else if (el.Name.LocalName == "Color")
                {
                    var c = el.Value.Trim();
                    if (c.Length > 0) map[key!] = c;
                }
            }
        }
        return map;
    }

    private static Dictionary<string, StyleInfo> BuildGlobalStyles(List<(string File, Dictionary<string, StyleInfo> Styles)> perDoc)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (_, styles) in perDoc)
            foreach (var key in styles.Keys)
                counts[key] = counts.TryGetValue(key, out var n) ? n + 1 : 1;

        var global = new Dictionary<string, StyleInfo>(StringComparer.Ordinal);
        foreach (var (file, styles) in perDoc)
        {
            var name = Path.GetFileName(file);
            var isTheme = name.Equals("Theme.xaml", StringComparison.OrdinalIgnoreCase) ||
                          name.Equals("ToolButtonStyles.xaml", StringComparison.OrdinalIgnoreCase) ||
                          name.Equals("App.xaml", StringComparison.OrdinalIgnoreCase);
            foreach (var (key, info) in styles)
            {
                if (isTheme || counts[key] == 1)
                    if (!global.ContainsKey(key)) global[key] = info;
            }
        }
        return global;
    }

    private static StyleInfo? LookupStyle(Dictionary<string, StyleInfo> doc, Dictionary<string, StyleInfo> global, string? key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        if (doc.TryGetValue(key!, out var d)) return d;
        return global.TryGetValue(key!, out var g) ? g : null;
    }

    private static string? StyleProp(Dictionary<string, StyleInfo> doc, Dictionary<string, StyleInfo> global, string? key, string prop, int depth = 0)
    {
        if (string.IsNullOrEmpty(key) || depth > 8) return null;
        var info = LookupStyle(doc, global, key);
        if (info is null) return null;
        if (info.Setters.TryGetValue(prop, out var v)) return v;
        return StyleProp(doc, global, RefKey(info.BasedOn), prop, depth + 1);
    }

    private static bool StyleChainHasTemplate(Dictionary<string, StyleInfo> doc, Dictionary<string, StyleInfo> global, string? key, int depth = 0)
    {
        if (string.IsNullOrEmpty(key) || depth > 8) return false;
        var info = LookupStyle(doc, global, key);
        if (info is null) return false;
        if (info.Setters.ContainsKey("Template")) return true;
        return StyleChainHasTemplate(doc, global, RefKey(info.BasedOn), depth + 1);
    }

    // =========================================================================
    // 颜色工具（白色系 / 蓝色系判定）
    // =========================================================================

    private static string? ResolveRaw(string? raw, Dictionary<string, string> colors, int depth = 0)
    {
        if (raw is null || depth > 6) return null;
        var s = raw.Trim();
        if (s.Length == 0) return null;
        if (s.StartsWith("{", StringComparison.Ordinal))
        {
            var key = RefKey(s);
            if (key is not null && colors.TryGetValue(key, out var inner)) return ResolveRaw(inner, colors, depth + 1);
            return null;
        }
        return s;
    }

    private static (int A, int R, int G, int B)? ToArgb(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var s = value.Trim();
        if (s.StartsWith('#'))
        {
            var h = s[1..];
            if (h.Length == 3) h = string.Concat(h.Select(c => new string(c, 2)));
            else if (h.Length == 4) h = string.Concat(h.Select(c => new string(c, 2)));
            if (h.Length == 6) h = "FF" + h;
            if (h.Length != 8) return null;
            if (!int.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return null;
            return ((v >> 24) & 0xFF, (v >> 16) & 0xFF, (v >> 8) & 0xFF, v & 0xFF);
        }
        return s.ToLowerInvariant() switch
        {
            "white" => (255, 255, 255, 255),
            "black" => (255, 0, 0, 0),
            "transparent" => (0, 0, 0, 0),
            "gray" or "grey" => (255, 128, 128, 128),
            "royalblue" => (255, 65, 105, 225),
            "slategray" => (255, 112, 128, 144),
            "navy" => (255, 0, 0, 128),
            _ => null
        };
    }

    private static double Channel(int v)
    {
        var c = v / 255.0;
        return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }

    private static double Luminance(int r, int g, int b) => 0.2126 * Channel(r) + 0.7152 * Channel(g) + 0.0722 * Channel(b);

    /// <summary>蓝色系（强蓝 / 深海军蓝）；浅蓝白底（#E8F0FF/#EEF3FF/#EAF1FF 等，R ≥ 0xB8）不算。</summary>
    private static bool IsBlueRgb(int r, int g, int b)
    {
        var strong = b - r >= 25 && b >= 70 && r < 0xB8 && g < 0xD0;
        var navy = b - r >= 18 && b >= 40 && b <= 100 && r < 60 && b > g;
        return strong || navy;
    }

    private static BgKind ClassifyBgColor(string? raw, Dictionary<string, string> colors)
    {
        var resolved = ResolveRaw(raw, colors);
        if (resolved is null) return BgKind.None;
        var c = ToArgb(resolved);
        if (c is null) return BgKind.None;
        if (c.Value.A < 0xB0) return BgKind.None; // 半透明叠加 / 轻着色不改变底色归属
        return IsBlueRgb(c.Value.R, c.Value.G, c.Value.B) ? BgKind.Blue : BgKind.Other;
    }

    private static BgKind ClassifyPropertyBrush(XElement propEl, Dictionary<string, string> colors)
    {
        var found = BgKind.None;
        foreach (var d in propEl.Descendants())
        {
            string? raw = null;
            if (d.Name.LocalName is "GradientStop" or "SolidColorBrush") raw = d.Attribute("Color")?.Value;
            if (raw is null) continue;
            var k = ClassifyBgColor(raw, colors);
            if (k == BgKind.Blue) return BgKind.Blue;
            if (k == BgKind.Other) found = BgKind.Other;
        }
        return found;
    }

    private static bool IsLightForeground(string? raw, Dictionary<string, string> colors)
    {
        if (raw is null) return false;
        var resolved = ResolveRaw(raw, colors);
        if (resolved is null)
        {
            // {Binding}/{TemplateBinding}/{x:Static} 等运行时决定的前景：无法静态判定，不误报
            return raw.Contains("Binding", StringComparison.Ordinal) || raw.Contains("x:Static", StringComparison.Ordinal);
        }
        var c = ToArgb(resolved);
        if (c is null) return false;
        if (c.Value.A < 0xB0) return false;
        return Luminance(c.Value.R, c.Value.G, c.Value.B) >= 0.5;
    }

    // =========================================================================
    // XAML 蓝底区域审计
    // =========================================================================

    private static void Walk(XElement el, string rel, WalkContext ctx, BgKind bg, string? inlineFg)
    {
        var ln = el.Name.LocalName;
        if (string.IsNullOrEmpty(ln)) return;

        // 属性元素（Window.Resources / Border.Effect / Grid.Background / LinearGradientBrush...）：不是可见元素本身
        if (ln.Contains('.'))
        {
            foreach (var ch in el.Elements()) Walk(ch, rel, ctx, bg, null);
            return;
        }

        var styleKey = RefKey(el.Attribute("Style")?.Value);
        var localBg = el.Attribute("Background")?.Value;
        var bgRaw = localBg ?? StyleProp(ctx.DocStyles, ctx.GlobalStyles, styleKey, "Background");
        var kind = ClassifyBgColor(bgRaw, ctx.Colors);
        if (kind != BgKind.None) bg = kind;

        // 属性元素写法的 Background（如 <Grid.Background><LinearGradientBrush>...）
        foreach (var prop in el.Elements().Where(e => e.Name.LocalName.EndsWith(".Background", StringComparison.Ordinal)))
        {
            var pk = ClassifyPropertyBrush(prop, ctx.Colors);
            if (pk != BgKind.None) bg = pk;
        }

        // 自带白/浅色模板的输入类控件：其内部文字不在蓝底上
        if (ln is "TextBox" or "PasswordBox" or "RichTextBox" or "ComboBox" or "DatePicker" or "ListBox" or "DataGrid" or "Calendar")
        {
            if (kind != BgKind.Blue) bg = BgKind.Other;
        }

        var isText = ln is "TextBlock" or "Label" or "Run" or "Span" or "Hyperlink" or "Button" or "RadioButton" or "CheckBox" or "ToggleButton" or "ListBoxItem" or "ComboBoxItem" or "TabItem";
        string? effectiveFg = null;
        if (isText)
        {
            var localFg = el.Attribute("Foreground")?.Value ?? el.Attribute("TextElement.Foreground")?.Value;
            var styleFg = StyleProp(ctx.DocStyles, ctx.GlobalStyles, styleKey, "Foreground");
            var fgRaw = localFg ?? styleFg;
            if (fgRaw is null && ln is "Run" or "Span" or "Hyperlink") fgRaw = inlineFg;
            // Theme.xaml 的隐式 TextBlock 样式（Text.Base）与 WPF 按钮/复选框主题样式都显式设了深色前景，优先于祖先继承
            effectiveFg = fgRaw ?? (ln == "TextBlock" ? "#1F2329" : "#000000");
            if (bg == BgKind.Blue)
            {
                ctx.TextOnBlue++;
                if (!IsLightForeground(effectiveFg, ctx.Colors))
                {
                    var text = (el.Attribute("Content")?.Value ?? el.Value ?? string.Empty).Trim();
                    if (text.Length > 30) text = text[..30] + "…";
                    ctx.Violations.Add($"{rel}:{LineOf(el)} <{ln}> 蓝底上出现非白色前景 fg={effectiveFg} text=\"{text}\"");
                }
            }
        }

        if (ln == "Button" && bg == BgKind.Blue)
        {
            // 蓝底区域里的按钮必须使用带自定义模板的样式：WPF 默认模板会灰底黑字、悬浮/按下变浅蓝、禁用强制灰字
            if (!StyleChainHasTemplate(ctx.DocStyles, ctx.GlobalStyles, styleKey))
            {
                var text = (el.Attribute("Content")?.Value ?? string.Empty).Trim();
                ctx.Violations.Add($"{rel}:{LineOf(el)} <Button> 蓝底区域里的按钮未使用带自定义模板的样式（默认 WPF 模板会灰底黑字 / 悬浮浅蓝 / 禁用灰字） text=\"{text}\" style={styleKey ?? "无"}");
            }
        }

        var childInline = ln is "TextBlock" or "Span" or "Label" or "Hyperlink" ? effectiveFg : null;
        foreach (var ch in el.Elements()) Walk(ch, rel, ctx, bg, childInline);
    }

    private static List<string> AuditAllXaml(out int textOnBlue, out int scannedFiles)
    {
        var root = SrcRoot();
        var files = XamlFiles();
        scannedFiles = files.Count;
        var docs = files.Select(f => (File: f, Doc: XDocument.Load(f, LoadOptions.SetLineInfo))).ToList();
        var colors = CollectColors(docs.Select(x => x.Doc));
        var perDoc = docs.Select(x => (x.File, Styles: CollectStyles(x.Doc))).ToList();
        var global = BuildGlobalStyles(perDoc);
        var violations = new List<string>();
        var totalText = 0;
        for (var i = 0; i < docs.Count; i++)
        {
            var rel = Path.GetRelativePath(root, docs[i].File).Replace('\\', '/');
            var ctx = new WalkContext { DocStyles = perDoc[i].Styles, GlobalStyles = global, Colors = colors };
            Walk(docs[i].Doc.Root!, rel, ctx, BgKind.None, null);
            violations.AddRange(ctx.Violations);
            totalText += ctx.TextOnBlue;
        }
        textOnBlue = totalText;
        return violations;
    }

    // =========================================================================
    // 1. 主题蓝按钮样式
    // =========================================================================

    [ClassPilotTest(Name = "v1.16 主题蓝按钮 Button.Form / Button.Blue 常态·悬浮·按下·禁用全程白字")]
    public static void 主题蓝按钮样式_全状态白字()
    {
        var themePath = SrcPath("ClassPilot", "Resources", "Theme.xaml");
        var doc = XDocument.Load(themePath, LoadOptions.SetLineInfo);
        var styles = CollectStyles(doc);

        Assert.True(styles.ContainsKey("Button.Form"), "Theme.xaml 应有 Button.Form 样式");
        Assert.Equal("White", styles["Button.Form"].Setters["Foreground"]);
        Assert.True(styles["Button.Form"].Setters["Background"].Contains("Brush.Brand", StringComparison.Ordinal), "Button.Form 应为品牌蓝底");
        foreach (var key in new[] { "IsMouseOver", "IsPressed" })
        {
            var trigger = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Trigger" && e.Attribute("Property")?.Value == key && e.Ancestors().Any(a => a.Name.LocalName == "Style" && a.Attribute(X + "Key")?.Value == "Button.Form"));
            Assert.NotNull(trigger, $"Button.Form 应有 {key} 触发器");
            var bg = trigger!.Elements().FirstOrDefault(s => s.Name.LocalName == "Setter" && s.Attribute("Property")?.Value == "Background");
            Assert.NotNull(bg, $"Button.Form {key} 触发器应切换蓝底（BrandHover/BrandPressed）");
            Assert.True(bg!.Attribute("Value")!.Value.Contains("Brush.Brand", StringComparison.Ordinal), $"Button.Form {key} 背景应仍为蓝色系 Brand 资源");
            Assert.Null(trigger.Elements().FirstOrDefault(s => s.Name.LocalName == "Setter" && s.Attribute("Property")?.Value == "Foreground"), $"Button.Form {key} 不应把前景改回深色");
        }
        // 模板内容器必须绑定 Foreground，避免继承系统黑字
        var formEl = doc.Descendants().First(e => e.Name.LocalName == "Style" && e.Attribute(X + "Key")?.Value == "Button.Form");
        Assert.True(formEl.ToString().Contains("TextElement.Foreground=\"{TemplateBinding Foreground}\"", StringComparison.Ordinal), "Button.Form 模板的 ContentPresenter 应绑定 Foreground");

        Assert.True(styles.ContainsKey("Button.Blue"), "Theme.xaml 应有 v1.16 新增的 Button.Blue 扁平蓝按钮样式");
        Assert.Equal("White", styles["Button.Blue"].Setters["Foreground"]);
        Assert.Equal("#317FFF", styles["Button.Blue"].Setters["Background"]);
        Assert.True(styles["Button.Blue"].Setters.ContainsKey("Template"), "Button.Blue 必须自带 ControlTemplate");
        var blueEl = doc.Descendants().First(e => e.Name.LocalName == "Style" && e.Attribute(X + "Key")?.Value == "Button.Blue");
        var blueTriggers = blueEl.Descendants().Where(e => e.Name.LocalName == "Trigger").ToList();
        Assert.True(blueTriggers.Count >= 3, "Button.Blue 应覆盖悬浮 / 按下 / 禁用三种状态");
        foreach (var t in blueTriggers)
        {
            var prop = t.Attribute("Property")?.Value;
            var setters = t.Elements().Where(e => e.Name.LocalName == "Setter").ToList();
            Assert.False(setters.Any(s => string.Equals(s.Attribute("Property")?.Value, "Foreground", StringComparison.Ordinal)), $"Button.Blue {prop} 不应把前景改为灰色/深色");
            if (prop is "IsMouseOver" or "IsPressed")
            {
                var bg = setters.FirstOrDefault(s => string.Equals(s.Attribute("Property")?.Value, "Background", StringComparison.Ordinal));
                Assert.NotNull(bg, $"Button.Blue {prop} 应保持蓝底");
                var argb = ToArgb(bg!.Attribute("Value")?.Value);
                Assert.True(argb is not null && argb.Value.A >= 0xB0 && IsBlueRgb(argb.Value.R, argb.Value.G, argb.Value.B), $"Button.Blue {prop} 的背景仍应为不透明蓝色系（实际 {bg.Attribute("Value")?.Value}）");
            }
        }
        // 幽灵按钮不继承蓝底
        Assert.True(styles.ContainsKey("Button.FormGhost"));
        Assert.False(styles["Button.FormGhost"].Setters.Values.Any(v => v.Contains("Brush.Brand", StringComparison.Ordinal)), "Button.FormGhost 不应引用品牌蓝底/蓝字");
        Assert.Equal("White", styles["Button.Blue"].Setters["Foreground"]);
    }

    // =========================================================================
    // 2. 全仓 XAML 蓝底区域审计
    // =========================================================================

    [ClassPilotTest(Name = "v1.16 全仓 XAML 蓝底区域：文字/图标前景为白色系，蓝底按钮均带自定义模板")]
    public static void 全仓XAML_蓝底区域文字与按钮必须白色()
    {
        var violations = AuditAllXaml(out var textOnBlue, out var scannedFiles);
        Assert.True(scannedFiles >= 45, $"应扫描到至少 45 个 XAML 文件（实际 {scannedFiles}）");
        Assert.True(textOnBlue >= 60, $"审计器应实际命中蓝底上的大量文本，避免空跑通过（实际 {textOnBlue}）");
        Assert.True(violations.Count == 0, "蓝底白字审计发现以下问题（蓝色系背景上的文字/按钮前景不是白色系）：\n" + string.Join("\n", violations));
    }

    // =========================================================================
    // 3. 本轮新增窗口 / 深蓝标题区窗口
    // =========================================================================

    private static XDocument LoadXaml(params string[] parts) => XDocument.Load(SrcPath(parts), LoadOptions.SetLineInfo);

    private static void AssertAllHexForegroundsLight(XDocument doc, string rel)
    {
        var dark = new List<string>();
        foreach (var el in doc.Descendants())
        {
            var fg = el.Attribute("Foreground")?.Value;
            if (fg is null || !fg.StartsWith('#')) continue;
            if (!IsLightForeground(fg, new Dictionary<string, string>())) dark.Add($"{rel}:{LineOf(el)} {fg} ({el.Name.LocalName})");
        }
        Assert.True(dark.Count == 0, "以下十六进制前景不够浅，不满足蓝底白字：\n" + string.Join("\n", dark));
    }

    [ClassPilotTest(Name = "v1.16 新增大屏/生日庆祝/定时传旨/值日清单/仪表盘统计 蓝底白字成对")]
    public static void 新窗口蓝底白字成对()
    {
        // 大屏
        var big = LoadXaml("ClassPilot", "Views", "BigScreenWindow.xaml");
        var bigText = big.ToString();
        Assert.True(bigText.Contains("Background=\"#0A1C49\"", StringComparison.Ordinal), "大屏应使用深蓝底 #0A1C49");
        AssertAllHexForegroundsLight(big, "BigScreenWindow.xaml");
        Assert.True(big.Descendants().Any(e => e.Name.LocalName == "Style" && e.Attribute(X + "Key")?.Value == "CardLabel" && e.Elements().Any(s => s.Attribute("Property")?.Value == "Foreground" && s.Attribute("Value")?.Value == "#F2FFFFFF")), "大屏 CardLabel 应为半透明白字");
        // 大屏卡片标题/正文样式（非十六进制资源）应由专用白色系样式承担
        foreach (var key in new[] { "CardLabel", "BadgeText", "StatLabel", "StatValue", "ExitButton", "FooterPill", "PrimaryBigButton" })
            Assert.True(big.Descendants().Any(e => e.Name.LocalName == "Style" && e.Attribute(X + "Key")?.Value == key), $"大屏缺少样式 {key}");

        // 生日庆祝
        var bday = LoadXaml("ClassPilot", "Views", "BirthdayCelebrationWindow.xaml");
        AssertAllHexForegroundsLight(bday, "BirthdayCelebrationWindow.xaml");
        foreach (var c in new[] { "#082468", "#1548B8", "#2F7DF0" })
            Assert.True(bday.ToString().Contains(c, StringComparison.Ordinal), $"生日庆祝背景渐变应包含蓝色 {c}");

        // 定时传旨 / 消息模板
        var decree = LoadXaml("ClassPilot", "Views", "ScheduledDecreeWindow.xaml");
        // 注：该窗口白底卡片上有大量深色字（#12305A/#1D4ED8/#C0392B 等），不能用“全文件十六进制前景必须浅色”的粗暴断言；
        // 蓝底区域（#12305A 头部、BlueButton、ItemStyle 选中态）由全仓遍历审计 + 下方专项断言共同兜底。
        var decreeText = decree.ToString();
        Assert.True(decreeText.Contains("x:Key=\"BlueButton\"", StringComparison.Ordinal) && decreeText.Contains("x:Key=\"ItemStyle\"", StringComparison.Ordinal), "定时传旨应有 BlueButton 与 ItemStyle 样式");
        var blueBtn = decree.Descendants().First(e => e.Name.LocalName == "Style" && e.Attribute(X + "Key")?.Value == "BlueButton");
        Assert.True(blueBtn.Elements().Any(s => s.Attribute("Property")?.Value == "Foreground" && s.Attribute("Value")?.Value == "White"), "BlueButton 应为白字");
        var itemStyle = decree.Descendants().First(e => e.Name.LocalName == "Style" && e.Attribute(X + "Key")?.Value == "ItemStyle");
        var selectedTriggers = itemStyle.Descendants().Where(e => e.Name.LocalName == "Trigger" && e.Attribute("Property")?.Value == "IsSelected").ToList();
        Assert.True(selectedTriggers.Count >= 1, "ItemStyle 应有 IsSelected 触发器");
        Assert.True(selectedTriggers.SelectMany(t => t.Elements()).Any(s => s.Attribute("Property")?.Value == "Foreground" && s.Attribute("Value")?.Value == "White"), "ItemStyle 选中（蓝底）时必须把 Foreground 设为 White");
        // 浅蓝底 SoftButton 是深蓝字（浅底深字，不属于蓝底），必须与蓝底按钮区分
        var soft = decree.Descendants().First(e => e.Name.LocalName == "Style" && e.Attribute(X + "Key")?.Value == "SoftButton");
        Assert.True(soft.Elements().Any(s => s.Attribute("Property")?.Value == "Background" && s.Attribute("Value")?.Value == "#EEF3FF"), "SoftButton 保持浅蓝底");

        // 今日值日清单
        var duty = LoadXaml("ClassPilot", "Views", "DutyChecklistWindow.xaml");
        AssertAllHexForegroundsLight(duty, "DutyChecklistWindow.xaml");
        var card = duty.Descendants().First(e => e.Name.LocalName == "Style" && e.Attribute(X + "Key")?.Value == "ChecklistCard");
        Assert.True(card.Elements().Any(s => s.Attribute("Property")?.Value == "Background" && s.Attribute("Value")?.Value == "{StaticResource Brush.Brand}"), "值日清单的 ChecklistCard 应为品牌蓝底");
        var cardUse = duty.Descendants().First(e => e.Attribute("Style")?.Value == "{StaticResource ChecklistCard}");
        var cardBlocks = cardUse.Descendants().Where(e => e.Name.LocalName is "TextBlock" or "ProgressBar").ToList();
        Assert.True(cardBlocks.Count >= 4, "ChecklistCard 内应有标题/组名/进度/进度条");
        foreach (var b in cardBlocks)
            Assert.True(IsLightForeground(b.Attribute("Foreground")?.Value, new Dictionary<string, string>()), $"{b.Name.LocalName} 在蓝底 ChecklistCard 内必须显式设为白色前景");

        // 仪表盘：本学期值日统计（蓝底白字卡片）
        var dash = LoadXaml("ClassPilot", "Views", "DashboardWindow.xaml");
        var statsCard = dash.Descendants().First(e => e.Attribute(X + "Name")?.Value == "DutyStatsCard");
        Assert.True(statsCard.Attribute("Background")?.Value == "{StaticResource Brush.Brand}", "值日统计卡片应为品牌蓝底");
        var statsBlocks = statsCard.Descendants().Where(e => e.Name.LocalName == "TextBlock").ToList();
        Assert.True(statsBlocks.Count >= 4, "值日统计卡片应有标题/范围/空态说明/口径说明");
        foreach (var b in statsBlocks)
            Assert.True(IsLightForeground(b.Attribute("Foreground")?.Value, new Dictionary<string, string>()), "值日统计卡片内所有 TextBlock（蓝底）必须显式白色前景");

        // 大屏抽签（整窗深蓝）与今日收尾：原先偏暗的灰蓝 (#7287A7/#8FA8CC) 与青色 (#67D7FF) 文字改为白色 / 半透明白
        foreach (var rel in new[] { "BigPickWindow.xaml", "EndOfDayWindow.xaml" })
        {
            var text = File.ReadAllText(SrcPath("ClassPilot", "Views", rel));
            Assert.False(text.Contains("#7287A7", StringComparison.OrdinalIgnoreCase) || text.Contains("#8FA8CC", StringComparison.OrdinalIgnoreCase) || text.Contains("#67D7FF", StringComparison.OrdinalIgnoreCase),
                $"{rel} 深蓝底上的偏暗灰蓝/青色文字应改为白色或半透明白");
        }
        var bigPick = LoadXaml("ClassPilot", "Views", "BigPickWindow.xaml");
        AssertAllHexForegroundsLight(bigPick, "BigPickWindow.xaml");
    }

    [ClassPilotTest(Name = "v1.16 远端客户端（ClassPilot.Remote）深蓝标题区：所有按钮蓝底白字且使用蓝按钮模板")]
    public static void 远端客户端_深蓝标题区按钮蓝底白字()
    {
        var app = LoadXaml("ClassPilot.Remote", "App.xaml");
        var appStyles = CollectStyles(app);
        Assert.True(appStyles.ContainsKey("BlueButton"), "远端 App.xaml 应提供 BlueButton 样式");
        Assert.Equal("White", appStyles["BlueButton"].Setters["Foreground"]);
        Assert.True(appStyles["BlueButton"].Setters.ContainsKey("Template"), "BlueButton 必须自带 ControlTemplate");

        foreach (var file in new[] { "MainWindow.xaml", "ControlPanel.xaml", "AlertWindow.xaml" })
        {
            var doc = LoadXaml("ClassPilot.Remote", file);
            var blueButtons = doc.Descendants().Where(e =>
            {
                if (e.Name.LocalName != "Button") return false;
                var bg = e.Attribute("Background")?.Value;
                var c = ToArgb(bg);
                return c is not null && c.Value.A >= 0xB0 && IsBlueRgb(c.Value.R, c.Value.G, c.Value.B);
            }).ToList();
            Assert.True(blueButtons.Count >= 1, $"{file} 应至少包含一个蓝底按钮");
            foreach (var b in blueButtons)
            {
                Assert.Equal("{StaticResource BlueButton}", b.Attribute("Style")?.Value, $"{file}:{LineOf(b)} 蓝底按钮必须使用 BlueButton 模板（不要用默认 WPF 模板）");
                var fg = b.Attribute("Foreground")?.Value ?? StyleProp(new Dictionary<string, StyleInfo>(), appStyles, "BlueButton", "Foreground");
                Assert.True(IsLightForeground(fg, new Dictionary<string, string>()), $"{file}:{LineOf(b)} 蓝底按钮前景应为白色（实际 {fg}）");
            }
        }

        // 主窗口深蓝标题区：所有文字均为白色 / 极浅蓝白（原 6 个灰色默认按钮已改为 HeaderBlueButton/BlueButton）
        var main = LoadXaml("ClassPilot.Remote", "MainWindow.xaml");
        var header = main.Descendants().First(e => e.Name.LocalName == "Border" && e.Attribute("Background")?.Value == "#12305A");
        var headerButtons = header.Descendants().Where(e => e.Name.LocalName == "Button").ToList();
        Assert.True(headerButtons.Count >= 7, $"深蓝标题区应有连接按钮 + 6 个快捷按钮等（实际 {headerButtons.Count}）");
        Assert.True(headerButtons.All(b => b.Attribute("Style")?.Value == "{StaticResource BlueButton}"), "深蓝标题区里的全部按钮都应使用 BlueButton 样式（蓝底白字）");
        var headerTexts = header.Descendants().Where(e => e.Name.LocalName is "TextBlock" or "CheckBox").ToList();
        foreach (var t in headerTexts)
        {
            var fg = t.Attribute("Foreground")?.Value;
            Assert.True(IsLightForeground(fg, new Dictionary<string, string>()), $"MainWindow.xaml:{LineOf(t)} 深蓝标题区的文字应显式设为白色系（实际 {fg}）");
        }
    }

    // =========================================================================
    // 4. 内嵌网页 CSS（班级小站 / 手机遥控页面）
    // =========================================================================

    private static readonly string[] StrongBlueTokens =
    {
        "#317fff", "#3d7df0", "#2f6bff", "#2563eb", "#1d4ed8", "#6ea8ff", "#4a8cff", "#0a1e4a", "#06122e", "#0c2a6b",
        "#1547b8", "#17408f", "#0c2357", "#12305a", "#0e2448", "#0c2a6b", "#0f327c", "#071638"
    };

    private static bool ContainsBlueColor(string cssValue)
    {
        var v = cssValue.ToLowerInvariant();
        if (v.Contains("gradient", StringComparison.Ordinal))
        {
            foreach (Match m in Regex.Matches(v, @"#[0-9a-f]{6}\b"))
                if (StrongBlueTokens.Contains(m.Value)) return true;
            return false;
        }
        if (v.Contains("linear-gradient", StringComparison.Ordinal) || v.Contains("radial-gradient", StringComparison.Ordinal))
        {
            foreach (Match m in Regex.Matches(v, @"#[0-9a-f]{6}\b"))
                if (StrongBlueTokens.Contains(m.Value)) return true;
            return false;
        }
        foreach (Match m in Regex.Matches(v, @"#[0-9a-f]{6}\b"))
        {
            var h = m.Value;
            if (StrongBlueTokens.Contains(h)) return true;
            var argb = ToArgb(h);
            if (argb is not null && IsBlueRgb(argb.Value.R, argb.Value.G, argb.Value.B) && argb.Value.R < 0x6E) return true;
        }
        // rgba(49,127,255,..) / rgba(5,18,52,..) 之类的蓝色
        foreach (Match m in Regex.Matches(v, @"rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)"))
        {
            var r = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var g = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            var b = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            if (IsBlueRgb(r, g, b)) return true;
        }
        return false;
    }

    private static bool IsLightCssColor(string cssValue)
    {
        var v = cssValue.ToLowerInvariant();
        if (v.Contains("white", StringComparison.Ordinal)) return true;
        foreach (Match m in Regex.Matches(v, @"#[0-9a-f]{3,8}\b"))
        {
            var argb = ToArgb(m.Value);
            if (argb is null) continue;
            if (argb.Value.A >= 0xB0 && Luminance(argb.Value.R, argb.Value.G, argb.Value.B) >= 0.5) return true;
        }
        foreach (Match m in Regex.Matches(v, @"rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)"))
        {
            var r = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var g = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            var b = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            if (Luminance(r, g, b) >= 0.5) return true;
        }
        return false;
    }

    private static List<string> CssBlueRulesWithDarkText(string source)
    {
        var results = new List<string>();
        foreach (Match m in Regex.Matches(source, @"(?<sel>[^{}]+)\{(?<body>[^{}]*)\}"))
        {
            var body = m.Groups["body"].Value;
            if (!Regex.IsMatch(body, @"(?:^|;)\s*(?:background|background-color|color)\s*:")) continue;
            var bg = Regex.Match(body, @"(?:^|;)\s*background(?:-color)?\s*:\s*([^;]+)");
            if (!bg.Success) continue;
            if (!ContainsBlueColor(bg.Groups[1].Value)) continue;
            var color = Regex.Match(body, @"(?:^|;)\s*color\s*:\s*([^;]+)");
            if (!color.Success) continue; // 未显式设色：继承 body 的白色（下方另有断言 body 为白字）
            if (!IsLightCssColor(color.Groups[1].Value))
            {
                var sel = Regex.Replace(m.Groups["sel"].Value, @"\s+", " ").Trim();
                if (sel.Length > 70) sel = "…" + sel[^70..];
                results.Add($"{sel} => background:{bg.Groups[1].Value.Trim()} color:{color.Groups[1].Value.Trim()}");
            }
        }
        return results;
    }

    [ClassPilotTest(Name = "v1.16 内嵌网页 CSS：蓝色背景规则的前景为白色（班级小站 / 手机遥控页面）")]
    public static void 内嵌网页CSS_蓝底文字为白色()
    {
        // 班级小站：深蓝主题 + 白字；金色主按钮 .btn-primary 是金底深蓝字（不是蓝底），不应被误伤
        var site = ReadSource("ClassPilot", "Core", "ClassSite", "ClassSiteAssets.Css.cs");
        var siteRules = CssBlueRulesWithDarkText(site);
        Assert.True(siteRules.Count == 0, "ClassSiteAssets.Css.cs 中以下蓝底规则的文字不是白色：\n" + string.Join("\n", siteRules));
        Assert.True(Regex.IsMatch(site, @"body\{[^}]*color:#fff;background:#0a1e4a"), "班级小站 body 应为深蓝底 + 白字（白色是未显式设色规则的继承来源）");
        Assert.True(site.Contains(".avatar{", StringComparison.Ordinal) && Regex.IsMatch(site, @"\.avatar\{[^}]*color:#fff"), "班级小站头像（蓝紫渐变底）文字必须为白色");
        Assert.True(site.Contains(".brand-dot{", StringComparison.Ordinal) && site.Contains("background:linear-gradient(135deg,#3b82f6,#1d4ed8)", StringComparison.Ordinal), "班级小站 .brand-dot 为蓝色渐变底，文字继承 body 白色");
        // 金色主按钮保持金底深蓝字（用户规则只针对蓝底；金底深字对比度足够）
        Assert.True(Regex.IsMatch(site, @"\.btn-primary\{[^}]*color:#10214E"), "金色 .btn-primary 应保持深蓝字（非蓝底，不应改白）");
        // HTML builder / JS 内联头像渐变：使用 class="avatar"（白字）
        var htmlBuilder = ReadSource("ClassPilot", "Core", "ClassSite", "ClassSiteHtmlBuilder.cs");
        Assert.True(htmlBuilder.Contains("class=\\\"avatar ", StringComparison.Ordinal), "HTML builder 头像应使用 avatar 类（白字）");
        var js = ReadSource("ClassPilot", "Core", "ClassSite", "ClassSiteAssets.Js.cs");
        Assert.True(js.Contains("class=\"avatar ", StringComparison.Ordinal), "JS 动态头像应使用 avatar 类（白字）");

        // 手机遥控（新版 / 旧版兼容页）：蓝色 header / button.primary / 传旨附件确认按钮均白字
        foreach (var (file, label) in new[] { ("RemotePage.cs", "新版手机遥控页"), ("RemoteLegacyPage.cs", "旧版手机遥控兼容页") })
        {
            var src = ReadSource("ClassPilot", "Core", "Remote", file);
            var rules = CssBlueRulesWithDarkText(src);
            Assert.True(rules.Count == 0, $"{label} {file} 中以下蓝底规则的文字不是白色：\n" + string.Join("\n", rules));
            Assert.True(Regex.IsMatch(src, @"button\.primary\s*\{[^}]*background:#317fff;\s*color:#fff"), $"{label} 的 button.primary 应为蓝底白字");
        }
        var remote = ReadSource("ClassPilot", "Core", "Remote", "RemotePage.cs");
        Assert.True(Regex.IsMatch(remote, @"header\s*\{[^}]*linear-gradient\(135deg,#317fff,#6ea8ff\);\s*color:#fff"), "手机遥控页 header 为蓝色渐变底 + 白字");
        // 值日拍照结果条：红/绿浅底 + 深色字（非蓝底），保持原配色
        Assert.True(remote.Contains("result.style.background = \"#ffecec\"; result.style.color = \"#d92d20\";", StringComparison.Ordinal), "值日拍照失败条应保持浅红底红字");
        Assert.True(remote.Contains("result.style.background = \"#ecfdf3\"; result.style.color = \"#067647\";", StringComparison.Ordinal), "值日拍照成功条应保持浅绿底绿字");
    }

    // =========================================================================
    // 5. code-behind 动态创建的蓝底文字 / 按钮
    // =========================================================================

    [ClassPilotTest(Name = "v1.16 code-behind 动态蓝底：文字白色、蓝按钮用自定义模板")]
    public static void 动态蓝底文字与按钮_必须白色()
    {
        // 大屏：动态生成的卡片文字全部白色；文件内不得出现黑色前景
        var big = ReadSource("ClassPilot", "Views", "BigScreenWindow.xaml.cs");
        Assert.False(Regex.IsMatch(big, @"Foreground\s*=\s*(Brushes\.Black|Colors\.Black|#000000)"), "BigScreenWindow.xaml.cs 不应出现黑色前景");
        Assert.True(big.Contains("private static SolidColorBrush White(byte alpha)", StringComparison.Ordinal) && big.Contains("Color.FromArgb(alpha, 255, 255, 255)", StringComparison.Ordinal), "大屏动态文字应通过 White(alpha) 生成白色/半透明白");
        Assert.True(big.Contains("Foreground = Brushes.White", StringComparison.Ordinal) && big.Contains("Foreground = White(0xCC)", StringComparison.Ordinal), "大屏动态文字应为白色 / 半透明白");

        // 仪表盘本学期值日统计：动态表格单元必须白色
        var dash = ReadSource("ClassPilot", "Views", "DashboardWindow.xaml.cs");
        var cellStart = dash.IndexOf("private void AddDutyStatCell", StringComparison.Ordinal);
        Assert.True(cellStart >= 0, "DashboardWindow.xaml.cs 应保留 AddDutyStatCell");
        var cellBody = dash.Substring(cellStart, Math.Min(1400, dash.Length - cellStart));
        Assert.True(cellBody.Contains("Foreground = Brushes.White", StringComparison.Ordinal), "值日统计表格单元（蓝底）必须 Foreground = Brushes.White");
        var statsStart = dash.IndexOf("private void UpdateDutyStats", StringComparison.Ordinal);
        Assert.True(statsStart >= 0, "DashboardWindow.xaml.cs 应保留 UpdateDutyStats");
        var statsBody = dash.Substring(statsStart, Math.Min(4200, dash.Length - statsStart));
        Assert.False(Regex.IsMatch(statsBody, @"Foreground\s*=\s*(BrushRes|new SolidColorBrush|Brushes\.(Black|Gray)|Colors\.)"), "UpdateDutyStats 内动态文字不得使用深色/灰色前景");

        // 聊天：用户气泡蓝底 + 白字；提供方切换选中态由代码置蓝底白字
        var chatXaml = ReadSource("ClassPilot", "Views", "ChatWindow.xaml");
        var chatCs = ReadSource("ClassPilot", "Views", "ChatWindow.xaml.cs");
        Assert.True(chatXaml.Contains("Property=\"Background\" Value=\"{StaticResource Brush.Brand}\"", StringComparison.Ordinal) && chatXaml.Contains("Property=\"Foreground\" Value=\"White\"", StringComparison.Ordinal), "用户聊天气泡蓝底时正文必须变白");
        Assert.True(chatCs.Contains("tab.Background = (Brush)FindResource(\"Brush.Brand\");", StringComparison.Ordinal), "选中态应设置品牌蓝底");
        Assert.True(Regex.IsMatch(chatCs, @"tab\.Background = \(Brush\)FindResource\(""Brush\.Brand""\);\s*\r?\n\s*tab\.Foreground = Brushes\.White;"), "选中态应紧接着设置白色前景（蓝底白字）");
        var offIdx = chatCs.IndexOf("tab.Background = new SolidColorBrush(Color.FromRgb(0xEE, 0xF2, 0xF8));", StringComparison.Ordinal);
        Assert.True(offIdx >= 0 && chatCs.Substring(offIdx, 260).Contains("tab.Foreground = new SolidColorBrush(Color.FromRgb(0x3A, 0x46, 0x58));", StringComparison.Ordinal), "未选中态为浅灰底深色字（非蓝底）");

        // 小组积分 +1 按钮 / 首次向导主选项：蓝底白字，并使用 Button.Blue 自定义模板（避免默认模板悬浮变浅蓝、禁用变灰）
        var group = ReadSource("ClassPilot", "Views", "GroupScoreWindow.xaml.cs");
        Assert.True(group.Contains("Text = \"+1\", Foreground = Brushes.White", StringComparison.Ordinal), "小组积分 +1 按钮（蓝底）文字必须为白色");
        Assert.True(group.Contains("TryFindResource(\"Button.Blue\") as Style", StringComparison.Ordinal), "小组积分 +1 按钮应使用 Button.Blue 模板");
        var wizard = ReadSource("ClassPilot", "Views", "WizardChoiceWindow.xaml.cs");
        Assert.True(wizard.Contains("Foreground = isPrimary ? Brushes.White", StringComparison.Ordinal), "首次向导主选项（蓝底）文字必须为白色，次选项浅灰底保持深色字");
        Assert.True(wizard.Contains("if (isPrimary) button.Style = Application.Current?.TryFindResource(\"Button.Blue\") as Style;", StringComparison.Ordinal), "首次向导主选项应使用 Button.Blue 模板（不得给次选项赋 Style=null）");
        Assert.False(wizard.Contains("Style = isPrimary ?", StringComparison.Ordinal), "不得给次选项赋 Style=null（会丢失主题默认模板）");

        // 值日窗口 / 值日向导 / 设置：动态创建的按钮均使用 Button.Form / Button.FormGhost，不得用默认模板承接蓝底
        var duty = ReadSource("ClassPilot", "Views", "DutyWindow.xaml.cs");
        Assert.True(duty.Contains("Style = FindResource(primary ? \"Button.Form\" : \"Button.FormGhost\") as Style", StringComparison.Ordinal), "值日窗口动态按钮应使用 Button.Form / Button.FormGhost");

        // 全仓蓝底 XAML 按钮：不得再出现“只设 Background=蓝、走默认模板”的按钮（上面已通过样式模板链检查兜底，这里再给出直观断言）
        foreach (var rel in new[]
                 {
                     ("ClassPilot", "Views", "RemoteControlWindow.xaml"),
                     ("ClassPilot", "Views", "RemoteDecreeWindow.xaml"),
                     ("ClassPilot", "Views", "RemoteMessagesWindow.xaml"),
                     ("ClassPilot.Remote", ".", "MainWindow.xaml"),
                     ("ClassPilot.Remote", ".", "ControlPanel.xaml"),
                     ("ClassPilot.Remote", ".", "AlertWindow.xaml"),
                 })
        {
            var doc = LoadXaml(rel.Item1, rel.Item2, rel.Item3);
            foreach (var b in doc.Descendants().Where(e => e.Name.LocalName == "Button"))
            {
                var c = ToArgb(b.Attribute("Background")?.Value);
                if (c is null || c.Value.A < 0xB0 || !IsBlueRgb(c.Value.R, c.Value.G, c.Value.B)) continue;
                Assert.True(b.Attribute("Style")?.Value is "{StaticResource Button.Blue}" or "{StaticResource BlueButton}", $"{rel.Item3}:{LineOf(b)} 蓝底按钮应使用 Button.Blue / BlueButton 样式（实际 {b.Attribute("Style")?.Value ?? "无"}）");
            }
        }

        // 今日收尾（整窗深蓝底）：返回按钮也必须走蓝按钮模板；页脚提示改为半透明白
        var eod = LoadXaml("ClassPilot", "Views", "EndOfDayWindow.xaml");
        var back = eod.Descendants().FirstOrDefault(e => e.Name.LocalName == "Button");
        Assert.NotNull(back, "EndOfDayWindow 应有返回按钮");
        Assert.Equal("{StaticResource Button.Blue}", back!.Attribute("Style")?.Value, "今日收尾窗口的返回按钮在深蓝底上，必须使用 Button.Blue（否则默认模板为灰底黑字）");
        Assert.False(eod.ToString().Contains("Foreground=\"#7287A7\"", StringComparison.Ordinal) || eod.ToString().Contains("Foreground=\"#8FA8CC\"", StringComparison.Ordinal), "今日收尾窗口不应残留偏暗的灰蓝文字（#7287A7/#8FA8CC）");
    }

    // =========================================================================
    // 6. 审计器自检（防误报：白底卡片、浅蓝底 Secondary 按钮、金底主按钮必须不被判定为问题）
    // =========================================================================

    [ClassPilotTest(Name = "v1.16 审计器自检：白底卡片/浅蓝底次按钮/金底按钮不误报，蓝底深字必报")]
    public static void 审计器自检_蓝底深字必报_非蓝底不误报()
    {
        const string xmlns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        const string x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XDocument Make(string body) => XDocument.Parse($"<Window xmlns=\"{xmlns}\" xmlns:x=\"{x}\" Background=\"White\">{body}</Window>");
        var colors = new Dictionary<string, string> { ["Brush.Brand"] = "#317FFF", ["Brush.Surface"] = "#FFFFFF", ["Brush.TextPrimary"] = "#1F2329" };
        List<string> Run(XDocument doc)
        {
            var ctx = new WalkContext { DocStyles = CollectStyles(doc), GlobalStyles = new Dictionary<string, StyleInfo>(), Colors = colors };
            Walk(doc.Root!, "self-test.xaml", ctx, BgKind.None, null);
            return ctx.Violations;
        }

        // 白底卡片 + 深色字：正常，不报
        Assert.Equal(0, Run(Make("<Border Background=\"White\"><TextBlock Text=\"白底黑字\" Foreground=\"#1F2329\" /></Border>")).Count);
        // 浅蓝底 Secondary 按钮 + 深蓝字：不是“蓝底”，不报
        Assert.Equal(0, Run(Make("<Button Background=\"#E8F0FF\" Foreground=\"#2463D4\" Content=\"浅蓝次按钮\" />")).Count);
        // 金底深蓝字主按钮：不报
        var gold = XDocument.Parse($"<Window xmlns=\"{xmlns}\" Background=\"#FFFFFF\"><Button Background=\"#FFE08A\" Foreground=\"#10214E\" Content=\"金底主按钮\" /></Window>");
        Assert.Equal(0, Run(gold).Count);
        // 蓝底 + 深色字：必报
        Assert.True(Run(Make("<Border Background=\"#317FFF\"><TextBlock Text=\"蓝底黑字\" Foreground=\"#1F2329\" /></Border>")).Count == 1, "蓝底黑字必须被审计器抓到");
        // 蓝底 + TextBlock 未显式设前景（隐式主题为深色）：必报
        Assert.True(Run(Make("<Border Background=\"#12305A\"><TextBlock Text=\"蓝底未设前景\" /></Border>")).Count == 1, "蓝底上未显式设前景的 TextBlock 必须被审计器抓到");
        // 蓝底 + Brand 资源前景（蓝色字不是白字）：必报
        Assert.True(Run(Make("<Border Background=\"#317FFF\"><TextBlock Text=\"蓝底蓝字\" Foreground=\"{StaticResource Brush.Brand}\" /></Border>")).Count == 1, "蓝底上的品牌蓝/深色资源前景必须被审计器抓到");
        // 蓝底 + 半透明白 / 极浅蓝白：不报
        Assert.Equal(0, Run(Make("<Border Background=\"#12305A\"><StackPanel><TextBlock Text=\"白\" Foreground=\"White\" /><TextBlock Text=\"半透明白\" Foreground=\"#CCFFFFFF\" /><TextBlock Text=\"极浅蓝白\" Foreground=\"#C7D8F5\" /></StackPanel></Border>")).Count);
        // 蓝底 + 默认模板 Button（只设 Foreground=White 也不算过）：必报
        Assert.True(Run(Make("<Border Background=\"#317FFF\"><Button Content=\"默认模板蓝按钮\" Foreground=\"White\" /></Border>")).Count == 1, "蓝底区域内的默认模板按钮必须被审计器抓到");
        // 深海军蓝 #07182F 窗口 + 默认模板按钮：必报
        var dark = XDocument.Parse($"<Window xmlns=\"{xmlns}\" Background=\"#07182F\"><Button Content=\"返回\" /></Window>");
        var darkViolations = Run(dark);
        Assert.True(darkViolations.Count >= 1 && darkViolations.Any(v => v.Contains("默认模板", StringComparison.Ordinal) || v.Contains("未使用带自定义模板", StringComparison.Ordinal)), "深海军蓝窗口上的默认模板按钮必须被审计器抓到");
    }
}
