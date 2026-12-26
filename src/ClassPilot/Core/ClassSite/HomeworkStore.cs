using System.Text;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.IO;

namespace ClassPilot.Core.ClassSite;

/// <summary>作业文件的持久化 DTO。</summary>
public sealed class HomeworkFile
{
    public int Version { get; set; } = 1;
    public List<HomeworkDayRecord> Days { get; set; } = new();
}

public sealed class HomeworkDayRecord
{
    /// <summary>yyyy-MM-dd。</summary>
    public string Date { get; set; } = "";
    public List<HomeworkEntryRecord> Entries { get; set; } = new();
}

public sealed class HomeworkEntryRecord
{
    public string Subject { get; set; } = "";
    public string Content { get; set; } = "";
}

/// <summary>
/// v1.16.0：班级小站“今日作业 / 昨日作业”的按日期录入存储（独立的 class-site-homework.json）。
/// <para>只做展示：不提供、也永远不会提供作业提交 / 缺交追踪之类的功能。</para>
/// </summary>
public sealed class HomeworkStore
{
    public const int MaxSubjectLength = 20;
    public const int MaxContentLength = 1000;
    private readonly object _gate = new();
    private readonly string _path;
    private readonly Dictionary<DateOnly, List<SiteHomeworkEntry>> _days = new();

    /// <summary>数据变化（录入/删除/重载）后触发，供小站自动刷新。</summary>
    public event EventHandler? Changed;

    public string FilePath => _path;

    public HomeworkStore() : this(Path.Combine(AppPaths.Root, "class-site-homework.json"))
    {
    }

    public HomeworkStore(string? path)
    {
        _path = string.IsNullOrWhiteSpace(path)
            ? Path.Combine(AppPaths.Root, "class-site-homework.json")
            : Path.GetFullPath(path);
        Reload();
    }

    public static DateOnly Today(DateTime now) => DateOnly.FromDateTime(now);
    public static DateOnly Yesterday(DateTime now) => DateOnly.FromDateTime(now).AddDays(-1);

    /// <summary>读磁盘上的作业文件（文件损坏时由 SafeJsonStore 走 .bak 回退）。</summary>
    public void Reload()
    {
        var file = SafeJsonStore.Load(_path, () => new HomeworkFile()) ?? new HomeworkFile();
        lock (_gate)
        {
            _days.Clear();
            foreach (var day in (file.Days ?? new List<HomeworkDayRecord>()).Where(d => d is not null))
            {
                if (!DateOnly.TryParseExact(day.Date ?? "", "yyyy-MM-dd", out var date)) continue;
                var entries = NormalizeEntries(day.Entries?.Select(e => new SiteHomeworkEntry
                {
                    Subject = e?.Subject ?? "",
                    Content = e?.Content ?? ""
                }));
                if (entries.Count > 0) _days[date] = entries;
            }
        }
    }

    /// <summary>某天的作业条目（副本；无则空列表）。</summary>
    public IReadOnlyList<SiteHomeworkEntry> Get(DateOnly date)
    {
        lock (_gate)
        {
            return _days.TryGetValue(date, out var list)
                ? list.Select(e => new SiteHomeworkEntry { Subject = e.Subject, Content = e.Content }).ToList()
                : new List<SiteHomeworkEntry>();
        }
    }

    public IReadOnlyList<SiteHomeworkEntry> ForToday(DateTime now) => Get(Today(now));
    public IReadOnlyList<SiteHomeworkEntry> ForYesterday(DateTime now) => Get(Yesterday(now));

    /// <summary>已录入作业的日期（升序）。</summary>
    public IReadOnlyList<DateOnly> Dates
    {
        get { lock (_gate) return _days.Keys.OrderBy(d => d).ToList(); }
    }

    /// <summary>
    /// 覆盖某天的作业条目。空科目按“作业”归档；科目与内容都为空的条目会被丢弃；
    /// 保存后没有任何条目等价于删除当天作业。返回规整后实际写入的条目数。
    /// </summary>
    public int Set(DateOnly date, IEnumerable<SiteHomeworkEntry>? entries)
    {
        var normalized = NormalizeEntries(entries);
        bool changed;
        lock (_gate)
        {
            changed = !SameEntries(_days.TryGetValue(date, out var old) ? old : null, normalized);
            if (normalized.Count == 0) _days.Remove(date);
            else _days[date] = normalized;
            if (changed) SaveLocked();
        }
        if (changed) RaiseChanged();
        return normalized.Count;
    }

    public bool Remove(DateOnly date)
    {
        bool removed;
        lock (_gate)
        {
            removed = _days.Remove(date);
            if (removed) SaveLocked();
        }
        if (removed) RaiseChanged();
        return removed;
    }

    /// <summary>保存到磁盘（原子写入 + .bak 备份）。</summary>
    public void Save()
    {
        lock (_gate) SaveLocked();
    }

    private void SaveLocked()
    {
        var file = new HomeworkFile
        {
            Version = 1,
            Days = _days.OrderBy(kv => kv.Key).Select(kv => new HomeworkDayRecord
            {
                Date = kv.Key.ToString("yyyy-MM-dd"),
                Entries = kv.Value.Select(e => new HomeworkEntryRecord { Subject = e.Subject, Content = e.Content }).ToList()
            }).ToList()
        };
        SafeJsonStore.Save(_path, file);
    }

    private static List<SiteHomeworkEntry> NormalizeEntries(IEnumerable<SiteHomeworkEntry>? entries)
    {
        var result = new List<SiteHomeworkEntry>();
        if (entries is null) return result;
        foreach (var entry in entries)
        {
            if (entry is null) continue;
            var subject = Clean(entry.Subject, MaxSubjectLength);
            var content = CleanContent(entry.Content);
            if (subject.Length == 0 && content.Length == 0) continue;
            if (subject.Length == 0) subject = "作业";
            if (subject.Length > MaxSubjectLength) subject = subject[..MaxSubjectLength];
            if (content.Length > MaxContentLength) content = content[..MaxContentLength];
            result.Add(new SiteHomeworkEntry { Subject = subject, Content = content });
        }
        return result;
    }

    private static string Clean(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new StringBuilder();
        foreach (var ch in text!.Trim())
        {
            if (char.IsControl(ch)) continue;
            sb.Append(ch);
            if (sb.Length >= max) break;
        }
        return sb.ToString().Trim();
    }

    private static string CleanContent(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var normalized = text!.Replace("\r\n", "\n").Replace('\r', '\n');
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (ch == '\n') { sb.Append('\n'); continue; }
            if (ch == '\t') { sb.Append(' '); continue; }
            if (char.IsControl(ch)) continue;
            sb.Append(ch);
        }
        var lines = sb.ToString().Split('\n').Select(l => l.TrimEnd()).ToArray();
        var joined = string.Join("\n", lines).Trim();
        while (joined.Contains("\n\n\n", StringComparison.Ordinal)) joined = joined.Replace("\n\n\n", "\n\n");
        return joined.Length > MaxContentLength ? joined[..MaxContentLength].TrimEnd() : joined;
    }

    private static bool SameEntries(List<SiteHomeworkEntry>? a, List<SiteHomeworkEntry> b)
    {
        if (a is null) return b.Count == 0;
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
            if (a[i].Subject != b[i].Subject || a[i].Content != b[i].Content) return false;
        return true;
    }

    private void RaiseChanged()
    {
        try { Changed?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { Log.Warn("班级小站作业 Changed 订阅者异常：" + ex.Message); }
    }
}
