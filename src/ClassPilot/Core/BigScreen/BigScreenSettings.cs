using System.Text.Json.Serialization;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.IO;

namespace ClassPilot.Core.BigScreen;

/// <summary>
/// v1.16.0：教室大屏自定义进入时段。开始/结束为 "HH:mm"（24 小时制）；结束早于开始表示跨午夜
/// （例如 23:00–00:30）；开始等于结束视为无效时段（不会自动进入）。
/// </summary>
public sealed class BigScreenSlot
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>可选名称（为空时界面显示“自定义时段 N”）。</summary>
    public string Name { get; set; } = "";
    public string Start { get; set; } = "08:00";
    public string End { get; set; } = "08:40";
    public bool Enabled { get; set; } = true;

    public BigScreenSlot Clone() => new()
    {
        Id = Id,
        Name = Name,
        Start = Start,
        End = End,
        Enabled = Enabled
    };
}

/// <summary>
/// 教室大屏（仪表盘 Pro Max）自己持久化的设置，存放于 %APPDATA%\ClassPilot\board-settings.json。
/// 午间时段不在这里配置：它来自课堂时段设置（AppSettings.LunchStartTime / LunchEndTime），
/// 由 <see cref="BigScreenSettings.LunchAuto"/> 控制是否在午间自动进入大屏。
/// </summary>
public sealed class BigScreenSettings
{
    [JsonIgnore]
    public const int MaxSlots = 24;

    public int Version { get; set; } = 1;

    /// <summary>自动进入总开关（关闭后所有时段都不再自动进入；手动进入不受影响）。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>午间自动进入（默认开启；午间起止时间读取 AppSettings.LunchStartTime / LunchEndTime）。</summary>
    public bool LunchAuto { get; set; } = true;

    public List<BigScreenSlot> Slots { get; set; } = new();

    /// <summary>把非法值收敛到合法范围：补齐列表、去重 Id、规范时间/名称、最多保留 <see cref="MaxSlots"/> 条。</summary>
    public void Normalize()
    {
        Slots ??= new List<BigScreenSlot>();
        Slots.RemoveAll(s => s is null);
        if (Slots.Count > MaxSlots) Slots = Slots.Take(MaxSlots).ToList();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var slot in Slots)
        {
            if (string.IsNullOrWhiteSpace(slot.Id) || !seen.Add(slot.Id.Trim()))
            {
                var id = Guid.NewGuid().ToString("N");
                while (!seen.Add(id)) id = Guid.NewGuid().ToString("N");
                slot.Id = id;
            }
            else
            {
                slot.Id = slot.Id.Trim();
            }

            slot.Name = (slot.Name ?? "").Trim();
            if (slot.Name.Length > 40) slot.Name = slot.Name[..40];

            slot.Start = BigScreenTime.Normalize(slot.Start, "08:00");
            slot.End = BigScreenTime.Normalize(slot.End, "08:40");
        }
    }

    public BigScreenSettings Clone()
    {
        var copy = (BigScreenSettings)MemberwiseClone();
        copy.Slots = Slots.Select(s => s.Clone()).ToList();
        return copy;
    }
}

/// <summary>"HH:mm" 时段解析/格式化工具（纯函数，便于单测）。</summary>
public static class BigScreenTime
{
    public const string DefaultLunchStart = "12:05";
    public const string DefaultLunchEnd = "12:50";

    /// <summary>
    /// 解析 "H:mm" / "HH:mm"（也接受全角冒号）。小时 0–23、分钟 0–59，否则返回 false。
    /// </summary>
    public static bool TryParse(string? text, out TimeSpan time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim().Replace('：', ':');
        var parts = s.Split(':');
        if (parts.Length != 2) return false;
        var hText = parts[0].Trim();
        var mText = parts[1].Trim();
        if (hText.Length == 0 || hText.Length > 2 || mText.Length == 0 || mText.Length > 2) return false;
        foreach (var ch in hText) if (ch < '0' || ch > '9') return false;
        foreach (var ch in mText) if (ch < '0' || ch > '9') return false;
        var h = int.Parse(hText, System.Globalization.CultureInfo.InvariantCulture);
        var m = int.Parse(mText, System.Globalization.CultureInfo.InvariantCulture);
        if (h < 0 || h > 23 || m < 0 || m > 59) return false;
        time = new TimeSpan(h, m, 0);
        return true;
    }

    public static string Format(TimeSpan time)
    {
        var totalMinutes = (int)Math.Floor(time.TotalMinutes);
        totalMinutes = ((totalMinutes % 1440) + 1440) % 1440;
        return $"{totalMinutes / 60:00}:{totalMinutes % 60:00}";
    }

    /// <summary>合法则返回规范化后的 "HH:mm"，非法则返回 fallback。</summary>
    public static string Normalize(string? text, string fallback)
        => TryParse(text, out var t) ? Format(t) : fallback;
}

/// <summary>
/// 大屏设置存储：%APPDATA%\ClassPilot\board-settings.json（可用构造参数指定其他路径，便于单测）。
/// 复用 <see cref="SafeJsonStore"/> 的原子写入/损坏回退。
/// </summary>
public sealed class BigScreenSettingsStore
{
    public const string FileName = "board-settings.json";

    private readonly object _gate = new();

    public string FilePath { get; }
    public BigScreenSettings Current { get; private set; }

    /// <summary>设置被修改并保存后触发（UI 线程可能不在同一线程，订阅方自行切回 UI）。</summary>
    public event EventHandler? Changed;

    public BigScreenSettingsStore(string? filePath = null)
    {
        FilePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(AppPaths.Root, FileName)
            : filePath!;
        Current = Load();
    }

    private BigScreenSettings Load()
    {
        var loaded = SafeJsonStore.Load(FilePath, () => new BigScreenSettings()) ?? new BigScreenSettings();
        loaded.Normalize();
        return loaded;
    }

    /// <summary>修改当前设置 → Normalize → 立即落盘 → 触发 Changed。</summary>
    public void Update(Action<BigScreenSettings> mutate)
    {
        if (mutate is null) return;
        lock (_gate)
        {
            mutate(Current);
            Current.Normalize();
            SaveCore();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>整体替换（用于备份恢复/测试）：保存并触发 Changed。</summary>
    public void Replace(BigScreenSettings settings)
    {
        lock (_gate)
        {
            Current = settings ?? new BigScreenSettings();
            Current.Normalize();
            SaveCore();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Save()
    {
        lock (_gate)
        {
            Current.Normalize();
            SaveCore();
        }
    }

    private void SaveCore()
    {
        try
        {
            SafeJsonStore.Save(FilePath, Current);
        }
        catch (Exception ex)
        {
            Log.Error("保存教室大屏设置失败", ex);
        }
    }
}
