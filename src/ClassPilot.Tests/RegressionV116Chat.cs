using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Ai;
using ClassPilot.Core.IO;
using ClassPilot.Core.Settings;

namespace ClassPilot.Tests;

/// <summary>
/// v1.16 聊天窗口 AI 来源选择（本地模型 / 用户自己的 OpenAI 兼容 API Key）回归测试。
/// 全部为纯逻辑、请求体构造、设置 JSON 兼容与源码级静态核对；不调用真实 API、不下载模型、不联网。
/// </summary>
public static class RegressionV116Chat
{
    // =========================================================================
    // 提供方选择状态决策
    // =========================================================================

    [ClassPilotTest]
    public static void V116提供方_无模型无Key为空状态且给出两个入口()
    {
        var s = AiChatProviderLogic.Decide(localAvailable: false, localLoading: false, localFailed: false,
            localPresent: false, apiAvailable: false, preference: "local", vendorName: "DeepSeek", apiModel: "deepseek-chat");

        Assert.Equal(AiChatSource.None, s.Active, "两者都没有时不应有可用来源");
        Assert.Equal(AiChatSource.Local, s.Requested);
        Assert.True(s.NeedsSetup, "应为空状态");
        Assert.False(s.Fallback);
        Assert.False(s.CanLoadLocal);
        Assert.True(s.Notice.Contains("本地模型") && s.Notice.Contains("API Key"), "空状态说明应同时提到本地模型与 API Key：" + s.Notice);
        Assert.Equal(AiChatNoticeAction.None, s.NoticeAction);
        Assert.Equal("本地模型（未就绪）", AiChatProviderLogic.BuildLocalTabLabel(s));
        Assert.Equal("API Key（未配置）", AiChatProviderLogic.BuildApiTabLabel(s));
        Assert.Equal("未配置 AI 来源", AiChatProviderLogic.BuildStatusText(s, null));
        Assert.True(AiChatProviderLogic.BuildNoSourceReply(s).Contains("下载模型"), "未配置时发送应引导下载模型");
        Assert.True(AiChatProviderLogic.BuildNoSourceReply(s).Contains("添加 API Key"), "未配置时发送应引导添加 API Key");

        // 空状态两个按钮与事件处理必须在聊天窗口 XAML / 代码里真实存在
        var xaml = File.ReadAllText(FindSourceFile("Views", "ChatWindow.xaml")!);
        Assert.True(xaml.Contains("x:Name=\"EmptyActionsPanel\""), "缺少空状态入口面板");
        Assert.True(xaml.Contains("x:Name=\"EmptyDownloadButton\"") && xaml.Contains("Content=\"下载模型\""), "缺少「下载模型」按钮");
        Assert.True(xaml.Contains("x:Name=\"EmptyApiKeyButton\"") && xaml.Contains("Content=\"添加 API Key\""), "缺少「添加 API Key」按钮");
        Assert.True(xaml.Contains("Click=\"OnDownloadModelClick\"") && xaml.Contains("Click=\"OnApiSettingsClick\""), "两个入口按钮应绑定点击事件");
        var code = File.ReadAllText(FindSourceFile("Views", "ChatWindow.xaml.cs")!);
        Assert.True(code.Contains("EmptyActionsPanel.Visibility = Visibility.Visible"), "空状态时应显示两个入口按钮");
        Assert.True(code.Contains("private void OnDownloadModelClick") && code.Contains("AppServices.Current.ShowAiModelManager()"), "「下载模型」应打开现有模型管理/下载窗口");
        Assert.True(code.Contains("private void OnApiSettingsClick") && code.Contains("new AiProviderWindow { Owner = this }.ShowDialog()"), "「添加 API Key」应打开 AI 服务设置窗口");

        // 本地模型加载失败：空状态动作应指向模型管理
        var failed = AiChatProviderLogic.Decide(false, false, true, false, false, "local");
        Assert.True(failed.NeedsSetup);
        Assert.Equal(AiChatNoticeAction.OpenModelManager, failed.NoticeAction);
        Assert.True(failed.Notice.Contains("加载失败"));

        // 本地文件存在但未加载：提供「加载本地模型」入口
        var present = AiChatProviderLogic.Decide(false, false, false, true, false, "local");
        Assert.True(present.NeedsSetup);
        Assert.True(present.CanLoadLocal, "本地模型文件存在且未加载时应显示加载入口");
        Assert.Equal(AiChatNoticeAction.LoadLocalModel, present.NoticeAction);
        Assert.True(xaml.Contains("x:Name=\"LoadLocalButton\""), "缺少「加载本地模型」按钮");
        Assert.True(code.Contains("_ai.LoadModelAsync(path)"), "加载本地模型入口应调用现有 LoadModelAsync");

        // 本地加载中：不显示两个入口，只提示稍候
        var loading = AiChatProviderLogic.Decide(false, true, false, false, false, "local");
        Assert.True(loading.NeedsSetup);
        Assert.False(loading.CanLoadLocal);
        Assert.Equal(AiChatNoticeAction.None, loading.NoticeAction);
        Assert.True(loading.Notice.Contains("加载中"));
        Assert.Equal("本地模型加载中…", AiChatProviderLogic.BuildStatusText(loading, null));
    }

    [ClassPilotTest]
    public static void V116提供方_仅本地可用时切API会提示并回退本地()
    {
        var local = AiChatProviderLogic.Decide(localAvailable: true, localLoading: false, localFailed: false,
            localPresent: true, apiAvailable: false, preference: "local", vendorName: "DeepSeek", apiModel: "deepseek-chat");
        Assert.Equal(AiChatSource.Local, local.Active);
        Assert.False(local.Fallback);
        Assert.Equal("", local.Notice, "偏好本地且本地可用时不应有警告");
        Assert.Equal(AiChatNoticeAction.None, local.NoticeAction);
        Assert.Equal("本地模型", AiChatProviderLogic.BuildLocalTabLabel(local));
        Assert.Equal("API Key（未配置）", AiChatProviderLogic.BuildApiTabLabel(local));
        Assert.True(AiChatProviderLogic.BuildStatusText(local, "Qwen2.5-1.5B").Contains("Qwen2.5-1.5B"), "状态栏应显示本地模型名");
        Assert.True(AiChatProviderLogic.BuildInfoText(local, "Qwen2.5-1.5B").Contains("全部在本地运行，聊天记录不落盘"));
        Assert.False(AiChatProviderLogic.BuildBottomHint(local).Contains("API Key"), "本地模式底部提示不应提到 API");
        Assert.Equal(AiChatSource.Local, local.Requested);

        // 用户显式切到 API，但没有 Key：询问“所选项不可用” → 回退本地 + 清晰提示 + 引导去 AI 服务设置
        var wantApi = AiChatProviderLogic.Decide(true, false, false, true, false, "api", "DeepSeek", "deepseek-chat");
        Assert.Equal(AiChatSource.Api, wantApi.Requested, "应记住用户选择了 API");
        Assert.Equal(AiChatSource.Local, wantApi.Active, "没有 Key 时不能走 API，应回退本地");
        Assert.True(wantApi.Fallback);
        Assert.False(wantApi.NeedsSetup);
        Assert.True(wantApi.LocalTabActive && !wantApi.ApiTabActive, "切换控件应显示当前实际使用的本地模型");
        Assert.Equal(AiChatNoticeAction.OpenApiSettings, wantApi.NoticeAction);
        Assert.True(wantApi.Notice.Contains("API Key") && wantApi.Notice.Contains("本地模型"), "应提示没有可用 API Key 并已使用本地模型：" + wantApi.Notice);
        Assert.Equal("api", wantApi.Preference);
    }

    [ClassPilotTest]
    public static void V116提供方_仅API可用时可直接聊天并显示厂商与模型()
    {
        // 本地未下载、已配置 API Key：即使偏好是默认本地，也可临时使用 API（不显示空状态死路）
        var fallback = AiChatProviderLogic.Decide(localAvailable: false, localLoading: false, localFailed: false,
            localPresent: false, apiAvailable: true, preference: "local", vendorName: "DeepSeek", apiModel: "deepseek-chat");
        Assert.Equal(AiChatSource.Api, fallback.Active);
        Assert.True(fallback.Fallback);
        Assert.False(fallback.NeedsSetup, "已配置 API Key 时应可直接聊天，不应停在空状态");
        Assert.False(fallback.LocalTabActive);
        Assert.True(fallback.ApiTabActive, "切换控件应显示当前实际使用 API");
        Assert.Equal(AiChatNoticeAction.OpenModelManager, fallback.NoticeAction);
        Assert.True(fallback.Notice.Contains("API Key") && fallback.Notice.Contains("本地模型"), "应提示本地模型未就绪、临时使用 API：" + fallback.Notice);
        Assert.Equal("本地模型（未就绪）", AiChatProviderLogic.BuildLocalTabLabel(fallback));
        Assert.Equal("API Key", AiChatProviderLogic.BuildApiTabLabel(fallback));
        Assert.Equal("API 模式 · deepseek-chat", AiChatProviderLogic.BuildStatusText(fallback, null));
        var info = AiChatProviderLogic.BuildInfoText(fallback, null);
        Assert.True(info.Contains("将通过 API Key 把聊天内容发送给 DeepSeek（deepseek-chat）"), "API 模式应明确提示内容会发送给厂商/模型：" + info);
        Assert.True(info.Contains("聊天记录仅保存在内存"));
        var hint = AiChatProviderLogic.BuildBottomHint(fallback);
        Assert.True(hint.Contains("发送给 DeepSeek（deepseek-chat）"), "底部提示也应说明会发送给谁：" + hint);
        Assert.False(AiChatProviderLogic.BuildNoSourceReply(fallback).Contains("没有可用的 AI 来源"), "API 可用时发送不应提示无来源");

        // 用户显式切到 API 且可用：不再回退，提示消失
        var api = AiChatProviderLogic.Decide(false, false, false, false, true, "api", "DeepSeek", "deepseek-chat");
        Assert.Equal(AiChatSource.Api, api.Active);
        Assert.False(api.Fallback);
        Assert.Equal("", api.Notice);
        Assert.Equal(AiChatNoticeAction.None, api.NoticeAction);
        Assert.Equal("DeepSeek", api.VendorName);

        // 本地加载中 + 已配置 API：先走 API，提示加载中，不显示“模型管理”动作
        var loading = AiChatProviderLogic.Decide(false, true, false, false, true, "local", "Moonshot", "kimi-k2");
        Assert.Equal(AiChatSource.Api, loading.Active);
        Assert.True(loading.Fallback);
        Assert.True(loading.Notice.Contains("加载中"), "本地加载中时应提示正在加载：" + loading.Notice);
        Assert.Equal(AiChatNoticeAction.None, loading.NoticeAction);
        Assert.Equal("本地模型（加载中）", AiChatProviderLogic.BuildLocalTabLabel(loading));

        // 本地加载失败 + 已配置 API：临时走 API，并引导打开模型管理
        var failed = AiChatProviderLogic.Decide(false, false, true, false, true, "local", "Moonshot", "kimi-k2");
        Assert.Equal(AiChatSource.Api, failed.Active);
        Assert.True(failed.Notice.Contains("加载失败"));
        Assert.Equal(AiChatNoticeAction.OpenModelManager, failed.NoticeAction);
    }

    [ClassPilotTest]
    public static void V116提供方_两者都可用时默认本地只有用户切换后才走API()
    {
        // 未设置偏好 / 空 / 非法值 → 默认本地，绝不偷偷走 API
        foreach (var pref in new[] { null, "", "   ", "local", "LOCAL", "garbage", "1" })
        {
            var def = AiChatProviderLogic.Decide(true, false, false, true, true, pref, "DeepSeek", "deepseek-chat");
            Assert.Equal(AiChatSource.Local, def.Requested, "偏好 [" + pref + "] 应归为本地");
            Assert.Equal(AiChatSource.Local, def.Active, "两者都可用时默认必须走本地");
            Assert.False(def.Fallback);
            Assert.Equal("", def.Notice);
            Assert.True(def.LocalTabActive && !def.ApiTabActive);
            Assert.Equal("本地模型", AiChatProviderLogic.BuildLocalTabLabel(def));
            Assert.Equal("API Key", AiChatProviderLogic.BuildApiTabLabel(def), "两者都可用时 API 标签不应显示未配置");
        }

        // 用户显式切到 API：走 API，且不提示回退
        var api = AiChatProviderLogic.Decide(true, false, false, true, true, "api", "OpenAI", "gpt-4o-mini");
        Assert.Equal(AiChatSource.Api, api.Requested);
        Assert.Equal(AiChatSource.Api, api.Active);
        Assert.False(api.Fallback);
        Assert.Equal("", api.Notice);
        Assert.Equal("API 模式 · gpt-4o-mini", AiChatProviderLogic.BuildStatusText(api, "Qwen2.5-1.5B"));
        Assert.True(AiChatProviderLogic.BuildInfoText(api, "Qwen2.5-1.5B").Contains("发送给 OpenAI（gpt-4o-mini）"));
        // 大小写 / 空白归一化
        Assert.Equal("api", AiChatProviderLogic.NormalizePreference(" API "));
        Assert.Equal("api", AiChatProviderLogic.NormalizePreference("Api"));
        Assert.Equal("local", AiChatProviderLogic.NormalizePreference(null));
        Assert.Equal("local", AiChatProviderLogic.NormalizePreference("unknown"));
        Assert.Equal(AiChatSource.Api, AiChatProviderLogic.Decide(true, false, false, true, true, " Api ").Active);

        // 偏好 API 但 Key 被移除（不可用），本地可用 → 回退本地并提示
        var revoked = AiChatProviderLogic.Decide(true, false, false, true, false, "api", "DeepSeek", "deepseek-chat");
        Assert.Equal(AiChatSource.Local, revoked.Active);
        Assert.True(revoked.Fallback);
        Assert.Equal(AiChatNoticeAction.OpenApiSettings, revoked.NoticeAction);
        Assert.True(revoked.Notice.Contains("没有可用的 API Key"));
    }

    [ClassPilotTest]
    public static void V116提供方_偏好API但两者都不可用时给出含API配置的空状态提示()
    {
        var s = AiChatProviderLogic.Decide(false, false, false, false, false, "api", "DeepSeek", "deepseek-chat");
        Assert.Equal(AiChatSource.Api, s.Requested);
        Assert.Equal(AiChatSource.None, s.Active);
        Assert.True(s.NeedsSetup);
        Assert.True(s.Fallback);
        Assert.Equal(AiChatNoticeAction.OpenApiSettings, s.NoticeAction);
        Assert.True(s.Notice.Contains("API Key") && s.Notice.Contains("本地模型"), "应说明没有 Key 且本地也不可用：" + s.Notice);
        Assert.True(AiChatProviderLogic.BuildNoSourceReply(s).Contains("AI 服务设置"), "API 偏好下发送应引导去 AI 服务设置");
        Assert.True(AiChatProviderLogic.BuildNoSourceReply(s).Contains("添加 API Key"));

        // 本地加载中但偏好 API 且无 Key：仍要给提示，不能静默假装在走 API
        var loading = AiChatProviderLogic.Decide(false, true, false, false, false, "api", "DeepSeek", "deepseek-chat");
        Assert.Equal(AiChatSource.None, loading.Active);
        Assert.Equal(AiChatNoticeAction.OpenApiSettings, loading.NoticeAction);
        Assert.True(loading.Notice.Contains("没有可用的 API Key") && loading.Notice.Contains("加载中"));
    }

    [ClassPilotTest]
    public static void V116提供方_由设置与模型状态计算实际可用性()
    {
        // 默认设置：无 Key、无模型 → 空状态
        var settings = new AppSettings();
        settings.Normalize();
        var none = AiChatProviderLogic.Decide(settings.Ai, false, false, false, false);
        Assert.Equal(AiChatSource.None, none.Active);
        Assert.False(none.ApiAvailable);
        Assert.Equal("local", settings.Ai.ChatProviderPreference);

        // 有明文 Key + 合法 https URL（即使 Provider 仍是 local，只要用户填过 Key 就算已配置）
        var withKey = new AiSettings { Provider = "local", ApiKey = "sk-v116-test-key", ApiBaseUrl = "https://api.example.com/v1", ApiModel = "my-model" };
        withKey.Normalize();
        var fallbackApi = AiChatProviderLogic.Decide(withKey, false, false, false, false);
        Assert.True(fallbackApi.ApiAvailable, "有可用 Key 与合法 URL 应视为已配置 API");
        Assert.Equal(AiChatSource.Api, fallbackApi.Active);
        Assert.Equal("my-model", fallbackApi.ApiModel);

        // 有 Key 但 URL 非法（远程 http）→ 不算可用
        var badUrl = new AiSettings { Provider = "openai", ApiKey = "sk-v116-test-key", ApiBaseUrl = "http://api.example.com/v1", ApiModel = "m" };
        Assert.False(AiChatProviderLogic.HasUsableApiConfig(badUrl), "远程 http URL 不应视为可用 API");
        var bad = AiChatProviderLogic.Decide(badUrl, true, false, false, false);
        Assert.Equal(AiChatSource.Local, bad.Active);

        // 密文无法解密（dpapi:AAAA）→ 不算可用 Key
        var brokenKey = new AiSettings { Provider = "deepseek", ApiKey = "dpapi:AAAA", ApiBaseUrl = "https://api.deepseek.com/v1" };
        Assert.False(AiChatProviderLogic.HasUsableApiConfig(brokenKey), "无法解密的 Key 不应视为可用");
        var broken = AiChatProviderLogic.Decide(brokenKey, false, false, false, false);
        Assert.Equal(AiChatSource.None, broken.Active, "Key 解不开时不能假装可用，应进入空状态");
        Assert.Equal("API Key（未配置）", AiChatProviderLogic.BuildApiTabLabel(broken));

        // 记住用户选择：偏好 api 时 Decide 结果应反映
        var apiPref = new AiSettings { Provider = "Api", ApiKey = "sk-v116-test-key", ApiBaseUrl = "https://gateway.example.com/v1", ApiModel = "custom-model", ChatProviderPreference = "api" };
        apiPref.Normalize();
        var chosen = AiChatProviderLogic.Decide(apiPref, true, false, false, true);
        Assert.Equal(AiChatSource.Api, chosen.Active);
        Assert.Equal("Api", AiChatProviderLogic.DescribeApiVendor(apiPref));
        Assert.True(AiChatProviderLogic.BuildInfoText(chosen, "Qwen").Contains("发送给 Api（custom-model）"));
    }

    // =========================================================================
    // 设置保存/读取与 JSON 兼容
    // =========================================================================

    [ClassPilotTest]
    public static void V116设置_聊天来源偏好默认本地并归一化()
    {
        Assert.Equal("local", new AiSettings().ChatProviderPreference, "默认偏好必须是本地，避免偷偷走 API");
        Assert.Equal("local", new AppSettings().Ai.ChatProviderPreference);

        var s = new AiSettings { ChatProviderPreference = " API " };
        s.Normalize();
        Assert.Equal("api", s.ChatProviderPreference);
        s.ChatProviderPreference = "whatever";
        s.Normalize();
        Assert.Equal("local", s.ChatProviderPreference, "非法值应归一化为 local");
        s.ChatProviderPreference = null!;
        s.Normalize();
        Assert.Equal("local", s.ChatProviderPreference, "null 应归一化为 local");
        s.ChatProviderPreference = "API";
        s.Normalize();
        Assert.Equal("api", s.ChatProviderPreference, "大小写不敏感");

        // Clone 应带上偏好
        s.ChatProviderPreference = "api";
        Assert.Equal("api", s.Clone().ChatProviderPreference);
    }

    [ClassPilotTest]
    public static void V116设置_旧版JSON无偏好字段按本地读取且新字段可往返()
    {
        // 旧版 v1.15 settings.json 片段：没有 chatProviderPreference 字段
        const string oldJson = "{\"ai\":{\"provider\":\"deepseek\",\"apiBaseUrl\":\"https://api.deepseek.com/v1\",\"apiKey\":\"sk-legacy\",\"apiModel\":\"deepseek-chat\"}}";
        var old = JsonSerializer.Deserialize<AppSettings>(oldJson, SafeJsonStore.Options)!;
        old.Normalize();
        Assert.Equal("local", old.Ai.ChatProviderPreference, "旧设置缺字段时应默认为本地");
        Assert.Equal("deepseek", old.Ai.Provider, "旧 Provider=deepseek 必须继续兼容");
        Assert.Equal("sk-legacy", old.Ai.ApiKey);
        Assert.Equal("deepseek-chat", old.Ai.ApiModel);

        // 用户切到 API 后写入 JSON，再读回应保留 api
        old.Ai.ChatProviderPreference = "api";
        var json = JsonSerializer.Serialize(old, SafeJsonStore.Options);
        Assert.True(json.Contains("\"chatProviderPreference\": \"api\""), "JSON 应写入 chatProviderPreference：" + json);
        var round = JsonSerializer.Deserialize<AppSettings>(json, SafeJsonStore.Options)!;
        round.Normalize();
        Assert.Equal("api", round.Ai.ChatProviderPreference, "重启读回应保留 API 偏好");
        Assert.Equal(AiChatSource.Api, AiChatProviderLogic.Decide(round.Ai, false, false, false, false).Requested);

        // 自定义 provider 名称大小写/空白归一化后仍保留（不写死只认 deepseek）
        const string customJson = "{\"ai\":{\"provider\":\"  Moonshot \",\"apiBaseUrl\":\"https://api.moonshot.cn/v1\",\"apiKey\":\"sk-x\",\"apiModel\":\"kimi-k2\"}}";
        var custom = JsonSerializer.Deserialize<AppSettings>(customJson, SafeJsonStore.Options)!;
        custom.Normalize();
        Assert.Equal("moonshot", custom.Ai.Provider);
        Assert.True(AiChatProviderLogic.IsOpenAiCompatibleProvider(custom.Ai.Provider), "自定义厂商应被视为 OpenAI 兼容 provider");
        Assert.Equal("Moonshot", AiChatProviderLogic.DescribeApiVendor(custom.Ai));
    }

    // =========================================================================
    // 非 deepseek provider 也进入 API 分支
    // =========================================================================

    [ClassPilotTest]
    public static void V116指令与聊天_任意非local的兼容provider都进入API分支()
    {
        var providers = new[] { "deepseek", "openai", "custom", "moonshot", "siliconflow", "dashscope", "zhipu", "my-gateway" };
        foreach (var provider in providers)
        {
            var ai = new AiSettings
            {
                Provider = provider,
                ApiKey = "sk-v116-plain-key",
                ApiBaseUrl = "https://api.example.com/v1",
                ApiModel = "some-model"
            };
            ai.Normalize();
            Assert.True(AiChatProviderLogic.IsOpenAiCompatibleProvider(ai.Provider), provider + " 应被视为 OpenAI 兼容 provider");
            Assert.True(AiChatProviderLogic.ShouldUseApiForCommands(ai), provider + " + 可用 Key/URL 应走 API 分支");
            Assert.True(AiChatProviderLogic.HasUsableApiConfig(ai), provider + " 的配置应可用");
            Assert.Null(AiChatProviderLogic.ValidateApiConfig(ai));
        }

        // 本地 / 空 / 空白 provider 不走 API
        foreach (var local in new[] { "local", "LOCAL", "", "   ", null })
        {
            var ai = new AiSettings { Provider = local!, ApiKey = "sk-v116-plain-key", ApiBaseUrl = "https://api.example.com/v1" };
            ai.Normalize();
            Assert.Equal("local", ai.Provider);
            Assert.True(AiChatProviderLogic.IsLocalProvider(ai.Provider));
            Assert.False(AiChatProviderLogic.ShouldUseApiForCommands(ai), "本地 provider 不应走 API");
        }

        // 非 deepseek 但缺 Key / Key 不可解密 / URL 非法：不进入 API
        foreach (var provider in new[] { "openai", "custom", "moonshot" })
        {
            var noKey = new AiSettings { Provider = provider, ApiKey = "", ApiBaseUrl = "https://api.example.com/v1" };
            noKey.Normalize();
            Assert.False(AiChatProviderLogic.ShouldUseApiForCommands(noKey), provider + " 没有 Key 时不应走 API");

            var brokenKey = new AiSettings { Provider = provider, ApiKey = "dpapi:AAAA", ApiBaseUrl = "https://api.example.com/v1" };
            Assert.False(AiChatProviderLogic.ShouldUseApiForCommands(brokenKey), provider + " 的 Key 无法解密时不应走 API");

            var badUrl = new AiSettings { Provider = provider, ApiKey = "sk-v116-plain-key", ApiBaseUrl = "http://api.example.com/v1" };
            Assert.False(AiChatProviderLogic.ShouldUseApiForCommands(badUrl), provider + " 的远程 http URL 不应走 API");
        }

        // 源码核对：CompleteAsync 不再写死只认 "deepseek"，改为统一判断
        var cmd = File.ReadAllText(FindSourceFile("Core", "Ai", "AiCommandService.cs")!);
        var completeStart = cmd.IndexOf("public async Task<string?> CompleteAsync", StringComparison.Ordinal);
        Assert.True(completeStart >= 0, "找不到 CompleteAsync");
        var completeEnd = cmd.IndexOf("public async Task<AiApiChatResult> ChatAsync", completeStart, StringComparison.Ordinal);
        Assert.True(completeEnd > completeStart, "找不到 ChatAsync");
        var complete = cmd[completeStart..completeEnd];
        Assert.True(complete.Contains("AiChatProviderLogic.ShouldUseApiForCommands(ai)"), "CompleteAsync 应使用统一的 provider 分支判断");
        Assert.False(complete.Contains("string.Equals(ai.Provider, \"deepseek\""), "CompleteAsync 不应再写死只认 deepseek");
        Assert.True(complete.Contains("CallOpenAiCompatibleAsync"), "走 API 分支时应调用 OpenAI 兼容调用");

        // AI 指令窗口的提供方文案也不应只认 deepseek
        var commandWindow = File.ReadAllText(FindSourceFile("Views", "AiCommandWindow.xaml.cs")!);
        Assert.False(commandWindow.Contains("string.Equals(ai.Provider, \"deepseek\"", StringComparison.Ordinal), "AI 指令窗口不应写死 deepseek");
        Assert.True(commandWindow.Contains("AiChatProviderLogic.ShouldUseApiForCommands(ai)"), "AI 指令窗口应使用统一判断");
        Assert.True(commandWindow.Contains("AiChatProviderLogic.DescribeApiVendor(ai)"), "AI 指令窗口应显示实际厂商名");
    }

    [ClassPilotTest]
    public static void V116厂商名_按provider或域名解析不写死DeepSeek()
    {
        Assert.Equal("DeepSeek", AiChatProviderLogic.DescribeApiVendor(new AiSettings { Provider = "deepseek" }));
        Assert.Equal("OpenAI", AiChatProviderLogic.DescribeApiVendor(new AiSettings { Provider = "openai" }));
        Assert.Equal("Moonshot", AiChatProviderLogic.DescribeApiVendor(new AiSettings { Provider = "Moonshot" }));
        Assert.Equal("通义千问", AiChatProviderLogic.DescribeApiVendor(new AiSettings { Provider = "custom", ApiBaseUrl = "https://dashscope.aliyuncs.com/compatible-mode/v1" }));
        Assert.Equal("OpenAI", AiChatProviderLogic.DescribeApiVendor(new AiSettings { Provider = "custom", ApiBaseUrl = "https://api.openai.com/v1" }));
        Assert.Equal("Kimi（Moonshot）", AiChatProviderLogic.DescribeApiVendor(new AiSettings { Provider = "custom", ApiBaseUrl = "https://api.moonshot.cn/v1" }));
        Assert.Equal("硅基流动", AiChatProviderLogic.DescribeApiVendor(new AiSettings { Provider = "custom", ApiBaseUrl = "https://api.siliconflow.cn/v1" }));
        Assert.Equal("OpenAI", AiChatProviderLogic.DescribeApiVendor(new AiSettings { Provider = "local", ApiBaseUrl = "https://api.openai.com/v1" }), "provider=local 但 URL 是 OpenAI 时聊天展示应按 URL 解析");
        Assert.Equal("gateway.school.example", AiChatProviderLogic.DescribeApiVendor(new AiSettings { Provider = "custom", ApiBaseUrl = "https://gateway.school.example/v1" }));
        Assert.Equal("OpenAI 兼容服务", AiChatProviderLogic.DescribeApiVendor(new AiSettings { Provider = "custom", ApiBaseUrl = "not a url" }));
        Assert.Equal("OpenAI 兼容服务", AiChatProviderLogic.DescribeApiVendor(new AiSettings { Provider = "custom", ApiBaseUrl = "" }));
        Assert.Equal("OpenAI 兼容服务", AiChatProviderLogic.DescribeApiVendor(null));
        Assert.Equal("deepseek-chat", AiChatProviderLogic.ResolveApiModel(new AiSettings { ApiModel = "" }));
        Assert.Equal("my-model", AiChatProviderLogic.ResolveApiModel(new AiSettings { ApiModel = "  my-model  " }));
    }

    // =========================================================================
    // API 聊天请求体构造（system + history 映射）
    // =========================================================================

    [ClassPilotTest]
    public static void V116请求体_包含system与完整多轮历史且不含厂商限制()
    {
        var history = new List<AiChatMessage>
        {
            new() { Role = AiChatRole.System, Content = "额外约定：回答里可以提到班级。" },
            new() { Role = AiChatRole.Assistant, Content = "嗨，我是ClassPilot！" },
            new() { Role = AiChatRole.User, Content = "今天有什么课？" },
            new() { Role = AiChatRole.User, Content = "   " }, // 空消息应跳过
            new() { Role = AiChatRole.Assistant, Content = "  今天有数学和语文。  " },
            new() { Role = AiChatRole.User, Content = "谢谢" }
        };
        var ai = new AiSettings { Provider = "moonshot", ApiModel = "kimi-k2-0711-preview", ApiBaseUrl = "https://api.moonshot.cn/v1" };
        var maxTokens = 256;
        var temperature = 0.7;
        var payload = AiChatApiBuilder.BuildRequestPayload(ai, history, maxTokens, temperature);

        // 键集合：只有通用 chat/completions 字段，不带 response_format 或任何厂商专属字段
        var keys = payload.Keys.OrderBy(k => k).ToArray();
        Assert.Equal("max_tokens,messages,model,stream,temperature", string.Join(",", keys));
        Assert.False(payload.ContainsKey("response_format"), "聊天请求不应带 response_format");
        Assert.Equal("kimi-k2-0711-preview", payload["model"], "model 应使用用户配置的模型名");
        Assert.Equal(maxTokens, payload["max_tokens"]);
        Assert.Equal(temperature, payload["temperature"]);
        Assert.Equal(false, payload["stream"]);

        // 序列化后再检查（模拟真实发送的 JSON）
        var json = AiChatApiBuilder.SerializePayload(payload);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("kimi-k2-0711-preview", root.GetProperty("model").GetString());
        Assert.False(root.TryGetProperty("response_format", out _), "JSON 中不应出现 response_format");
        var messages = root.GetProperty("messages");
        Assert.Equal(5, messages.GetArrayLength(), "system + 4 条有效对话（空内容已跳过）");

        // 第 0 条：system = 内置人设 + 历史 System 消息
        var first = messages[0];
        Assert.Equal("system", first.GetProperty("role").GetString());
        var system = first.GetProperty("content").GetString()!;
        Assert.True(system.Contains(AiPromptBuilder.SystemPrompt.Trim()), "system 应包含内置聊天人设");
        Assert.True(system.Contains("额外约定：回答里可以提到班级。"), "历史里的 System 消息应并入 system");
        Assert.False(system.Contains("今天有什么课"), "对话内容不应混入 system");

        // 后续角色与内容按时间顺序映射
        Assert.Equal("assistant", messages[1].GetProperty("role").GetString());
        Assert.Equal("嗨，我是ClassPilot！", messages[1].GetProperty("content").GetString());
        Assert.Equal("user", messages[2].GetProperty("role").GetString());
        Assert.Equal("今天有什么课？", messages[2].GetProperty("content").GetString());
        Assert.Equal("assistant", messages[3].GetProperty("role").GetString());
        Assert.Equal("今天有数学和语文。", messages[3].GetProperty("content").GetString(), "内容应去掉首尾空白");
        Assert.Equal("user", messages[4].GetProperty("role").GetString());
        Assert.Equal("谢谢", messages[4].GetProperty("content").GetString());

        // 不同厂商只是 model 不同，请求结构完全一致（不写死 DeepSeek）
        var deepseek = AiChatApiBuilder.BuildRequestPayload(new AiSettings { Provider = "deepseek", ApiModel = "deepseek-chat" }, history, 128, 0.2);
        var openai = AiChatApiBuilder.BuildRequestPayload(new AiSettings { Provider = "openai", ApiModel = "gpt-4o-mini" }, history, 128, 0.2);
        Assert.Equal("deepseek-chat", deepseek["model"]);
        Assert.Equal("gpt-4o-mini", openai["model"]);
        Assert.Equal(AiChatApiBuilder.SerializePayload(deepseek).Replace("deepseek-chat", "MODEL"),
            AiChatApiBuilder.SerializePayload(openai).Replace("gpt-4o-mini", "MODEL"),
            "不同厂商的请求体除 model 外应完全一致");

        // 自定义 systemPrompt 覆盖内置人设
        var custom = AiChatApiBuilder.BuildRequestMessages(history, "你是测试助手。");
        Assert.Equal("system", custom[0].Role);
        Assert.True(custom[0].Content.StartsWith("你是测试助手。", StringComparison.Ordinal));
        Assert.False(custom[0].Content.Contains("方形、雾蓝色"));
    }

    [ClassPilotTest]
    public static void V116请求体_空历史与超长历史都安全()
    {
        var ai = new AiSettings { Provider = "openai", ApiModel = "gpt-4o-mini" };
        var empty = AiChatApiBuilder.BuildRequestMessages(null);
        Assert.Equal(1, empty.Count, "空历史仅返回 system");
        Assert.Equal("system", empty[0].Role);
        Assert.Equal(1, AiChatApiBuilder.BuildRequestMessages(Array.Empty<AiChatMessage>()).Count);
        var onlySystem = AiChatApiBuilder.BuildRequestMessages(new[] { new AiChatMessage { Role = AiChatRole.System, Content = "仅系统" } });
        Assert.Equal(1, onlySystem.Count, "只有 system 时没有可发送的对话消息");
        Assert.True(onlySystem[0].Content.Contains("仅系统"));
        Assert.Equal(1, AiChatApiBuilder.BuildRequestMessages(new[] { new AiChatMessage { Role = AiChatRole.User, Content = "   " } }).Count, "空白消息应被跳过");

        // 超长历史：只保留最近若干条，system 仍在第一位，最新一条必须在
        var longHistory = new List<AiChatMessage>();
        for (var i = 0; i < 200; i++)
            longHistory.Add(new AiChatMessage { Role = i % 2 == 0 ? AiChatRole.User : AiChatRole.Assistant, Content = $"第{i}条历史消息：" + new string('话', 30) });
        var trimmed = AiChatApiBuilder.BuildRequestMessages(longHistory, null, maxHistoryTokens: 300);
        Assert.Equal("system", trimmed[0].Role);
        Assert.True(trimmed.Count >= 2 && trimmed.Count < 201, "应只保留最近的一部分历史，实际 " + trimmed.Count);
        Assert.True(trimmed[^1].Content.StartsWith("第199条", StringComparison.Ordinal), "最新一条必须保留");
        Assert.False(trimmed.Any(m => m.Content.StartsWith("第0条", StringComparison.Ordinal)), "过旧的消息应被丢弃");
        var totalTokens = trimmed.Skip(1).Sum(m => AiPromptBuilder.EstimateTokens(m.Content) + 4);
        Assert.True(totalTokens <= 300 + 10, "历史 token 估算应在预算内，实际 " + totalTokens);

        // 单条超长消息：截断到预算内而不是整次请求失败
        var huge = new List<AiChatMessage> { new() { Role = AiChatRole.User, Content = new string('长', 5000) } };
        var hugeMsgs = AiChatApiBuilder.BuildRequestMessages(huge, null, maxHistoryTokens: 200);
        Assert.Equal(2, hugeMsgs.Count);
        Assert.Equal("user", hugeMsgs[1].Role);
        Assert.True(hugeMsgs[1].Content.Length > 0 && hugeMsgs[1].Content.Length < 5000, "超长最新消息应被截断保留开头");
    }

    // =========================================================================
    // API Key 缺失 / URL 非法 报错文案
    // =========================================================================

    [ClassPilotTest]
    public static void V116校验_APIKey缺失时给出中文提示并引导去AI服务设置()
    {
        foreach (var stored in new[] { null, "", "   " })
        {
            var ai = new AiSettings { Provider = "deepseek", ApiKey = stored!, ApiBaseUrl = "https://api.deepseek.com/v1" };
            var r = AiChatProviderLogic.ValidateApiConfig(ai);
            Assert.NotNull(r, "缺少 Key 时校验不应通过");
            Assert.False(r!.Success);
            Assert.Equal(AiApiFailureKind.MissingKey, r.FailureKind);
            Assert.True(r.NeedsApiSettings, "缺 Key 失败应引导去 AI 服务设置");
            Assert.True(r.Error.Contains("API Key"), "应明确说明缺少 API Key：" + r.Error);
            Assert.True(r.Error.Contains("AI 服务设置"), "应引导去 AI 服务设置：" + r.Error);
            Assert.False(r.Error.Contains("sk-"), "错误文案不应包含 Key 片段");
        }

        // 无法解密的密文（换机器/换用户/损坏）同样按缺失处理
        var broken = new AiSettings { Provider = "openai", ApiKey = "dpapi:AAAA", ApiBaseUrl = "https://api.openai.com/v1" };
        var br = AiChatProviderLogic.ValidateApiConfig(broken);
        Assert.NotNull(br);
        Assert.Equal(AiApiFailureKind.MissingKey, br!.FailureKind);
        Assert.True(br.Error.Contains("API Key") && br.Error.Contains("AI 服务设置"));

        // null 设置不抛异常
        var nullResult = AiChatProviderLogic.ValidateApiConfig(null);
        Assert.NotNull(nullResult);
        Assert.Equal(AiApiFailureKind.MissingKey, nullResult!.FailureKind);

        // 有效配置通过校验
        Assert.Null(AiChatProviderLogic.ValidateApiConfig(new AiSettings { Provider = "moonshot", ApiKey = "sk-v116-plain-key", ApiBaseUrl = "https://api.moonshot.cn/v1", ApiModel = "kimi-k2" }));
        Assert.Null(AiChatProviderLogic.ValidateApiConfig(new AiSettings { Provider = "custom", ApiKey = "sk-v116-plain-key", ApiBaseUrl = "http://127.0.0.1:11434/v1", ApiModel = "qwen3" }), "本机 http 地址应被允许");
    }

    [ClassPilotTest]
    public static void V116校验_BaseURL非法时给出中文原因且不发起请求()
    {
        var badUrls = new[]
        {
            "", "   ", "not a url", "ftp://api.example.com/v1", "http://api.example.com/v1",
            "https://user:pass@api.example.com/v1", "https://api.example.com/v1?key=1", "https://api.example.com/v1#frag"
        };
        foreach (var url in badUrls)
        {
            var ai = new AiSettings { Provider = "custom", ApiKey = "sk-v116-plain-key", ApiBaseUrl = url };
            var r = AiChatProviderLogic.ValidateApiConfig(ai);
            Assert.NotNull(r, "非法 URL 应校验失败：" + url);
            Assert.False(r!.Success);
            Assert.Equal(AiApiFailureKind.InvalidConfig, r.FailureKind);
            Assert.True(r.NeedsApiSettings, "URL 非法应引导去 AI 服务设置");
            Assert.True(r.Error.Contains("API Base URL") || r.Error.Contains("API 接口地址"), "应明确提到 Base URL：" + r.Error);
            Assert.True(r.Error.Contains("AI 服务设置"), "应引导去 AI 服务设置：" + r.Error);
            Assert.False(r.Error.Contains("sk-v116-plain-key"), "错误文案不应泄露 Key");
        }

        // 报错文案沿用 AiApiSecurity 的中文原因（如 https 要求 / 不允许查询串）
        var httpRemote = AiChatProviderLogic.ValidateApiConfig(new AiSettings { Provider = "openai", ApiKey = "sk-v116-plain-key", ApiBaseUrl = "http://api.example.com/v1" });
        Assert.True(httpRemote!.Error.Contains("https"), "远程 http 应提示必须使用 https：" + httpRemote.Error);

        // 源码核对：ChatAsync 复用统一的配置校验与底层发送（超时/重试/脱敏）
        var cmd = File.ReadAllText(FindSourceFile("Core", "Ai", "AiCommandService.cs")!);
        var chatStart = cmd.IndexOf("public async Task<AiApiChatResult> ChatAsync", StringComparison.Ordinal);
        var chatEnd = cmd.IndexOf("public async Task<AiCommandPlan> PlanAsync", chatStart, StringComparison.Ordinal);
        Assert.True(chatStart >= 0 && chatEnd > chatStart, "找不到 ChatAsync");
        var chat = cmd[chatStart..chatEnd];
        Assert.True(chat.Contains("AiChatProviderLogic.ValidateApiConfig(ai)"), "ChatAsync 应复用配置校验");
        Assert.True(chat.Contains("AiChatApiBuilder.BuildRequestPayload(ai, history, maxTokens, temperature)"), "ChatAsync 应使用 system+history 请求体构造");
        Assert.True(chat.Contains("PostChatCompletionAsync(endpointUri, key, json, ct)"), "ChatAsync 应复用底层 POST（60 秒超时/脱敏）");
        Assert.True(chat.Contains("AiApiSecurity.RedactSecret(reason, key)"), "失败原因应脱敏");
        Assert.True(chat.Contains("DescribeHttpFailure"), "HTTP 失败应翻译为中文原因");
        Assert.True(chat.Contains("Task.Delay(500, ct)"), "429/5xx 应重试一次");
        Assert.True(chat.Contains("ApiChatMaxAttempts"), "聊天请求应有最大尝试次数");
        Assert.False(chat.Contains("response_format"), "聊天请求不应带 response_format");
        // 隐私：聊天路径不得把消息内容/Key 写进日志，也不得在日志里拼用户输入变量
        foreach (var forbidden in new[] { "Log.Info(json", "Log.Warn(json", "Log.Info(text", "Log.Warn(text", "Log.Info(content", "Log.Warn(content)", "+ key)", "+ json)" })
            Assert.False(chat.Contains(forbidden, StringComparison.Ordinal), "API 聊天日志不应包含请求体/Key/内容：" + forbidden);
        Assert.True(chat.Contains("（内容不写日志）"), "成功日志应标注不写内容");

        // 底层发送：调用方取消向上抛、超时转结果、网络错误脱敏
        var postStart = cmd.IndexOf("private static async Task<ApiPostResult> PostChatCompletionAsync", StringComparison.Ordinal);
        var postEnd = cmd.IndexOf("private async Task<string?> CallOpenAiCompatibleAsync", postStart, StringComparison.Ordinal);
        Assert.True(postStart >= 0 && postEnd > postStart, "找不到 PostChatCompletionAsync");
        var post = cmd[postStart..postEnd];
        Assert.True(post.Contains("catch (OperationCanceledException) when (ct.IsCancellationRequested)"), "调用方取消应单独识别");
        Assert.True(post.Contains("throw;"), "调用方取消必须向上抛出 OCE，聊天窗口才能显示已停止生成");
        Assert.True(post.Contains("CancelAfter(ApiRequestTimeout)"), "单次请求应有 60 秒超时");
        Assert.True(post.Contains("AiApiSecurity.RedactSecret"), "网络错误信息应脱敏");
    }

    // =========================================================================
    // 聊天窗口 / AI 服务设置窗口 源码级核对（本地模式不受影响、取消、隐私、UI）
    // =========================================================================

    [ClassPilotTest]
    public static void V116聊天窗口_保留本地流式路径与取消且新增API可停止()
    {
        var code = File.ReadAllText(FindSourceFile("Views", "ChatWindow.xaml.cs")!);
        var sendStart = code.IndexOf("private async void SendAsync()", StringComparison.Ordinal);
        Assert.True(sendStart >= 0, "找不到 ChatWindow.SendAsync");
        var sendEnd = code.IndexOf("private async Task SendViaApiAsync", sendStart, StringComparison.Ordinal);
        Assert.True(sendEnd > sendStart, "找不到 SendViaApiAsync");
        var send = code[sendStart..sendEnd];
        var api = code[sendEnd..code.IndexOf("private ChatMessageVm AddMessage", sendEnd, StringComparison.Ordinal)];

        // API 模式优先分流，且不依赖本地模型
        var apiBranch = send.IndexOf("if (_state.Active == AiChatSource.Api)", StringComparison.Ordinal);
        var awaitApi = send.IndexOf("await SendViaApiAsync(text);", StringComparison.Ordinal);
        var notLoaded = send.IndexOf("if (!_ai.IsModelLoaded)", StringComparison.Ordinal);
        var addUser = send.IndexOf("_history.Add(new AiChatMessage { Role = AiChatRole.User, Content = text });", StringComparison.Ordinal);
        Assert.True(apiBranch >= 0 && awaitApi > apiBranch, "SendAsync 应把 API 模式分流到 SendViaApiAsync");
        Assert.True(notLoaded > awaitApi, "API 分流必须在本地未加载提示之前");
        Assert.True(addUser > notLoaded, "本地未加载模型的提示仍必须在 user 消息写入历史之前返回");

        // 本地路径保持原样：流式增量、取消分支、历史占位
        Assert.True(send.Contains("_ai.GenerateChatReplyAsync(historySnapshot, delta =>"), "本地模式仍应调用本地流式生成");
        Assert.True(send.Contains("catch (OperationCanceledException)"), "本地路径缺少取消分支");
        Assert.True(send.Contains("（已停止生成）"));
        Assert.True(send.Contains("_history.RemoveAt(_history.Count - 1)"), "本地生成前被卸载时仍应撤回用户消息");
        Assert.True(send.Contains("（上一条回复生成失败）"));
        Assert.True(send.Contains("AiChatProviderLogic.BuildNoSourceReply(_state)"), "未加载/未配置时应给出明确中文引导");

        // API 路径：调用 AiCommandService.ChatAsync（非流式）、传取消令牌、可停止、异常不崩
        Assert.True(api.Contains("AiChatProviderLogic.ValidateApiConfig(ai)"), "发送前应再次校验 Key/URL，缺失时给中文提示");
        Assert.True(api.Contains("AddMessage(false, invalid.Error"), "配置缺失时应显示清晰中文提示气泡");
        Assert.True(api.Contains("_commands.ChatAsync(historySnapshot, _generationCts.Token)"), "API 模式应调用 ChatAsync 并传入取消令牌");
        Assert.True(api.Contains("catch (OperationCanceledException)"), "API 路径必须处理取消");
        Assert.True(api.Contains("（已停止生成）"), "API 取消后应显示已停止生成");
        Assert.True(api.Contains("_history.Add(new AiChatMessage { Role = AiChatRole.Assistant, Content = \"（已停止生成）\" })"), "API 取消后应补助手占位保持角色交替");
        Assert.True(api.Contains("catch (Exception ex)") && api.Contains("Log.Error(\"聊天窗口 API 生成回复失败\", ex)"), "API 异常应记录且不崩溃");
        Assert.True(api.Contains("API 请求出现异常，请稍后再试"), "API 异常应给中文提示");
        Assert.True(api.Contains("result.NeedsApiSettings"), "Key 无效等失败应设置引导提示");
        Assert.True(api.Contains("_apiErrorNotice = result.Error"), "应保留 API 错误供提示条展示");
        Assert.True(api.Contains("AiTextSanitizer.CleanAssistantText(result.Content)"), "API 回复应做同样的文本清洗");
        Assert.True(api.Contains("vm.IsStreaming = false;"), "完成/失败/取消后应结束流式状态");

        // 取消入口仍由「停止生成」按钮触发 CTS.Cancel
        Assert.True(code.Contains("private void OnStopClick") && code.Contains("_generationCts?.Cancel()"), "停止生成按钮应继续取消当前请求");
        Assert.True(File.ReadAllText(FindSourceFile("Views", "ChatWindow.xaml")!).Contains("x:Name=\"StopButton\""), "XAML 应保留停止按钮");

        // 隐私：聊天窗口与 API 聊天路径不得把聊天内容/Key 写日志
        foreach (var forbidden in new[] { "Log.Info(text", "Log.Warn(text", "Log.Info(final", "Log.Warn(final", "Log.Info(sb", "Log.Warn(sb", "Log.Info(apiKey", "Log.Warn(apiKey", "Log.Info(key", "Log.Warn(key" })
        {
            Assert.False(code.Contains(forbidden, StringComparison.Ordinal), "聊天窗口日志不应包含聊天内容/Key：" + forbidden);
        }
        Assert.False(code.Contains("File.WriteAllText") || code.Contains("File.AppendAllText"), "聊天记录仍只保存在内存，不写入文件");
        Assert.False(api.Contains("_history.Add(new AiChatMessage { Role = AiChatRole.User, Content = text });") && api.IndexOf("_history.Add(new AiChatMessage { Role = AiChatRole.User, Content = text });", StringComparison.Ordinal) < api.IndexOf("ValidateApiConfig", StringComparison.Ordinal), "配置无效时不应把用户消息写入历史");
    }

    [ClassPilotTest]
    public static void V116聊天窗口_具有本地与API分段切换并记住偏好()
    {
        var xaml = File.ReadAllText(FindSourceFile("Views", "ChatWindow.xaml")!);
        var code = File.ReadAllText(FindSourceFile("Views", "ChatWindow.xaml.cs")!);
        Assert.True(xaml.Contains("x:Name=\"LocalTabButton\"") && xaml.Contains("x:Name=\"ApiTabButton\""), "缺少本地模型 / API Key 分段切换按钮");
        Assert.True(xaml.Contains("Click=\"OnLocalModeClick\"") && xaml.Contains("Click=\"OnApiModeClick\""), "分段切换按钮应绑定点击事件");
        Assert.True(xaml.Contains("x:Name=\"ProviderSummaryText\"") && xaml.Contains("x:Name=\"ProviderNoticePanel\""), "缺少当前提供方摘要 / 提示条");
        Assert.True(xaml.Contains("x:Name=\"LoadLocalButton\"") && xaml.Contains("Content=\"加载本地模型\""), "缺少加载本地模型入口");
        Assert.True(xaml.Contains("x:Name=\"ApiSettingsButton\"") && xaml.Contains("Content=\"AI 服务设置\""), "顶部应有 AI 服务设置入口");
        Assert.True(xaml.Contains("x:Name=\"StatusText\"") && xaml.Contains("x:Name=\"ModelInfoText\""), "应保留状态栏提供方信息");

        Assert.True(code.Contains("private void SetProviderPreference(string preference)"), "缺少切换偏好逻辑");
        Assert.True(code.Contains("AppServices.Current.Settings.Update(s => s.Ai.ChatProviderPreference = normalized)"), "显式切换应写入设置偏好");
        Assert.True(code.Contains("AppServices.Current.Settings.Save()"), "切换偏好后应立即保存（重启保留）");
        Assert.True(code.Contains("AppServices.Current.Settings.Changed += OnSettingsChanged"), "应监听设置变化，保存后聊天窗口立刻生效");
        Assert.True(code.Contains("AiChatProviderLogic.BuildInfoText(_state, _ai.LoadedModelName)"), "顶部应显示当前提供方 / 隐私提示");
        Assert.True(code.Contains("AiChatProviderLogic.BuildBottomHint(_state)"), "底部应显示当前提供方的隐私提示");
        Assert.True(code.Contains("tab.Foreground = Brushes.White"), "选中态应为蓝底白字");
        Assert.True(code.Contains("tab.FontWeight = FontWeights.Bold"), "选中态应加粗便于辨认");
        Assert.False(code.Contains("DoubleAnimation") || code.Contains("Storyboard") || xaml.Contains("Storyboard"), "不应新增多余动画");
        Assert.True(code.Contains("OpenApiSettings()") && code.Contains("new AiProviderWindow { Owner = this }.ShowDialog()"), "提示条/按钮应能打开 AI 服务设置");
        Assert.True(code.Contains("RefreshProviderState(clearApiError: true)"), "从设置窗口返回后应立刻刷新并清除旧错误");
    }

    [ClassPilotTest]
    public static void V116服务设置窗口_支持任意OpenAI兼容厂商并保留测试连接()
    {
        var xaml = File.ReadAllText(FindSourceFile("Views", "AiProviderWindow.xaml")!);
        var code = File.ReadAllText(FindSourceFile("Views", "AiProviderWindow.xaml.cs")!);

        Assert.True(xaml.Contains("Tag=\"local\"") && xaml.Contains("Tag=\"deepseek\"") && xaml.Contains("Tag=\"custom\""), "服务设置应提供本地 / DeepSeek 官方 / 自定义 OpenAI 兼容三种选项");
        Assert.True(xaml.Contains("x:Name=\"CustomProviderPanel\"") && xaml.Contains("x:Name=\"CustomNameBox\""), "应允许输入自定义服务商名称");
        Assert.True(xaml.Contains("x:Name=\"BaseUrlBox\"") && xaml.Contains("x:Name=\"ModelBox\"") && xaml.Contains("x:Name=\"ApiKeyBox\""), "应保留 Base URL / 模型名 / API Key 字段");
        Assert.True(xaml.Contains("x:Name=\"TestButton\"") && xaml.Contains("Content=\"测试连接\""), "保存/测试连接按钮应保留");
        Assert.True(xaml.Contains("OpenAI 兼容"), "界面文案应说明支持任意 OpenAI 兼容厂商，而不是只写 DeepSeek");
        Assert.False(xaml.Contains("也支持使用你自己的 DeepSeek 官方 API Key。"), "旧文案不应仍暗示只支持 DeepSeek 官方");

        Assert.True(code.Contains("AiChatProviderLogic.IsOpenAiCompatibleProvider(Provider)"), "是否启用 API 字段应基于任意非 local 的 OpenAI 兼容判断");
        Assert.False(code.Contains("var deep = Provider == \"deepseek\""), "不应只对 deepseek 启用 API 字段");
        Assert.False(code.Contains("if (Provider != \"deepseek\")"), "测试连接不应只允许 deepseek");
        Assert.True(code.Contains("await AiApiSecurity.TestConnectionAsync(baseUrl, model, key)"), "测试连接应保留并走 AiApiSecurity");
        Assert.True(code.Contains("AiApiSecurity.ValidateBaseUrl(baseUrl, out var urlError)"), "保存前应校验 Base URL");
        Assert.True(code.Contains("AiApiSecurity.ProtectApiKey(key)"), "保存时应只写入 DPAPI 密文");
        Assert.True(code.Contains("s.Ai.Provider = providerName;") && code.Contains("s.Ai.ApiBaseUrl = baseUrl;") && code.Contains("s.Ai.ApiModel = model;"), "保存应写入自定义 provider / Base URL / 模型名");
        Assert.True(code.Contains("AppServices.Current.Settings.Save()"), "保存后应立即落盘，聊天窗口立刻可用");
        Assert.True(code.Contains("s.Ai.Provider = \"local\"") && code.Contains("保留已填写的 API 配置"), "切回本地只改 Provider，不应清空已保存的 API 配置");
        Assert.True(code.Contains("AiApiSecurity.RedactSecret(AiApiSecurity.ShortMessage(ex), key)"), "测试连接异常显示前应脱敏");
        Assert.False(code.Contains("Log.Info(ApiKeyBox") || code.Contains("Log.Warn(ApiKeyBox") || code.Contains("Log.Info(key") || code.Contains("Log.Warn(key"), "不应记录 Key");
        Assert.True(code.Contains("selected = FindProviderItem(\"custom\")") && code.Contains("CustomNameBox.Text = (ai.Provider ?? \"\").Trim()"), "旧设置里的自定义 provider 名称应回显到自定义输入框");
    }

    // =========================================================================
    // 本地模型文件探测（加载本地模型入口）
    // =========================================================================

    [ClassPilotTest]
    public static void V116本地模型探测_配置路径或模型目录里的GGUF都可找到()
    {
        var dir = Path.Combine(@"D:\Program\workshop\.runtime\tmp\v116-chatai", "test-findmodel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var configured = Path.Combine(dir, "configured.gguf");
            File.WriteAllText(configured, "x");
            var option = new AiModelOption { Id = "test", Name = "Test", FileName = "catalog-model.gguf" };
            Assert.Equal(configured, AiChatProviderLogic.FindLocalModelPath(configured, dir, new[] { option }), "配置路径存在时应优先使用");
            Assert.Null(AiChatProviderLogic.FindLocalModelPath(Path.Combine(dir, "missing.gguf"), dir, Array.Empty<AiModelOption>()), "不存在时应返回 null");
            Assert.Null(AiChatProviderLogic.FindLocalModelPath("", dir, new[] { option }), "目录里没有模型文件时应返回 null");

            var catalogPath = Path.Combine(dir, option.FileName);
            File.WriteAllText(catalogPath, "x");
            Assert.Equal(catalogPath, AiChatProviderLogic.FindLocalModelPath(Path.Combine(dir, "missing.gguf"), dir, new[] { option }), "配置路径失效时应回退到模型目录里已存在的 GGUF");
            Assert.Null(AiChatProviderLogic.FindLocalModelPath(null, null, new[] { option }), "目录为空时不应抛异常");
            Assert.Null(AiChatProviderLogic.FindLocalModelPath(null, dir, null), "options 为空时不应抛异常");
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* ignore */ }
        }
    }

    // =========================================================================
    // 辅助
    // =========================================================================

    // =========================================================================
    // v1.16：API 聊天端到端（仅本机回环 127.0.0.1 的假服务器；不访问外网、不调用真实 API）
    // =========================================================================

    private const string OkChatBody = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"你好呀，这是 API 回复。\"}}]}";

    [ClassPilotTest]
    public static void V116API聊天_本地回环_多轮请求体与鉴权头正确且非deepseek厂商可聊天()
    {
        using var server = new LoopbackServer((_, _) => (200, OkChatBody, 0));
        var settings = new FakeSettings();
        settings.Current.Ai.Provider = "moonshot";
        settings.Current.Ai.ApiBaseUrl = server.BaseUrl;
        settings.Current.Ai.ApiModel = "kimi-k2-0711-preview";
        settings.Current.Ai.ApiKey = "sk-v116-loopback-key";
        settings.Current.Ai.ChatProviderPreference = "api";
        var fakeAi = new FakeAi();
        var service = new AiCommandService(settings, fakeAi);

        var history = new List<AiChatMessage>
        {
            new() { Role = AiChatRole.Assistant, Content = "嗨，我是ClassPilot！" },
            new() { Role = AiChatRole.User, Content = "今天有什么课？" },
            new() { Role = AiChatRole.Assistant, Content = "今天有数学和语文。" },
            new() { Role = AiChatRole.User, Content = "谢谢" }
        };
        var result = service.ChatAsync(history).GetAwaiter().GetResult();

        Assert.True(result.Success, "回环服务器返回 200 时应成功：" + result.Error);
        Assert.Equal("你好呀，这是 API 回复。", result.Content);
        Assert.Equal(AiApiFailureKind.None, result.FailureKind);
        Assert.Equal(0, fakeAi.RawCalls, "API 聊天不应调用本地模型");

        var reqs = server.Snapshot();
        Assert.Equal(1, reqs.Length, "成功请求应只发一次");
        var req = reqs[0];
        Assert.Equal("POST", req.Method);
        Assert.Equal("/v1/chat/completions", req.Path, "应复用 OpenAI 兼容 /chat/completions 端点");
        Assert.True(req.Headers.TryGetValue("Authorization", out var auth) && auth == "Bearer sk-v116-loopback-key", "应带 Bearer 明文 Key（由 DPAPI/存储解密得到）");
        Assert.True(req.Headers.TryGetValue("Content-Type", out var ct) && ct.StartsWith("application/json", StringComparison.OrdinalIgnoreCase), "Content-Type 应为 application/json");

        using var doc = JsonDocument.Parse(req.Body);
        var root = doc.RootElement;
        Assert.Equal("kimi-k2-0711-preview", root.GetProperty("model").GetString(), "应把用户配置的模型名发给厂商");
        Assert.False(root.TryGetProperty("response_format", out _), "聊天请求体不应带 response_format");
        Assert.Equal(false, root.GetProperty("stream").GetBoolean());
        var messages = root.GetProperty("messages");
        Assert.Equal(5, messages.GetArrayLength(), "system + 4 条历史");
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.True(messages[0].GetProperty("content").GetString()!.Contains("ClassPilot"), "system 应为内置 ClassPilot 人设");
        Assert.Equal("assistant", messages[1].GetProperty("role").GetString());
        Assert.Equal("user", messages[2].GetProperty("role").GetString());
        Assert.Equal("assistant", messages[3].GetProperty("role").GetString());
        Assert.Equal("user", messages[4].GetProperty("role").GetString());
        Assert.Equal("谢谢", messages[4].GetProperty("content").GetString(), "最后一条应为最新用户输入");
        Assert.False(req.Body.Contains("sk-v116-loopback-key"), "聊天请求体本身不应包含 Key（Key 只在 Authorization 头）");

        // AI 指令通路：非 deepseek 的 OpenAI 兼容 provider 也真正走 API（回环收到请求并返回内容）
        const string commandReply = "{\"action\":\"unknown\",\"reply\":\"好的\"}";
        using var cmdServer = new LoopbackServer((_, _) => (200, "{\"choices\":[{\"message\":{\"content\":" + JsonSerializer.Serialize(commandReply) + "}}]}", 0));
        foreach (var provider in new[] { "moonshot", "openai", "custom", "siliconflow" })
        {
            settings.Current.Ai.Provider = provider;
            settings.Current.Ai.ApiBaseUrl = cmdServer.BaseUrl;
            var before = cmdServer.RequestCount;
            var raw = service.CompleteAsync("sys", "user", 64, 0.1).GetAwaiter().GetResult();
            Assert.Equal(commandReply, raw, provider + " 的 AI 指令应走 API 并返回内容");
            Assert.Equal(before + 1, cmdServer.RequestCount, provider + " 应真正发出 API 请求");
        }
        var cmdReqs = cmdServer.Snapshot();
        using (var cmdDoc = JsonDocument.Parse(cmdReqs[0].Body))
            Assert.True(cmdDoc.RootElement.TryGetProperty("response_format", out _), "AI 指令（JSON 动作）仍应带 response_format");
        Assert.Equal(0, fakeAi.RawCalls, "非 local provider 不应调用本地模型");

        // provider=local 时走本地：不向 API 服务器发请求
        settings.Current.Ai.Provider = "local";
        var beforeLocal = cmdServer.RequestCount;
        var localRaw = service.CompleteAsync("sys", "user", 64, 0.1).GetAwaiter().GetResult();
        Assert.Equal("本地回复", localRaw, "local provider 应使用本地 AI 服务");
        Assert.Equal(1, fakeAi.RawCalls, "local provider 应调用本地模型一次");
        Assert.Equal(beforeLocal, cmdServer.RequestCount, "local provider 不应发出 API 请求");
    }

    [ClassPilotTest]
    public static void V116API聊天_错误状态映射为中文提示且失败原因已脱敏()
    {
        const string secretKey = "sk-v116-secret-key-should-not-leak";
        var history = new List<AiChatMessage> { new() { Role = AiChatRole.User, Content = "你好" } };

        AiApiChatResult Run(int status, string body, out int requests, FakeAi? fakeAi = null, int delayMs = 0, FakeSettings? settingsOverride = null)
        {
            using var server = new LoopbackServer((_, _) => (status, body, delayMs));
            var settings = settingsOverride ?? new FakeSettings();
            settings.Current.Ai.Provider = "openai";
            settings.Current.Ai.ApiBaseUrl = server.BaseUrl;
            settings.Current.Ai.ApiModel = "gpt-4o-mini";
            settings.Current.Ai.ApiKey = secretKey;
            var service = new AiCommandService(settings, fakeAi ?? new FakeAi());
            var result = service.ChatAsync(history).GetAwaiter().GetResult();
            requests = server.RequestCount;
            return result;
        }

        // 401：Key 无效 → 明确中文原因 + 引导去 AI 服务设置 + 服务端回显的 Key 必须脱敏 + 不重试
        var r401 = Run(401, "{\"error\":{\"message\":\"Incorrect API key provided: " + secretKey + "\"}}", out var n401);
        Assert.False(r401.Success);
        Assert.Equal(AiApiFailureKind.Unauthorized, r401.FailureKind);
        Assert.True(r401.NeedsApiSettings, "Key 无效应引导去 AI 服务设置");
        Assert.True(r401.Error.Contains("API Key 无效或已过期"), "应给出 Key 无效的中文原因：" + r401.Error);
        Assert.True(r401.Error.Contains("请打开「AI 服务设置」检查或重新填写 API Key"), "应引导用户去重新填写 Key：" + r401.Error);
        Assert.False(r401.Error.Contains(secretKey), "错误信息不得泄露 Key 原文：" + r401.Error);
        Assert.Equal(1, n401, "401 不应重试");

        // 400 / 422：请求格式或参数不被支持 → 中文原因 + 引导检查模型名/地址；聊天请求不做 response_format 回退重试
        foreach (var (status, kind) in new[] { (400, AiApiFailureKind.ApiError), (422, AiApiFailureKind.ApiError) })
        {
            var r = Run(status, "{\"error\":{\"message\":\"unsupported parameter\"}}", out var n);
            Assert.False(r.Success);
            Assert.Equal(kind, r.FailureKind);
            Assert.True(r.NeedsApiSettings);
            Assert.True(r.Error.Contains("HTTP " + status) && r.Error.Contains("AI 服务设置"), $"HTTP {status} 应给出中文原因并引导设置：{r.Error}");
            Assert.Equal(1, n, $"HTTP {status} 不应重试（聊天请求不带 response_format）");
        }

        // 404：接口地址或模型名不存在 → 引导检查 Base URL 与模型名
        var r404 = Run(404, "{\"error\":{\"message\":\"model not found\"}}", out var n404);
        Assert.Equal(AiApiFailureKind.InvalidConfig, r404.FailureKind);
        Assert.True(r404.NeedsApiSettings);
        Assert.True(r404.Error.Contains("接口地址或模型名不存在") && r404.Error.Contains("API Base URL"), "404 应说明地址/模型不存在：" + r404.Error);
        Assert.Equal(1, n404);

        // 403：无权限 → Unauthorized 类，不重试
        var r403 = Run(403, "{\"error\":{\"message\":\"forbidden\"}}", out var n403);
        Assert.Equal(AiApiFailureKind.Unauthorized, r403.FailureKind);
        Assert.True(r403.Error.Contains("没有权限访问该接口"));
        Assert.Equal(1, n403);

        // 429：重试一次后仍失败 → RateLimited；不引导去改设置（NeedsApiSettings=false），提示稍后再试
        var r429 = Run(429, "{\"error\":{\"message\":\"rate limit\"}}", out var n429);
        Assert.Equal(AiApiFailureKind.RateLimited, r429.FailureKind);
        Assert.False(r429.Success);
        Assert.False(r429.NeedsApiSettings, "限流不是配置问题，不应引导去改设置");
        Assert.True(r429.Error.Contains("请求过于频繁或额度不足") && r429.Error.Contains("稍后再试"), "429 应提示限流/额度并稍后再试：" + r429.Error);
        Assert.Equal(2, n429, "429 应重试一次（共 2 次请求）");

        // 5xx：重试一次后仍失败 → ServerError；提示服务暂时不可用
        var r503 = Run(503, "{\"error\":{\"message\":\"upstream unavailable\"}}", out var n503);
        Assert.Equal(AiApiFailureKind.ServerError, r503.FailureKind);
        Assert.False(r503.NeedsApiSettings);
        Assert.True(r503.Error.Contains("API 服务暂时不可用（HTTP 503）") && r503.Error.Contains("稍后再试"), "503 应提示服务暂时不可用：" + r503.Error);
        Assert.Equal(2, n503, "503 应重试一次（共 2 次请求）");

        // 500 然后 200：瞬时失败重试一次后成功
        {
            using var server = new LoopbackServer((_, idx) => idx == 1 ? (500, "{\"error\":{\"message\":\"boom\"}}", 0) : (200, OkChatBody, 0));
            var settings = new FakeSettings();
            settings.Current.Ai.Provider = "deepseek";
            settings.Current.Ai.ApiBaseUrl = server.BaseUrl;
            settings.Current.Ai.ApiKey = secretKey;
            var service = new AiCommandService(settings, new FakeAi());
            var retried = service.ChatAsync(history).GetAwaiter().GetResult();
            Assert.True(retried.Success, "500 后重试一次成功应返回成功：" + retried.Error);
            Assert.Equal("你好呀，这是 API 回复。", retried.Content);
            Assert.Equal(2, server.RequestCount, "500 后应恰好重试一次");
        }

        // 200 但内容为空 / 响应不是合法 JSON：不崩溃，给中文提示
        foreach (var badBody in new[] { "{\"choices\":[{\"message\":{\"content\":\"   \"}}]}", "not-json", "{\"choices\":[]}", "" })
        {
            var r = Run(200, badBody, out var n);
            Assert.False(r.Success);
            Assert.Equal(AiApiFailureKind.EmptyResponse, r.FailureKind);
            Assert.True(r.Error.Contains("空内容"), "空响应应提示空内容：" + r.Error);
            Assert.Equal(1, n, "空响应不应重试");
        }

        // 没有任何可用消息（只有空白）：不发起请求，提示没有可发送内容
        {
            using var server = new LoopbackServer((_, _) => (200, OkChatBody, 0));
            var settings = new FakeSettings();
            settings.Current.Ai.ApiBaseUrl = server.BaseUrl;
            settings.Current.Ai.ApiKey = secretKey;
            var service = new AiCommandService(settings, new FakeAi());
            var empty = service.ChatAsync(new List<AiChatMessage> { new() { Role = AiChatRole.User, Content = "   " } }).GetAwaiter().GetResult();
            Assert.False(empty.Success);
            Assert.Equal(AiApiFailureKind.Other, empty.FailureKind);
            Assert.True(empty.Error.Contains("没有可发送的聊天内容"));
            Assert.Equal(0, server.RequestCount, "没有有效消息时不应发出请求");
        }
    }

    [ClassPilotTest]
    public static void V116API聊天_缺Key或URL非法时不发请求并给中文引导()
    {
        var history = new List<AiChatMessage> { new() { Role = AiChatRole.User, Content = "你好" } };
        using var server = new LoopbackServer((_, _) => (200, OkChatBody, 0));
        var fakeAi = new FakeAi();

        // 缺 Key
        var noKey = new FakeSettings();
        noKey.Current.Ai.Provider = "deepseek";
        noKey.Current.Ai.ApiBaseUrl = server.BaseUrl;
        noKey.Current.Ai.ApiKey = "";
        var r1 = new AiCommandService(noKey, fakeAi).ChatAsync(history).GetAwaiter().GetResult();
        Assert.False(r1.Success);
        Assert.Equal(AiApiFailureKind.MissingKey, r1.FailureKind);
        Assert.True(r1.NeedsApiSettings);
        Assert.True(r1.Error.Contains("API Key") && r1.Error.Contains("AI 服务设置"), "缺 Key 应中文提示并引导去 AI 服务设置：" + r1.Error);

        // Key 密文无法解密
        var brokenKey = new FakeSettings();
        brokenKey.Current.Ai.Provider = "openai";
        brokenKey.Current.Ai.ApiBaseUrl = server.BaseUrl;
        brokenKey.Current.Ai.ApiKey = "dpapi:AAAA";
        var r2 = new AiCommandService(brokenKey, fakeAi).ChatAsync(history).GetAwaiter().GetResult();
        Assert.Equal(AiApiFailureKind.MissingKey, r2.FailureKind);
        Assert.True(r2.Error.Contains("API Key") && r2.Error.Contains("AI 服务设置"));
        Assert.False(r2.Error.Contains("dpapi:"), "错误提示不应包含存储的密文");

        // URL 非法（远程 http / 非 http 协议）
        foreach (var badUrl in new[] { "http://api.example.com/v1", "ftp://api.example.com/v1", "not a url" })
        {
            var bad = new FakeSettings();
            bad.Current.Ai.Provider = "custom";
            bad.Current.Ai.ApiBaseUrl = badUrl;
            bad.Current.Ai.ApiKey = "sk-v116-plain-key";
            var r = new AiCommandService(bad, fakeAi).ChatAsync(history).GetAwaiter().GetResult();
            Assert.False(r.Success);
            Assert.Equal(AiApiFailureKind.InvalidConfig, r.FailureKind);
            Assert.True(r.NeedsApiSettings);
            Assert.True(r.Error.Contains("AI 服务设置") && (r.Error.Contains("API Base URL") || r.Error.Contains("API 接口地址")), "URL 非法应中文提示并引导去 AI 服务设置：" + r.Error);
            Assert.False(r.Error.Contains("sk-v116-plain-key"), "错误提示不应泄露 Key");
        }

        Assert.Equal(0, server.RequestCount, "配置无效时不应发出任何网络请求");
        Assert.Equal(0, fakeAi.RawCalls, "API 模式配置无效时不应回退调用本地模型");
    }

    [ClassPilotTest]
    public static void V116API聊天_调用方取消会及时抛OperationCanceledException()
    {
        var history = new List<AiChatMessage> { new() { Role = AiChatRole.User, Content = "你好" } };

        // 请求已发出、服务器迟迟不响应时取消：应立即抛 OCE（聊天窗口据此显示“已停止生成”）
        using (var server = new LoopbackServer((_, _) => (200, OkChatBody, 3000)))
        {
            var settings = new FakeSettings();
            settings.Current.Ai.Provider = "openai";
            settings.Current.Ai.ApiBaseUrl = server.BaseUrl;
            settings.Current.Ai.ApiKey = "sk-v116-plain-key";
            var fakeAi = new FakeAi();
            var service = new AiCommandService(settings, fakeAi);
            using var cts = new CancellationTokenSource(250);
            var sw = Stopwatch.StartNew();
            var canceled = false;
            try { service.ChatAsync(history, cts.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { canceled = true; }
            sw.Stop();
            Assert.True(canceled, "调用方取消时 ChatAsync 必须抛出 OperationCanceledException");
            Assert.True(sw.ElapsedMilliseconds < 2500, "取消后应尽快返回，实际耗时 " + sw.ElapsedMilliseconds + "ms");
            Assert.Equal(0, fakeAi.RawCalls, "API 取消不应转去调用本地模型");
        }

        // 已取消的令牌：直接抛 OCE，不返回“失败”结果
        using (var server = new LoopbackServer((_, _) => (200, OkChatBody, 0)))
        {
            var settings = new FakeSettings();
            settings.Current.Ai.Provider = "openai";
            settings.Current.Ai.ApiBaseUrl = server.BaseUrl;
            settings.Current.Ai.ApiKey = "sk-v116-plain-key";
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var canceled = false;
            try { new AiCommandService(settings, new FakeAi()).ChatAsync(history, cts.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { canceled = true; }
            Assert.True(canceled, "已取消的令牌应直接抛 OperationCanceledException");
        }
    }

    // ---- 测试用假设置 / 假本地 AI / 本机回环 HTTP 假服务器 ----

    private sealed class FakeSettings : ISettingsService
    {
        public AppSettings Current { get; } = new();
        public event EventHandler? Changed;
        public void Update(Action<AppSettings> mutate) { mutate?.Invoke(Current); Current.Normalize(); Changed?.Invoke(this, EventArgs.Empty); }
        public void Save() { }
        public void ResetToDefaults() { }
    }

    private sealed class FakeAi : IAiService
    {
        public int RawCalls;
        public AiModelStatus Status => AiModelStatus.NotInstalled;
        public bool IsModelLoaded => false;
        public string? LoadedModelName => null;
        public string? LoadedModelPath => null;
        public string ModelDirectory => "";
        public IReadOnlyList<AiModelOption> ModelOptions => Array.Empty<AiModelOption>();
        public event EventHandler? StatusChanged { add { } remove { } }
        public event EventHandler<AiDownloadProgress>? DownloadProgress { add { } remove { } }
        public Task<bool> LoadModelAsync(string modelPath, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public void Unload() { }
        public void TryAutoLoad() { }
        public Task<bool> DownloadModelAsync(AiModelOption option, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<AiDownloadResult> DownloadModelWithResultAsync(AiModelOption option, CancellationToken cancellationToken = default) => Task.FromResult(new AiDownloadResult());
        public Task WaitForWeightsReleaseAsync() => Task.CompletedTask;
        public int CleanupStaleParts(TimeSpan maxAge) => 0;
        public Task<string?> GenerateChatReplyAsync(IReadOnlyList<AiChatMessage> history, Action<string>? onDelta, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<string?> GenerateRawAsync(string systemPrompt, string userPrompt, int maxTokens = 256, double? temperature = null, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref RawCalls);
            return Task.FromResult<string?>("本地回复");
        }
        public Task<string?> TryGenerateQuipAsync(string? contextHint = null, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<string?> TryGenerateGreetingAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }

    private sealed class CapturedRequest
    {
        public string Method { get; init; } = "";
        public string Path { get; init; } = "";
        public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public string Body { get; init; } = "";
    }

    /// <summary>只监听 127.0.0.1 随机端口的极简 HTTP/1.1 假服务器（不访问外网）。</summary>
    private sealed class LoopbackServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Func<CapturedRequest, int, (int Status, string Body, int DelayMs)> _handler;
        private readonly List<CapturedRequest> _requests = new();
        private readonly object _gate = new();
        private readonly Task _acceptLoop;

        public int Port { get; }
        public string BaseUrl => $"http://127.0.0.1:{Port}/v1";
        public int RequestCount { get { lock (_gate) return _requests.Count; } }

        public LoopbackServer(Func<CapturedRequest, int, (int Status, string Body, int DelayMs)> handler)
        {
            _handler = handler;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        public CapturedRequest[] Snapshot() { lock (_gate) return _requests.ToArray(); }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { break; }
                _ = Task.Run(() => HandleClientAsync(client));
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var buffer = new byte[8192];
                    using var ms = new MemoryStream();
                    var headerEnd = -1;
                    while (headerEnd < 0)
                    {
                        var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), _cts.Token).ConfigureAwait(false);
                        if (read <= 0) return;
                        ms.Write(buffer, 0, read);
                        headerEnd = FindHeaderEnd(ms.GetBuffer(), (int)ms.Length);
                    }
                    var rawHead = Encoding.ASCII.GetString(ms.GetBuffer(), 0, headerEnd);
                    var lines = rawHead.Split("\r\n");
                    var requestLine = lines[0].Split(' ');
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (var i = 1; i < lines.Length; i++)
                    {
                        var idx = lines[i].IndexOf(':');
                        if (idx > 0) headers[lines[i][..idx].Trim()] = lines[i][(idx + 1)..].Trim();
                    }
                    var contentLength = headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out var n) ? n : 0;
                    var bodyBytes = new byte[Math.Max(0, contentLength)];
                    var already = (int)ms.Length - (headerEnd + 4);
                    var copied = Math.Min(Math.Max(0, already), bodyBytes.Length);
                    if (copied > 0) Array.Copy(ms.GetBuffer(), headerEnd + 4, bodyBytes, 0, copied);
                    var got = copied;
                    while (got < bodyBytes.Length)
                    {
                        var read = await stream.ReadAsync(bodyBytes.AsMemory(got, bodyBytes.Length - got), _cts.Token).ConfigureAwait(false);
                        if (read <= 0) break;
                        got += read;
                    }
                    var req = new CapturedRequest
                    {
                        Method = requestLine.Length > 0 ? requestLine[0] : "",
                        Path = requestLine.Length > 1 ? requestLine[1] : "",
                        Headers = headers,
                        Body = Encoding.UTF8.GetString(bodyBytes, 0, got)
                    };
                    int index;
                    lock (_gate) { _requests.Add(req); index = _requests.Count; }
                    var (status, respBody, delayMs) = _handler(req, index);
                    if (delayMs > 0) await Task.Delay(delayMs, _cts.Token).ConfigureAwait(false);
                    var respBytes = Encoding.UTF8.GetBytes(respBody ?? "");
                    var reason = status switch
                    {
                        200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not Found",
                        422 => "Unprocessable Entity", 429 => "Too Many Requests", 500 => "Internal Server Error",
                        503 => "Service Unavailable", _ => "Status"
                    };
                    var head = $"HTTP/1.1 {status} {reason}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {respBytes.Length}\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(head), _cts.Token).ConfigureAwait(false);
                    await stream.WriteAsync(respBytes, _cts.Token).ConfigureAwait(false);
                    await stream.FlushAsync(_cts.Token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // 测试假服务器：客户端取消/断开时忽略
                }
            }
        }

        private static int FindHeaderEnd(byte[] buf, int length)
        {
            for (var i = 0; i + 3 < length; i++)
                if (buf[i] == 13 && buf[i + 1] == 10 && buf[i + 2] == 13 && buf[i + 3] == 10) return i;
            return -1;
        }

        public void Dispose()
        {
            try { _cts.Cancel(); } catch { /* ignore */ }
            try { _listener.Stop(); } catch { /* ignore */ }
            try { _acceptLoop.Wait(500); } catch { /* ignore */ }
            _cts.Dispose();
        }
    }

    /// <summary>从测试输出目录向上定位仓库源码文件（只读，用于静态核对）。</summary>
    private static string? FindSourceFile(params string[] relativeParts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(new[] { dir.FullName, "src", "ClassPilot" }.Concat(relativeParts).ToArray());
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
}
