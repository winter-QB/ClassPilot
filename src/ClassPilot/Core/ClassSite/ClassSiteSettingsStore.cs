using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.IO;

namespace ClassPilot.Core.ClassSite;

/// <summary>
/// v1.16.0：班级小站自己的设置文件（class-site-settings.json）与输出目录管理。
/// 独立于 settings.json：不占用主设置结构，也不随“恢复默认设置”被清掉。
/// </summary>
public sealed class ClassSiteSettingsStore
{
    private readonly object _gate = new();
    private readonly string _settingsPath;
    private readonly string _defaultDir;
    private ClassSiteSettings _current;

    public event EventHandler? Changed;

    public string SettingsPath => _settingsPath;
    public string DefaultOutputDirectory => _defaultDir;

    public ClassSiteSettingsStore(string? settingsPath = null, string? defaultOutputDirectory = null)
    {
        _settingsPath = string.IsNullOrWhiteSpace(settingsPath)
            ? Path.Combine(AppPaths.Root, "class-site-settings.json")
            : Path.GetFullPath(settingsPath);
        _defaultDir = string.IsNullOrWhiteSpace(defaultOutputDirectory)
            ? Path.Combine(AppPaths.Root, "class-site")
            : Path.GetFullPath(defaultOutputDirectory);
        _current = SafeJsonStore.Load(_settingsPath, () => new ClassSiteSettings()) ?? new ClassSiteSettings();
        NormalizeLoaded();
    }

    private void NormalizeLoaded()
    {
        _current ??= new ClassSiteSettings();
        _current.OutputDirectory = (_current.OutputDirectory ?? "").Trim();
        if (_current.OutputDirectory.Length > 0)
        {
            // 已保存的目录若格式非法，静默回退默认目录而不是让设置页崩掉。
            if (!IsValidDirectoryText(_current.OutputDirectory, out _))
                _current.OutputDirectory = "";
        }
    }

    public ClassSiteSettings Current
    {
        get { lock (_gate) return _current.Clone(); }
    }

    /// <summary>实际生效的输出目录（配置为空则用默认目录）。</summary>
    public string EffectiveOutputDirectory
    {
        get
        {
            lock (_gate)
            {
                return _current.OutputDirectory.Length > 0
                    ? _current.OutputDirectory
                    : _defaultDir;
            }
        }
    }

    public string SiteFilePath => Path.Combine(EffectiveOutputDirectory, "index.html");

    /// <summary>
    /// 修改输出目录：空白 = 恢复默认目录；否则必须是完整路径，且能创建/写入。
    /// 校验失败抛 <see cref="ArgumentException"/>（由设置页 Guard 转成中文提示），不改动已保存的值。
    /// 返回生效后的目录。
    /// </summary>
    public string SetOutputDirectory(string? directory)
    {
        var text = (directory ?? "").Trim();
        string effective;
        if (text.Length == 0)
        {
            effective = _defaultDir;
            Directory.CreateDirectory(effective);
            lock (_gate)
            {
                _current.OutputDirectory = "";
                SaveLocked();
            }
        }
        else
        {
            if (!IsValidDirectoryText(text, out var error)) throw new ArgumentException(error);
            effective = Path.GetFullPath(Environment.ExpandEnvironmentVariables(text));
            try
            {
                Directory.CreateDirectory(effective);
                var probe = Path.Combine(effective, ".classpilot-write-test-" + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
            }
            catch (Exception ex)
            {
                throw new ArgumentException($"无法写入该目录：{ex.Message}");
            }
            lock (_gate)
            {
                _current.OutputDirectory = effective;
                SaveLocked();
            }
        }
        RaiseChanged();
        return effective;
    }

    /// <summary>校验用户输入的目录文本；合法返回 true，否则 error 为中文原因。</summary>
    public static bool IsValidDirectoryText(string? text, out string error)
    {
        error = "";
        var value = (text ?? "").Trim();
        if (value.Length == 0) return true;
        var expanded = Environment.ExpandEnvironmentVariables(value);
        if (expanded.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            error = "目录路径包含非法字符";
            return false;
        }
        if (expanded.IndexOfAny(new[] { '<', '>', '"', '|', '?', '*' }) >= 0)
        {
            error = "目录路径包含非法字符（< > \" | ? *）";
            return false;
        }
        if (!Path.IsPathFullyQualified(expanded))
        {
            error = "请填写完整路径（例如 D:\\ClassPilotSite）";
            return false;
        }
        try
        {
            var full = Path.GetFullPath(expanded);
            var root = Path.GetPathRoot(full);
            if (string.Equals(full.TrimEnd('\\'), (root ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                error = "不能直接输出到磁盘根目录，请选择或新建一个文件夹";
                return false;
            }
        }
        catch (Exception ex)
        {
            error = "目录路径无效：" + ex.Message;
            return false;
        }
        return true;
    }

    /// <summary>v1.16 安全加固：开启/关闭在线班级小站（GET /site）。默认关闭；修改立即保存并触发 Changed。</summary>
    public bool SetOnlineSiteEnabled(bool enabled)
    {
        lock (_gate)
        {
            if (_current.OnlineSiteEnabled == enabled) return enabled;
            _current.OnlineSiteEnabled = enabled;
            SaveLocked();
        }
        RaiseChanged();
        return enabled;
    }

    /// <summary>v1.16 安全加固：开启/关闭小站传旨（POST /api/site/decree；仍需登录 + 老师审核）。默认关闭。</summary>
    public bool SetSiteDecreeEnabled(bool enabled)
    {
        lock (_gate)
        {
            if (_current.SiteDecreeEnabled == enabled) return enabled;
            _current.SiteDecreeEnabled = enabled;
            SaveLocked();
        }
        RaiseChanged();
        return enabled;
    }

    public void MarkGenerated(DateTime at)
    {
        lock (_gate)
        {
            _current.LastGeneratedAt = at;
            SaveLocked();
        }
    }

    public void Save()
    {
        lock (_gate) SaveLocked();
    }

    private void SaveLocked()
    {
        try { SafeJsonStore.Save(_settingsPath, _current); }
        catch (Exception ex) { Log.Warn("保存班级小站设置失败：" + ex.Message); }
    }

    private void RaiseChanged()
    {
        try { Changed?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { Log.Warn("班级小站设置 Changed 订阅者异常：" + ex.Message); }
    }
}
