using System.Globalization;
using System.Text.RegularExpressions;

namespace ClassPilot.Core.Community;

/// <summary>解析后的生日：月/日必填，年份可选（有年份时用于显示“2008年9月1日”，不会影响每年生日提醒）。</summary>
public readonly struct BirthdayValue
{
    public BirthdayValue(int month, int day, int? year = null)
    {
        Month = month;
        Day = day;
        Year = year;
    }

    public int Month { get; }
    public int Day { get; }
    public int? Year { get; }

    /// <summary>规范化存储值：有年份为 yyyy-MM-dd，无年份为 MM-dd。</summary>
    public string ToStored() => Year is { } y
        ? $"{y:0000}-{Month:00}-{Day:00}"
        : $"{Month:00}-{Day:00}";

    public override string ToString() => ToStored();
}

/// <summary>
/// v1.16 生日解析器：把表格/手动录入里常见的生日写法统一成 <c>MM-dd</c>（无年份）或 <c>yyyy-MM-dd</c>（有年份）。
/// 支持：yyyy-MM-dd、yyyy/M/d、yyyy.M.d、yyyyMMdd、yyyy年M月d日、
/// “yyyy-MM-dd HH:mm(:ss)”（Excel 日期单元格被读成文本时）、M/d、MM-dd、M-d、M.d、M月d日（可带“号”）、
/// 以及 Excel 日期序列号（约 20000–80000，按 1899-12-30 为起点的 1900 日期系统换算）。
/// 月份在前；仅当第一段大于 12 且第二段不超过 12 时按“日/月”兜底。
/// </summary>
public static class BirthdayParser
{
    private const int MinYear = 1900;
    private const int MaxYear = 2100;

    private static readonly Regex ChineseFull = new(@"^(\d{4})\s*年\s*(\d{1,2})\s*月\s*(\d{1,2})\s*[日号]?$", RegexOptions.Compiled);
    private static readonly Regex ChineseNoYear = new(@"^(\d{1,2})\s*月\s*(\d{1,2})\s*[日号]?$", RegexOptions.Compiled);
    private static readonly Regex ThreeParts = new(@"^(\d{1,4})\s*[-/.．]\s*(\d{1,2})\s*[-/.．]\s*(\d{1,4})(?:[ T].*)?$", RegexOptions.Compiled);
    private static readonly Regex TwoParts = new(@"^(\d{1,2})\s*[-/.．]\s*(\d{1,2})$", RegexOptions.Compiled);
    private static readonly Regex TailTime = new(@"\s+\d{1,2}:\d{2}(?::\d{2})?(?:\.\d+)?$", RegexOptions.Compiled);

    /// <summary>尝试解析生日。空值/非法日期（如 2 月 30 日、13 月）返回 false。</summary>
    public static bool TryParse(string? raw, out BirthdayValue value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var text = ToHalfWidth(raw).Trim().Trim('"', '\'', '“', '”');
        if (text.Length == 0) return false;
        // 去掉末尾纯时间部分（yyyy-MM-dd HH:mm:ss）
        text = TailTime.Replace(text, "").Trim();
        if (text.Length == 0) return false;
        // 去掉末尾的“（公历）”“(农历)”等说明
        text = Regex.Replace(text, @"[\(（\[【].*?[\)）\]】]\s*$", "").Trim();
        if (text.Length == 0) return false;

        // 1) 纯数字：yyyyMMdd 或 Excel 序列号
        if (text.All(char.IsAsciiDigit))
        {
            if (text.Length == 8)
            {
                var y = int.Parse(text[..4], CultureInfo.InvariantCulture);
                var m = int.Parse(text.Substring(4, 2), CultureInfo.InvariantCulture);
                var d = int.Parse(text.Substring(6, 2), CultureInfo.InvariantCulture);
                if (TryCreate(y, m, d, out value)) return true;
            }
            if (text.Length is >= 5 and <= 6 && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var serial))
                return TryFromExcelSerial(serial, out value);
            // 其他长度（1–4 位、7 位）不当作生日，避免把学号/序号误判成生日
            return false;
        }

        // 2) 中文年月日
        var mFull = ChineseFull.Match(text);
        if (mFull.Success)
        {
            var y = int.Parse(mFull.Groups[1].Value, CultureInfo.InvariantCulture);
            var m = int.Parse(mFull.Groups[2].Value, CultureInfo.InvariantCulture);
            var d = int.Parse(mFull.Groups[3].Value, CultureInfo.InvariantCulture);
            return TryCreate(y, m, d, out value);
        }
        var mNoYear = ChineseNoYear.Match(text);
        if (mNoYear.Success)
        {
            var m = int.Parse(mNoYear.Groups[1].Value, CultureInfo.InvariantCulture);
            var d = int.Parse(mNoYear.Groups[2].Value, CultureInfo.InvariantCulture);
            return TryCreate(2000, m, d, out value, null);
        }

        // 3) 三段：年-月-日
        var m3 = ThreeParts.Match(text);
        if (m3.Success)
        {
            var a = int.Parse(m3.Groups[1].Value, CultureInfo.InvariantCulture);
            var b = int.Parse(m3.Groups[2].Value, CultureInfo.InvariantCulture);
            var c = int.Parse(m3.Groups[3].Value, CultureInfo.InvariantCulture);
            // 仅第一段是 4 位年份（或数值 >= 100 且第 3 段看起来像日）时按“年/月/日”
            if (m3.Groups[1].Value.Length == 4)
                return TryCreate(a, b, c, out value);
            // 兼容 “1985.3.5” 这类被识别为 3 段的写法已是第一段 4 位；两位年份不猜测，避免歧义。
            return false;
        }

        // 4) 两段：月-日
        var m2 = TwoParts.Match(text);
        if (m2.Success)
        {
            var a = int.Parse(m2.Groups[1].Value, CultureInfo.InvariantCulture);
            var b = int.Parse(m2.Groups[2].Value, CultureInfo.InvariantCulture);
            if (a is >= 1 and <= 12) return TryCreate(2000, a, b, out value, null);
            if (a is >= 13 and <= 31 && b is >= 1 and <= 12) return TryCreate(2000, b, a, out value, null);
            return false;
        }

        // 5) 浮点文本的 Excel 序列号（如 "45123.0"）
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var oa))
            return TryFromExcelSerial((int)Math.Floor(oa), out value);

        return false;
    }

    /// <summary>规范化为存储值（"MM-dd" 或 "yyyy-MM-dd"）；空/非法返回 null。</summary>
    public static string? NormalizeToStored(string? raw)
        => TryParse(raw, out var value) ? value.ToStored() : null;

    /// <summary>规范化为存储值；失败时 normalized 为 ""。</summary>
    public static bool TryNormalize(string? raw, out string normalized)
    {
        if (TryParse(raw, out var value))
        {
            normalized = value.ToStored();
            return true;
        }
        normalized = "";
        return false;
    }

    /// <summary>从存储值（或任意可解析文本）取月/日。</summary>
    public static bool TryGetMonthDay(string? stored, out int month, out int day)
    {
        month = 0;
        day = 0;
        if (!TryParse(stored, out var value)) return false;
        month = value.Month;
        day = value.Day;
        return true;
    }

    /// <summary>显示文本：有年份 “2008年9月1日”，无年份 “9月1日”。</summary>
    public static string FormatDisplay(string? stored)
        => TryParse(stored, out var value)
            ? value.Year is { } y ? $"{y}年{value.Month}月{value.Day}日" : $"{value.Month}月{value.Day}日"
            : "";

    /// <summary>
    /// 用于批量粘贴/无表头自动识别时判断“这个单元格像日期”：
    /// 必须带分隔符或中文年月日；纯数字（8 位 yyyyMMdd、5 位 Excel 序列号、学号等）不在此列，避免把学号误吞成生日。
    /// </summary>
    public static bool LooksLikeDateText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var text = raw.Trim();
        if (text.All(char.IsAsciiDigit)) return false;
        return TryParse(text, out _);
    }

    /// <summary>某人的生日（存储值）在给定日期是否过生日。2 月 29 日在平年按 2 月 28 日提醒。</summary>
    public static bool MatchesDate(string? storedBirthday, DateOnly date)
    {
        if (!TryGetMonthDay(storedBirthday, out var m, out var d)) return false;
        if (m == date.Month && d == date.Day) return true;
        return m == 2 && d == 29 && date.Month == 2 && date.Day == 28 && !DateTime.IsLeapYear(date.Year);
    }

    private static bool TryFromExcelSerial(int serial, out BirthdayValue value)
    {
        value = default;
        // 1900 日期系统：序列号 1 = 1900-01-01；以 1899-12-30 为起点可同时兼容 Excel 的 1900 闰年 bug。
        // 限制在常见生日范围（约 1954–2119），避免把普通数字误当序列号。
        if (serial < 20000 || serial > 80000) return false;
        try
        {
            var dt = DateTime.FromOADate(serial);
            if (dt.Year < MinYear || dt.Year > MaxYear) return false;
            value = new BirthdayValue(dt.Month, dt.Day, dt.Year);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryCreate(int year, int month, int day, out BirthdayValue value, int? storedYear = -1)
    {
        value = default;
        if (year < MinYear || year > MaxYear) return false;
        if (month < 1 || month > 12) return false;
        if (day < 1 || day > DateTime.DaysInMonth(year, month)) return false;
        var y = storedYear == -1 ? year : storedYear;
        value = new BirthdayValue(month, day, y);
        return true;
    }

    /// <summary>全角数字/符号转半角，便于解析中文输入法打出的日期。</summary>
    private static string ToHalfWidth(string input)
    {
        var chars = input.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            if (c >= '０' && c <= '９') chars[i] = (char)('0' + (c - '０'));
            else if (c == '－') chars[i] = '-';
            else if (c == '／') chars[i] = '/';
            else if (c == '．') chars[i] = '.';
            else if (c == '　') chars[i] = ' ';
        }
        return new string(chars);
    }
}
