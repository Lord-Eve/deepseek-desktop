using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DeepSeekDesktop.Core;
using DeepSeekDesktop.Gateway;

namespace DeepSeekDesktop;

public partial class MainWindow : Window
{
    private Settings settings = new();
    private readonly EngineHost engine = new();
    private readonly ConcurrentQueue<string> logs = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private TrayHost? tray;
    private bool busy, polling, quitting, initialized;
    private bool stopInProgress;
    private bool initializeStarted;
    private int stopRequests;
    private string? startFailure;
    private int editing = -1;
    private CancellationTokenSource? testCancellation;
    private PoolStatus? poolStatus;
    private readonly CancellationTokenSource updateCancellation = new();
    private bool checkingUpdates, startupUpdateChecked;
    private bool updating;
    private CancellationTokenSource? installUpdateCancellation;
    private DesktopRelease? availableRelease;
    private string updatePageUrl = UpdateFeed.ReleasesUrl;
    private bool loadingProvider;
    private CancellationTokenSource? grokLoginCancellation;
    private GrokLoginInput? grokLoginInput;
    private CancellationTokenSource? buddyOperationCancellation;
    private CancellationTokenSource? deepAiOperationCancellation;
    private DeepAiLoginInput? deepAiLoginInput;
    private readonly Dictionary<string, string[]> buddyModels = new();
    private bool copying;

    public MainWindow()
    {
        InitializeComponent();
        engine.Log += line => { if (logs.Count < 2000) logs.Enqueue(line); };
        engine.RefreshTokenChanged += (old, next) => Dispatcher.Invoke(() =>
        {
            var candidate = Clone();
            var account = candidate.Accounts.Single(a => a.Enabled && a.Provider == Providers.Qingyan && a.RefreshToken == old);
            account.RefreshToken = next;
            PrivateStorage.Save(candidate);
            settings = candidate;
        });
        engine.GrokTokensChanged += (id, tokens) => Dispatcher.Invoke(() =>
        {
            var candidate = Clone();
            var account = candidate.Accounts.Single(a => a.Provider == Providers.Grok && a.Id == id);
            account.AccessToken = tokens.AccessToken;
            account.RefreshToken = tokens.RefreshToken;
            account.TokenExpiresAt = tokens.ExpiresAt;
            PrivateStorage.Save(candidate);
            settings = candidate;
        });
        engine.BuddyTokensChanged += (id, tokens) => Dispatcher.Invoke(() => SaveBuddyTokens(settings.Provider, id, tokens));
        Loaded += (_, _) => Initialize();
        timer.Tick += async (_, _) => await RefreshAsync();
    }

    internal void StartInTray()
    {
        new WindowInteropHelper(this).EnsureHandle();
        Initialize();
    }

    private void Initialize()
    {
        if (initializeStarted) return;
        initializeStarted = true;
        try
        {
            settings = PrivateStorage.Load();
            PrivateStorage.Save(settings);
            var runtime = Path.Combine(PrivateStorage.Root, "runtime");
            if (Directory.Exists(runtime))
                foreach (var dir in Directory.EnumerateDirectories(runtime))
                {
                    if (Guid.TryParseExact(Path.GetFileName(dir), "N", out _))
                        try { PrivateStorage.CleanRuntime(dir); } catch (IOException) { logs.Enqueue("历史运行目录未能清除，请停止其他后端实例后重试。"); }
                }
            initialized = true;
            LoadSettings(); LoadAccounts(); ResetAccount();
            tray = new TrayHost(() => Dispatcher.Invoke(ShowWindow), StopServiceAsync, QuitAsync);
            UpdateState(); timer.Start();
            var args = Environment.GetCommandLineArgs()[1..];
            bool resume = UpdateService.ConfirmRestart(args);
            try { UpdateService.CleanCompleted(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            if (ServiceLaunch.AfterUpdateResume(settings.ServiceDesired, resume) is bool desired) SaveServiceDesired(desired);
            if (ServiceLaunch.ShouldStart(settings.ServiceDesired, ServiceLaunch.Has(args, ServiceLaunch.StartServiceArgument), resume)) _ = StartServiceAsync(false);
            (Application.Current as App)?.ListenForStartRequests(() => Dispatcher.BeginInvoke(StartRequested));
            if (!startupUpdateChecked) { startupUpdateChecked = true; _ = CheckForUpdatesAsync(); }
        }
        catch (Exception ex)
        {
            MessageBox.Show("无法读取或保护本机设置。为避免覆盖现有账号数据，程序将退出。\n\n" + ex.Message, "DeepSeek Desktop", MessageBoxButton.OK, MessageBoxImage.Error);
            quitting = true; Application.Current.Shutdown();
        }
    }

    private void ShowWindow() { Show(); WindowState = WindowState.Normal; Activate(); }
    private Settings Clone() => settings.Clone();
    private bool IsSigningIn => grokLoginCancellation != null || buddyOperationCancellation != null || deepAiOperationCancellation != null;
    private bool CanMutateConfig => !quitting && !engine.IsRunning && !busy && !stopInProgress && !updating && !IsSigningIn;

    private void LoadSettings()
    {
        loadingProvider = true;
        ProviderBox.SelectedIndex = settings.Provider switch
        {
            Providers.Qingyan => 1,
            Providers.Grok => 2,
            Providers.CodeBuddy => 3,
            Providers.WorkBuddy => 4,
            Providers.DeepAi => 5,
            _ => 0
        };
        GrokModelBox.ItemsSource = GrokProtocol.Models;
        GrokModelBox.SelectedItem = settings.GrokModel;
        BuddyModelBox.ItemsSource = buddyModels.TryGetValue(BuddyModelCacheKey(), out var models) ? models : new[] { settings.Model };
        BuddyModelBox.Text = settings.Model;
        loadingProvider = false;

        bool qingyan = settings.Provider == Providers.Qingyan;
        bool grok = settings.Provider == Providers.Grok;
        bool buddy = Providers.IsBuddy(settings.Provider);
        bool deepAi = settings.Provider == Providers.DeepAi;

        GrokModelPanel.Visibility = GrokCredentials.Visibility = grok ? Visibility.Visible : Visibility.Collapsed;
        BuddyModelPanel.Visibility = buddy || deepAi ? Visibility.Visible : Visibility.Collapsed;
        BuddyCredentials.Visibility = buddy ? Visibility.Visible : Visibility.Collapsed;
        DeepAiCredentials.Visibility = deepAi ? Visibility.Visible : Visibility.Collapsed;
        DeepSeekCredentials.Visibility = qingyan || grok || buddy || deepAi ? Visibility.Collapsed : Visibility.Visible;
        QingyanCredentials.Visibility = qingyan ? Visibility.Visible : Visibility.Collapsed;

        BuddyLoginButton.Content = "登录 / 重新登录 " + settings.ProviderName;
        BuddyLoginHelp.Text = ProviderTexts.BuddyLoginHelp(settings.Provider);
        CredentialHelpButton.Content = ProviderTexts.CredentialHelpButtonLabel(settings.Provider);
        ModelHint.Text = ProviderTexts.ModelHint(settings);
        StartupHint.Text = ProviderTexts.StartupHint(settings.Provider);
        if ((buddy || deepAi) && !buddyModels.ContainsKey(BuddyModelCacheKey()))
            BuddyModelsStatus.Text = ProviderTexts.InitialModelCatalogStatus(settings.Provider);

        PortBox.Text = settings.Port.ToString();
        QuotaBox.Text = settings.HourlyQuota.ToString();
        ProxyBox.Text = settings.ProxyUrl;
        SearchEnabled.IsChecked = settings.SearchEnabled;
        EndpointBox.Text = settings.BaseUrl;
        QingyanThinkingBox.IsChecked = settings.QingyanThinking;
        QingyanReuseBox.IsChecked = settings.QingyanReuseConversation;
        ApiKeyBox.Text = settings.ApiKey;
    }

    private void Provider_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized || loadingProvider) return;
        try
        {
            var candidate = Clone();
            candidate.Provider = ProviderBox.SelectedIndex switch
            {
                1 => Providers.Qingyan,
                2 => Providers.Grok,
                3 => Providers.CodeBuddy,
                4 => Providers.WorkBuddy,
                5 => Providers.DeepAi,
                _ => Providers.DeepSeek
            };
            Save(candidate); ResetAccount(); poolStatus = null; TestReply.Text = "尚未测试"; UpdateState();
            BuddyModelsStatus.Text = ProviderTexts.InitialModelCatalogStatus(settings.Provider);
            Tell($"已切换到{settings.ProviderName}。原平台账号已保留；客户端模型请改为 {settings.Model}。");
        }
        catch (Exception ex) { LoadSettings(); Error(ex); }
    }

    private void GrokModel_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized || loadingProvider || GrokModelBox.SelectedItem is not string model) return;
        try { var candidate = Clone(); candidate.GrokModel = model; Save(candidate); Tell("Grok 默认测试模型已保存；客户端请求可自行指定模型。"); }
        catch (Exception ex) { LoadSettings(); Error(ex); }
    }

    private void Save(Settings candidate)
    {
        if (engine.IsRunning || busy || stopInProgress || IsSigningIn || updating)
            throw new InvalidOperationException("请先停止服务或完成当前登录、查询、更新，再修改配置。");
        PrivateStorage.Save(candidate); settings = candidate; LoadSettings(); LoadAccounts();
    }

    private void Tell(string text) => Notice.Text = text;

    private void Error(Exception ex)
    {
        var safe = LogRedactor.Redact(ex.Message, settings, "");
        Tell(safe); logs.Enqueue(safe);
        MessageBox.Show(this, safe, "DeepSeek Desktop", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void UpdateState()
    {
        bool running = engine.IsRunning, ready = running && engine.IsReady;
        bool signingIn = IsSigningIn;
        bool editable = !running && !busy && !stopInProgress && !signingIn && !updating;

        StartButton.IsEnabled = editable;
        ProviderBox.IsEnabled = GrokModelBox.IsEnabled = editable;
        BuddyModelBox.IsEnabled = SaveBuddyModelButton.IsEnabled = RefreshBuddyModelsButton.IsEnabled = editable;
        CancelBuddyOperationButton.Visibility = buddyOperationCancellation != null || deepAiOperationCancellation != null ? Visibility.Visible : Visibility.Collapsed;
        StopButton.IsEnabled = (running || busy) && !stopInProgress;
        ProbeButton.IsEnabled = ready && !busy && !stopInProgress;
        TestButton.IsEnabled = ready && poolStatus?.HasUsableAccount == true && !busy && !stopInProgress && testCancellation == null;

        AccountEditor.IsEnabled = !running && !busy && !stopInProgress && !updating;
        SettingsEditor.IsEnabled = NewAccountButton.IsEnabled = DeleteAccountButton.IsEnabled = editable;
        AccountList.IsEnabled = SaveAccountButton.IsEnabled = AccountName.IsEnabled = AccountEnabled.IsEnabled = !signingIn;

        GrokLoginButton.IsEnabled = !signingIn;
        CancelGrokLoginButton.IsEnabled = grokLoginCancellation != null;
        BuddyLoginButton.IsEnabled = QueryBuddyBalanceButton.IsEnabled = !signingIn;
        CancelBuddyLoginButton.IsEnabled = buddyOperationCancellation != null;
        DeepAiLoginButton.IsEnabled = QueryDeepAiBalanceButton.IsEnabled = DeepAiApiKeyBox.IsEnabled = !signingIn;
        CancelDeepAiLoginButton.IsEnabled = deepAiOperationCancellation != null;

        DeepAiCodePanel.Visibility = deepAiOperationCancellation != null && deepAiLoginInput != null ? Visibility.Visible : Visibility.Collapsed;
        DeepAiAuthorizationCode.IsEnabled = SubmitDeepAiCodeButton.IsEnabled = deepAiOperationCancellation != null && deepAiLoginInput?.CanSubmit == true;
        GrokCodePanel.Visibility = grokLoginCancellation != null ? Visibility.Visible : Visibility.Collapsed;
        GrokAuthorizationCode.IsEnabled = SubmitGrokCodeButton.IsEnabled = grokLoginCancellation != null && grokLoginInput?.CanSubmit == true;

        DownloadUpdateButton.IsEnabled = availableRelease != null && !updating && !checkingUpdates && !signingIn && !busy && !stopInProgress;
        CheckUpdatesButton.IsEnabled = !checkingUpdates && !updating;
        CancelUpdateButton.Visibility = UpdateProgressBar.Visibility = updating ? Visibility.Visible : Visibility.Collapsed;

        ServiceStatus.Text = stopInProgress ? "停止中" : busy ? "正在启动" : ready ? poolStatus?.Title ?? "账号状态待确认" : running ? "初始化中" : startFailure != null ? "自动启动失败" : "已停止";
        StatusPill.Background = new SolidColorBrush(ready
            ? poolStatus is { HasUsableAccount: true, HasFailures: false } ? Color.FromRgb(225, 246, 236) : Color.FromRgb(255, 237, 213)
            : Color.FromRgb(237, 240, 246));
        ServiceDetail.Text = ready
            ? poolStatus?.Detail ?? "本地端口已启动，账号状态尚未确认；请等待状态读取或查看日志。"
            : busy ? "正在连接上游并初始化账号，最长等待 3 分钟；可随时停止。"
            : startFailure != null ? startFailure + " 修正后可点击“启动服务”重试。"
            : "服务已停止，账号和连接设置可修改。";
        tray?.SetStatus(ServiceStatus.Text);
    }

    private void Navigate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b) Pages.SelectedIndex = int.Parse((string)b.Tag);
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!int.TryParse(PortBox.Text, out var port) || !int.TryParse(QuotaBox.Text, out var quota))
                throw new ArgumentException("端口和请求上限应填写整数。");
            var candidate = Clone();
            candidate.Port = port;
            candidate.HourlyQuota = quota;
            candidate.ProxyUrl = ProxyBox.Text.Trim();
            candidate.SearchEnabled = SearchEnabled.IsChecked == true;
            candidate.QingyanThinking = QingyanThinkingBox.IsChecked == true;
            candidate.QingyanReuseConversation = QingyanReuseBox.IsChecked == true;
            Save(candidate);
            Tell("连接设置已保存。");
        }
        catch (Exception ex) { Error(ex); }
    }

    private void RegenerateKey_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "重新生成后，所有客户端都需要更新 API Key。继续？", "重新生成 API Key", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try { var candidate = Clone(); candidate.ApiKey = Settings.NewKey(); Save(candidate); Tell("新的 Key 已保存，可回到服务概览复制。"); }
        catch (Exception ex) { Error(ex); }
    }

    private async Task CopyAsync(string value, string notice)
    {
        if (copying) { Tell("正在等待剪贴板，请稍候。"); return; }
        copying = true;
        try
        {
            Tell("正在复制…");
            Tell(await ClipboardWriter.CopyAsync(value)
                ? notice
                : "剪贴板正被其他程序占用，未能完成复制。请稍后重试，或暂时关闭剪贴板管理工具。");
        }
        catch (Exception) { Tell("复制未完成，请稍后重试。"); }
        finally { copying = false; }
    }

    private async void CopyUrl_Click(object sender, RoutedEventArgs e) => await CopyAsync(settings.BaseUrl, "API 地址已复制。");
    private async void CopyKey_Click(object sender, RoutedEventArgs e) => await CopyAsync(settings.ApiKey, "API Key 已复制，请粘贴到客户端的 Key 设置中。");
    private async void CopyLogs_Click(object sender, RoutedEventArgs e) => await CopyAsync(LogsBox.Text, "日志已复制；对外分享前请检查是否含个人信息。");
    private void ClearLogs_Click(object sender, RoutedEventArgs e) { logs.Clear(); LogsBox.Clear(); Tell("日志显示已清空。"); }
    private void OpenData_Click(object sender, RoutedEventArgs e) { try { Process.Start(new ProcessStartInfo(PrivateStorage.Root) { UseShellExecute = true }); } catch (Exception ex) { Error(ex); } }
    private void OpenReadme_Click(object sender, RoutedEventArgs e) { try { Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "README.md")) { UseShellExecute = true }); } catch (Exception ex) { Error(ex); } }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (quitting) return;
        e.Cancel = true;
        Hide();
    }

    private async void Exit_Click(object sender, RoutedEventArgs e) => await QuitAsync();

    private async Task QuitAsync()
    {
        if (quitting) return;
        quitting = true;
        timer.Stop();
        testCancellation?.Cancel();
        updateCancellation.Cancel();
        grokLoginCancellation?.Cancel();
        buddyOperationCancellation?.Cancel();
        deepAiOperationCancellation?.Cancel();
        try { if (initialized) await engine.StopAsync(); }
        catch (Exception) { MessageBox.Show(this, "退出时未能完成运行文件清理，下次启动将再次尝试清理。", "DeepSeek Desktop", MessageBoxButton.OK, MessageBoxImage.Information); }
        finally { tray?.Dispose(); engine.Dispose(); Application.Current.Shutdown(); }
    }
}
