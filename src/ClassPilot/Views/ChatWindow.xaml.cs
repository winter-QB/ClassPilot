using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Ai;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;

namespace ClassPilot.Views;

/// <summary>
/// 与ClassPilot聊天的窗口（v1.2.0；v1.16 支持本地模型 / 用户自己的 OpenAI 兼容 API Key 两种来源）。
/// Win11 风格、气泡列表、流式逐字显示；聊天历史只保存在内存，不落盘，也不写入日志。
/// 模型未安装时显示下载引导，不阻塞宠物窗。
/// v1.16：
/// - 顶部「聊天使用」分段切换：本地模型 / API Key；两者都可用时默认本地，只有用户显式切到 API 才走 API；
/// - 未下载本地模型且未配置 API Key 时，空状态直接给出「下载模型」「添加 API Key」两个入口；
/// - API 模式复用 AiCommandService.ChatAsync（OpenAI 兼容 /chat/completions，system + history，非流式，可取消）。
/// </summary>
public partial class ChatWindow : Window
{
    private readonly IAiService _ai;
    private readonly AiCommandService _commands;
    private readonly ObservableCollection<ChatMessageVm> _messages = new();
    private readonly List<AiChatMessage> _history = new();
    private CancellationTokenSource? _generationCts;
    private bool _isGenerating;
    private bool _closed;
    private bool _loaded;
    private bool _greeted;
    /// <summary>v1.16：当前提供方状态（本地/API/都不可用 + 回退提示）。</summary>
    private AiChatProviderState _state = AiChatProviderLogic.Decide(
        localAvailable: false, localLoading: false, localFailed: false, localPresent: false, apiAvailable: false,
        preference: AiChatProviderLogic.PreferenceLocal);
    /// <summary>v1.16：最近一次 API 聊天因 Key/配置失败的中文提示；成功、切换或设置变更后清除。</summary>
    private string _apiErrorNotice = "";

    private static readonly string[] FallbackGreetings =
    {
        "嗨，我是ClassPilot！今天哪节课最想吐槽？",
        "我在这儿。课间想问点什么，随时说。",
        "刚擦干净屏幕，脑袋也清空了——有事尽管问，没事聊两句也行。",
        "上课别犯困，困了就眯十秒，我帮你看着老师。"
    };

    public ChatWindow()
    {
        InitializeComponent();
        _ai = AppServices.Current.Ai;
        _commands = new AiCommandService();
        MessageList.ItemsSource = _messages;
        _ai.StatusChanged += OnAiStatusChanged;
        AppServices.Current.Settings.Changed += OnSettingsChanged;
        Loaded += OnWindowLoaded;
        Closed += OnWindowClosed;
        RefreshProviderState();
        UpdateBusyUi();
    }

    // =========================================================================
    // 生命周期
    // =========================================================================

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        InputBox.Focus();
        EnsureGreeting();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _closed = true;
        try { _ai.StatusChanged -= OnAiStatusChanged; } catch { /* ignore */ }
        try { AppServices.Current.Settings.Changed -= OnSettingsChanged; } catch { /* ignore */ }
        try { _generationCts?.Cancel(); } catch { /* ignore */ }
        try { _generationCts?.Dispose(); } catch { /* ignore */ }
    }

    private void OnAiStatusChanged(object? sender, EventArgs e) => AppServices.RunOnUi(() =>
    {
        if (_closed) return;
        RefreshProviderState();
        EnsureGreeting();
    });

    private void OnSettingsChanged(object? sender, EventArgs e) => AppServices.RunOnUi(() =>
    {
        if (_closed) return;
        // 设置变了（例如在 AI 服务设置里新增/更换 Key、换模型）：清除旧的 API 错误提示并重新决策
        _apiErrorNotice = "";
        RefreshProviderState();
    });

    // =========================================================================
    // v1.16：提供方状态刷新与界面渲染
    // =========================================================================

    /// <summary>重新读取设置与本地模型状态，计算当前实际使用的来源并刷新切换控件、提示、状态栏。</summary>
    private void RefreshProviderState(bool clearApiError = false)
    {
        try
        {
            if (clearApiError) _apiErrorNotice = "";
            var ai = AppServices.Current.Settings.Current.Ai;
            var localAvailable = _ai.IsModelLoaded;
            var localLoading = _ai.Status == AiModelStatus.Loading;
            var localFailed = _ai.Status == AiModelStatus.Failed;
            var localPresent = AiChatProviderLogic.FindLocalModelPath(ai.ModelPath, _ai.ModelDirectory, _ai.ModelOptions) is not null;
            _state = AiChatProviderLogic.Decide(ai, localAvailable, localLoading, localFailed, localPresent);
            ApplyProviderUi();
            UpdateBusyUi();
            if (_loaded && !_closed) EnsureGreeting();
        }
        catch (Exception ex)
        {
            Log.Warn("刷新聊天窗口模型状态失败：" + ex.Message);
        }
    }

    private void ApplyProviderUi()
    {
        // ---- 分段切换（选中 = 品牌蓝底白字；未选 = 浅灰底深色字） ----
        LocalTabButton.Content = AiChatProviderLogic.BuildLocalTabLabel(_state);
        ApiTabButton.Content = AiChatProviderLogic.BuildApiTabLabel(_state);
        StyleProviderTab(LocalTabButton, _state.LocalTabActive, _state.LocalAvailable);
        StyleProviderTab(ApiTabButton, _state.ApiTabActive, _state.ApiAvailable);
        ProviderSummaryText.Text = AiChatProviderLogic.BuildSummaryText(_state, _ai.LoadedModelName);
        LoadLocalButton.Visibility = _state.CanLoadLocal ? Visibility.Visible : Visibility.Collapsed;

        // ---- 顶部状态栏：当前提供方（本地模型名 / API 模型名） ----
        var statusText = AiChatProviderLogic.BuildStatusText(_state, _ai.LoadedModelName);
        var color = _state.Active switch
        {
            AiChatSource.Api => Color.FromRgb(0x22, 0xC5, 0x5E),
            AiChatSource.Local => Color.FromRgb(0x22, 0xC5, 0x5E),
            _ => _state.LocalLoading ? Color.FromRgb(0xFF, 0x9F, 0x1C) : Color.FromRgb(0x9A, 0xA3, 0xAF)
        };
        StatusText.Text = statusText;
        StatusDot.Fill = new SolidColorBrush(color);
        ModelInfoText.Text = AiChatProviderLogic.BuildInfoText(_state, _ai.LoadedModelName);
        BottomHint.Text = AiChatProviderLogic.BuildBottomHint(_state);

        // 本地模型的加载中/失败提示统一在下方提示条里呈现（不再单独用旧 Banner，避免两处重复）
        BannerPanel.Visibility = Visibility.Collapsed;

        // ---- 提示条：回退提示 / 配置缺失 / API 运行期错误（Key 无效等） ----
        var notice = _state.Notice;
        var action = _state.NoticeAction;
        if (_state.Active == AiChatSource.Api && _apiErrorNotice.Length > 0)
        {
            notice = _apiErrorNotice;
            action = AiChatNoticeAction.OpenApiSettings;
        }
        if (string.IsNullOrWhiteSpace(notice))
        {
            ProviderNoticePanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            ProviderNoticePanel.Visibility = Visibility.Visible;
            ProviderNoticeText.Text = notice;
            if (_state.NeedsSetup)
            {
                // 两者都不可用：提示条上也直接给两个入口（用户发过消息后空状态面板会隐藏，这里仍可进入）
                NoticePrimaryButton.Content = "下载模型";
                NoticePrimaryButton.Tag = "models";
                NoticePrimaryButton.Visibility = Visibility.Visible;
                NoticeSecondaryButton.Content = "添加 API Key";
                NoticeSecondaryButton.Tag = "api";
                NoticeSecondaryButton.Visibility = Visibility.Visible;
            }
            else if (action == AiChatNoticeAction.None)
            {
                NoticePrimaryButton.Visibility = Visibility.Collapsed;
                NoticeSecondaryButton.Visibility = Visibility.Collapsed;
            }
            else
            {
                NoticePrimaryButton.Content = action switch
                {
                    AiChatNoticeAction.OpenApiSettings => "去添加 API Key",
                    AiChatNoticeAction.OpenModelManager => "打开模型管理",
                    AiChatNoticeAction.LoadLocalModel => "加载本地模型",
                    _ => "打开"
                };
                NoticePrimaryButton.Tag = action switch
                {
                    AiChatNoticeAction.OpenApiSettings => "api",
                    AiChatNoticeAction.OpenModelManager => "models",
                    AiChatNoticeAction.LoadLocalModel => "load",
                    _ => "none"
                };
                NoticePrimaryButton.Visibility = Visibility.Visible;
                NoticeSecondaryButton.Visibility = Visibility.Collapsed;
            }
        }

        // ---- 空状态内容 ----
        if (_state.NeedsSetup)
        {
            if (_state.LocalLoading)
            {
                EmptyTitleText.Text = "本地模型正在加载中…";
                EmptySubText.Text = "模型读进内存需要几秒，加载好就能聊天了。";
                EmptyHintText.Visibility = Visibility.Collapsed;
                EmptyActionsPanel.Visibility = Visibility.Collapsed;
                EmptyActionHint.Visibility = Visibility.Collapsed;
            }
            else
            {
                EmptyTitleText.Text = "先准备一个 AI 来源吧";
                EmptySubText.Text = "下载一个本地模型（全部在本地运行、免费），或者添加你自己的 API Key 使用在线模型。";
                EmptyHintText.Visibility = Visibility.Collapsed;
                EmptyActionsPanel.Visibility = Visibility.Visible;
                EmptyActionHint.Visibility = Visibility.Visible;
            }
        }
        else
        {
            EmptyTitleText.Text = "和 ClassPilot聊聊吧";
            EmptySubText.Text = "问问课堂、作业、作息，或者只是课间随便说两句。";
            EmptyHintText.Text = "Enter 发送，Shift+Enter 换行";
            EmptyHintText.Visibility = Visibility.Visible;
            EmptyActionsPanel.Visibility = Visibility.Collapsed;
            EmptyActionHint.Visibility = Visibility.Collapsed;
        }
    }

    private void StyleProviderTab(Button tab, bool active, bool available)
    {
        if (active)
        {
            // 蓝底白字（用户界面偏好）
            tab.Background = (Brush)FindResource("Brush.Brand");
            tab.Foreground = Brushes.White;
            tab.FontWeight = FontWeights.Bold;
        }
        else
        {
            tab.Background = new SolidColorBrush(Color.FromRgb(0xEE, 0xF2, 0xF8));
            tab.Foreground = new SolidColorBrush(Color.FromRgb(0x3A, 0x46, 0x58));
            tab.FontWeight = FontWeights.Normal;
        }
        tab.Opacity = active || available ? 1.0 : 0.8;
    }

    private void UpdateBusyUi()
    {
        SendButton.IsEnabled = !_isGenerating;
        SendButton.Content = _isGenerating ? "生成中…" : "发送";
        StopButton.Visibility = _isGenerating ? Visibility.Visible : Visibility.Collapsed;
        QuickPanel.IsEnabled = !_isGenerating;
        // 生成期间不允许切换来源，避免请求与界面显示不一致
        LocalTabButton.IsEnabled = !_isGenerating;
        ApiTabButton.IsEnabled = !_isGenerating;
        // 未就绪/未配置时也允许点击发送：SendAsync 会给出明确的中文引导而不是静默无反应
    }

    private void UpdateEmptyState()
    {
        EmptyPanel.Visibility = _messages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ScrollToEnd()
    {
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try { MessageScroll.ScrollToEnd(); } catch { /* ignore */ }
            }));
        }
        catch (Exception)
        {
            // 忽略：窗口可能已关闭
        }
    }

    // =========================================================================
    // 交互
    // =========================================================================

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            SendAsync();
        }
    }

    private void OnInputTextChanged(object sender, TextChangedEventArgs e)
    {
        InputPlaceholder.Visibility = string.IsNullOrEmpty(InputBox.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSendClick(object sender, RoutedEventArgs e) => SendAsync();

    private void OnStopClick(object sender, RoutedEventArgs e)
    {
        try { _generationCts?.Cancel(); } catch { /* ignore */ }
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        try { _generationCts?.Cancel(); } catch { /* ignore */ }
        _messages.Clear();
        _history.Clear();
        _greeted = false;
        _apiErrorNotice = "";
        SpeedText.Text = "";
        RefreshProviderState();
        UpdateEmptyState();
        EnsureGreeting();
    }

    // ---- v1.16：提供方切换与入口 ----

    private void OnLocalModeClick(object sender, RoutedEventArgs e) => SetProviderPreference(AiChatProviderLogic.PreferenceLocal);

    private void OnApiModeClick(object sender, RoutedEventArgs e) => SetProviderPreference(AiChatProviderLogic.PreferenceApi);

    /// <summary>显式切换聊天来源并持久化偏好（local / api）；实际用哪种由状态决策决定（不可用时提示并回退）。</summary>
    private void SetProviderPreference(string preference)
    {
        if (_isGenerating) return;
        var ai = AppServices.Current.Settings.Current.Ai;
        var normalized = AiChatProviderLogic.NormalizePreference(preference);
        if (!string.Equals(AiChatProviderLogic.NormalizePreference(ai.ChatProviderPreference), normalized, StringComparison.Ordinal))
        {
            AppServices.Current.Settings.Update(s => s.Ai.ChatProviderPreference = normalized);
            AppServices.Current.Settings.Save();
        }
        _apiErrorNotice = "";
        RefreshProviderState();
    }

    private void OnManageModelsClick(object sender, RoutedEventArgs e) => OpenModelManager();

    private void OnDownloadModelClick(object sender, RoutedEventArgs e) => OpenModelManager();

    private void OnBannerButtonClick(object sender, RoutedEventArgs e) => OpenModelManager();

    private void OpenModelManager()
    {
        try { AppServices.Current.ShowAiModelManager(); }
        catch (Exception ex) { Log.Error("打开模型管理窗口失败", ex); }
    }

    private void OnApiSettingsClick(object sender, RoutedEventArgs e) => OpenApiSettings();

    private void OpenApiSettings()
    {
        try { new AiProviderWindow { Owner = this }.ShowDialog(); }
        catch (Exception ex) { Log.Error("打开 AI 服务设置窗口失败", ex); }
        if (_closed) return;
        // 保存后设置已落盘并触发 Changed；这里再刷新一次，确保新增的 Key/模型立刻生效
        RefreshProviderState(clearApiError: true);
    }

    private void OnNoticePrimaryClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        switch (button.Tag as string)
        {
            case "api": OpenApiSettings(); break;
            case "models": OpenModelManager(); break;
            case "load": LoadLocalModelAsync(); break;
        }
    }

    private void OnNoticeSecondaryClick(object sender, RoutedEventArgs e) => OpenApiSettings();

    private void OnLoadLocalClick(object sender, RoutedEventArgs e) => LoadLocalModelAsync();

    /// <summary>「加载本地模型」快捷入口：用设置里的模型路径（或模型目录里已存在的 GGUF）调用现有 LoadModelAsync。</summary>
    private async void LoadLocalModelAsync()
    {
        try
        {
            var ai = AppServices.Current.Settings.Current.Ai;
            var path = AiChatProviderLogic.FindLocalModelPath(ai.ModelPath, _ai.ModelDirectory, _ai.ModelOptions);
            if (string.IsNullOrWhiteSpace(path)) return;
            LoadLocalButton.IsEnabled = false;
            LoadLocalButton.Content = "加载中…";
            await Task.Run(() => _ai.LoadModelAsync(path));
        }
        catch (Exception ex)
        {
            Log.Error("聊天窗口加载本地模型失败", ex);
        }
        finally
        {
            LoadLocalButton.Content = "加载本地模型";
            LoadLocalButton.IsEnabled = true;
            if (!_closed) RefreshProviderState();
        }
    }

    private void OnQuickPromptClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string prompt) return;
        InputBox.Text = prompt;
        InputBox.CaretIndex = prompt.Length;
        InputBox.Focus();
        SendAsync();
    }

    // =========================================================================
    // 发送 / 生成
    // =========================================================================

    private async void SendAsync()
    {
        if (_isGenerating) return;
        var text = (InputBox.Text ?? "").Trim();
        if (text.Length == 0) return;

        InputBox.Clear();
        InputPlaceholder.Visibility = Visibility.Visible;
        AddMessage(isUser: true, text);

        // v1.16：API Key 模式不依赖本地模型，走 OpenAI 兼容多轮聊天通路；未配置时给出中文提示并引导去设置
        if (_state.Active == AiChatSource.Api)
        {
            await SendViaApiAsync(text);
            return;
        }

        // v1.15：未加载模型时的本地提示不进入 _history；用户这句话也不写入历史，避免污染之后的对话。
        if (!_ai.IsModelLoaded)
        {
            AddMessage(false, AiChatProviderLogic.BuildNoSourceReply(_state));
            return;
        }

        // 确认开始生成后才把当前用户消息写入历史
        _history.Add(new AiChatMessage { Role = AiChatRole.User, Content = text });

        _isGenerating = true;
        _generationCts = new CancellationTokenSource();
        UpdateBusyUi();

        var vm = AddMessage(false, "");
        vm.IsStreaming = true;
        var sb = new StringBuilder();
        var tokenCount = 0;
        var sw = Stopwatch.StartNew();
        var lastDispatch = 0L;

        try
        {
            var historySnapshot = _history.ToList();
            var reply = await _ai.GenerateChatReplyAsync(historySnapshot, delta =>
            {
                if (string.IsNullOrEmpty(delta)) return;
                sb.Append(delta);
                Interlocked.Increment(ref tokenCount);
                var now = sw.ElapsedMilliseconds;
                if (now - lastDispatch < 60) return;
                lastDispatch = now;
                var snapshot = AiTextSanitizer.CleanReply(sb.ToString());
                AppServices.RunOnUi(() =>
                {
                    vm.Text = snapshot;
                    ScrollToEnd();
                });
            }, _generationCts.Token);

            sw.Stop();
            if (reply is null && tokenCount == 0)
            {
                // 生成前模型被卸载（或服务拒绝生成）：按本地提示处理，并撤回刚写入历史的用户消息，不污染后续历史。
                if (_history.Count > 0 && _history[^1].Role == AiChatRole.User) _history.RemoveAt(_history.Count - 1);
                vm.IsStreaming = false;
                vm.Text = "ClassPilot现在没有可用的 AI 模型。点右上角「模型管理」加载一个本地模型后再试。";
                SpeedText.Text = "";
                return;
            }

            var final = string.IsNullOrWhiteSpace(reply)
                ? AiTextSanitizer.CleanAssistantText(sb.ToString())
                : reply!;
            if (string.IsNullOrWhiteSpace(final))
                final = "（这次没想出来…换个说法再试试？）";

            vm.IsStreaming = false;
            vm.Text = final;
            _history.Add(new AiChatMessage { Role = AiChatRole.Assistant, Content = final });

            if (tokenCount > 0 && sw.Elapsed.TotalSeconds > 0.15)
            {
                var tps = tokenCount / sw.Elapsed.TotalSeconds;
                SpeedText.Text = $"上次速度 {tps:0.0} tokens/s · {tokenCount} tokens";
            }
        }
        catch (OperationCanceledException)
        {
            // v1.15：服务层取消时不再吞掉 OperationCanceledException，取消会走到这里显示“已停止生成”。
            sw.Stop();
            vm.IsStreaming = false;
            var partial = AiTextSanitizer.CleanAssistantText(sb.ToString());
            vm.Text = string.IsNullOrWhiteSpace(partial) ? "（已停止生成）" : partial + "\n（已停止生成）";
            SpeedText.Text = "已停止生成";
            // 历史策略：保留用户消息，并补一条助手消息（有部分输出用部分输出，否则用占位），保持 user/assistant 角色交替。
            if (_history.Count == 0 || _history[^1].Role != AiChatRole.Assistant)
                _history.Add(new AiChatMessage
                {
                    Role = AiChatRole.Assistant,
                    Content = string.IsNullOrWhiteSpace(partial) ? "（已停止生成）" : partial
                });
        }
        catch (Exception ex)
        {
            Log.Error("聊天窗口生成回复失败", ex);
            vm.IsStreaming = false;
            vm.Text = "刚才走神了，没生成成功。再试一次？";
            SpeedText.Text = "";
            // 历史策略：异常时也补一条中性助手占位（界面仍显示友好提示），避免连续两条 user 消息破坏角色交替。
            if (_history.Count > 0 && _history[^1].Role != AiChatRole.Assistant)
                _history.Add(new AiChatMessage { Role = AiChatRole.Assistant, Content = "（上一条回复生成失败）" });
        }
        finally
        {
            sw.Stop();
            _isGenerating = false;
            try { _generationCts?.Dispose(); } catch { /* ignore */ }
            _generationCts = null;
            UpdateBusyUi();
            ScrollToEnd();
        }
    }

    /// <summary>
    /// v1.16：API Key 模式的发送/取消/异常处理。历史只保存在内存；出错时给中文提示（已脱敏），不崩溃。
    /// 请求体（system + history）与 HTTP 细节都在 AiCommandService.ChatAsync / AiChatApiBuilder 中，这里只负责界面状态。
    /// </summary>
    private async Task SendViaApiAsync(string text)
    {
        var ai = AppServices.Current.Settings.Current.Ai;
        var invalid = AiChatProviderLogic.ValidateApiConfig(ai);
        if (invalid is not null)
        {
            // 选择 API 模式但 Key 缺失/无法解密/URL 非法：不写入历史，直接提示并引导去「AI 服务设置」
            _apiErrorNotice = invalid.Error;
            AddMessage(false, invalid.Error + " 可点击右上角「AI 服务设置」或上方提示条里的按钮进行配置。");
            RefreshProviderState();
            ScrollToEnd();
            return;
        }

        _history.Add(new AiChatMessage { Role = AiChatRole.User, Content = text });
        _isGenerating = true;
        _generationCts = new CancellationTokenSource();
        UpdateBusyUi();

        var vm = AddMessage(false, "");
        vm.IsStreaming = true;
        vm.Text = "正在思考…";
        var sw = Stopwatch.StartNew();
        try
        {
            var historySnapshot = _history.ToList();
            var result = await _commands.ChatAsync(historySnapshot, _generationCts.Token);
            sw.Stop();
            if (result.Success)
            {
                var final = AiTextSanitizer.CleanAssistantText(result.Content);
                if (string.IsNullOrWhiteSpace(final)) final = "（这次没想出来…换个说法再试试？）";
                vm.IsStreaming = false;
                vm.Text = final;
                _history.Add(new AiChatMessage { Role = AiChatRole.Assistant, Content = final });
                _apiErrorNotice = "";
                SpeedText.Text = $"API 回复 · {sw.Elapsed.TotalSeconds:0.0}s";
                RefreshProviderState();
            }
            else
            {
                vm.IsStreaming = false;
                vm.Text = result.Error.Length > 0 ? result.Error : "API 请求没有成功，请稍后再试。";
                SpeedText.Text = "";
                // 保持 user/assistant 角色交替：失败也补一条中性助手占位（界面仍显示具体错误）
                if (_history.Count > 0 && _history[^1].Role != AiChatRole.Assistant)
                    _history.Add(new AiChatMessage { Role = AiChatRole.Assistant, Content = "（上一条回复生成失败）" });
                if (result.NeedsApiSettings)
                {
                    _apiErrorNotice = result.Error;
                    RefreshProviderState();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 用户在 API 请求/重试等待期间点了「停止生成」：取消会一路传播到这里
            sw.Stop();
            vm.IsStreaming = false;
            vm.Text = "（已停止生成）";
            SpeedText.Text = "已停止生成";
            if (_history.Count == 0 || _history[^1].Role != AiChatRole.Assistant)
                _history.Add(new AiChatMessage { Role = AiChatRole.Assistant, Content = "（已停止生成）" });
        }
        catch (Exception ex)
        {
            sw.Stop();
            Log.Error("聊天窗口 API 生成回复失败", ex);
            vm.IsStreaming = false;
            vm.Text = "API 请求出现异常，请稍后再试，或检查「AI 服务设置」里的配置。";
            SpeedText.Text = "";
            if (_history.Count > 0 && _history[^1].Role != AiChatRole.Assistant)
                _history.Add(new AiChatMessage { Role = AiChatRole.Assistant, Content = "（上一条回复生成失败）" });
        }
        finally
        {
            sw.Stop();
            _isGenerating = false;
            try { _generationCts?.Dispose(); } catch { /* ignore */ }
            _generationCts = null;
            UpdateBusyUi();
            ScrollToEnd();
        }
    }

    private ChatMessageVm AddMessage(bool isUser, string text)
    {
        var vm = new ChatMessageVm
        {
            IsUser = isUser,
            Text = text,
            TimeText = DateTime.Now.ToString("HH:mm")
        };
        _messages.Add(vm);
        UpdateEmptyState();
        ScrollToEnd();
        return vm;
    }

    /// <summary>空对话时给一句开场白：本地模型生成（可能回退内置台词）；API 模式直接用内置台词，不额外发起请求。</summary>
    private void EnsureGreeting()
    {
        if (_greeted || _closed || _messages.Count > 0) return;
        if (_state.Active == AiChatSource.Local && _ai.IsModelLoaded)
        {
            _ = AddGreetingAsync();
        }
        else if (_state.Active == AiChatSource.Api)
        {
            AddFallbackGreeting();
        }
    }

    private void AddFallbackGreeting()
    {
        if (_greeted || _messages.Count > 0 || _history.Any(m => m.Role == AiChatRole.User)) return;
        _greeted = true;
        var text = FallbackGreetings[Random.Shared.Next(FallbackGreetings.Length)];
        _history.Add(new AiChatMessage { Role = AiChatRole.Assistant, Content = text });
        AddMessage(isUser: false, text);
    }

    private async Task AddGreetingAsync()
    {
        if (_greeted) return;
        _greeted = true;
        try
        {
            var greeting = await _ai.TryGenerateGreetingAsync();
            if (_closed) return;
            var text = string.IsNullOrWhiteSpace(greeting)
                ? FallbackGreetings[Random.Shared.Next(FallbackGreetings.Length)]
                : greeting!;
            await Dispatcher.InvokeAsync(() =>
            {
                if (_closed) return;
                if (_history.Any(m => m.Role == AiChatRole.User)) return; // 用户已经先开口了
                _history.Add(new AiChatMessage { Role = AiChatRole.Assistant, Content = text });
                AddMessage(isUser: false, text);
            });
        }
        catch (Exception ex)
        {
            Log.Warn("生成聊天开场白失败（使用本地开场白）：" + ex.Message);
            if (!_closed)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_closed || _messages.Count > 0) return;
                    AddMessage(isUser: false, FallbackGreetings[Random.Shared.Next(FallbackGreetings.Length)]);
                });
            }
        }
    }

    // =========================================================================
    // 气泡 ViewModel
    // =========================================================================

    public sealed class ChatMessageVm : INotifyPropertyChanged
    {
        private string _text = "";
        private bool _isStreaming;

        public bool IsUser { get; init; }
        public string TimeText { get; init; } = "";

        public string Text
        {
            get => _text;
            set
            {
                if (_text == value) return;
                _text = value ?? "";
                Raise(nameof(Text));
                Raise(nameof(DisplayText));
            }
        }

        public bool IsStreaming
        {
            get => _isStreaming;
            set
            {
                if (_isStreaming == value) return;
                _isStreaming = value;
                Raise(nameof(IsStreaming));
                Raise(nameof(DisplayText));
            }
        }

        public string DisplayText => _isStreaming
            ? (_text.Length > 0 ? _text + " ▍" : "▍")
            : _text;

        public event PropertyChangedEventHandler? PropertyChanged;

        private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
