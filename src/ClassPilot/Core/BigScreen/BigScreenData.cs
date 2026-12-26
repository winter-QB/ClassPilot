using ClassPilot.Core.Models;
using ClassPilot.Core.Remote;

namespace ClassPilot.Core.BigScreen;

/// <summary>教室大屏展示用纯函数（最近消息 / 抽签显示 / 消息摘要），便于单测。</summary>
public static class BigScreenData
{
    /// <summary>
    /// 读取消息仓库里<b>最新</b>的一条远端消息（没有返回 null）。
    /// <para>
    /// RemoteMessageStore 只公开 <c>GetAfter(afterId, limit)</c>（升序取 afterId 之后的至多 limit 条），
    /// 因此这里用“是否存在 id &gt; x 的消息”做倍增 + 二分，O(log N) 次调用找到最大 id，再取最后一条；
    /// 不修改共享的 RemoteMessageStore，也不依赖其私有字段。Id 从 1 开始单调递增。
    /// </para>
    /// </summary>
    public static RemoteMessage? FindLatestMessage(RemoteMessageStore? store)
    {
        if (store is null) return null;
        if (store.GetAfter(0, 1).Count == 0) return null;
        // P(x) = “存在 id > x 的消息” = (最大 Id > x)。满足 P 的最大 x 恰好是（最大 Id − 1）。
        long lo = 0, hi = 1;
        while (hi < (1L << 40) && store.GetAfter(hi, 1).Count > 0)
        {
            lo = hi;
            hi <<= 1;
        }
        while (lo + 1 < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (store.GetAfter(mid, 1).Count > 0) lo = mid;
            else hi = mid;
        }
        // lo = 最大 Id − 1：取 id > lo 的第一条（也就是唯一的一条最新消息）。
        var last = store.GetAfter(lo, 1);
        return last.Count > 0 ? last[^1] : null;
    }

    /// <summary>抽签记录的显示名：“姓名（学号）”；只有姓名显示姓名，只有学号显示学号；空记录返回空串。</summary>
    public static string PickDisplayName(PickRecord? record)
    {
        if (record is null) return "";
        var name = (record.StudentName ?? "").Trim();
        var id = (record.StudentId ?? "").Trim();
        if (name.Length > 0 && id.Length > 0) return $"{name}（{id}）";
        if (name.Length > 0) return name;
        if (id.Length > 0) return id;
        return (record.StudentKey ?? "").Trim();
    }

    /// <summary>
    /// 把一条远端消息压成卡片上的一行摘要 + 元信息（发送者/时间/方向）。
    /// 空消息返回“暂无传旨或远端消息”。
    /// </summary>
    public static (string Text, string Meta) SummarizeMessage(RemoteMessage? message, int maxTextLength = 22)
    {
        if (message is null) return ("暂无传旨或远端消息", "点击「传旨」打开消息窗口");
        if (maxTextLength < 4) maxTextLength = 4;

        var text = (message.Text ?? "").Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
        var attachment = (message.AttachmentName ?? "").Trim();
        if (text.Length == 0)
            text = attachment.Length > 0 ? $"[附件] {attachment}" : "（无文字内容）";
        else if (attachment.Length > 0)
            text += $"  [附件] {attachment}";
        if (text.Length > maxTextLength) text = text[..maxTextLength] + "…";

        var who = string.Equals(message.Direction, "in", StringComparison.OrdinalIgnoreCase)
            ? (string.IsNullOrWhiteSpace(message.Sender) ? "学生来信" : message.Sender.Trim())
            : "主端发送";
        return ($"{who}：{text}", $"{message.Time:M月d日 HH:mm}");
    }

    public static string WeekdayText(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "星期一",
        DayOfWeek.Tuesday => "星期二",
        DayOfWeek.Wednesday => "星期三",
        DayOfWeek.Thursday => "星期四",
        DayOfWeek.Friday => "星期五",
        DayOfWeek.Saturday => "星期六",
        _ => "星期日"
    };
}
