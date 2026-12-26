namespace ClassPilot.Core.Picker;

/// <summary>
/// v1.16 抽签 2.0：全班不重复轮转池的持久化状态（<c>pick-cycle.json</c>，原子写、容错读取）。
/// 语义：对当前激活花名册维护“本轮还没被抽到的学生键”；每抽 1 人就从池中移除 1 人，
/// 池空后下一次抽签自动开启新一轮（轮次 +1，全员重新入池）。
/// </summary>
public sealed class PickCycleState
{
    /// <summary>该池所属花名册 Id。</summary>
    public string RosterId { get; set; } = "";
    /// <summary>当前轮次（从 1 开始）。</summary>
    public int CycleNumber { get; set; } = 1;
    /// <summary>建立本轮池时该花名册全部有效学生的键（用于检测花名册增删；比较时与顺序无关）。</summary>
    public List<string> AllKeys { get; set; } = new();
    /// <summary>本轮尚未被抽到的学生键。</summary>
    public List<string> RemainingKeys { get; set; } = new();
    /// <summary>最后一次更新该池的本地时间。</summary>
    public DateTime UpdatedAt { get; set; }
}

/// <summary>v1.16：轮转池对外只读快照（供设置/气泡/大屏 UI 显示“第 K 轮 · 本轮还剩 N 人”）。</summary>
public sealed record PickCycleInfo(string RosterId, int CycleNumber, int RemainingCount, int TotalCount)
{
    public static PickCycleInfo Empty { get; } = new("", 0, 0, 0);
}
