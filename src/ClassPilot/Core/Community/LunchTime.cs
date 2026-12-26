using System.Globalization;

namespace ClassPilot.Core.Community;

/// <summary>
/// v1.16 午间时段（生日庆祝与大屏模式共用）：
/// 存于 AppSettings.LunchStartTime / LunchEndTime（"HH:mm"），默认 12:05 – 12:50。
/// 非法格式一份回退默认；开始时间不早于结束时间时整对回退默认。
/// </summary>
public static class LunchTime
{
    public const string DefaultStart = "12:05";
    public const string DefaultEnd = "12:50";

    /// <summary>解析 "H:mm" / "HH:mm"（也接受全角冒号与首尾空白）为一天内的时间；拒绝 24:00 及非法分钟。</summary>
    public static bool TryParse(string? text, out TimeSpan time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().Replace('：', ':');
        var parts = s.Split(':');
        if (parts.Length != 2) return false;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h)) return false;
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m)) return false;
        if (parts[0].Length is < 1 or > 2 || parts[1].Length != 2) return false;
        if (h < 0 || h > 23 || m < 0 || m > 59) return false;
        time = new TimeSpan(h, m, 0);
        return true;
    }

    public static string Format(TimeSpan time)
        => $"{(int)time.TotalHours:00}:{time.Minutes:00}";

    /// <summary>解析一对午间起止时间并校验 结束 &gt; 开始。</summary>
    public static bool TryParseRange(string? start, string? end, out TimeSpan startTime, out TimeSpan endTime)
    {
        startTime = default;
        endTime = default;
        if (!TryParse(start, out var s) || !TryParse(end, out var e)) return false;
        if (e <= s) return false;
        startTime = s;
        endTime = e;
        return true;
    }

    /// <summary>规范化单个时间文本：合法返回 "HH:mm"，非法返回 fallback。</summary>
    public static string NormalizeOne(string? text, string fallback)
        => TryParse(text, out var t) ? Format(t) : fallback;

    /// <summary>规范化一对午间时间：非法格式各自回退默认；若结束不晚于开始，整对回退默认。</summary>
    public static (string Start, string End) NormalizeRange(string? start, string? end)
    {
        var s = NormalizeOne(start, DefaultStart);
        var e = NormalizeOne(end, DefaultEnd);
        if (TryParse(s, out var st) && TryParse(e, out var et) && et > st)
            return (s, e);
        return (DefaultStart, DefaultEnd);
    }
}
