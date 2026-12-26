using ClassPilot.Core.Models;
using ClassPilot.Core.Quips;

namespace ClassPilot.Core.Countdown;

/// <summary>
/// v1.16：倒计时行的一段纯文本描述。
/// <see cref="IsEmphasis"/> 为 true 的段沿用现有单条倒计时的强调样式（事件颜色、加粗、13 号字）；
/// 其余段沿用普通样式（常规字重、10.5 号字，WPF 端用普通正文色绘制）。<see cref="Color"/> 始终是该行事件自己的颜色
/// （未填/空白时回退 #FF6B6B），强调段用它绘制；非强调段在现有单条样式里保持普通正文色。
/// </summary>
public readonly record struct CountdownLineSegment(string Text, bool IsEmphasis, bool IsToday, string Color);

/// <summary>
/// v1.16：课表展开形态“重要日子（倒计时）”区的纯逻辑（不依赖 WPF，便于单测）。
/// 与宠物单条倒计时（<see cref="PetUiFormatter.NextCountdown"/>）口径一致：启用、未过期（今天算未过期）、名称非空；
/// 在此基础上只显示用户勾选了“课表显示”（<see cref="CountdownEventItem.ShowOnTimetable"/>）的事件，数量不限。
/// </summary>
public static class CountdownDisplay
{
    /// <summary>未填/非法颜色时的回退色（与 TimetablePanelWindow.CountdownBrush、PetUiFormatter 一致）。</summary>
    public const string DefaultColor = "#FF6B6B";

    /// <summary>颜色规范化：空白回退默认色，其余去掉首尾空白后使用。</summary>
    public static string NormalizeColor(string? color)
        => string.IsNullOrWhiteSpace(color) ? DefaultColor : color.Trim();

    /// <summary>
    /// 某个事件是否应出现在课表展开形态的“重要日子”区：
    /// 非 null、已启用（Enabled）、勾选了课表显示（ShowOnTimetable）、名称非空、且未过期（剩余天数 &gt;= 0，今天算 D-Day）。
    /// </summary>
    public static bool IsVisibleOnTimetable(CountdownEventItem? item, DateOnly today)
        => item is not null
           && item.Enabled
           && item.ShowOnTimetable
           && !string.IsNullOrWhiteSpace(item.Name)
           && item.DaysLeft(today) >= 0;

    /// <summary>
    /// 课表展开形态要显示的全部倒计时行（数量不限、不截断）：
    /// 过滤 Enabled &amp;&amp; ShowOnTimetable &amp;&amp; 未过期（D-Day 保留、已过期忽略、空名忽略）；
    /// 排序：剩余天数（即日期）升序 → 同一天按配置里的原始顺序，稳定可复现。
    /// <paramref name="showOnTimetable"/> 对应全局开关 <c>ShowCountdownOnPet</c>：为 false 时全部不显示。
    /// 行文案与现有单条一致：今天 = “XX就是今天！”，其余 = “距XX N 天”。
    /// </summary>
    public static IReadOnlyList<CountdownLine> BuildTimetableLines(
        IEnumerable<CountdownEventItem>? events, DateOnly today, bool showOnTimetable = true)
    {
        var result = new List<CountdownLine>();
        if (!showOnTimetable || events is null) return result;

        var ordered = events
            .Select((item, index) => (item, index))
            .Where(x => IsVisibleOnTimetable(x.item, today))
            .OrderBy(x => x.item!.DaysLeft(today))
            .ThenBy(x => x.item!.Date)
            .ThenBy(x => x.index);

        foreach (var (item, _) in ordered)
        {
            var name = item!.Name.Trim();
            var days = item.DaysLeft(today);
            var text = days == 0 ? $"{name}就是今天！" : $"距{name} {days} 天";
            result.Add(new CountdownLine(name, days, text, days == 0, NormalizeColor(item.Color)));
        }
        return result;
    }

    /// <summary>
    /// 把一行倒计时拆成与课表现有单条样式一致的片段：
    /// 今天 → 整行强调（“XX就是今天！”，事件颜色加粗）；非今天 → “距XX ”普通段 + “N 天”强调段（事件颜色加粗）。
    /// </summary>
    public static IReadOnlyList<CountdownLineSegment> BuildLineSegments(CountdownLine line)
    {
        var color = NormalizeColor(line.Color);
        if (line.IsToday)
        {
            return new[]
            {
                new CountdownLineSegment(line.Text, true, true, color)
            };
        }
        return new[]
        {
            new CountdownLineSegment($"距{line.Name} ", false, false, color),
            new CountdownLineSegment($"{line.DaysLeft} 天", true, false, color)
        };
    }

    /// <summary>整行纯文本（= 各片段拼接；与 <see cref="CountdownLine.Text"/>、现有单条倒计时文案一致）。</summary>
    public static string BuildLineText(CountdownLine line)
        => string.Concat(BuildLineSegments(line).Select(s => s.Text));
}
