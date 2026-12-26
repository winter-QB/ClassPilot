using System.Windows;
using System.Windows.Controls;
using ClassPilot.Core.Ai;
using ClassPilot.Core.Boot;

namespace ClassPilot.Views;

/// <summary>
/// v1.16：AI 服务设置。默认本地 Qwen；也支持 DeepSeek 官方与任意 OpenAI 兼容厂商（自定义名称 / Base URL / 模型名 / API Key）。
/// 保存后写入 AppSettings.Ai 并立即落盘，聊天窗口通过 Settings.Changed 立刻生效。
/// </summary>
public partial class AiProviderWindow : Window
{
    private const string DeepSeekBaseUrl = AiChatProviderLogic.DefaultDeepSeekBaseUrl;
    private const string DeepSeekModel = AiChatProviderLogic.DefaultDeepSeekModel;
    private bool _testing;
    private bool _loading = true;

    public AiProviderWindow()
    {
        InitializeComponent();
        var ai = AppServices.Current.Settings.Current.Ai;
        var provider = (ai.Provider ?? "").Trim().ToLowerInvariant();
        ComboBoxItem? selected;
        if (provider.Length == 0 || provider == "local")
        {
            selected = FindProviderItem("local");
        }
        else if (provider == "deepseek")
        {
            selected = FindProviderItem("deepseek");
        }
        else
        {
            // 旧设置里的 openai / custom / 任意自定义厂商名都回显为「其他 OpenAI 兼容厂商」，并带上原名称
            selected = FindProviderItem("custom");
            CustomNameBox.Text = (ai.Provider ?? "").Trim();
        }
        ProviderCombo.SelectedItem = selected ?? FindProviderItem("local");
        BaseUrlBox.Text = ai.ApiBaseUrl;
        ModelBox.Text = ai.ApiModel;
        // v1.15：settings.json 里存的是 DPAPI 密文（dpapi:<base64>），这里解密后显示在 PasswordBox；旧版明文原样兼容。
        ApiKeyBox.Password = AiApiSecurity.UnprotectApiKey(ai.ApiKey);
        _loading = false;
        OnProviderChanged(null, null!);
        RefreshPlaceholders();
    }

    private ComboBoxItem? FindProviderItem(string tag)
        => ProviderCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => string.Equals(i.Tag as string, tag, StringComparison.OrdinalIgnoreCase));

    private string Provider => (ProviderCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "local";

    private bool IsApiProvider => AiChatProviderLogic.IsOpenAiCompatibleProvider(Provider);

    private void OnProviderChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (BaseUrlBox is null || CustomProviderPanel is null) return;
        var api = IsApiProvider;
        var custom = Provider == "custom";
        CustomProviderPanel.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        BaseUrlBox.IsEnabled = api;
        ModelBox.IsEnabled = api;
        ApiKeyBox.IsEnabled = api;
        TestButton.IsEnabled = api && !_testing;
        HintText.Text = api
            ? "费用由 API 提供方按你的 Key 计费；本项目不垫付、不内置任何 Key。任何 OpenAI 兼容接口（/chat/completions）都可以接入，保存后聊天窗口和 AI 指令都会使用这里的配置。"
            : "本地 Qwen 请在“AI 模型管理”里下载/加载；推荐 1.5B，3B 可作为更高质量的可选项。切换到本地不会删除已保存的 API 配置。";
        if (!api)
        {
            TestResultText.Text = "";
        }
        else if (!_loading)
        {
            // 从本地切到 API 时：
            // - 选自定义但字段仍是 DeepSeek 默认值 → 清空让用户填写自己的厂商信息；
            // - 选回 DeepSeek → 空字段补默认值。
            if (custom && BaseUrlBox.Text.Trim() == DeepSeekBaseUrl && ModelBox.Text.Trim() == DeepSeekModel
                && CustomNameBox.Text.Trim().Length == 0)
            {
                BaseUrlBox.Text = "";
                ModelBox.Text = "";
            }
            else if (Provider == "deepseek")
            {
                if (string.IsNullOrWhiteSpace(BaseUrlBox.Text)) BaseUrlBox.Text = DeepSeekBaseUrl;
                if (string.IsNullOrWhiteSpace(ModelBox.Text)) ModelBox.Text = DeepSeekModel;
            }
        }
        RefreshPlaceholders();
    }

    private void OnFieldTextChanged(object sender, TextChangedEventArgs e) => RefreshPlaceholders();

    private void RefreshPlaceholders()
    {
        if (BaseUrlPlaceholder is null || ModelPlaceholder is null || CustomNamePlaceholder is null) return;
        BaseUrlPlaceholder.Visibility = string.IsNullOrEmpty(BaseUrlBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        ModelPlaceholder.Visibility = string.IsNullOrEmpty(ModelBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        CustomNamePlaceholder.Visibility = string.IsNullOrEmpty(CustomNameBox.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowValidationError(string message)
    {
        TestResultText.Text = message;
        MessageBox.Show(this, message, "AI 服务设置", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var provider = Provider;
        // 本地 Qwen：只改 Provider，保留已填写的 API 配置（Key 仍是 DPAPI 密文，不删除）
        if (!IsApiProvider)
        {
            AppServices.Current.Settings.Update(s => s.Ai.Provider = "local");
            AppServices.Current.Settings.Save();
            Close();
            return;
        }

        var key = ApiKeyBox.Password.Trim();
        if (key.Length == 0)
        {
            MessageBox.Show(this, "使用 API 需要填写你自己的 API Key；不想用 API 可以切回本地 Qwen。",
                "AI 服务设置", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var isDeepSeek = provider == "deepseek";
        var baseUrl = BaseUrlBox.Text.Trim();
        if (baseUrl.Length == 0)
        {
            if (isDeepSeek) baseUrl = DeepSeekBaseUrl;
            else { ShowValidationError("请填写 API Base URL（例如 https://api.openai.com/v1）。"); return; }
        }
        // v1.15：保存前校验 Base URL（仅 https；http 只允许本机回环地址）
        if (!AiApiSecurity.ValidateBaseUrl(baseUrl, out var urlError))
        {
            ShowValidationError(urlError);
            return;
        }

        var model = ModelBox.Text.Trim();
        if (model.Length == 0)
        {
            if (isDeepSeek) model = DeepSeekModel;
            else { ShowValidationError("请填写模型名（例如 gpt-4o-mini、qwen-plus），具体以提供方文档为准。"); return; }
        }

        var providerName = isDeepSeek ? "deepseek" : CustomNameBox.Text.Trim();
        if (providerName.Length == 0) providerName = "custom";
        if (AiChatProviderLogic.IsLocalProvider(providerName))
        {
            ShowValidationError("服务商名称不能填写 local（保留给本地模型），可以写 custom 或你的厂商名称。");
            return;
        }
        if (providerName.Length > 40) providerName = providerName[..40];

        AppServices.Current.Settings.Update(s =>
        {
            s.Ai.Provider = providerName;
            s.Ai.ApiBaseUrl = baseUrl;
            s.Ai.ApiModel = model;
            // v1.15：只保存 DPAPI 密文（dpapi:<base64>），不再把明文 Key 写进 settings.json
            s.Ai.ApiKey = AiApiSecurity.ProtectApiKey(key);
        });
        AppServices.Current.Settings.Save();
        Close();
    }

    /// <summary>v1.15：测试连接（GET /models 最小请求）；失败给出中文原因，不记录/显示完整 Key。v1.16：对任意 OpenAI 兼容厂商可用。</summary>
    private async void OnTestClick(object sender, RoutedEventArgs e)
    {
        if (_testing) return;
        if (!IsApiProvider)
        {
            TestResultText.Text = "当前选择的是本地 Qwen，不经过 API，无需测试连接。";
            return;
        }
        var isDeepSeek = Provider == "deepseek";
        var baseUrl = BaseUrlBox.Text.Trim();
        if (baseUrl.Length == 0) baseUrl = isDeepSeek ? DeepSeekBaseUrl : "";
        if (!AiApiSecurity.ValidateBaseUrl(baseUrl, out var urlError))
        {
            TestResultText.Text = urlError;
            return;
        }
        var key = ApiKeyBox.Password.Trim();
        if (key.Length == 0)
        {
            TestResultText.Text = "请先填写 API Key，再测试连接。";
            return;
        }
        var model = ModelBox.Text.Trim();
        if (model.Length == 0) model = isDeepSeek ? DeepSeekModel : "";
        if (model.Length == 0)
        {
            TestResultText.Text = "请先填写模型名，再测试连接。";
            return;
        }
        _testing = true;
        TestButton.IsEnabled = false;
        TestResultText.Text = "正在测试连接（GET /models）…";
        try
        {
            var result = await AiApiSecurity.TestConnectionAsync(baseUrl, model, key);
            TestResultText.Text = (result.Success ? "✔ " : "✘ ") + result.Message;
        }
        catch (Exception ex)
        {
            // 异常信息先脱敏，避免任何情况下把 Key 显示出来
            TestResultText.Text = "✘ 测试失败：" + AiApiSecurity.RedactSecret(AiApiSecurity.ShortMessage(ex), key);
        }
        finally
        {
            _testing = false;
            TestButton.IsEnabled = IsApiProvider;
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
}
