using System.Diagnostics;
using System.Text;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;

namespace ClassPilot.Core.ClassSite;

/// <summary>
/// v1.16.0：离线班级小站服务。
/// <para>• 生成完全自包含的单文件 index.html（CSS/JS/数据全内联，无任何外部请求），默认输出到 %APPDATA%\ClassPilot\class-site\index.html；</para>
/// <para>• 打开时重建再打开（<see cref="OpenSite"/>）；课表/名单/设置/值日/老师/作业变化后自动防抖重建（仅在已生成过离线文件时）；</para>
/// <para>• 在线版由 RemoteControlService 的 GET /site 调用 <see cref="BuildHtml"/> 实时生成（不走 gy7 额外服务，不需要登录）。</para>
/// </summary>
public sealed class ClassSiteService : IDisposable
{
    /// <summary>在线版首页路由（RemoteControlService 内注册）。</summary>
    public const string SiteRoute = "/site";
    /// <summary>在线版传旨路由（POST JSON）。</summary>
    public const string DecreeRoute = "/api/site/decree";

    private const int AutoRefreshDebounceMs = 1200;

    private readonly ClassSiteContext _ctx;
    private readonly ClassSiteSettingsStore _store;
    private readonly HomeworkStore _homework;
    private readonly Func<string>? _siteUrlProvider;
    private readonly object _writeGate = new();
    private readonly System.Threading.Timer? _refreshTimer;
    private readonly EventHandler _sourceChangedHandler;
    private int _disposed;

    /// <summary>离线文件已重新生成（参数为文件路径）。</summary>
    public event EventHandler<string>? Generated;

    /// <summary>生产构造：由 AppServices 在自己的构造函数末尾创建。</summary>
    public ClassSiteService(AppServices app)
        : this(BuildContext(app), null, null, () => SiteUrlOf(app), enableAutoRefresh: true)
    {
    }

    /// <summary>可测试构造：可注入临时文件路径的服务、固定时钟；enableAutoRefresh=false 时不订阅自动刷新。</summary>
    public ClassSiteService(ClassSiteContext context, HomeworkStore? homework = null, ClassSiteSettingsStore? settingsStore = null,
        Func<string>? siteUrlProvider = null, bool enableAutoRefresh = true)
    {
        _ctx = context ?? throw new ArgumentNullException(nameof(context));
        _homework = homework ?? new HomeworkStore();
        _store = settingsStore ?? new ClassSiteSettingsStore();
        _siteUrlProvider = siteUrlProvider;
        _sourceChangedHandler = (_, _) => ScheduleAutoRefresh();

        if (enableAutoRefresh)
        {
            _ctx.Timetable.Changed += _sourceChangedHandler;
            _ctx.Rosters.Changed += _sourceChangedHandler;
            _ctx.Settings.Changed += _sourceChangedHandler;
            if (_ctx.Duty is not null) _ctx.Duty.Changed += _sourceChangedHandler;
            if (_ctx.Community is not null) _ctx.Community.Changed += _sourceChangedHandler;
            _homework.Changed += _sourceChangedHandler;
            _refreshTimer = new System.Threading.Timer(_ => AutoRefreshTick(), null, Timeout.Infinite, Timeout.Infinite);
        }
    }

    private static ClassSiteContext BuildContext(AppServices app)
    {
        if (app is null) throw new ArgumentNullException(nameof(app));
        return new ClassSiteContext
        {
            Settings = app.Settings,
            Rosters = app.Rosters,
            Timetable = app.Timetable,
            Schedule = app.Schedule,
            WeekParity = app.WeekParity,
            Duty = app.Duty,
            Picker = app.Picker,
            Community = app.Community,
            Awards = app.Awards,
            Now = () => DateTime.Now
        };
    }

    private static string SiteUrlOf(AppServices app)
    {
        try
        {
            var remote = app.RemoteControl;
            if (remote is { IsRunning: true } && !string.IsNullOrWhiteSpace(remote.Url))
                return remote.Url!.TrimEnd('/') + SiteRoute;
        }
        catch { /* 服务未就绪时视为无在线地址 */ }
        return "";
    }

    // =========================================================================
    // 公共属性 / 路径 / 地址
    // =========================================================================

    public ClassSiteSettingsStore Store => _store;
    public HomeworkStore Homework => _homework;
    public ClassSiteContext Context => _ctx;

    /// <summary>当前生效的输出目录。</summary>
    public string OutputDirectory => _store.EffectiveOutputDirectory;

    /// <summary>v1.16 安全加固：在线班级小站是否已开启（默认关闭；关闭时 /site 403、GetSiteUrl() 为空）。</summary>
    public bool OnlineSiteEnabled => _store.Current.OnlineSiteEnabled;

    /// <summary>v1.16 安全加固：小站传旨是否已开启（默认关闭；仍需登录 + 老师审核）。</summary>
    public bool SiteDecreeEnabled => _store.Current.SiteDecreeEnabled;

    /// <summary>离线网页文件路径（当前输出目录下的 index.html）。</summary>
    public string GetSiteFilePath() => _store.SiteFilePath;

    /// <summary>
    /// 在线版地址：仅当“设置 → 班级小站 → 开启在线班级小站”已开启、且主端“手机遥控”HTTP 服务正在运行时返回
    /// http://&lt;局域网IP&gt;:&lt;端口&gt;/site；未开启或未运行时返回空字符串（永不为 null；本方法不会自动启动服务）。
    /// </summary>
    public string GetSiteUrl()
    {
        return OnlineUrlIfEnabled();
    }

    /// <summary>修改输出目录（空白 = 恢复默认目录）。若旧目录已有 index.html，则立即在新目录重新生成。返回生效目录。</summary>
    public string SetOutputDirectory(string? directory)
    {
        var hadFile = false;
        try { hadFile = File.Exists(GetSiteFilePath()); } catch { /* ignore */ }
        var effective = _store.SetOutputDirectory(directory);
        if (hadFile) Regenerate();
        return effective;
    }

    // =========================================================================
    // 生成
    // =========================================================================

    /// <summary>
    /// 只生成 HTML 字符串（不落盘）。online=true 为在线版（页面可传旨）；false 为离线文件版（file:// 只读）。
    /// </summary>
    public string BuildHtml(bool online = false, string? onlineUrl = null, DateTime? now = null)
    {
        var at = now ?? _ctx.Now();
        var url = onlineUrl ?? (online ? "" : SafeSiteUrl());
        var data = ClassSiteDataBuilder.Build(_ctx, _homework, at, url);
        return ClassSiteHtmlBuilder.Build(data, online);
    }

    private string SafeSiteUrl()
    {
        return OnlineUrlIfEnabled();
    }

    /// <summary>安全加固：在线地址只在“在线班级小站”开关开启时对外提供（含离线页里内嵌的在线地址提示）。</summary>
    private string OnlineUrlIfEnabled()
    {
        try
        {
            if (!_store.Current.OnlineSiteEnabled) return "";
            return (_siteUrlProvider?.Invoke() ?? "").Trim();
        }
        catch { return ""; }
    }

    /// <summary>重新生成离线 index.html（原子写入 + 保留上一版 .bak）。返回文件完整路径。</summary>
    public string Regenerate(DateTime? now = null)
    {
        lock (_writeGate)
        {
            if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(nameof(ClassSiteService));
            var at = now ?? _ctx.Now();
            var dir = OutputDirectory;
            Directory.CreateDirectory(dir);
            var path = GetSiteFilePath();
            var html = BuildHtml(online: false, onlineUrl: SafeSiteUrl(), now: at);
            WriteAtomic(path, html);
            _store.MarkGenerated(at);
            try { Generated?.Invoke(this, path); }
            catch (Exception ex) { Log.Warn("班级小站 Generated 订阅者异常：" + ex.Message); }
            return path;
        }
    }

    /// <summary>重新生成离线网页并用系统默认浏览器打开；返回文件完整路径。</summary>
    public string OpenSite()
    {
        var path = Regenerate();
        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("打开班级小站网页失败：" + ex.Message);
            throw new InvalidOperationException("班级小站已生成到 " + path + "，但无法自动打开浏览器：" + ex.Message, ex);
        }
        return path;
    }

    private static void WriteAtomic(string path, string html)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, html, new UTF8Encoding(false));
        try
        {
            if (File.Exists(path))
            {
                try { File.Replace(tmp, path, path + ".bak", ignoreMetadataErrors: true); }
                catch
                {
                    try { File.Copy(path, path + ".bak", overwrite: true); } catch { /* 备份失败不阻塞 */ }
                    File.Move(tmp, path, overwrite: true);
                }
            }
            else
            {
                File.Move(tmp, path);
            }
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
        }
    }

    // =========================================================================
    // 自动刷新（防抖；只在离线文件已存在时）
    // =========================================================================

    private void ScheduleAutoRefresh()
    {
        if (Volatile.Read(ref _disposed) != 0 || _refreshTimer is null) return;
        try
        {
            if (!File.Exists(GetSiteFilePath())) return;
            _refreshTimer.Change(AutoRefreshDebounceMs, Timeout.Infinite);
        }
        catch (ObjectDisposedException) { /* 已释放 */ }
        catch (Exception ex) { Log.Warn("班级小站安排自动刷新失败：" + ex.Message); }
    }

    private void AutoRefreshTick()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        try
        {
            if (!File.Exists(GetSiteFilePath())) return;
            Regenerate();
        }
        catch (ObjectDisposedException) { /* 退出阶段 */ }
        catch (Exception ex) { Log.Warn("班级小站自动刷新失败：" + ex.Message); }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            _ctx.Timetable.Changed -= _sourceChangedHandler;
            _ctx.Rosters.Changed -= _sourceChangedHandler;
            _ctx.Settings.Changed -= _sourceChangedHandler;
            if (_ctx.Duty is not null) _ctx.Duty.Changed -= _sourceChangedHandler;
            if (_ctx.Community is not null) _ctx.Community.Changed -= _sourceChangedHandler;
            _homework.Changed -= _sourceChangedHandler;
        }
        catch (Exception ex) { Log.Warn("班级小站取消事件订阅失败：" + ex.Message); }
        try { _refreshTimer?.Dispose(); } catch { /* ignore */ }
    }
}
