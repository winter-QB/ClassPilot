using System.Text.Json;
using System.Text.Json.Serialization;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Settings;

namespace ClassPilot.Core.Ai;

/// <summary>v1.16：聊天窗口当前实际使用的 AI 来源。</summary>
public enum AiChatSource
{
    /// <summary>本地模型与 API Key 都不可用（空状态，展示下载模型 / 添加 API Key 两个入口）。</summary>
    None = 0,
    /// <summary>本地 GGUF 模型（全部在本地运行，聊天记录不落盘）。</summary>
    Local = 1,
    /// <summary>用户自己的 OpenAI 兼容 API Key。</summary>
    Api = 2
}

/// <summary>v1.16：聊天窗口提示条上的引导动作。</summary>
public enum AiChatNoticeAction
{
    None = 0,
    OpenApiSettings = 1,
    OpenModelManager = 2,
    LoadLocalModel = 3
}

/// <summary>v1.16：API 聊天失败分类（用于决定是否引导去 AI 服务设置）。</summary>
public enum AiApiFailureKind
{
    None = 0,
    MissingKey = 1,
    InvalidConfig = 2,
    Unauthorized = 3,
    RateLimited = 4,
    ServerError = 5,
    Timeout = 6,
    Network = 7,
    EmptyResponse = 8,
    ApiError = 9,
    Other = 10
}

/// <summary>v1.16：一次 API 聊天调用的结果（中文错误信息，已脱敏；绝不包含 Key 或聊天内容）。</summary>
public sealed class AiApiChatResult
{
    public bool Success { get; init; }
    public string Content { get; init; } = "";
    public string Error { get; init; } = "";
    public AiApiFailureKind FailureKind { get; init; } = AiApiFailureKind.None;

    /// <summary>失败是否应引导用户去「AI 服务设置」检查 Key / Base URL / 模型名。</summary>
    public bool NeedsApiSettings => FailureKind is AiApiFailureKind.MissingKey or AiApiFailureKind.InvalidConfig
        or AiApiFailureKind.Unauthorized or AiApiFailureKind.ApiError;

    public static AiApiChatResult Ok(string content) => new() { Success = true, Content = content ?? "" };

    public static AiApiChatResult Fail(AiApiFailureKind kind, string error) => new()
    {
        Success = false,
        FailureKind = kind,
        Error = error ?? ""
    };
}

/// <summary>v1.16：聊天窗口提供方状态（纯数据，供 ChatWindow 渲染，便于单测）。</summary>
public sealed class AiChatProviderState
{
    public bool LocalAvailable { get; init; }
    public bool LocalLoading { get; init; }
    public bool LocalFailed { get; init; }
    public bool LocalPresent { get; init; }
    public bool ApiAvailable { get; init; }
    /// <summary>用户偏好（Local = 默认本地 / Api = 用户显式切到 API Key）。</summary>
    public AiChatSource Requested { get; init; } = AiChatSource.Local;
    /// <summary>实际生效的来源；None 表示两者都不可用（空状态）。</summary>
    public AiChatSource Active { get; init; } = AiChatSource.None;
    /// <summary>偏好不可用，已回退到另一种来源（界面要提示）。</summary>
    public bool Fallback { get; init; }
    public bool NeedsSetup => Active == AiChatSource.None;
    public bool LocalTabActive => Active == AiChatSource.Local;
    public bool ApiTabActive => Active == AiChatSource.Api;
    public string Notice { get; init; } = "";
    public AiChatNoticeAction NoticeAction { get; init; } = AiChatNoticeAction.None;
    public string VendorName { get; init; } = "";
    public string ApiModel { get; init; } = "";
    /// <summary>应显示「加载本地模型」快捷入口（本地文件存在但尚未加载完成）。</summary>
    public bool CanLoadLocal => LocalPresent && !LocalAvailable && !LocalLoading;
    public string Preference => Requested == AiChatSource.Api ? AiChatProviderLogic.PreferenceApi : AiChatProviderLogic.PreferenceLocal;
}

/// <summary>
/// v1.16：聊天提供方选择决策与相关纯函数。
/// 规则：
/// 1) 两者都可用时，默认走本地（绝不偷偷走 API）；只有用户显式切到 API 才走 API；
/// 2) 偏好为 API 但不可用：有本地可用则回退本地并提示；两者都没有则进入空状态并提示；
/// 3) 偏好为本地但本地未就绪：已配置 API Key 时可临时使用 API 并提示，否则进入空状态；
/// 4) 任意非 "local" 的 OpenAI 兼容 provider 都走 API，不再只认 "deepseek"。
/// </summary>
public static class AiChatProviderLogic
{
    public const string PreferenceLocal = "local";
    public const string PreferenceApi = "api";
    public const string DefaultDeepSeekBaseUrl = "https://api.deepseek.com/v1";
    public const string DefaultDeepSeekModel = "deepseek-chat";

    // =========================================================================
    // Provider / 配置判断
    // =========================================================================

    public static string NormalizePreference(string? preference)
        => string.Equals((preference ?? "").Trim(), PreferenceApi, StringComparison.OrdinalIgnoreCase)
            ? PreferenceApi
            : PreferenceLocal;

    /// <summary>是否使用本地 Qwen：空值与 "local" 都算本地。</summary>
    public static bool IsLocalProvider(string? provider)
        => string.IsNullOrWhiteSpace(provider) || string.Equals(provider.Trim(), "local", StringComparison.OrdinalIgnoreCase);

    /// <summary>任意非 "local" 的 provider（deepseek / openai / custom / 自定义厂商名）都视为 OpenAI 兼容 API。</summary>
    public static bool IsOpenAiCompatibleProvider(string? provider) => !IsLocalProvider(provider);

    /// <summary>API 是否已配置可用：Key 可解密（或旧版明文）且 Base URL 通过安全校验。</summary>
    public static bool HasUsableApiConfig(AiSettings? ai)
    {
        if (ai is null) return false;
        if (!AiApiSecurity.HasUsableApiKey(ai.ApiKey)) return false;
        return AiApiSecurity.ValidateBaseUrl(ai.ApiBaseUrl, out _);
    }

    /// <summary>AI 指令/动作规划走哪条通路：provider 非 local 且 Key/URL 可用 → API；否则本地。</summary>
    public static bool ShouldUseApiForCommands(AiSettings? ai)
        => ai is not null && IsOpenAiCompatibleProvider(ai.Provider) && HasUsableApiConfig(ai);

    public static string ResolveApiModel(AiSettings? ai)
    {
        var model = ai?.ApiModel?.Trim() ?? "";
        return model.Length > 0 ? model : DefaultDeepSeekModel;
    }

    /// <summary>把 provider / Base URL 解析成界面上展示的厂商名（不联网；未知自定义厂商展示其名称或域名）。</summary>
    public static string DescribeApiVendor(AiSettings? ai)
    {
        var rawProvider = (ai?.Provider ?? "").Trim();
        var provider = rawProvider.ToLowerInvariant();
        if (provider == "deepseek") return "DeepSeek";
        if (provider == "openai") return "OpenAI";
        if (provider.Length > 0 && provider is not ("local" or "custom" or "openai-compatible" or "openai_compatible" or "compatible"))
            return rawProvider.Length <= 24 ? char.ToUpperInvariant(rawProvider[0]) + rawProvider[1..] : rawProvider;

        var host = "";
        if (Uri.TryCreate((ai?.ApiBaseUrl ?? "").Trim(), UriKind.Absolute, out var uri)) host = uri.Host.ToLowerInvariant();
        if (host.Contains("deepseek", StringComparison.Ordinal)) return "DeepSeek";
        if (host.Contains("openai", StringComparison.Ordinal)) return "OpenAI";
        if (host.Contains("dashscope", StringComparison.Ordinal) || host.Contains("aliyun", StringComparison.Ordinal)) return "通义千问";
        if (host.Contains("moonshot", StringComparison.Ordinal)) return "Kimi（Moonshot）";
        if (host.Contains("bigmodel", StringComparison.Ordinal) || host.Contains("zhipu", StringComparison.Ordinal)) return "智谱 AI";
        if (host.Contains("siliconflow", StringComparison.Ordinal)) return "硅基流动";
        if (host.Contains("openrouter", StringComparison.Ordinal)) return "OpenRouter";
        if (host is "localhost" or "127.0.0.1" or "::1") return "本机 API 服务";
        return host.Length > 0 ? host : "OpenAI 兼容服务";
    }

    /// <summary>
    /// 发送 API 聊天前的配置校验：通过返回 null；否则返回带中文提示的结果（MissingKey / InvalidConfig）。
    /// 不发起任何网络请求，也不抛出异常。
    /// </summary>
    public static AiApiChatResult? ValidateApiConfig(AiSettings? ai)
    {
        if (ai is null || !AiApiSecurity.HasUsableApiKey(ai.ApiKey))
            return AiApiChatResult.Fail(AiApiFailureKind.MissingKey,
                "还没有配置可用的 API Key（未填写或本机无法解密）。请打开「AI 服务设置」添加或重新填写 API Key，或改用本地模型。");
        if (!AiApiSecurity.ValidateBaseUrl(ai.ApiBaseUrl, out var urlError))
            return AiApiChatResult.Fail(AiApiFailureKind.InvalidConfig,
                "API Base URL 配置有误：" + urlError + "。请打开「AI 服务设置」修改。");
        var endpoint = AiApiSecurity.BuildEndpoint(ai.ApiBaseUrl, "/chat/completions");
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out _))
            return AiApiChatResult.Fail(AiApiFailureKind.InvalidConfig,
                "API 接口地址不合法，请打开「AI 服务设置」检查 API Base URL。");
        return null;
    }

    // =========================================================================
    // 提供方决策
    // =========================================================================

    public static AiChatProviderState Decide(AiSettings? ai, bool localAvailable, bool localLoading, bool localFailed,
        bool localPresent)
        => Decide(localAvailable, localLoading, localFailed, localPresent, HasUsableApiConfig(ai),
            ai?.ChatProviderPreference, DescribeApiVendor(ai), ResolveApiModel(ai));

    public static AiChatProviderState Decide(bool localAvailable, bool localLoading, bool localFailed, bool localPresent,
        bool apiAvailable, string? preference, string? vendorName = null, string? apiModel = null)
    {
        var requested = NormalizePreference(preference) == PreferenceApi ? AiChatSource.Api : AiChatSource.Local;
        var vendor = string.IsNullOrWhiteSpace(vendorName) ? "OpenAI 兼容服务" : vendorName!.Trim();
        var model = (apiModel ?? "").Trim();

        AiChatSource active;
        var fallback = false;
        var notice = "";
        var action = AiChatNoticeAction.None;

        if (requested == AiChatSource.Api)
        {
            if (apiAvailable)
            {
                active = AiChatSource.Api;
            }
            else if (localAvailable)
            {
                active = AiChatSource.Local;
                fallback = true;
                notice = "你选择了 API Key 模式，但当前没有可用的 API Key，已继续使用本地模型。添加或修正 API Key 后会自动切换到 API 模式。";
                action = AiChatNoticeAction.OpenApiSettings;
            }
            else
            {
                active = AiChatSource.None;
                fallback = true;
                notice = localLoading
                    ? "你选择了 API Key 模式，但当前没有可用的 API Key；本地模型正在加载中，加载完成后可先切回本地模型。请添加 API Key，或稍候再试。"
                    : "你选择了 API Key 模式，但当前没有可用的 API Key，本地模型也还没有就绪。请添加 API Key，或下载/加载本地模型。";
                action = AiChatNoticeAction.OpenApiSettings;
            }
        }
        else
        {
            if (localAvailable)
            {
                active = AiChatSource.Local;
            }
            else if (apiAvailable)
            {
                active = AiChatSource.Api;
                fallback = true;
                if (localLoading)
                {
                    notice = "本地模型正在加载中，加载完成前先使用已配置的 API Key 聊天。";
                }
                else
                {
                    notice = localFailed
                        ? "本地模型加载失败，已临时使用已配置的 API Key 聊天。可在「模型管理」里重新下载或加载本地模型。"
                        : "本地模型尚未就绪，已临时使用已配置的 API Key 聊天。下载或加载本地模型后，可切回「本地模型」。";
                    action = AiChatNoticeAction.OpenModelManager;
                }
            }
            else
            {
                active = AiChatSource.None;
                if (localLoading)
                {
                    notice = "本地模型正在加载中，稍等一会儿就能聊天了。";
                }
                else if (localFailed)
                {
                    notice = "本地模型加载失败，且还没有配置 API Key。可以重新下载/加载本地模型，或添加 API Key 使用在线模型。";
                    action = AiChatNoticeAction.OpenModelManager;
                }
                else if (localPresent)
                {
                    notice = "检测到本地模型文件，但还没有加载，也没有配置 API Key。可以加载本地模型，或添加 API Key 使用在线模型。";
                    action = AiChatNoticeAction.LoadLocalModel;
                }
                else
                {
                    notice = "还没有可用的 AI 来源：可以下载一个本地模型（全部在本地运行），或添加你自己的 API Key 使用在线模型。";
                    action = AiChatNoticeAction.None;
                }
            }
        }

        return new AiChatProviderState
        {
            LocalAvailable = localAvailable,
            LocalLoading = localLoading,
            LocalFailed = localFailed,
            LocalPresent = localPresent,
            ApiAvailable = apiAvailable,
            Requested = requested,
            Active = active,
            Fallback = fallback,
            Notice = notice,
            NoticeAction = action,
            VendorName = vendor,
            ApiModel = model
        };
    }

    // =========================================================================
    // 界面文案（纯函数，单测直接断言）
    // =========================================================================

    public static string BuildLocalTabLabel(AiChatProviderState s)
        => s.LocalAvailable ? "本地模型" : s.LocalLoading ? "本地模型（加载中）" : "本地模型（未就绪）";

    public static string BuildApiTabLabel(AiChatProviderState s)
        => s.ApiAvailable ? "API Key" : "API Key（未配置）";

    public static string BuildStatusText(AiChatProviderState s, string? localModelName)
    {
        return s.Active switch
        {
            AiChatSource.Api => $"API 模式 · {s.ApiModel}",
            AiChatSource.Local => $"本地模式 · {(string.IsNullOrWhiteSpace(localModelName) ? "本地模型" : localModelName!.Trim())}",
            _ => s.LocalLoading ? "本地模型加载中…" : "未配置 AI 来源"
        };
    }

    public static string BuildInfoText(AiChatProviderState s, string? localModelName)
    {
        var local = string.IsNullOrWhiteSpace(localModelName) ? "本地模型" : localModelName!.Trim();
        return s.Active switch
        {
            AiChatSource.Api => $"将通过 API Key 把聊天内容发送给 {s.VendorName}（{s.ApiModel}） · 聊天记录仅保存在内存",
            AiChatSource.Local => $"{local} · 全部在本地运行，聊天记录不落盘",
            _ => "本地模型与 API Key 均未配置 · 聊天记录只保存在内存"
        };
    }

    public static string BuildSummaryText(AiChatProviderState s, string? localModelName)
    {
        var local = string.IsNullOrWhiteSpace(localModelName) ? "本地模型" : localModelName!.Trim();
        return s.Active switch
        {
            AiChatSource.Api => $"当前：API · {s.VendorName}（{s.ApiModel}）",
            AiChatSource.Local => $"当前：本地模型 · {local}",
            _ => s.LocalLoading ? "当前：等待本地模型加载" : "当前：尚无可用来源"
        };
    }

    public static string BuildBottomHint(AiChatProviderState s)
    {
        return s.Active switch
        {
            AiChatSource.Api => $"AI 生成内容仅供参考；聊天内容会通过 API Key 发送给 {s.VendorName}（{s.ApiModel}），不写入日志。",
            AiChatSource.Local => "AI 生成内容仅供参考；模型只在本地运行，不会上传聊天内容。",
            _ => "AI 生成内容仅供参考；请先下载本地模型或添加 API Key。"
        };
    }

    /// <summary>找不到可用模型时的中文引导（发送时兜底）。</summary>
    public static string BuildNoSourceReply(AiChatProviderState s)
    {
        // 防御：API 可用时 UI 会走 SendViaApiAsync，不会调用到这里；即使被误调用也不能提示“没有可用来源”。
        if (s.Active == AiChatSource.Api) return "现在正在使用 API 模式，请直接重新发送消息。";
        return s.Requested == AiChatSource.Api
            ? "现在还没有可用的 API Key，本地模型也没有就绪。请点上方「添加 API Key」打开「AI 服务设置」填写你的 Key，或先下载/加载一个本地模型。"
            : "ClassPilot现在还没有可用的 AI 来源。请点「下载模型」或右上角「模型管理」准备一个本地模型，也可以点「添加 API Key」使用在线模型。";
    }

    // =========================================================================
    // 本地模型文件探测（供「加载本地模型」快捷入口使用）
    // =========================================================================

    /// <summary>优先使用设置里的 ModelPath；否则在模型目录里找目录中已存在的 GGUF 文件。找不到返回 null。</summary>
    public static string? FindLocalModelPath(string? configuredPath, string? modelDirectory,
        IEnumerable<AiModelOption>? options)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath) && File.Exists(configuredPath)) return configuredPath;
        if (options is null || string.IsNullOrWhiteSpace(modelDirectory)) return null;
        foreach (var option in options)
        {
            if (option is null) continue;
            try
            {
                var path = AiModelCatalog.GetModelPath(modelDirectory, option);
                if (File.Exists(path)) return path;
            }
            catch (Exception)
            {
                // 单个选项路径异常不影响其它候选
            }
        }
        return null;
    }
}

/// <summary>v1.16：OpenAI 兼容 chat/completions 的消息与请求体构造（纯函数，不联网）。</summary>
public sealed class AiChatApiMessage
{
    [JsonPropertyName("role")]
    public string Role { get; init; } = "";

    [JsonPropertyName("content")]
    public string Content { get; init; } = "";
}

public static class AiChatApiBuilder
{
    /// <summary>API 请求里历史消息的估算 token 上限（约 6000 tokens；超出时从最旧的消息丢弃，至少保留最新一条）。</summary>
    public const int DefaultMaxHistoryTokens = 6000;

    /// <summary>
    /// 构造 messages：system（内置人设 + 历史里的 System 消息）+ 按时间顺序的 user/assistant 历史。
    /// 不包含任何厂商专属字段；system 永远排第一。
    /// </summary>
    public static List<AiChatApiMessage> BuildRequestMessages(IReadOnlyList<AiChatMessage>? history,
        string? systemPrompt = null, int maxHistoryTokens = DefaultMaxHistoryTokens)
    {
        var systemParts = new List<string>();
        var baseSystem = string.IsNullOrWhiteSpace(systemPrompt) ? AiPromptBuilder.SystemPrompt.Trim() : systemPrompt!.Trim();
        if (baseSystem.Length > 0) systemParts.Add(baseSystem);

        var dialog = new List<AiChatMessage>();
        if (history is not null)
        {
            foreach (var m in history)
            {
                if (m is null || string.IsNullOrWhiteSpace(m.Content)) continue;
                if (m.Role == AiChatRole.System)
                {
                    var text = m.Content.Trim();
                    if (!systemParts.Contains(text)) systemParts.Add(text);
                }
                else
                {
                    dialog.Add(m);
                }
            }
        }

        var budget = Math.Max(64, maxHistoryTokens);
        var picked = new List<AiChatMessage>();
        var used = 0;
        for (var i = dialog.Count - 1; i >= 0; i--)
        {
            var content = dialog[i].Content.Trim();
            var cost = AiPromptBuilder.EstimateTokens(content) + 4;
            if (picked.Count == 0)
            {
                if (cost > budget)
                {
                    var truncated = AiPromptBuilder.TruncateToTokenBudget(content, Math.Max(1, budget - 4));
                    if (truncated.Length == 0) continue;
                    content = truncated;
                }
                picked.Add(new AiChatMessage { Role = dialog[i].Role, Content = content });
                used += cost;
                continue;
            }
            if (used + cost > budget) break;
            picked.Add(new AiChatMessage { Role = dialog[i].Role, Content = content });
            used += cost;
        }
        picked.Reverse();

        var result = new List<AiChatApiMessage>();
        if (systemParts.Count > 0)
            result.Add(new AiChatApiMessage { Role = "system", Content = string.Join("\n", systemParts) });
        foreach (var m in picked)
            result.Add(new AiChatApiMessage { Role = AiPromptBuilder.RoleName(m.Role), Content = m.Content.Trim() });
        return result;
    }

    /// <summary>
    /// 构造 OpenAI 兼容 /chat/completions 请求体：model、messages（system + history）、temperature、max_tokens、stream=false。
    /// 不带 response_format / 厂商专属字段，任何 OpenAI 兼容厂商都可直接使用。
    /// </summary>
    public static Dictionary<string, object?> BuildRequestPayload(AiSettings? ai, IReadOnlyList<AiChatMessage>? history,
        int maxTokens, double temperature, string? systemPrompt = null, int maxHistoryTokens = DefaultMaxHistoryTokens)
    {
        var messages = BuildRequestMessages(history, systemPrompt, maxHistoryTokens);
        return new Dictionary<string, object?>
        {
            ["model"] = AiChatProviderLogic.ResolveApiModel(ai),
            ["messages"] = messages,
            ["temperature"] = temperature,
            ["max_tokens"] = maxTokens,
            ["stream"] = false
        };
    }

    /// <summary>把请求体序列化成 JSON 字符串（测试与调用方共用）。</summary>
    public static string SerializePayload(Dictionary<string, object?> payload) => JsonSerializer.Serialize(payload);
}
