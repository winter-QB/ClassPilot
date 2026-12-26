using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using ClassPilot.Core.Backup;

namespace ClassPilot.Tests;

/// <summary>
/// v1.16 集成审计 H1：一键备份白名单补齐本轮 5 个新数据文件（community/celebrations/board-settings/
/// scheduled-decrees/pick-cycle），完整备份预校验清单同步；值日留档照片随完整备份整目录迁移、不进入一键备份。
/// 只使用隔离临时目录（优先 D 盘），不读写真实 %APPDATA%\ClassPilot。
/// </summary>
public static class RegressionV116Backup
{
    private static readonly string[] NewDataFiles =
    {
        "community.json",
        "celebrations.json",
        "board-settings.json",
        "scheduled-decrees.json",
        "pick-cycle.json"
    };

    private static string NewTempDir(string tag)
    {
        var root = Directory.Exists(@"D:\")
            ? @"D:\Program\workshop\.runtime\tmp\v116-h1-tests"
            : Path.Combine(Path.GetTempPath(), "classpilot-v116-h1-tests");
        var dir = Path.Combine(root, tag + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
    }

    [ClassPilotTest]
    public static void V116备份_五个新数据文件导出后改坏可完整恢复()
    {
        var dir = NewTempDir("new-files");
        try
        {
            var dataDir = Path.Combine(dir, "data");
            Directory.CreateDirectory(dataDir);
            var contents = new Dictionary<string, string>
            {
                ["community.json"] = "{\"teachers\":[{\"name\":\"王老师\",\"subject\":\"数学\"}],\"anniversaries\":[{\"title\":\"校庆\",\"date\":\"2026-10-01\"}]}",
                ["celebrations.json"] = "{\"date\":\"2026-12-26\",\"plan\":[\"唱生日歌\",\"送祝福\"],\"seed\":7}",
                ["board-settings.json"] = "{\"profiles\":[{\"name\":\"上午\",\"start\":\"08:00\",\"end\":\"12:00\"},{\"name\":\"下午\",\"start\":\"14:00\",\"end\":\"18:00\"}]}",
                ["scheduled-decrees.json"] = "{\"items\":[{\"id\":\"d1\",\"text\":\"请交数学作业\",\"at\":\"08:00\",\"enabled\":true}],\"templates\":[{\"name\":\"交作业\",\"text\":\"请交数学作业\"}]}",
                ["pick-cycle.json"] = "{\"dates\":{\"2026-12-26\":{\"rosterId\":\"r1\",\"remaining\":[\"s2\",\"s3\"],\"round\":2}}}"
            };
            var settingsJson = "{\"version\":3,\"activeRosterId\":\"r1\"}";
            File.WriteAllText(Path.Combine(dataDir, "settings.json"), settingsJson, new UTF8Encoding(false));
            foreach (var kv in contents)
                File.WriteAllText(Path.Combine(dataDir, kv.Key), kv.Value, new UTF8Encoding(false));
            var outside = Path.Combine(dataDir, "not-in-backup.txt");
            File.WriteAllText(outside, "keep-me", new UTF8Encoding(false));

            // 白名单：5 个新文件都在，且原有的班级小站两份仍保留
            foreach (var name in NewDataFiles)
                Assert.True(BackupService.DataFileNames.Contains(name), "BackupService.DataFiles 应包含 " + name);
            Assert.True(BackupService.DataFileNames.Contains("class-site-homework.json"), "应保留 class-site-homework.json");
            Assert.True(BackupService.DataFileNames.Contains("class-site-settings.json"), "应保留 class-site-settings.json");

            var svc = new BackupService(dataDir, () => new DateTime(2026, 12, 26, 23, 30, 0));
            var backupFile = Path.Combine(dir, "out", "v116.classpilot");
            var size = svc.ExportTo(backupFile);
            Assert.True(size > 0, "导出应返回文件大小");
            Assert.Null(svc.LastError);

            // 备份 zip 内应有这 5 个文件，manifest.files 也应列出
            using (var zip = ZipFile.OpenRead(backupFile))
            {
                foreach (var name in NewDataFiles)
                    Assert.NotNull(zip.GetEntry(name), "备份 zip 应包含 " + name);
                var manifest = zip.GetEntry("manifest.json");
                Assert.NotNull(manifest, "备份应包含 manifest.json");
                using var reader = new StreamReader(manifest!.Open());
                using var doc = JsonDocument.Parse(reader.ReadToEnd());
                var files = doc.RootElement.GetProperty("files").EnumerateArray().Select(e => e.GetString()).ToList();
                foreach (var name in NewDataFiles)
                    Assert.True(files.Contains(name), "manifest.files 应列出 " + name);
            }
            var info = svc.Inspect(backupFile);
            foreach (var name in NewDataFiles)
                Assert.True(info.Files.Contains(name), "Inspect 应列出 " + name);
            Assert.Null(svc.LastWarning);

            // 模拟数据丢失/损坏：删除 2 个、改坏 3 个，同时改坏 settings.json
            File.Delete(Path.Combine(dataDir, "community.json"));
            File.Delete(Path.Combine(dataDir, "pick-cycle.json"));
            File.WriteAllText(Path.Combine(dataDir, "celebrations.json"), "{ broken", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(dataDir, "board-settings.json"), "{}", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(dataDir, "scheduled-decrees.json"), "not json", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(dataDir, "settings.json"), "{}", new UTF8Encoding(false));

            svc.RestoreFrom(backupFile);
            Assert.Null(svc.LastError);

            // 恢复后 5 个新文件内容完整还原且仍是合法 JSON
            foreach (var kv in contents)
            {
                var restored = File.ReadAllText(Path.Combine(dataDir, kv.Key), Encoding.UTF8);
                Assert.Equal(kv.Value, restored, kv.Key + " 恢复后内容应完整一致");
                using var doc = JsonDocument.Parse(restored);
                Assert.NotNull(doc.RootElement, kv.Key + " 恢复后应仍是合法 JSON");
            }
            Assert.Equal(settingsJson, File.ReadAllText(Path.Combine(dataDir, "settings.json"), Encoding.UTF8), "settings.json 也应恢复");
            Assert.Equal("keep-me", File.ReadAllText(outside, Encoding.UTF8), "白名单外文件不应被恢复改动");
        }
        finally { TryDeleteDir(dir); }
    }

    [ClassPilotTest]
    public static void V116备份_旧备份缺少新文件时恢复不报错且保留本机新数据()
    {
        var dir = NewTempDir("legacy-backup");
        try
        {
            var dataDir = Path.Combine(dir, "data");
            Directory.CreateDirectory(dataDir);
            // 本机已有本轮新数据（旧备份里没有这些文件）
            var localCommunity = "{\"teachers\":[{\"name\":\"本机老师\"}]}";
            File.WriteAllText(Path.Combine(dataDir, "community.json"), localCommunity, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(dataDir, "pick-cycle.json"), "{\"local\":true}", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(dataDir, "celebrations.json"), "{\"local\":\"celebration\"}", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(dataDir, "settings.json"), "{\"version\":2,\"marker\":\"local\"}", new UTF8Encoding(false));

            // 旧版备份包：只有 settings.json，manifest 无 manifestVersion、无新增文件
            var oldBackup = Path.Combine(dir, "旧备份.classpilot");
            using (var zip = ZipFile.Open(oldBackup, ZipArchiveMode.Create))
            {
                var m = zip.CreateEntry("manifest.json");
                using (var w = new StreamWriter(m.Open(), new UTF8Encoding(false)))
                    w.Write("{\"createdAt\":\"2026-11-06T12:34:56\",\"appVersion\":\"1.14.1\",\"rosterCount\":0,\"studentCount\":0,\"hasTimetable\":false,\"hasSettings\":true,\"files\":[\"settings.json\"]}");
                var s = zip.CreateEntry("settings.json");
                using (var w = new StreamWriter(s.Open(), new UTF8Encoding(false)))
                    w.Write("{\"version\":3,\"marker\":\"from-old-backup\"}");
            }

            var svc = new BackupService(dataDir, () => new DateTime(2026, 12, 26, 23, 0, 0));
            var info = svc.Inspect(oldBackup);
            Assert.True(info.Files.Contains("settings.json"));
            Assert.False(info.Files.Any(f => NewDataFiles.Contains(f)), "旧备份 Inspect 不应凭空出现新文件");
            Assert.Null(svc.LastWarning, "旧格式清单（无 manifestVersion）不应提示版本问题");

            // 不应抛异常：旧备份只覆盖它包含的文件
            svc.RestoreFrom(oldBackup);
            Assert.Null(svc.LastError);
            Assert.Equal("{\"version\":3,\"marker\":\"from-old-backup\"}",
                File.ReadAllText(Path.Combine(dataDir, "settings.json"), Encoding.UTF8), "旧备份里的 settings.json 应恢复");
            Assert.Equal(localCommunity, File.ReadAllText(Path.Combine(dataDir, "community.json"), Encoding.UTF8),
                "旧备份不含 community.json 时，本机已有内容应保留");
            Assert.Equal("{\"local\":true}", File.ReadAllText(Path.Combine(dataDir, "pick-cycle.json"), Encoding.UTF8),
                "旧备份不含 pick-cycle.json 时，本机已有内容应保留");
            Assert.Equal("{\"local\":\"celebration\"}", File.ReadAllText(Path.Combine(dataDir, "celebrations.json"), Encoding.UTF8),
                "旧备份不含 celebrations.json 时，本机已有内容应保留");
        }
        finally { TryDeleteDir(dir); }
    }

    [ClassPilotTest]
    public static void V116完整备份_预校验清单含新增文件且整目录打包含值日留档照片()
    {
        var script = FullBackupService.BuildRestoreScript();
        var listLine = script.Split('\n').FirstOrDefault(l => l.Contains("$jsonDataFiles = @(", StringComparison.Ordinal));
        Assert.NotNull(listLine, "恢复脚本应定义 $jsonDataFiles 预校验清单");
        var required = NewDataFiles.Concat(new[]
        {
            "settings.json", "rosters.json", "timetable.json", "overrides.json", "pick-history.json", "pet-growth.json",
            "duty.json", "class-site-homework.json", "class-site-settings.json", "remote-keys.json"
        });
        foreach (var name in required)
            Assert.True(listLine!.Contains("\"" + name + "\"", StringComparison.Ordinal),
                "FullBackupService 的 $jsonDataFiles 应包含 " + name + "：" + listLine);

        // 恢复说明注明数据目录整目录打包含值日留档照片
        var readmeMethod = typeof(FullBackupService).GetMethod("BuildRestoreReadme", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(readmeMethod, "找不到 FullBackupService.BuildRestoreReadme");
        var readme = (string)readmeMethod!.Invoke(null, null)!;
        Assert.True(readme.Contains("duty-photos", StringComparison.Ordinal), "完整恢复说明应注明数据目录含值日留档照片 duty-photos");

        // Collect（私有）是完整备份真正的打包清单：整目录打包，duty-photos 与新增 JSON 均应进入 Data/ 条目
        var dir = NewTempDir("fullbackup-collect");
        try
        {
            var dataDir = Path.Combine(dir, "data");
            Directory.CreateDirectory(Path.Combine(dataDir, "duty-photos"));
            File.WriteAllBytes(Path.Combine(dataDir, "duty-photos", "20261226-值日.jpg"), new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
            foreach (var name in NewDataFiles)
                File.WriteAllText(Path.Combine(dataDir, name), "{}", new UTF8Encoding(false));
            Directory.CreateDirectory(Path.Combine(dataDir, "logs"));
            File.WriteAllText(Path.Combine(dataDir, "logs", "app-20261226.log"), "x", new UTF8Encoding(false));
            Directory.CreateDirectory(Path.Combine(dataDir, "models"));
            File.WriteAllText(Path.Combine(dataDir, "models", "big.gguf"), "x", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(dataDir, "half.part"), "x", new UTF8Encoding(false));

            var collect = typeof(FullBackupService).GetMethod("Collect", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(collect, "找不到 FullBackupService.Collect");
            var list = new List<(string Source, string Entry, long Length)>();
            collect!.Invoke(null, new object[] { dataDir, "Data", list, Path.Combine(dir, "backup.zip"), false, false });
            var entries = list.Select(f => f.Entry).ToList();
            Assert.True(entries.Contains("Data/duty-photos/20261226-值日.jpg"),
                "完整备份整目录打包应包含 duty-photos 下的值日留档照片：" + string.Join(", ", entries));
            foreach (var name in NewDataFiles)
                Assert.True(entries.Contains("Data/" + name), "完整备份应包含 Data/" + name);
            Assert.False(entries.Any(e => e.Contains("/logs/", StringComparison.Ordinal)), "默认不含日志");
            Assert.False(entries.Any(e => e.Contains("/models/", StringComparison.Ordinal)), "默认不含 AI 模型");
            Assert.False(entries.Any(e => e.EndsWith(".part", StringComparison.Ordinal)), "不应打包 .part 临时文件");

            // 勾选“包含 AI 模型”时应打包 models，证明排除是按选项而非写死
            var withModels = new List<(string Source, string Entry, long Length)>();
            collect.Invoke(null, new object[] { dataDir, "Data", withModels, Path.Combine(dir, "backup.zip"), true, false });
            Assert.True(withModels.Any(f => f.Entry == "Data/models/big.gguf"), "勾选包含 AI 模型时应打包 models");
        }
        finally { TryDeleteDir(dir); }
    }

    [ClassPilotTest]
    public static void V116备份说明_列出一键备份范围与值日照片口径()
    {
        var root = TestFileBuilder.TryFindRepoRoot() ?? throw new Exception("找不到仓库根目录（ClassPilot.sln）");
        var path = Path.Combine(root, "src", "ClassPilot", "Views", "SettingsWindow.Sections.cs");
        Assert.True(File.Exists(path), "找不到 " + path);
        var text = File.ReadAllText(path);

        // 一键备份说明应列出新增范围
        foreach (var keyword in new[]
                 {
                     "设置", "花名册（含生日）", "课表", "临时换课", "值日/单双周", "抽签历史", "宠物养成", "远程永久授权密码",
                     "小站作业/设置", "老师名单与纪念日", "生日庆祝计划", "大屏时段设置", "定时传旨与模板", "抽签轮转进度"
                 })
            Assert.True(text.Contains(keyword, StringComparison.Ordinal), "备份说明应列出：" + keyword);

        // 值日留档照片口径：一键备份不含、默认在数据目录 duty-photos、完整备份可迁移
        Assert.True(text.Contains("值日留档照片不在 .classpilot 一键备份内", StringComparison.Ordinal), "应注明值日留档照片不进入一键备份");
        Assert.True(text.Contains("duty-photos", StringComparison.Ordinal), "应注明默认照片目录 duty-photos");
        Assert.True(text.Contains("随数据目录一起迁移", StringComparison.Ordinal), "应说明完整备份可随数据目录迁移照片");
        Assert.True(text.Contains("完整备份包含", StringComparison.Ordinal) && text.Contains("值日留档照片 duty-photos", StringComparison.Ordinal),
            "完整备份说明应明确包含 duty-photos");

        // v1.15 S3 的关键词仍保留，避免回归
        Assert.True(text.Contains("白名单数据文件", StringComparison.Ordinal), "应说明只覆盖白名单数据文件");
        Assert.True(text.Contains("其余文件保留", StringComparison.Ordinal), "应说明其余文件保留");
        Assert.True(text.Contains("永久授权密钥", StringComparison.Ordinal) && text.Contains("AI API Key", StringComparison.Ordinal),
            "应提示永久授权密钥与 AI API Key 等敏感信息");
    }
}
