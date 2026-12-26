using ClassPilot.Core.IO;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;

namespace ClassPilot.Core.Community;

/// <summary>班级老师（可过生日）。生日存 "MM-dd" 或 "yyyy-MM-dd"；无生日时为空字符串。</summary>
public sealed class Teacher
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>任教学科。</summary>
    public string Subject { get; set; } = "";
    /// <summary>职务/身份（如 班主任、语文老师）；留空时界面按“老师”显示。</summary>
    public string Role { get; set; } = "";
    /// <summary>规范化生日："MM-dd" 或 "yyyy-MM-dd"；空 = 未填写。</summary>
    public string Birthday { get; set; } = "";
    /// <summary>简介。</summary>
    public string Bio { get; set; } = "";

    public Teacher Clone() => new()
    {
        Id = Id, Name = Name, Subject = Subject, Role = Role, Birthday = Birthday, Bio = Bio
    };
}

/// <summary>
/// 班级纪念日：Recurring=true 时 Date 为 "MM-dd"（每年重复）；Recurring=false 时 Date 为 "yyyy-MM-dd"（仅一次）。
/// </summary>
public sealed class Anniversary
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Date { get; set; } = "";
    public bool Recurring { get; set; } = true;
    public string Note { get; set; } = "";
    /// <summary>可选图标（emoji）。</summary>
    public string Icon { get; set; } = "";

    public Anniversary Clone() => new()
    {
        Id = Id, Name = Name, Date = Date, Recurring = Recurring, Note = Note, Icon = Icon
    };
}

/// <summary>某一天过生日的人（学生 + 老师合并结果）。</summary>
public sealed class BirthdayPerson
{
    public string Name { get; init; } = "";
    public bool IsTeacher { get; init; }
    /// <summary>身份：学生固定为“学生”；老师优先取职务/身份，否则为“老师”。</summary>
    public string Role { get; init; } = "";
    /// <summary>补充信息：学生为学号（可能为空），老师为任教学科（可能为空）。</summary>
    public string Detail { get; init; } = "";
    /// <summary>学生学号；老师为空。</summary>
    public string StudentId { get; init; } = "";
    public string RosterId { get; init; } = "";
    public string StudentKey { get; init; } = "";
    /// <summary>规范化生日（"MM-dd" 或 "yyyy-MM-dd"）。</summary>
    public string Birthday { get; init; } = "";

    /// <summary>Role 的别名，便于展示代码统一读取。</summary>
    public string Identity => Role;
    /// <summary>Detail 的别名（老师任教学科）。</summary>
    public string Subject => IsTeacher ? Detail : "";
}

/// <summary>即将到来的生日。</summary>
public sealed class UpcomingBirthday
{
    public BirthdayPerson Person { get; init; } = new();
    public DateOnly Date { get; init; }
    public int DaysUntil { get; init; }
    public bool IsToday => DaysUntil == 0;
    public string Name => Person.Name;
    public bool IsTeacher => Person.IsTeacher;
}

/// <summary>即将到来的纪念日。</summary>
public sealed class UpcomingAnniversary
{
    public Anniversary Anniversary { get; init; } = new();
    public DateOnly Date { get; init; }
    public int DaysUntil { get; init; }
    public bool IsToday => DaysUntil == 0;
    public string Name => Anniversary.Name;
    public string Icon => Anniversary.Icon;
}

/// <summary>community.json 的持久化结构。</summary>
public sealed class CommunityData
{
    public int Version { get; set; } = 1;
    public List<Teacher> Teachers { get; set; } = new();
    public List<Anniversary> Anniversaries { get; set; } = new();
}

/// <summary>
/// v1.16 班级社区数据服务：班级老师名单与班级纪念日，持久化到 %APPDATA%\ClassPilot\community.json（原子保存、损坏回退）。
/// 今日生日/即将到来的生日会把“当前激活花名册的学生”与“老师”合并；纪念日倒计时支持每年重复与仅一次（跨年自动取下一次）。
/// 由 AppServices.Current.Community 暴露；本类线程安全，所有列表属性返回副本。
/// </summary>
public sealed class CommunityService
{
    private readonly object _gate = new();
    private readonly string _filePath;
    private readonly Func<IReadOnlyList<Roster>>? _rosters;
    private readonly Func<string?>? _activeRosterId;
    private readonly Func<DateTime> _now;
    private readonly List<Teacher> _teachers = new();
    private readonly List<Anniversary> _anniversaries = new();

    /// <summary>
    /// 宿主/测试使用。directoryOrFile：null = %APPDATA%\ClassPilot\community.json；以 .json 结尾视为文件路径，否则视为目录。
    /// rosterProvider 为空时不合并学生（仅老师）；activeRosterIdProvider 为空时取列表第一份。
    /// </summary>
    public CommunityService(
        string? directoryOrFile = null,
        Func<IReadOnlyList<Roster>>? rosterProvider = null,
        Func<string?>? activeRosterIdProvider = null,
        Func<DateTime>? now = null)
    {
        _filePath = ResolvePath(directoryOrFile);
        _rosters = rosterProvider;
        _activeRosterId = activeRosterIdProvider;
        _now = now ?? (() => DateTime.Now);
        LoadCore();
    }

    public string FilePath => _filePath;

    public event EventHandler? Changed;

    /// <summary>班级老师名单（副本）。</summary>
    public IReadOnlyList<Teacher> Teachers
    {
        get { lock (_gate) return _teachers.Select(t => t.Clone()).ToList(); }
    }

    /// <summary>班级纪念日列表（副本）。</summary>
    public IReadOnlyList<Anniversary> Anniversaries
    {
        get { lock (_gate) return _anniversaries.Select(a => a.Clone()).ToList(); }
    }

    private static string ResolvePath(string? directoryOrFile)
    {
        if (string.IsNullOrWhiteSpace(directoryOrFile)) return Path.Combine(AppPaths.Root, "community.json");
        var p = directoryOrFile.Trim();
        return p.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? p : Path.Combine(p, "community.json");
    }

    private void LoadCore()
    {
        CommunityData data;
        try
        {
            data = SafeJsonStore.Load(_filePath, () => new CommunityData());
        }
        catch (Exception ex)
        {
            Log.Error("读取 community.json 失败，已从空白开始", ex);
            data = new CommunityData();
        }
        lock (_gate)
        {
            _teachers.Clear();
            _anniversaries.Clear();
            foreach (var t in data.Teachers ?? new List<Teacher>())
            {
                if (t is null || string.IsNullOrWhiteSpace(t.Name)) continue;
                var copy = t.Clone();
                copy.Id = string.IsNullOrWhiteSpace(copy.Id) ? NewId() : copy.Id.Trim();
                copy.Name = copy.Name.Trim();
                copy.Subject = (copy.Subject ?? "").Trim();
                copy.Role = (copy.Role ?? "").Trim();
                copy.Bio = (copy.Bio ?? "").Trim();
                copy.Birthday = BirthdayParser.NormalizeToStored(copy.Birthday) ?? "";
                _teachers.Add(copy);
            }
            foreach (var a in data.Anniversaries ?? new List<Anniversary>())
            {
                if (a is null || string.IsNullOrWhiteSpace(a.Name)) continue;
                var copy = a.Clone();
                copy.Id = string.IsNullOrWhiteSpace(copy.Id) ? NewId() : copy.Id.Trim();
                copy.Name = copy.Name.Trim();
                copy.Note = (copy.Note ?? "").Trim();
                copy.Icon = (copy.Icon ?? "").Trim();
                copy.Date = NormalizeAnniversaryDate(copy.Date, copy.Recurring) ?? "";
                if (copy.Date.Length == 0) continue;
                _anniversaries.Add(copy);
            }
        }
    }

    // =========================================================================
    // 老师 CRUD
    // =========================================================================

    /// <summary>新增或更新一位老师（Id 为空或不存在则新增并分配 Id）。生日非法时按未填写处理。</summary>
    public Teacher AddOrUpdateTeacher(Teacher teacher)
    {
        if (teacher is null) throw new ArgumentNullException(nameof(teacher));
        var name = (teacher.Name ?? "").Trim();
        if (name.Length == 0) throw new ArgumentException("老师姓名不能为空。", nameof(teacher));

        Teacher stored;
        lock (_gate)
        {
            var id = (teacher.Id ?? "").Trim();
            var index = id.Length == 0 ? -1 : _teachers.FindIndex(t => string.Equals(t.Id, id, StringComparison.Ordinal));
            if (index < 0 && id.Length > 0)
            {
                // 传入的 Id 不存在：视为新增，但保留调用方给的 Id（若冲突则重新分配）
                if (_teachers.Any(t => string.Equals(t.Id, id, StringComparison.Ordinal))) id = NewId();
            }
            else if (id.Length == 0)
            {
                id = NewId();
            }
            stored = new Teacher
            {
                Id = id,
                Name = name,
                Subject = (teacher.Subject ?? "").Trim(),
                Role = (teacher.Role ?? "").Trim(),
                Birthday = BirthdayParser.NormalizeToStored(teacher.Birthday) ?? "",
                Bio = (teacher.Bio ?? "").Trim()
            };
            if (index >= 0) _teachers[index] = stored;
            else _teachers.Add(stored);
            SaveCore();
        }
        RaiseChanged();
        return stored.Clone();
    }

    /// <summary>删除一位老师；返回是否真的删除。</summary>
    public bool RemoveTeacher(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var removed = false;
        lock (_gate)
        {
            removed = _teachers.RemoveAll(t => string.Equals(t.Id, id.Trim(), StringComparison.Ordinal)) > 0;
            if (removed) SaveCore();
        }
        if (removed) RaiseChanged();
        return removed;
    }

    /// <summary>
    /// 批量合并老师（表格导入用）：按姓名（Trim，忽略大小写）匹配已有老师 → 只更新非空字段（学科/职务/生日/简介）；
    /// 匹配不到则新增。全部合并完成后只落盘一次、Changed 只广播一次；没有任何实际变化时不写文件也不广播。
    /// </summary>
    public TeacherMergeResult MergeTeachers(IReadOnlyList<Teacher> incoming)
    {
        if (incoming is null) throw new ArgumentNullException(nameof(incoming));
        var added = 0;
        var updated = 0;
        var unchanged = 0;
        lock (_gate)
        {
            foreach (var t in incoming)
            {
                if (t is null) continue;
                var name = (t.Name ?? "").Trim();
                if (name.Length == 0) continue;
                var subject = (t.Subject ?? "").Trim();
                var role = (t.Role ?? "").Trim();
                var bio = (t.Bio ?? "").Trim();
                var birthday = BirthdayParser.NormalizeToStored(t.Birthday) ?? "";
                var existing = _teachers.FirstOrDefault(x => string.Equals((x.Name ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase));
                if (existing is null)
                {
                    _teachers.Add(new Teacher
                    {
                        Id = NewId(),
                        Name = name,
                        Subject = subject,
                        Role = role,
                        Birthday = birthday,
                        Bio = bio
                    });
                    added++;
                    continue;
                }
                var changed = false;
                if (subject.Length > 0 && !string.Equals(subject, existing.Subject, StringComparison.Ordinal)) { existing.Subject = subject; changed = true; }
                if (role.Length > 0 && !string.Equals(role, existing.Role, StringComparison.Ordinal)) { existing.Role = role; changed = true; }
                if (birthday.Length > 0)
                {
                    // 导入只给了“月-日”而现有老师生日带年份时，保留原有年份（如 1985-03-05 + 03-06 → 1985-03-06）
                    var mergedBirthday = birthday.Length == 5 && existing.Birthday.Length == 10
                        ? existing.Birthday[..4] + "-" + birthday
                        : birthday;
                    if (!string.Equals(mergedBirthday, existing.Birthday, StringComparison.Ordinal)) { existing.Birthday = mergedBirthday; changed = true; }
                }
                if (bio.Length > 0 && !string.Equals(bio, existing.Bio, StringComparison.Ordinal)) { existing.Bio = bio; changed = true; }
                if (changed) updated++; else unchanged++;
            }
            if (added + updated > 0) SaveCore();
        }
        if (added + updated > 0) RaiseChanged();
        return new TeacherMergeResult { Added = added, Updated = updated, Unchanged = unchanged };
    }

    // =========================================================================
    // 纪念日 CRUD
    // =========================================================================

    /// <summary>
    /// 新增或更新一个纪念日。Recurring=true 时日期统一存 "MM-dd"（每年重复）；否则存 "yyyy-MM-dd"（仅一次）。
    /// 名称或日期为空/非法时抛 ArgumentException。
    /// </summary>
    public Anniversary AddOrUpdateAnniversary(Anniversary anniversary)
    {
        if (anniversary is null) throw new ArgumentNullException(nameof(anniversary));
        var name = (anniversary.Name ?? "").Trim();
        if (name.Length == 0) throw new ArgumentException("纪念日名称不能为空。", nameof(anniversary));
        var normalizedDate = NormalizeAnniversaryDate(anniversary.Date, anniversary.Recurring)
                             ?? throw new ArgumentException("纪念日日期格式不正确，请填写 月-日（如 09-01）或 年-月-日（如 2026-09-01）。", nameof(anniversary));

        Anniversary stored;
        lock (_gate)
        {
            var id = (anniversary.Id ?? "").Trim();
            var index = id.Length == 0 ? -1 : _anniversaries.FindIndex(a => string.Equals(a.Id, id, StringComparison.Ordinal));
            if (index < 0) id = id.Length == 0 || _anniversaries.Any(a => string.Equals(a.Id, id, StringComparison.Ordinal)) ? NewId() : id;
            stored = new Anniversary
            {
                Id = id,
                Name = name,
                Date = normalizedDate,
                Recurring = anniversary.Recurring,
                Note = (anniversary.Note ?? "").Trim(),
                Icon = (anniversary.Icon ?? "").Trim()
            };
            if (index >= 0) _anniversaries[index] = stored;
            else _anniversaries.Add(stored);
            SaveCore();
        }
        RaiseChanged();
        return stored.Clone();
    }

    /// <summary>删除一个纪念日；返回是否真的删除。</summary>
    public bool RemoveAnniversary(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var removed = false;
        lock (_gate)
        {
            removed = _anniversaries.RemoveAll(a => string.Equals(a.Id, id.Trim(), StringComparison.Ordinal)) > 0;
            if (removed) SaveCore();
        }
        if (removed) RaiseChanged();
        return removed;
    }

    /// <summary>立即落盘（通常 CRUD 已自动保存；退出/切换时可再调一次）。</summary>
    public void Save()
    {
        lock (_gate) SaveCore();
    }

    /// <summary>从磁盘重新载入（外部修改/恢复备份后使用）。</summary>
    public void Reload()
    {
        LoadCore();
        RaiseChanged();
    }

    // =========================================================================
    // 生日查询
    // =========================================================================

    /// <summary>今天过生日的人（当前激活花名册学生 + 老师），学生在前、老师在后。</summary>
    public IReadOnlyList<BirthdayPerson> GetTodayBirthdayPeople()
        => GetTodayBirthdayPeople(DateOnly.FromDateTime(_now()));

    /// <summary>指定日期过生日的人（当前激活花名册学生 + 老师）。2 月 29 日在平年按 2 月 28 日提醒。</summary>
    public IReadOnlyList<BirthdayPerson> GetTodayBirthdayPeople(DateOnly date)
    {
        var result = new List<BirthdayPerson>();
        Roster? roster = null;
        try { roster = ResolveActiveRoster(); }
        catch (Exception ex) { Log.Warn("读取激活花名册失败（生日查询仅含老师）：" + ex.Message); }
        if (roster is not null)
        {
            foreach (var s in roster.Students)
            {
                if (s is null || !s.IsValid) continue;
                if (!BirthdayParser.MatchesDate(s.Birthday, date)) continue;
                result.Add(new BirthdayPerson
                {
                    Name = s.DisplayName,
                    IsTeacher = false,
                    Role = "学生",
                    Detail = s.HasId ? s.Id.Trim() : "",
                    StudentId = s.HasId ? s.Id.Trim() : "",
                    RosterId = roster.Id,
                    StudentKey = s.Key,
                    Birthday = BirthdayParser.NormalizeToStored(s.Birthday) ?? ""
                });
            }
        }
        lock (_gate)
        {
            foreach (var t in _teachers)
            {
                if (!BirthdayParser.MatchesDate(t.Birthday, date)) continue;
                result.Add(new BirthdayPerson
                {
                    Name = t.Name,
                    IsTeacher = true,
                    Role = string.IsNullOrWhiteSpace(t.Role) ? "老师" : t.Role,
                    Detail = t.Subject ?? "",
                    Birthday = BirthdayParser.NormalizeToStored(t.Birthday) ?? ""
                });
            }
        }
        return result;
    }

    /// <summary>今天过生日的人数（学生 + 老师）。</summary>
    public int GetTodayBirthdayCount() => GetTodayBirthdayPeople().Count;

    /// <summary>从今天起 days 天内（含今天）即将过生日的人，按天数升序。</summary>
    public IReadOnlyList<UpcomingBirthday> GetUpcomingBirthdays(int days)
        => GetUpcomingBirthdays(DateOnly.FromDateTime(_now()), days);

    /// <summary>从 from 起 days 天内（含 from 当天）即将过生日的人，按天数升序；days&lt;0 返回空。</summary>
    public IReadOnlyList<UpcomingBirthday> GetUpcomingBirthdays(DateOnly from, int days)
    {
        if (days < 0) return Array.Empty<UpcomingBirthday>();
        var people = new List<BirthdayPerson>();
        // 生日查询不依赖“今天”，直接收集所有有生日的人
        try
        {
            var roster = ResolveActiveRoster();
            if (roster is not null)
            {
                foreach (var s in roster.Students)
                {
                    if (s is null || !s.IsValid || !BirthdayParser.TryGetMonthDay(s.Birthday, out _, out _)) continue;
                    people.Add(new BirthdayPerson
                    {
                        Name = s.DisplayName,
                        IsTeacher = false,
                        Role = "学生",
                        Detail = s.HasId ? s.Id.Trim() : "",
                        StudentId = s.HasId ? s.Id.Trim() : "",
                        RosterId = roster.Id,
                        StudentKey = s.Key,
                        Birthday = BirthdayParser.NormalizeToStored(s.Birthday) ?? ""
                    });
                }
            }
        }
        catch (Exception ex) { Log.Warn("读取激活花名册失败（即将到来的生日仅含老师）：" + ex.Message); }
        lock (_gate)
        {
            foreach (var t in _teachers)
            {
                if (!BirthdayParser.TryGetMonthDay(t.Birthday, out _, out _)) continue;
                people.Add(new BirthdayPerson
                {
                    Name = t.Name,
                    IsTeacher = true,
                    Role = string.IsNullOrWhiteSpace(t.Role) ? "老师" : t.Role,
                    Detail = t.Subject ?? "",
                    Birthday = BirthdayParser.NormalizeToStored(t.Birthday) ?? ""
                });
            }
        }

        var upcoming = new List<UpcomingBirthday>();
        foreach (var p in people)
        {
            if (!BirthdayParser.TryGetMonthDay(p.Birthday, out var m, out var d)) continue;
            var next = NextBirthday(m, d, from);
            var delta = next.DayNumber - from.DayNumber;
            if (delta < 0 || delta > days) continue;
            upcoming.Add(new UpcomingBirthday { Person = p, Date = next, DaysUntil = delta });
        }
        return upcoming
            .OrderBy(u => u.DaysUntil)
            .ThenBy(u => u.IsTeacher ? 1 : 0)
            .ThenBy(u => u.Person.Name, StringComparer.Ordinal)
            .ToList();
    }

    // =========================================================================
    // 纪念日倒计时
    // =========================================================================

    /// <summary>
    /// 从 from 起 days 天内（含 from 当天，days=0 只看当天）的纪念日，按剩余天数升序。
    /// 每年重复的纪念日：若今年已过则自动取明年（跨年）；2 月 29 日在平年按 2 月 28 日。
    /// 仅一次的纪念日：必须带年份，已过去的不会再返回。
    /// </summary>
    public IReadOnlyList<UpcomingAnniversary> GetUpcomingAnniversaries(DateOnly from, int days)
    {
        if (days < 0) return Array.Empty<UpcomingAnniversary>();
        List<Anniversary> snapshot;
        lock (_gate) snapshot = _anniversaries.Select(a => a.Clone()).ToList();

        var end = from.AddDays(days);
        var result = new List<UpcomingAnniversary>();
        foreach (var a in snapshot)
        {
            if (!TryResolveAnniversaryOccurrence(a, from, out var next)) continue;
            if (next < from || next > end) continue;
            result.Add(new UpcomingAnniversary
            {
                Anniversary = a,
                Date = next,
                DaysUntil = next.DayNumber - from.DayNumber
            });
        }
        return result
            .OrderBy(u => u.DaysUntil)
            .ThenBy(u => u.Name, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>最近的一个纪念日（含今天）；没有则返回 null。</summary>
    public UpcomingAnniversary? GetNearestAnniversary(DateOnly from)
    {
        var list = GetUpcomingAnniversaries(from, 366);
        return list.Count > 0 ? list[0] : null;
    }

    // =========================================================================
    // 内部
    // =========================================================================

    private Roster? ResolveActiveRoster()
    {
        if (_rosters is null) return null;
        var list = _rosters();
        if (list is null || list.Count == 0) return null;
        string? activeId = null;
        try { activeId = _activeRosterId?.Invoke(); } catch { /* 回退到第一份 */ }
        if (!string.IsNullOrWhiteSpace(activeId))
        {
            var hit = list.FirstOrDefault(r => string.Equals(r.Id, activeId, StringComparison.Ordinal));
            if (hit is not null) return hit;
        }
        return list[0];
    }

    /// <summary>下一次生日（含 from 当天）。</summary>
    private static DateOnly NextBirthday(int month, int day, DateOnly from)
    {
        var candidate = SafeDate(from.Year, month, day);
        if (candidate < from) candidate = SafeDate(from.Year + 1, month, day);
        return candidate;
    }

    /// <summary>按“每年重复（2 月 29 日平年落到 2 月 28 日）”构造日期。</summary>
    private static DateOnly SafeDate(int year, int month, int day)
    {
        var dim = DateTime.DaysInMonth(year, month);
        return new DateOnly(year, month, Math.Min(day, dim));
    }

    /// <summary>把用户输入的纪念日日期规范成存储格式；非法返回 null。</summary>
    private string? NormalizeAnniversaryDate(string? raw, bool recurring)
    {
        if (!BirthdayParser.TryParse(raw, out var value)) return null;
        if (recurring) return $"{value.Month:00}-{value.Day:00}";
        var year = value.Year ?? _now().Year;
        if (year < 1900 || year > 2200) return null;
        if (value.Day > DateTime.DaysInMonth(year, value.Month)) return null;
        return $"{year:0000}-{value.Month:00}-{value.Day:00}";
    }

    /// <summary>计算某条纪念日相对 from 的下一次发生日期。</summary>
    private static bool TryResolveAnniversaryOccurrence(Anniversary a, DateOnly from, out DateOnly next)
    {
        next = default;
        if (!BirthdayParser.TryGetMonthDay(a.Date, out var month, out var day)) return false;
        if (a.Recurring)
        {
            next = SafeDate(from.Year, month, day);
            if (next < from) next = SafeDate(from.Year + 1, month, day);
            return true;
        }
        // 仅一次：必须有年份
        if (a.Date.Length < 10) return false;
        if (!DateOnly.TryParseExact(a.Date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var once))
            return false;
        if (once < from) return false;
        next = once;
        return true;
    }

    private void SaveCore()
    {
        var data = new CommunityData
        {
            Version = 1,
            Teachers = _teachers.Select(t => t.Clone()).ToList(),
            Anniversaries = _anniversaries.Select(a => a.Clone()).ToList()
        };
        SafeJsonStore.Save(_filePath, data);
    }

    private void RaiseChanged()
    {
        try { Changed?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { Log.Error("community Changed 事件处理失败", ex); }
    }

    private static string NewId() => Guid.NewGuid().ToString("N");
}
