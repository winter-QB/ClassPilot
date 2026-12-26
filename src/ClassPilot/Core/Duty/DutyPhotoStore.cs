using System.Text;
using System.Text.Json;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Remote;

namespace ClassPilot.Core.Duty;

/// <summary>v1.16 值日拍照留档：保存/校验结果（StatusCode 与 HTTP 状态码一致：200/400/403/413/415/500）。</summary>
public sealed record DutyPhotoResult(
    int StatusCode,
    bool Ok,
    string Message,
    string? FullPath = null,
    string? RelativePath = null,
    long Size = 0,
    string? Format = null);

/// <summary>v1.16 已留档照片条目（供值日窗口“值日留档照片”列表展示）。</summary>
public sealed class DutyPhotoInfo
{
    public string FullPath { get; init; } = "";
    public string RelativePath { get; init; } = "";
    public string Date { get; init; } = "";
    public string FileName { get; init; } = "";
    public long Size { get; init; }
    public DateTime ModifiedAt { get; init; }
}

/// <summary>
/// v1.16 值日拍照留档的纯逻辑（便于单元测试）：
/// • 手机网页上传的照片（JSON：{ name, data(base64) }）在这里做角色校验、大小校验、格式嗅探、文件名安全化与落盘；
/// • 保存目录可由用户设置（AppSettings.DutyPhotoDirectory），留空 = %APPDATA%\ClassPilot\duty-photos；
/// • 按日期建子目录（yyyy-MM-dd），文件名 = HHmmss_上传人_安全化原文件名.扩展名；
/// • 单张上限 15MB（MaxPhotoBytes）；手机网页会先压缩到约 1600px / JPEG 0.8 再上传，远小于中继 8MB 请求上限。
/// </summary>
public static class DutyPhotoStore
{
    /// <summary>单张照片字节上限：15MB。</summary>
    public const int MaxPhotoBytes = 15 * 1024 * 1024;
    /// <summary>上传请求体（JSON + Base64，约 4/3 膨胀）上限：21MB。</summary>
    public const int MaxRequestBytes = 21 * 1024 * 1024;
    /// <summary>v1.16：留档目录默认总容量上限（MB），可用 AppSettings.DutyPhotoMaxTotalMB 调整。</summary>
    public const int DefaultMaxTotalMB = 2048;
    public const int MinMaxTotalMB = 100;
    public const int MaxMaxTotalMB = 20480;
    /// <summary>默认留档目录：%APPDATA%\ClassPilot\duty-photos。</summary>
    public static string DefaultDirectory => Path.Combine(AppPaths.Root, "duty-photos");

    /// <summary>解析留档目录：空/空白 = 默认目录；否则用用户设置的目录（去首尾空白）。</summary>
    public static string ResolveDirectory(string? configured)
        => string.IsNullOrWhiteSpace(configured) ? DefaultDirectory : configured.Trim();

    /// <summary>能否上传值日照片：只读账号拒绝；同学（student）与班主任/授权同学（manager）允许。</summary>
    public static bool CanUpload(RemoteRole role) => RemoteRoles.CanControl(role);

    /// <summary>v1.16：总容量上限（MB）规范化：夹取到 100–20480，默认 2048。</summary>
    public static int NormalizeMaxTotalMB(int value) => Math.Clamp(value, MinMaxTotalMB, MaxMaxTotalMB);

    /// <summary>
    /// v1.16：统计留档目录的总大小（字节）——递归遍历目录下所有文件（含非图片文件）求和；
    /// 目录不存在返回 0；个别文件无法访问时跳过，不抛异常。用于上传前的容量保护。
    /// </summary>
    public static long GetDirectoryTotalBytes(string? rootDirectory)
    {
        try
        {
            var root = ResolveDirectory(rootDirectory);
            if (!Directory.Exists(root)) return 0;
            long total = 0;
            foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var length = new FileInfo(path).Length;
                    if (length > 0) total = total > long.MaxValue - length ? long.MaxValue : total + length;
                }
                catch { /* 单个文件不可访问：跳过 */ }
            }
            return total;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>按文件头嗅探图片格式：jpg / png / webp；其余返回 null。</summary>
    public static string? DetectFormat(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) return "jpg";
        if (data.Length >= 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47
            && data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A) return "png";
        if (data.Length >= 12 && data[0] == (byte)'R' && data[1] == (byte)'I' && data[2] == (byte)'F' && data[3] == (byte)'F'
            && data[8] == (byte)'W' && data[9] == (byte)'E' && data[10] == (byte)'B' && data[11] == (byte)'P') return "webp";
        return null;
    }

    /// <summary>
    /// 安全化文件名（去掉路径分隔符、控制字符与 Windows 非法字符；空白→下划线；去掉扩展名与首尾的点/下划线；
    /// 超长截断；为空时用 fallback）。返回值永远不含目录分隔符，也不会是 "." / ".."。
    /// </summary>
    public static string SanitizeFileName(string? raw, string fallback = "照片", int maxLength = 40)
    {
        var text = raw ?? "";
        // 只取最后一段（同时处理 / 与 \ 路径）
        var cut = Math.Max(text.LastIndexOf('/'), text.LastIndexOf('\\'));
        if (cut >= 0) text = text[(cut + 1)..];
        // 去掉扩展名（扩展名由服务端按嗅探到的真实格式决定）
        var dot = text.LastIndexOf('.');
        if (dot > 0) text = text[..dot];

        var sb = new StringBuilder();
        foreach (var ch in text.Trim())
        {
            if (char.IsControl(ch) || ch == '\uFFFD') continue;
            if (char.IsSurrogate(ch)) continue; // emoji 等非 BMP 字符直接丢弃，避免文件名出现半个代理对
            if ("<>:\"/\\|?*".IndexOf(ch) >= 0) continue;
            if (ch == '.' || ch == '_' || ch == '-' || ch == ' ') { sb.Append(ch == ' ' ? '_' : ch); continue; }
            if (char.IsLetterOrDigit(ch)) { sb.Append(ch); continue; }
            if (ch > 0x7F && char.IsSymbol(ch) == false && char.IsPunctuation(ch) == false) { sb.Append(ch); continue; }
            // 其他符号（emoji 等）直接丢弃
        }
        var result = sb.ToString().Trim('_', '.', '-', ' ');
        while (result.Contains("__", StringComparison.Ordinal)) result = result.Replace("__", "_", StringComparison.Ordinal);
        if (result.Length == 0) result = fallback;
        if (result.Length > maxLength) result = result[..maxLength].Trim('_', '.', '-', ' ');
        if (result.Length == 0) result = fallback;
        return result;
    }

    /// <summary>把上传人昵称安全化为文件名片段（中文保留，去掉非法/控制字符，最长 20 字符）。</summary>
    public static string SanitizePersonName(string? raw)
        => SanitizeFileName(string.IsNullOrWhiteSpace(raw) ? "同学" : raw, "同学", 20);

    /// <summary>
    /// 保存一张照片到 根目录/yyyy-MM-dd/HHmmss_上传人_原文件名.ext。
    /// 校验：空数据 400、超过 15MB 413、非 JPG/PNG/WebP 415、留档目录超出总容量上限 507（不删除任何已有照片）；
    /// 重名自动追加 _2、_3…；先写临时文件再改名，避免半截文件。
    /// <paramref name="maxTotalBytes"/>：留档目录总容量上限（字节）；默认 long.MaxValue = 不限制（HandleUploadJson 会按 MB 设置传入）。
    /// </summary>
    public static DutyPhotoResult SavePhoto(string rootDirectory, DateTime time, string? uploader, string? originalName, byte[] data, long maxTotalBytes = long.MaxValue)
    {
        if (data is null || data.Length == 0)
            return new DutyPhotoResult(400, false, "照片内容为空，请重新拍照或选择图片。");
        if (data.Length > MaxPhotoBytes)
            return new DutyPhotoResult(413, false, $"照片过大（{data.Length / 1024.0 / 1024.0:0.0}MB），单张上限 {MaxPhotoBytes / 1024 / 1024}MB，请压缩后再上传。");
        var format = DetectFormat(data);
        if (format is null)
            return new DutyPhotoResult(415, false, "只支持 JPG / PNG / WebP 格式的照片，请重新拍照或换一张图片。");

        try
        {
            var root = Path.GetFullPath(string.IsNullOrWhiteSpace(rootDirectory) ? DefaultDirectory : rootDirectory.Trim());
            var dayName = time.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var dayDir = Path.GetFullPath(Path.Combine(root, dayName));
            if (!IsUnder(root, dayDir))
                return new DutyPhotoResult(400, false, "留档目录设置不合法，请在设置中重新选择值日留档照片目录。");

            // v1.16 容量保护：上传前统计留档目录总大小；超出上限直接拒绝（507），绝不删除用户已有照片。
            if (maxTotalBytes != long.MaxValue)
            {
                var limit = maxTotalBytes < 0 ? 0 : maxTotalBytes;
                var used = GetDirectoryTotalBytes(root);
                if (used >= limit || used > limit - data.Length)
                {
                    return new DutyPhotoResult(507, false,
                        $"留档目录已达容量上限，请在值日窗口清理旧照片或调大上限（当前已用 {used / 1024.0 / 1024.0:0.0}MB / 上限 {limit / 1024.0 / 1024.0:0.0}MB，本张 {data.Length / 1024.0 / 1024.0:0.0}MB）。",
                        Size: data.Length, Format: format);
                }
            }

            var person = SanitizePersonName(uploader);
            var baseName = SanitizeFileName(originalName, "照片");
            var stem = $"{time:HHmmss}_{person}_{baseName}";
            Directory.CreateDirectory(dayDir);

            var full = Path.Combine(dayDir, $"{stem}.{format}");
            var seq = 2;
            while (File.Exists(full))
            {
                full = Path.Combine(dayDir, $"{stem}_{seq}.{format}");
                seq++;
            }
            if (!IsUnder(root, Path.GetFullPath(full)))
                return new DutyPhotoResult(400, false, "文件名不合法，无法保存。");

            var tmp = full + ".tmp";
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, full, overwrite: true);

            var relative = dayName + "/" + Path.GetFileName(full);
            return new DutyPhotoResult(200, true, $"照片已保存到班级电脑：{relative}", full, relative, data.Length, format);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or PathTooLongException)
        {
            return new DutyPhotoResult(500, false, "保存照片失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 处理网页端 POST /api/duty/photo 的 JSON 请求体（纯逻辑，不依赖 WPF/AppServices，方便测试）：
    /// 角色校验（只读 403）→ JSON 解析（400）→ Base64 解码（400）→ 大小（413）→ 图片格式（415）→ 目录容量（507）→ 落盘（200/500）。
    /// <paramref name="maxTotalMB"/>：留档目录总容量上限（MB），默认 2048，按 100–20480 夹取。
    /// </summary>
    public static DutyPhotoResult HandleUploadJson(RemoteRole role, string? uploader, string? jsonBody, string? configuredDirectory, DateTime now, int maxTotalMB = DefaultMaxTotalMB)
    {
        if (!CanUpload(role))
            return new DutyPhotoResult(403, false, "权限不足：只读账号不能上传值日照片，请使用同学或班主任配对码连接。");

        string? name = null;
        string? raw = null;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(jsonBody) ? "{}" : jsonBody);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return new DutyPhotoResult(400, false, "请求格式不正确：需要 JSON 对象。");
            if (doc.RootElement.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String) name = n.GetString();
            if (doc.RootElement.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.String) raw = d.GetString();
        }
        catch (JsonException)
        {
            return new DutyPhotoResult(400, false, "请求格式不正确：不是有效的 JSON。");
        }

        raw = (raw ?? "").Trim();
        if (raw.Length == 0)
            return new DutyPhotoResult(400, false, "缺少照片数据（data），请重新选择照片。");
        if (raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var comma = raw.IndexOf(',');
            if (comma < 0) return new DutyPhotoResult(400, false, "照片数据格式不正确。");
            raw = raw[(comma + 1)..];
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(raw);
        }
        catch (FormatException)
        {
            return new DutyPhotoResult(400, false, "照片数据不是有效的 Base64 编码。");
        }

        var limitMB = NormalizeMaxTotalMB(maxTotalMB);
        var maxTotalBytes = (long)limitMB * 1024L * 1024L;
        return SavePhoto(ResolveDirectory(configuredDirectory), now, uploader, name, bytes, maxTotalBytes);
    }

    /// <summary>列出留档目录下最近的若干张照片（按修改时间倒序；目录不存在返回空列表，不抛异常）。</summary>
    public static IReadOnlyList<DutyPhotoInfo> ListPhotos(string? rootDirectory, int max = 30)
    {
        var list = new List<DutyPhotoInfo>();
        try
        {
            var root = ResolveDirectory(rootDirectory);
            if (!Directory.Exists(root)) return list;
            var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Where(IsPhotoFile)
                .Select(path =>
                {
                    try
                    {
                        var info = new FileInfo(path);
                        if (!IsUnder(root, info.FullName)) return null;
                        var dayDir = info.Directory?.Name ?? "";
                        return new DutyPhotoInfo
                        {
                            FullPath = info.FullName,
                            RelativePath = string.IsNullOrEmpty(dayDir) ? info.Name : dayDir + "/" + info.Name,
                            Date = dayDir,
                            FileName = info.Name,
                            Size = info.Length,
                            ModifiedAt = info.LastWriteTime
                        };
                    }
                    catch { return null; }
                })
                .Where(x => x is not null)
                .Select(x => x!)
                .OrderByDescending(x => x.ModifiedAt)
                .Take(Math.Max(1, max))
                .ToList();
            list.AddRange(files);
        }
        catch
        {
            // 目录不可访问时按空列表处理（界面只提示暂无照片）
        }
        return list;
    }

    private static bool IsPhotoFile(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".jpg" or ".jpeg" or ".png" or ".webp";
    }

    private static bool IsUnder(string root, string candidate)
    {
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var candidateFull = Path.GetFullPath(candidate);
        return candidateFull.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
