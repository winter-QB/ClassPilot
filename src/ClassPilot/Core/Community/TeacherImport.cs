using System.Text;
using System.Text.RegularExpressions;
using ClassPilot.Core.IO;
using ClassPilot.Core.Rosters;

namespace ClassPilot.Core.Community;

/// <summary>老师表格里一列的角色（v1.16 审计 M2：老师名单支持表格导入）。</summary>
public enum TeacherColumnKind
{
    Unknown = 0,
    Name = 1,
    Subject = 2,
    Role = 3,
    Birthday = 4,
    Bio = 5
}

/// <summary>单个工作表的老师表格识别结果。</summary>
public sealed class TeacherSheetAnalysis
{
    /// <summary>表头所在行（0-based）；-1 表示没有表头，已按列内容推断。</summary>
    public int HeaderRow { get; init; } = -1;
    public IReadOnlyList<string> Headers { get; init; } = Array.Empty<string>();
    public int? NameColumn { get; init; }
    public int? SubjectColumn { get; init; }
    public int? RoleColumn { get; init; }
    public int? BirthdayColumn { get; init; }
    public int? BioColumn { get; init; }
    /// <summary>表头/数据区中非空数据行数。</summary>
    public int DataRowCount { get; init; }
    public IReadOnlyList<IReadOnlyList<string>> SampleRows { get; init; } = Array.Empty<IReadOnlyList<string>>();
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    public bool HasHeader => HeaderRow >= 0;
    public bool HasRequiredColumns => NameColumn.HasValue;
}

/// <summary>
/// 老师名单表格识别器：表头同义词（姓名/老师/教师/姓名（必填）、学科/科目/任教、职务/身份/角色/职称、生日/出生日期、简介/备注）
/// + 无表头按列内容合理推断（默认顺序：姓名、学科、职务、生日、简介）。生日复用 <see cref="BirthdayParser"/>（多格式/Excel 序列号/日期单元格）。
/// 只服务老师名单，不会碰学生花名册。
/// </summary>
public static class TeacherImportAnalyzer
{
    public const int MaxSampleRows = 12;
    public const int MaxNameLength = 40;
    public const int MaxBioLength = 1000;

    private const int ScanRows = 12;

    private static readonly string[] NameExact = { "姓名", "老师", "教师", "名字", "name", "teacher", "teachername", "fullname", "老师姓名", "教师姓名" };
    private static readonly string[] NameStrongContains = { "姓名", "名字", "teacher", "fullname" };
    private static readonly string[] SubjectExact = { "学科", "科目", "任教", "任教学科", "任教科目", "所教学科", "课程", "subject", "course" };
    private static readonly string[] SubjectContains = { "学科", "科目", "任教", "所教", "课程", "subject" };
    private static readonly string[] RoleExact = { "职务", "身份", "角色", "职称", "职位", "岗位", "头衔", "职务身份", "role", "position", "title", "job", "duty" };
    private static readonly string[] RoleContains = { "职务", "身份", "角色", "职称", "职位", "岗位", "头衔", "role", "position", "title" };
    private static readonly string[] BirthdayExact = { "生日", "出生日期", "出生年月日", "出生年月", "出生日", "birthday", "birthdate", "birth", "dateofbirth", "dob" };
    private static readonly string[] BirthdayContains = { "生日", "出生日期", "出生年月", "出生日", "birthday", "birthdate", "dateofbirth", "dob" };
    private static readonly string[] BioExact = { "简介", "备注", "说明", "介绍", "简历", "个人简介", "教师简介", "bio", "note", "notes", "remark", "remarks", "description", "intro", "introduction", "profile" };
    private static readonly string[] BioContains = { "简介", "备注", "说明", "介绍", "简历", "bio", "note", "remark", "description", "intro", "profile" };

    private static readonly Regex StripHeaderRegex = new(@"[\s\(\)（）\[\]【】:：,，.。\-_/\\]+", RegexOptions.Compiled);
    private static readonly Regex PureDigitsRegex = new(@"^\d+$", RegexOptions.Compiled);

    /// <summary>表头归一化：去括号及其中说明、去空白与常见标点、转小写（“姓名（必填）”→“姓名”，“职务/身份”→“职务身份”）。</summary>
    public static string NormalizeHeader(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var s = text.Trim();
        s = Regex.Replace(s, @"[\(（\[【].*?[\)）\]】]", "");
        s = StripHeaderRegex.Replace(s, "");
        return s.ToLowerInvariant();
    }

    /// <summary>按表头文字匹配列角色；无法识别返回 Unknown。</summary>
    public static TeacherColumnKind MatchHeaderCell(string? text)
    {
        var h = NormalizeHeader(text);
        if (h.Length == 0) return TeacherColumnKind.Unknown;
        if (h.Any(char.IsAsciiDigit)) return TeacherColumnKind.Unknown;

        // 1) 精确匹配（"老师"/"教师"只接受精确匹配，避免把数据里的“李老师”误当表头）
        if (NameExact.Contains(h)) return TeacherColumnKind.Name;
        if (SubjectExact.Contains(h)) return TeacherColumnKind.Subject;
        if (RoleExact.Contains(h)) return TeacherColumnKind.Role;
        if (BirthdayExact.Contains(h)) return TeacherColumnKind.Birthday;
        if (BioExact.Contains(h)) return TeacherColumnKind.Bio;

        // 2) 包含匹配：先排除出生地/籍贯等非生日列
        if (h.Contains("出生地", StringComparison.Ordinal) || h.Contains("籍贯", StringComparison.Ordinal)
            || h.Contains("birthplace", StringComparison.Ordinal) || h.Contains("hometown", StringComparison.Ordinal))
            return TeacherColumnKind.Unknown;

        if (NameStrongContains.Any(w => h.Contains(w, StringComparison.Ordinal))) return TeacherColumnKind.Name;
        if (BirthdayContains.Any(w => h.Contains(w, StringComparison.Ordinal))) return TeacherColumnKind.Birthday;
        if (BioContains.Any(w => h.Contains(w, StringComparison.Ordinal))) return TeacherColumnKind.Bio;
        if (SubjectContains.Any(w => h.Contains(w, StringComparison.Ordinal))) return TeacherColumnKind.Subject;
        if (RoleContains.Any(w => h.Contains(w, StringComparison.Ordinal))) return TeacherColumnKind.Role;
        return TeacherColumnKind.Unknown;
    }

    /// <summary>分析一个工作表（自动识别表头；没有表头时按列内容推断）。</summary>
    public static TeacherSheetAnalysis Analyze(SheetData sheet) => AnalyzeCore(sheet, null);

    /// <summary>按指定表头行分析（-1 表示强制按无表头推断）。</summary>
    public static TeacherSheetAnalysis Analyze(SheetData sheet, int headerRowOverride) => AnalyzeCore(sheet, headerRowOverride);

    private static TeacherSheetAnalysis AnalyzeCore(SheetData sheet, int? headerRowOverride)
    {
        var warnings = new List<string>();
        var rows = sheet.Rows;
        if (rows.Count == 0 || rows.All(r => r.All(string.IsNullOrWhiteSpace)))
        {
            return new TeacherSheetAnalysis { Warnings = new[] { "这个工作表是空的。" } };
        }

        int headerRow;
        var headerKinds = new Dictionary<int, TeacherColumnKind>();
        if (headerRowOverride is { } forced)
        {
            headerRow = forced >= rows.Count ? -1 : forced;
            if (headerRow >= 0)
            {
                for (var c = 0; c < rows[headerRow].Count; c++)
                {
                    var kind = MatchHeaderCell(rows[headerRow][c]);
                    if (kind != TeacherColumnKind.Unknown) headerKinds[c] = kind;
                }
            }
        }
        else
        {
            headerRow = DetectHeaderRow(rows, out headerKinds);
        }

        var columnCount = Math.Max(rows.Max(r => r.Count), headerRow >= 0 && headerRow < rows.Count ? rows[headerRow].Count : 0);
        if (columnCount <= 0) columnCount = 1;

        int? nameColumn = null, subjectColumn = null, roleColumn = null, birthdayColumn = null, bioColumn = null;
        if (headerRow >= 0)
        {
            for (var c = 0; c < columnCount; c++)
            {
                switch (headerKinds.TryGetValue(c, out var kind) ? kind : TeacherColumnKind.Unknown)
                {
                    case TeacherColumnKind.Name when nameColumn is null: nameColumn = c; break;
                    case TeacherColumnKind.Subject when subjectColumn is null: subjectColumn = c; break;
                    case TeacherColumnKind.Role when roleColumn is null: roleColumn = c; break;
                    case TeacherColumnKind.Birthday when birthdayColumn is null: birthdayColumn = c; break;
                    case TeacherColumnKind.Bio when bioColumn is null: bioColumn = c; break;
                }
            }
        }

        var dataStart = headerRow >= 0 ? headerRow + 1 : 0;
        if (headerRow < 0 || nameColumn is null)
        {
            // 没有表头（或表头里没有姓名列）时按数据内容推断；表头没有姓名列时不信任表头映射，整表重新推断
            var inferred = InferColumnsFromData(rows, dataStart, columnCount);
            nameColumn = inferred.Name ?? nameColumn;
            subjectColumn = inferred.Subject ?? subjectColumn;
            roleColumn = inferred.Role ?? roleColumn;
            birthdayColumn = inferred.Birthday ?? birthdayColumn;
            bioColumn = inferred.Bio ?? bioColumn;
        }

        // 列去重（同一列不能被识别成两个角色；优先级：姓名 > 生日 > 学科 > 职务 > 简介）
        subjectColumn = Distinct(subjectColumn, nameColumn, birthdayColumn);
        roleColumn = Distinct(roleColumn, nameColumn, birthdayColumn, subjectColumn);
        bioColumn = Distinct(bioColumn, nameColumn, birthdayColumn, subjectColumn, roleColumn);

        var headers = new List<string>(columnCount);
        for (var c = 0; c < columnCount; c++)
        {
            var text = headerRow >= 0 ? sheet.Cell(headerRow, c).Trim() : "";
            headers.Add(string.IsNullOrWhiteSpace(text) ? $"第{c + 1}列" : text);
        }

        var sample = new List<IReadOnlyList<string>>();
        var dataRowCount = 0;
        for (var r = dataStart; r < rows.Count; r++)
        {
            var row = rows[r];
            if (row.All(string.IsNullOrWhiteSpace)) continue;
            dataRowCount++;
            if (sample.Count < MaxSampleRows) sample.Add(Pad(row, columnCount));
        }

        if (headerRow < 0)
            warnings.Add("没有识别到表头，已按列内容推断（默认顺序：姓名、学科、职务、生日、简介），请核对下方预览。");
        if (nameColumn is null)
            warnings.Add("没有识别到“姓名 / 老师 / 教师”列，无法导入。请确保表格第一列或表头包含“姓名/老师/教师”。");
        if (dataRowCount == 0) warnings.Add("表头下方没有数据行。");

        return new TeacherSheetAnalysis
        {
            HeaderRow = headerRow,
            Headers = headers,
            NameColumn = nameColumn,
            SubjectColumn = subjectColumn,
            RoleColumn = roleColumn,
            BirthdayColumn = birthdayColumn,
            BioColumn = bioColumn,
            DataRowCount = dataRowCount,
            SampleRows = sample,
            Warnings = warnings
        };
    }

    private static int? Distinct(int? column, params int?[] taken)
    {
        if (column is null) return null;
        return taken.Any(t => t == column) ? null : column;
    }

    private static bool IsPureNumber(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var t = raw.Trim();
        return PureDigitsRegex.IsMatch(t) || double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
    }

    private static bool LooksLikeDataCell(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var t = raw.Trim();
        if (BirthdayParser.LooksLikeDateText(t)) return true;
        if (IsPureNumber(t)) return true;
        return false;
    }

    /// <summary>扫描前 12 行找表头：至少 2 个可识别表头单元格，或单列“姓名/老师/教师”表头；且该行不能混有日期/数字等数据形态单元格。</summary>
    private static int DetectHeaderRow(IReadOnlyList<IReadOnlyList<string>> rows, out Dictionary<int, TeacherColumnKind> kinds)
    {
        kinds = new Dictionary<int, TeacherColumnKind>();
        var limit = Math.Min(rows.Count, ScanRows);
        for (var r = 0; r < limit; r++)
        {
            var row = rows[r];
            if (row.All(string.IsNullOrWhiteSpace)) continue;
            var map = new Dictionary<int, TeacherColumnKind>();
            for (var c = 0; c < row.Count; c++)
            {
                var kind = MatchHeaderCell(row[c]);
                if (kind != TeacherColumnKind.Unknown) map[c] = kind;
            }
            if (map.Count == 0) continue;
            // 表头行不应混有日期/数字等数据形态单元格（如 “李老师,语文,1985-03-05”）
            if (row.Any(LooksLikeDataCell)) continue;
            var nonEmpty = row.Count(v => !string.IsNullOrWhiteSpace(v));
            var hasNameHeader = map.Values.Contains(TeacherColumnKind.Name);
            if (map.Count >= 2 || (map.Count == 1 && hasNameHeader && nonEmpty == 1))
            {
                kinds = map;
                return r;
            }
        }
        return -1;
    }

    private static (int? Name, int? Subject, int? Role, int? Birthday, int? Bio) InferColumnsFromData(
        IReadOnlyList<IReadOnlyList<string>> rows,
        int dataStart,
        int columnCount)
    {
        var values = new List<List<string>>(columnCount);
        for (var c = 0; c < columnCount; c++) values.Add(new List<string>());
        for (var r = dataStart; r < rows.Count; r++)
        {
            var row = rows[r];
            if (row.All(string.IsNullOrWhiteSpace)) continue;
            for (var c = 0; c < columnCount; c++)
            {
                var v = c < row.Count ? (row[c] ?? "").Trim() : "";
                if (v.Length > 0) values[c].Add(v);
            }
        }

        // 生日列：带分隔符/中文日期占比高（或整列都是 5–6 位 Excel 序列号）
        int? birthdayColumn = null;
        var bestDateRatio = 0.6;
        for (var c = 0; c < columnCount; c++)
        {
            if (values[c].Count == 0) continue;
            var dateHits = values[c].Count(v =>
                BirthdayParser.LooksLikeDateText(v) ||
                (v.All(char.IsAsciiDigit) && (v.Length is 5 or 6) && BirthdayParser.TryParse(v, out _)));
            var ratio = (double)dateHits / values[c].Count;
            if (ratio > bestDateRatio)
            {
                bestDateRatio = ratio;
                birthdayColumn = c;
            }
        }

        // 姓名列：最像人名的列（复用花名册“像姓名”的内容特征，但排除日期/序号/表头词）
        int? nameColumn = null;
        var bestNameRatio = 0.6;
        for (var c = 0; c < columnCount; c++)
        {
            if (c == birthdayColumn || values[c].Count == 0) continue;
            var hits = values[c].Count(v =>
                MatchHeaderCell(v) == TeacherColumnKind.Unknown &&
                !BirthdayParser.LooksLikeDateText(v) &&
                RosterImportAnalyzer.LooksLikePersonName(v) &&
                v.Length <= MaxNameLength);
            var ratio = (double)hits / values[c].Count;
            if (ratio > bestNameRatio)
            {
                bestNameRatio = ratio;
                nameColumn = c;
            }
        }
        if (nameColumn is null)
        {
            // 兜底：第一列非空、不是日期列、也不像纯数字序号 → 当姓名列
            for (var c = 0; c < columnCount; c++)
            {
                if (c == birthdayColumn || values[c].Count == 0) continue;
                var numericRatio = (double)values[c].Count(IsPureNumber) / values[c].Count;
                // 多数单元格是纯数字的列（学号/成绩/序号）不能当姓名列，避免把“学号,成绩”这类无关表格的第一列误当姓名
                if (numericRatio >= 0.5) continue;
                nameColumn = c;
                break;
            }
        }

        // 剩余列：文本较长的优先当简介；其余短文本从左到右依次当“学科”“职务”。
        var remaining = Enumerable.Range(0, columnCount)
            .Where(c => c != nameColumn && c != birthdayColumn && values[c].Count > 0)
            .ToList();
        int? subjectColumn = null, roleColumn = null, bioColumn = null;
        var shortCols = new List<int>();
        foreach (var c in remaining)
        {
            var avgLen = values[c].Average(v => (double)v.Length);
            var looksLong = avgLen >= 14;
            if (looksLong)
            {
                bioColumn ??= c;
            }
            else
            {
                shortCols.Add(c);
            }
        }
        if (shortCols.Count >= 1) subjectColumn = shortCols[0];
        if (shortCols.Count >= 2) roleColumn = shortCols[1];
        if (shortCols.Count >= 3) bioColumn ??= shortCols[2];
        // 如果只有一列剩余且它被当成了学科，但平均长度很长（其实是简介）：只在完全没有短列时才纠正
        if (subjectColumn is null && roleColumn is null && bioColumn is not null)
        {
            // 只有一列长文本：默认当“学科”（老师表最常见的第二列是学科），除非它明显是句子（含标点/长度 > 24）
            var bio = bioColumn.Value;
            var avg = values[bio].Average(v => (double)v.Length);
            if (avg < 24 && !values[bio].Any(v => v.Contains('，') || v.Contains('。') || v.Contains(',')))
            {
                subjectColumn = bio;
                bioColumn = null;
            }
        }
        return (nameColumn, subjectColumn, roleColumn, birthdayColumn, bioColumn);
    }

    private static IReadOnlyList<string> Pad(IReadOnlyList<string> row, int columnCount)
    {
        var list = new List<string>(columnCount);
        for (var c = 0; c < columnCount; c++) list.Add(c < row.Count ? row[c] ?? "" : "");
        return list;
    }
}

/// <summary>一位待导入老师（已做表内重复合并）。</summary>
public sealed class TeacherImportCandidate
{
    public Teacher Teacher { get; init; } = new();
    /// <summary>首次出现的 Excel 行号（1-based）。</summary>
    public int FirstRow { get; init; }
    /// <summary>按姓名（Trim）匹配到已有老师 → true；否则新增。</summary>
    public bool IsUpdate { get; init; }
    /// <summary>导入后是否会实际改变已有信息（新增恒为 true）。</summary>
    public bool HasChanges { get; init; }
    public string ActionText => !IsUpdate ? "新增" : HasChanges ? "更新" : "无变化";
}

/// <summary>老师表格导入计划（预览用；构建计划不会修改社区数据，只有 Apply 才会写入）。</summary>
public sealed class TeacherImportPlan
{
    public string FilePath { get; init; } = "";
    public string SheetName { get; init; } = "";
    public int HeaderRow { get; init; } = -1;
    public bool HeaderDetected => HeaderRow >= 0;
    /// <summary>列映射文字，如 “姓名=第1列，学科=第2列，生日=第4列”。</summary>
    public string ColumnSummary { get; init; } = "";
    public IReadOnlyList<TeacherImportCandidate> Candidates { get; init; } = Array.Empty<TeacherImportCandidate>();
    public IReadOnlyList<Teacher> Teachers => Candidates.Select(c => c.Teacher).ToList();

    public int NewCount { get; init; }
    public int UpdateCount { get; init; }
    public int UnchangedCount { get; init; }
    public int SkippedEmptyName { get; init; }
    public int SkippedInvalidName { get; init; }
    public int SkippedHeaderRepeat { get; init; }
    public int DuplicateRows { get; init; }
    public int InvalidBirthdayRows { get; init; }
    public int ParsedCount => Candidates.Count;
    public int SkippedRows => SkippedEmptyName + SkippedInvalidName + SkippedHeaderRepeat;
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    /// <summary>中文总结（预览摘要栏）。</summary>
    public string Summary { get; init; } = "";
}

/// <summary>老师批量合并结果。</summary>
public sealed class TeacherMergeResult
{
    public int Added { get; init; }
    public int Updated { get; init; }
    public int Unchanged { get; init; }
}

/// <summary>老师导入合并结果（Apply 返回值）。</summary>
public sealed class TeacherImportApplyResult
{
    public int Added { get; init; }
    public int Updated { get; init; }
    public int Unchanged { get; init; }
}

/// <summary>
/// 老师名单表格导入服务：读取 .xlsx/.xlsm/.csv/.tsv/.txt（复用 <see cref="SpreadsheetReader"/>），自动识别表头或无表头推断，
/// 生成预览计划（不写数据）；用户确认后 <see cref="Apply"/> 按姓名（Trim，忽略大小写）合并：
/// 已有老师仅更新非空字段（学科/职务/生日/简介），没有则新增；成功后一次性保存 community.json 并广播 Changed。
/// </summary>
public static class TeacherImportService
{
    public static WorkbookData LoadWorkbook(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new InvalidOperationException("请先选择要导入的表格文件。");
        if (!File.Exists(filePath))
            throw new InvalidOperationException($"找不到文件：{filePath}");
        try
        {
            return SpreadsheetReader.Load(filePath);
        }
        catch (NotSupportedException ex)
        {
            throw new InvalidOperationException(ex.Message, ex);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidOperationException("这个文件看起来不是有效的表格：" + ex.Message, ex);
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException("读取文件失败，文件可能正被其他程序占用：" + ex.Message, ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new InvalidOperationException("没有权限读取这个文件：" + ex.Message, ex);
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("无法解析这个文件：" + ex.Message, ex);
        }
    }

    /// <summary>读取文件并生成预览计划（不修改社区数据）。</summary>
    public static TeacherImportPlan BuildPlan(string filePath, string? sheetName, CommunityService community)
    {
        if (community is null) throw new ArgumentNullException(nameof(community));
        var workbook = LoadWorkbook(filePath);
        return BuildPlan(workbook, sheetName, community, filePath);
    }

    /// <summary>从已读取的工作簿生成预览计划（切换工作表时不用重新读文件）。</summary>
    public static TeacherImportPlan BuildPlan(WorkbookData workbook, string? sheetName, CommunityService community, string? filePath = null)
    {
        if (workbook is null) throw new ArgumentNullException(nameof(workbook));
        if (community is null) throw new ArgumentNullException(nameof(community));
        if (workbook.Sheets.Count == 0) throw new InvalidOperationException("文件里没有可读取的工作表。");
        SheetData? sheet = null;
        if (!string.IsNullOrWhiteSpace(sheetName))
            sheet = workbook.Sheets.FirstOrDefault(s => string.Equals(s.Name, sheetName, StringComparison.OrdinalIgnoreCase));
        sheet ??= workbook.Sheets[0];

        var analysis = TeacherImportAnalyzer.Analyze(sheet);
        var warnings = new List<string>();
        foreach (var w in analysis.Warnings) if (!warnings.Contains(w)) warnings.Add(w);

        var parsed = new List<ParsedTeacher>();
        var byName = new Dictionary<string, ParsedTeacher>(StringComparer.OrdinalIgnoreCase);
        var emptyName = 0;
        var invalidName = 0;
        var headerRepeat = 0;
        var duplicateRows = 0;
        var invalidBirthday = 0;

        var start = analysis.HeaderRow >= 0 ? analysis.HeaderRow + 1 : 0;
        for (var r = start; r < sheet.Rows.Count; r++)
        {
            var row = sheet.Rows[r];
            if (row.All(string.IsNullOrWhiteSpace)) continue;
            var nameRaw = Cell(row, analysis.NameColumn);
            if (nameRaw.Length == 0)
            {
                emptyName++;
                continue;
            }
            // 表格中间重复出现的表头行（如分页导出）直接跳过
            if (IsRepeatedHeaderRow(row, analysis))
            {
                headerRepeat++;
                continue;
            }
            var name = nameRaw.Trim();
            if (name.Length > TeacherImportAnalyzer.MaxNameLength || name.Any(char.IsControl) || IsNumericName(name))
            {
                invalidName++;
                continue;
            }
            var subject = LimitBio(Cell(row, analysis.SubjectColumn), 120);
            var role = LimitBio(Cell(row, analysis.RoleColumn), 80);
            var bio = LimitBio(Cell(row, analysis.BioColumn), TeacherImportAnalyzer.MaxBioLength);
            var birthdayRaw = Cell(row, analysis.BirthdayColumn);
            var birthday = BirthdayParser.NormalizeToStored(birthdayRaw);
            if (birthday is null && birthdayRaw.Length > 0) invalidBirthday++;

            if (byName.TryGetValue(name, out var existing))
            {
                // 表内同名（Trim 后）：合并为同一位老师，后面的非空字段覆盖/补齐
                duplicateRows++;
                if (subject.Length > 0) existing.Teacher.Subject = subject;
                if (role.Length > 0) existing.Teacher.Role = role;
                if (birthday is { Length: > 0 }) existing.Teacher.Birthday = birthday;
                if (bio.Length > 0) existing.Teacher.Bio = bio;
                continue;
            }
            var teacher = new Teacher
            {
                Name = name,
                Subject = subject,
                Role = role,
                Birthday = birthday ?? "",
                Bio = bio
            };
            var item = new ParsedTeacher { Teacher = teacher, FirstRow = r + 1 };
            parsed.Add(item);
            byName[name] = item;
        }

        // 与现有老师合并：按姓名 Trim 匹配（忽略大小写）
        var existingTeachers = community.Teachers;
        var existingByName = new Dictionary<string, Teacher>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in existingTeachers)
        {
            var key = (t.Name ?? "").Trim();
            if (key.Length > 0 && !existingByName.ContainsKey(key)) existingByName[key] = t;
        }

        var candidates = new List<TeacherImportCandidate>(parsed.Count);
        int newCount = 0, updateCount = 0, unchangedCount = 0;
        foreach (var item in parsed)
        {
            if (existingByName.TryGetValue(item.Teacher.Name.Trim(), out var old))
            {
                var changed = WouldChange(old, item.Teacher);
                if (changed) updateCount++; else unchangedCount++;
                candidates.Add(new TeacherImportCandidate { Teacher = item.Teacher, FirstRow = item.FirstRow, IsUpdate = true, HasChanges = changed });
            }
            else
            {
                newCount++;
                candidates.Add(new TeacherImportCandidate { Teacher = item.Teacher, FirstRow = item.FirstRow, IsUpdate = false, HasChanges = true });
            }
        }

        if (emptyName > 0) warnings.Add($"跳过 {emptyName} 行空姓名记录");
        if (invalidName > 0) warnings.Add($"跳过 {invalidName} 行无效姓名记录（姓名过长、含非法字符或为纯数字）");
        if (headerRepeat > 0) warnings.Add($"跳过 {headerRepeat} 行重复表头");
        if (duplicateRows > 0) warnings.Add($"发现 {duplicateRows} 行重复姓名，已合并为同一位老师的信息");
        if (invalidBirthday > 0) warnings.Add($"{invalidBirthday} 行生日格式无法识别（已留空，可导入后在老师列表里补填）");

        var summary = new StringBuilder();
        if (candidates.Count == 0)
        {
            summary.Append("没有解析到可导入的老师，请检查表格内容或表头（第一列应为姓名）。");
        }
        else
        {
            summary.Append($"解析到 {candidates.Count} 位老师：新增 {newCount} 位，更新 {updateCount} 位");
            if (unchangedCount > 0) summary.Append($"（其中 {unchangedCount} 位与现有信息一致）");
            var skipped = new List<string>();
            if (emptyName > 0) skipped.Add($"空姓名 {emptyName} 行");
            if (invalidName > 0) skipped.Add($"无效姓名 {invalidName} 行");
            if (headerRepeat > 0) skipped.Add($"重复表头 {headerRepeat} 行");
            if (duplicateRows > 0) skipped.Add($"重复姓名合并 {duplicateRows} 行");
            if (invalidBirthday > 0) skipped.Add($"生日无法识别 {invalidBirthday} 行（已留空）");
            if (skipped.Count > 0) summary.Append("；").Append(string.Join("，", skipped));
            summary.Append("。");
        }

        return new TeacherImportPlan
        {
            FilePath = filePath ?? workbook.SourcePath ?? "",
            SheetName = sheet.Name,
            HeaderRow = analysis.HeaderRow,
            ColumnSummary = DescribeColumns(analysis),
            Candidates = candidates,
            NewCount = newCount,
            UpdateCount = updateCount,
            UnchangedCount = unchangedCount,
            SkippedEmptyName = emptyName,
            SkippedInvalidName = invalidName,
            SkippedHeaderRepeat = headerRepeat,
            DuplicateRows = duplicateRows,
            InvalidBirthdayRows = invalidBirthday,
            Warnings = warnings,
            Summary = summary.ToString()
        };
    }

    /// <summary>确认导入：按姓名合并到社区数据（只更新非空字段 / 新增），一次性保存并广播 Changed。取消时不要调用本方法。</summary>
    public static TeacherImportApplyResult Apply(CommunityService community, TeacherImportPlan plan)
    {
        if (community is null) throw new ArgumentNullException(nameof(community));
        if (plan is null) throw new ArgumentNullException(nameof(plan));
        var result = community.MergeTeachers(plan.Teachers);
        return new TeacherImportApplyResult { Added = result.Added, Updated = result.Updated, Unchanged = result.Unchanged };
    }

    private sealed class ParsedTeacher
    {
        public Teacher Teacher { get; init; } = new();
        public int FirstRow { get; init; }
    }

    private static string Cell(IReadOnlyList<string> row, int? column)
    {
        if (column is not { } c || c < 0 || c >= row.Count) return "";
        return (row[c] ?? "").Trim();
    }

    private static string LimitBio(string text, int max)
        => text.Length <= max ? text : text[..max];

    private static bool IsNumericName(string name)
    {
        var t = name.Trim();
        if (t.Length == 0) return true;
        if (t.All(ch => char.IsAsciiDigit(ch))) return true;
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
    }

    private static bool IsRepeatedHeaderRow(IReadOnlyList<string> row, TeacherSheetAnalysis analysis)
    {
        if (!analysis.HasHeader) return false;
        // 姓名列单元格本身必须是一个“姓名类表头词”，且整行至少还有一个其他表头词（或只有一个非空单元格）
        var nameCell = Cell(row, analysis.NameColumn);
        if (TeacherImportAnalyzer.MatchHeaderCell(nameCell) != TeacherColumnKind.Name) return false;
        var nonEmpty = row.Count(v => !string.IsNullOrWhiteSpace(v));
        if (nonEmpty <= 1) return true;
        var headerHits = row.Count(v => TeacherImportAnalyzer.MatchHeaderCell(v) != TeacherColumnKind.Unknown);
        return headerHits >= 2;
    }

    private static bool WouldChange(Teacher old, Teacher incoming)
    {
        if (incoming.Subject.Length > 0 && !string.Equals(incoming.Subject, old.Subject ?? "", StringComparison.Ordinal)) return true;
        if (incoming.Role.Length > 0 && !string.Equals(incoming.Role, old.Role ?? "", StringComparison.Ordinal)) return true;
        if (incoming.Bio.Length > 0 && !string.Equals(incoming.Bio, old.Bio ?? "", StringComparison.Ordinal)) return true;
        if (incoming.Birthday.Length > 0)
        {
            var oldBirthday = BirthdayParser.NormalizeToStored(old.Birthday) ?? "";
            // 与 CommunityService.MergeTeachers 同口径：导入不带年份时保留已有年份
            var merged = incoming.Birthday.Length == 5 && oldBirthday.Length == 10 ? oldBirthday[..4] + "-" + incoming.Birthday : incoming.Birthday;
            if (!string.Equals(merged, oldBirthday, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static string DescribeColumns(TeacherSheetAnalysis a)
    {
        var parts = new List<string>();
        if (a.NameColumn is { } n) parts.Add($"姓名=第{n + 1}列");
        if (a.SubjectColumn is { } s) parts.Add($"学科=第{s + 1}列");
        if (a.RoleColumn is { } r) parts.Add($"职务/身份=第{r + 1}列");
        if (a.BirthdayColumn is { } b) parts.Add($"生日=第{b + 1}列");
        if (a.BioColumn is { } o) parts.Add($"简介=第{o + 1}列");
        return parts.Count == 0 ? "未识别到可用列" : string.Join("，", parts);
    }
}
