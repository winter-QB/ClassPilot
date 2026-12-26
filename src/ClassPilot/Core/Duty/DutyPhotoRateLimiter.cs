namespace ClassPilot.Core.Duty;

/// <summary>v1.16 值日照片上传限速结果（Allowed=false 时 RetryAfterSeconds ≥ 1，用于 HTTP Retry-After 响应头）。</summary>
public sealed record DutyPhotoRateLimitResult(bool Allowed, int RetryAfterSeconds, string Message);

/// <summary>
/// v1.16 值日照片上传限速（滑动窗口，纯逻辑可测）：
/// • 每会话（永久密钥会话按 KeyId 计，普通会话按 token 计）：每分钟最多 10 张；
/// • 每 IP（经中继时为真实来源 IP）：每分钟最多 30 张；
/// 超限时返回 Allowed=false、RetryAfterSeconds 与中文提示；窗口滑过后自动恢复。
/// 只在放行时计入一次尝试（被拒绝的请求不会继续挤占窗口）。
/// </summary>
public sealed class DutyPhotoRateLimiter
{
    public const int PerSessionPerMinute = 10;
    public const int PerIpPerMinute = 30;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly object _gate = new();
    private readonly Dictionary<string, Queue<DateTime>> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Queue<DateTime>> _ips = new(StringComparer.Ordinal);
    private DateTime _lastSweepUtc = DateTime.MinValue;

    /// <summary>尝试为一次上传申请配额。nowUtc 由调用方传入（测试可注入时间）。</summary>
    public DutyPhotoRateLimitResult TryAcquire(string? sessionKey, string? ipKey, DateTime nowUtc)
    {
        var session = string.IsNullOrWhiteSpace(sessionKey) ? "session:?" : sessionKey!.Trim();
        var ip = string.IsNullOrWhiteSpace(ipKey) ? "ip:?" : ipKey!.Trim();
        lock (_gate)
        {
            Sweep(nowUtc);
            Prune(_sessions, session, nowUtc);
            Prune(_ips, ip, nowUtc);

            if (_sessions.TryGetValue(session, out var sHits) && sHits.Count >= PerSessionPerMinute)
            {
                var retry = RetryAfter(sHits, nowUtc);
                return new DutyPhotoRateLimitResult(false, retry,
                    $"上传过于频繁：同一会话每分钟最多上传 {PerSessionPerMinute} 张值日照片，请 {retry} 秒后重试。");
            }
            if (_ips.TryGetValue(ip, out var iHits) && iHits.Count >= PerIpPerMinute)
            {
                var retry = RetryAfter(iHits, nowUtc);
                return new DutyPhotoRateLimitResult(false, retry,
                    $"上传过于频繁：同一网络每分钟最多上传 {PerIpPerMinute} 张值日照片，请 {retry} 秒后重试。");
            }

            if (!_sessions.TryGetValue(session, out sHits)) { sHits = new Queue<DateTime>(); _sessions[session] = sHits; }
            if (!_ips.TryGetValue(ip, out iHits)) { iHits = new Queue<DateTime>(); _ips[ip] = iHits; }
            sHits.Enqueue(nowUtc);
            iHits.Enqueue(nowUtc);
            return new DutyPhotoRateLimitResult(true, 0, "");
        }
    }

    private static void Prune(Dictionary<string, Queue<DateTime>> map, string key, DateTime nowUtc)
    {
        if (!map.TryGetValue(key, out var hits)) return;
        while (hits.Count > 0 && nowUtc - hits.Peek() >= Window) hits.Dequeue();
        if (hits.Count == 0) map.Remove(key);
    }

    private static int RetryAfter(Queue<DateTime> hits, DateTime nowUtc)
    {
        if (hits.Count == 0) return 1;
        var remaining = Window - (nowUtc - hits.Peek());
        var seconds = (int)Math.Ceiling(remaining.TotalSeconds);
        return Math.Clamp(seconds, 1, (int)Window.TotalSeconds);
    }

    /// <summary>每过一个窗口清理一次所有空桶，避免长期运行后字典无限增长。</summary>
    private void Sweep(DateTime nowUtc)
    {
        if (nowUtc - _lastSweepUtc < Window) return;
        _lastSweepUtc = nowUtc;
        foreach (var key in _sessions.Keys.ToList()) Prune(_sessions, key, nowUtc);
        foreach (var key in _ips.Keys.ToList()) Prune(_ips, key, nowUtc);
    }
}
