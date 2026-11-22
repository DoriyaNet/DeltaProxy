using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using HarnessProxy.Core;
using HarnessProxy.Themes;
using Microsoft.Win32;

namespace HarnessProxy.ViewModels;

public sealed class DomainGroupViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private bool _isEnabled;
    private bool _isExpanded;

    public DomainGroupViewModel(MainViewModel owner, DomainGroupDefinition def, bool enabled)
    {
        _owner = owner;
        Definition = def;
        _isEnabled = enabled;
        Brush = (SolidColorBrush)new BrushConverter().ConvertFromString(def.Color)!;
        Brush.Freeze();
        SoftBrush = new SolidColorBrush(Color.FromArgb(0x26, Brush.Color.R, Brush.Color.G, Brush.Color.B));
        SoftBrush.Freeze();
    }

    public DomainGroupDefinition Definition { get; }
    public string Id => Definition.Id;
    public string Name => Definition.Name;
    public string Description => Definition.Description;
    public string Glyph => Definition.Glyph;
    public SolidColorBrush Brush { get; }
    public SolidColorBrush SoftBrush { get; }
    public IReadOnlyList<string> Hosts => Definition.Hosts;
    public string CountText => $"{Hosts.Count} 个域名";

    public bool IsEnabled
    {
        get => _isEnabled;
        set { if (Set(ref _isEnabled, value)) _owner.OnGroupsChanged(); }
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set => Set(ref _isExpanded, value);
    }
}

public sealed class HostStatViewModel : ObservableObject
{
    private string _connections = "";
    private string _traffic = "";
    private string _lastSeen = "";
    private string? _error;

    public string Host { get; init; } = "";
    public string Connections { get => _connections; set => Set(ref _connections, value); }
    public string Traffic { get => _traffic; set => Set(ref _traffic, value); }
    public string LastSeen { get => _lastSeen; set => Set(ref _lastSeen, value); }
    public string? Error { get => _error; set { if (Set(ref _error, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => !string.IsNullOrEmpty(_error);
}

public sealed class MainViewModel : ObservableObject
{
    private readonly AppConfig _config;
    private readonly ForwardServer _server = new();
    private readonly DispatcherTimer _timer;
    private long _lastUp, _lastDown;
    private bool _loading = true;

    public MainViewModel()
    {
        _config = AppConfig.Load();

        foreach (var def in DomainCatalog.Groups)
        {
            var enabled = _config.Groups.TryGetValue(def.Id, out var e) ? e : def.DefaultEnabled;
            Groups.Add(new DomainGroupViewModel(this, def, enabled));
        }

        _customEnabled = _config.CustomEnabled;
        _customHostsText = string.Join(Environment.NewLine, _config.CustomHosts);

        var p = _config.Proxy;
        _proxyType = p.Type == Core.ProxyType.Socks5 ? "socks5" : "http";
        _proxyHost = p.Host;
        _proxyPort = p.Port.ToString();
        _proxyUser = p.Username ?? "";
        _proxyPass = p.Password ?? "";

        _minimizeToTray = _config.MinimizeToTray;
        _autoAccelerate = _config.AutoAccelerateOnStart;
        _startMinimized = _config.StartMinimized;
        _enableHttpPort80 = _config.EnableHttpPort80;
        _antigravityPath = AntigravityLauncher.FindExecutable(_config.AntigravityPath) ?? "";
        _theme = string.Equals(_config.Theme, "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";
        ThemeManager.ApplyPalette(_theme);

        Log.Written += OnLog;

        ToggleCommand = RelayCommand.Async(ToggleAsync);
        NavigateCommand = new RelayCommand(p => SelectedPage = p?.ToString() ?? "home");
        DetectCommand = RelayCommand.Async(DetectAsync);
        TestCommand = RelayCommand.Async(TestAsync);
        ApplyDetectedCommand = new RelayCommand(p => { if (p is DetectedProxy d) ApplyDetected(d); });
        ClearLogsCommand = new RelayCommand(() => Logs.Clear());
        OpenLogFolderCommand = new RelayCommand(() => OpenPath(Log.LogDirectory));
        OpenHostsCommand = new RelayCommand(() => OpenPath("notepad.exe", HostsManager.HostsPath));
        OpenDataFolderCommand = new RelayCommand(() => OpenPath(AppPaths.DataDirectory));
        RestoreHostsCommand = new RelayCommand(RestoreHosts);
        BrowseAntigravityCommand = new RelayCommand(BrowseAntigravity);
        LaunchWithProxyCommand = RelayCommand.Async(LaunchWithProxyAsync);
        RestartAntigravityCommand = RelayCommand.Async(RestartAntigravityAsync);
        ResetStatsCommand = new RelayCommand(() => { _server.ResetStats(); _lastUp = _lastDown = 0; HostStats.Clear(); });
        ToggleGroupExpandCommand = new RelayCommand(p => { if (p is DomainGroupViewModel g) g.IsExpanded = !g.IsExpanded; });
        ToggleThemeCommand = new RelayCommand(() => Theme = IsDarkTheme ? "light" : "dark");

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => RefreshStats();
        _timer.Start();

        _loading = false;
        UpdateSummary();
    }

    // ===================== 导航 =====================
    private string _selectedPage = "home";
    public string SelectedPage { get => _selectedPage; set => Set(ref _selectedPage, value); }

    // ===================== 加速状态 =====================
    private bool _isAccelerating;
    private bool _isBusy;
    private bool _isStatusError;
    private string _statusText = "未加速";
    private string _statusDetail = "";

    public bool IsAccelerating
    {
        get => _isAccelerating;
        private set
        {
            if (Set(ref _isAccelerating, value))
            {
                OnPropertyChanged(nameof(AccelerateButtonText));
                AcceleratingChanged?.Invoke(value);
            }
        }
    }

    public event Action<bool>? AcceleratingChanged;

    public bool IsBusy { get => _isBusy; private set { if (Set(ref _isBusy, value)) OnPropertyChanged(nameof(AccelerateButtonText)); } }
    public bool IsStatusError { get => _isStatusError; private set => Set(ref _isStatusError, value); }
    public string AccelerateButtonText => IsBusy ? "请稍候…" : IsAccelerating ? "停止加速" : "一键加速";
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
    public string StatusDetail { get => _statusDetail; private set => Set(ref _statusDetail, value); }

    private string _summaryText = "";
    public string SummaryText { get => _summaryText; private set => Set(ref _summaryText, value); }

    public ObservableCollection<DomainGroupViewModel> Groups { get; } = new();

    // ===================== 统计 =====================
    private string _upSpeed = "0 B/s", _downSpeed = "0 B/s", _totalTraffic = "0 B";
    private int _activeConnections;
    private long _totalConnections;
    public string UpSpeed { get => _upSpeed; private set => Set(ref _upSpeed, value); }
    public string DownSpeed { get => _downSpeed; private set => Set(ref _downSpeed, value); }
    public string TotalTraffic { get => _totalTraffic; private set => Set(ref _totalTraffic, value); }
    public int ActiveConnections { get => _activeConnections; private set => Set(ref _activeConnections, value); }
    public long TotalConnections { get => _totalConnections; private set => Set(ref _totalConnections, value); }
    public ObservableCollection<HostStatViewModel> HostStats { get; } = new();

    // ===================== 自定义域名 =====================
    private bool _customEnabled;
    private string _customHostsText;
    public bool CustomEnabled
    {
        get => _customEnabled;
        set { if (Set(ref _customEnabled, value)) OnGroupsChanged(); }
    }
    public string CustomHostsText
    {
        get => _customHostsText;
        set { if (Set(ref _customHostsText, value)) OnGroupsChanged(); }
    }

    // ===================== 代理设置 =====================
    private string _proxyType, _proxyHost, _proxyPort, _proxyUser, _proxyPass;
    public string ProxyType { get => _proxyType; set { if (Set(ref _proxyType, value)) OnProxyChanged(); } }
    public string ProxyHost { get => _proxyHost; set { if (Set(ref _proxyHost, value)) OnProxyChanged(); } }
    public string ProxyPort { get => _proxyPort; set { if (Set(ref _proxyPort, value)) OnProxyChanged(); } }
    public string ProxyUser { get => _proxyUser; set { if (Set(ref _proxyUser, value)) OnProxyChanged(); } }
    public string ProxyPass { get => _proxyPass; set { if (Set(ref _proxyPass, value)) OnProxyChanged(); } }
    public string ProxyDisplay => BuildProxy()?.Display ?? "代理配置无效";

    private bool _isDetecting;
    private string _detectText = "";
    public bool IsDetecting { get => _isDetecting; private set => Set(ref _isDetecting, value); }
    public string DetectText { get => _detectText; private set => Set(ref _detectText, value); }
    public ObservableCollection<DetectedProxy> DetectedProxies { get; } = new();

    private bool _isTesting;
    private string _testResult = "";
    private bool? _testOk;
    public bool IsTesting { get => _isTesting; private set => Set(ref _isTesting, value); }
    public string TestResult { get => _testResult; private set => Set(ref _testResult, value); }
    public bool? TestOk { get => _testOk; private set => Set(ref _testOk, value); }

    // ===================== 设置 =====================
    private bool _minimizeToTray, _autoAccelerate, _startMinimized, _enableHttpPort80;
    public bool MinimizeToTray { get => _minimizeToTray; set { if (Set(ref _minimizeToTray, value)) SaveSettings(); } }
    public bool AutoAccelerateOnStart { get => _autoAccelerate; set { if (Set(ref _autoAccelerate, value)) SaveSettings(); } }
    public bool StartMinimized { get => _startMinimized; set { if (Set(ref _startMinimized, value)) SaveSettings(); } }
    public bool EnableHttpPort80 { get => _enableHttpPort80; set { if (Set(ref _enableHttpPort80, value)) SaveSettings(); } }

    private string _antigravityPath;
    public string AntigravityPath { get => _antigravityPath; set { if (Set(ref _antigravityPath, value)) SaveSettings(); } }

    private string _theme = "dark";
    public string Theme
    {
        get => _theme;
        set
        {
            var normalized = string.Equals(value, "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";
            if (Set(ref _theme, normalized))
            {
                OnPropertyChanged(nameof(IsDarkTheme));
                OnPropertyChanged(nameof(ThemeToggleGlyph));
                OnPropertyChanged(nameof(ThemeToggleTip));
                ThemeManager.ApplyPalette(_theme);
                SaveSettings();
            }
        }
    }

    public bool IsDarkTheme => _theme == "dark";
    public string ThemeToggleGlyph => IsDarkTheme ? "\uE706" : "\uE708";
    public string ThemeToggleTip => IsDarkTheme ? "切换到亮色玻璃模式" : "切换到纯黑暗色模式";

    // ===================== 日志 =====================
    public ObservableCollection<LogEntry> Logs { get; } = new();
    private LogEntry? _lastLog;
    public LogEntry? LastLog { get => _lastLog; private set => Set(ref _lastLog, value); }

    // ===================== 命令 =====================
    public RelayCommand ToggleCommand { get; }
    public RelayCommand NavigateCommand { get; }
    public RelayCommand DetectCommand { get; }
    public RelayCommand TestCommand { get; }
    public RelayCommand ApplyDetectedCommand { get; }
    public RelayCommand ClearLogsCommand { get; }
    public RelayCommand OpenLogFolderCommand { get; }
    public RelayCommand OpenHostsCommand { get; }
    public RelayCommand OpenDataFolderCommand { get; }
    public RelayCommand RestoreHostsCommand { get; }
    public RelayCommand BrowseAntigravityCommand { get; }
    public RelayCommand LaunchWithProxyCommand { get; }
    public RelayCommand RestartAntigravityCommand { get; }
    public RelayCommand ResetStatsCommand { get; }
    public RelayCommand ToggleGroupExpandCommand { get; }
    public RelayCommand ToggleThemeCommand { get; }

    // ===================== 逻辑 =====================

    public string AppVersion => "v" + (typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");

    private void OnLog(LogEntry entry)
    {
        var d = Application.Current?.Dispatcher;
        if (d is null) return;
        d.BeginInvoke(() =>
        {
            Logs.Insert(0, entry);
            while (Logs.Count > 1000) Logs.RemoveAt(Logs.Count - 1);
            LastLog = entry;
        });
    }

    private ProxySettings? BuildProxy()
    {
        if (string.IsNullOrWhiteSpace(_proxyHost)) return null;
        if (!int.TryParse(_proxyPort, out var port) || port is < 1 or > 65535) return null;
        return new ProxySettings
        {
            Type = _proxyType == "http" ? Core.ProxyType.Http : Core.ProxyType.Socks5,
            Host = _proxyHost.Trim(),
            Port = port,
            Username = string.IsNullOrWhiteSpace(_proxyUser) ? null : _proxyUser.Trim(),
            Password = string.IsNullOrEmpty(_proxyPass) ? null : _proxyPass,
        };
    }

    private void OnProxyChanged()
    {
        OnPropertyChanged(nameof(ProxyDisplay));
        TestOk = null;
        TestResult = "";
        if (_loading) return;
        var proxy = BuildProxy();
        if (proxy is null) return;
        _config.Proxy = proxy;
        _config.Save();
        if (IsAccelerating) _server.Update(proxy, CollectHosts());
    }

    private void SaveSettings()
    {
        if (_loading) return;
        _config.MinimizeToTray = _minimizeToTray;
        _config.AutoAccelerateOnStart = _autoAccelerate;
        _config.StartMinimized = _startMinimized;
        _config.EnableHttpPort80 = _enableHttpPort80;
        _config.AntigravityPath = string.IsNullOrWhiteSpace(_antigravityPath) ? null : _antigravityPath;
        _config.Theme = _theme;
        _config.Save();
    }

    public List<string> CollectHosts()
    {
        var set = new List<string>();
        foreach (var g in Groups.Where(g => g.IsEnabled))
            set.AddRange(g.Hosts);
        if (_customEnabled)
            set.AddRange(ParseCustomHosts());
        return set.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private IEnumerable<string> ParseCustomHosts() =>
        (_customHostsText ?? "")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(DomainCatalog.NormalizeHost)
            .Where(DomainCatalog.IsValidHost);

    private DispatcherTimer? _reapplyTimer;

    internal void OnGroupsChanged()
    {
        UpdateSummary();
        if (_loading) return;

        _config.Groups = Groups.ToDictionary(g => g.Id, g => g.IsEnabled);
        _config.CustomEnabled = _customEnabled;
        _config.CustomHosts = ParseCustomHosts().Distinct().ToList();
        _config.Save();

        if (!IsAccelerating) return;
        // 防抖：输入自定义域名时避免频繁写 hosts
        _reapplyTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _reapplyTimer.Stop();
        _reapplyTimer.Tick -= ReapplyTick;
        _reapplyTimer.Tick += ReapplyTick;
        _reapplyTimer.Start();
    }

    private void ReapplyTick(object? sender, EventArgs e)
    {
        _reapplyTimer!.Stop();
        try
        {
            var hosts = CollectHosts();
            var proxy = BuildProxy();
            if (proxy is null) return;
            if (hosts.Count == 0)
            {
                _ = ToggleAsync();
                return;
            }
            _server.Update(proxy, hosts);
            HostsManager.Apply(hosts, _server.IsIPv6Listening);
            Log.Info("加速域名列表已更新");
        }
        catch (Exception ex)
        {
            Log.Error($"更新加速列表失败：{ex.Message}");
        }
    }

    private void UpdateSummary()
    {
        var count = CollectHosts().Count;
        SummaryText = $"已选择 {Groups.Count(g => g.IsEnabled)} 个分组 · 共 {count} 个域名";
    }

    public async Task ToggleAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            if (IsAccelerating) await StopAsync();
            else await StartAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task StartAsync()
    {
        var proxy = BuildProxy();
        if (proxy is null)
        {
            Fail("代理配置无效", "请在「代理设置」中填写正确的代理地址和端口");
            SelectedPage = "proxy";
            return;
        }

        var hosts = CollectHosts();
        if (hosts.Count == 0)
        {
            Fail("没有可加速的域名", "请至少启用一个加速分组");
            return;
        }

        IsStatusError = false;
        StatusText = "正在启动…";
        StatusDetail = $"正在检查本地代理 {proxy.Host}:{proxy.Port}…";

        if (!await UpstreamConnector.IsPortOpenAsync(proxy.Host, proxy.Port, 1500))
        {
            Fail("无法连接本地代理", $"{proxy.Display} 未响应，请确认 Clash / v2rayN 等代理软件已启动，或在「代理设置」中点击「自动检测」");
            Log.Error($"本地代理 {proxy.Display} 无法连接");
            return;
        }

        foreach (var c in HostsManager.FindConflicts(hosts))
            Log.Warn($"hosts 中存在冲突条目（可能导致加速无效）：{c}");

        try
        {
            await Task.Run(() =>
            {
                _server.Start(proxy, hosts, _enableHttpPort80);
                HostsManager.Apply(hosts, _server.IsIPv6Listening);
            });
        }
        catch (Exception ex)
        {
            _server.Stop();
            try { HostsManager.Restore(); } catch { }
            Fail("启动失败", ex.Message);
            Log.Error($"启动加速失败：{ex.Message}");
            return;
        }

        _lastUp = Interlocked.Read(ref _server.BytesUp);
        _lastDown = Interlocked.Read(ref _server.BytesDown);
        IsStatusError = false;
        IsAccelerating = true;
        StatusText = "加速中";
        StatusDetail = $"已接管 {hosts.Count} 个域名 → {proxy.Display}，若 Antigravity 已在运行建议重启以生效";
        Log.Success($"加速已开启：{hosts.Count} 个域名 → {proxy.Display}");
    }

    private async Task StopAsync()
    {
        await Task.Run(() =>
        {
            try { HostsManager.Restore(); }
            catch (Exception ex) { Log.Error($"还原 hosts 失败：{ex.Message}"); }
            _server.Stop();
        });
        IsStatusError = false;
        IsAccelerating = false;
        StatusText = "未加速";
        StatusDetail = "";
        Log.Info("加速已停止");
    }

    private void Fail(string title, string detail)
    {
        IsStatusError = true;
        StatusText = title;
        StatusDetail = detail;
    }

    /// <summary>退出时调用：同步还原 hosts。</summary>
    public void Shutdown()
    {
        try { _timer.Stop(); } catch { }
        try { if (_server.IsRunning || HostsManager.HasEntries()) HostsManager.Restore(); } catch { }
        try { _server.Stop(); } catch { }
    }

    private void RefreshStats()
    {
        long up = Interlocked.Read(ref _server.BytesUp);
        long down = Interlocked.Read(ref _server.BytesDown);
        UpSpeed = FormatBytes(Math.Max(0, up - _lastUp)) + "/s";
        DownSpeed = FormatBytes(Math.Max(0, down - _lastDown)) + "/s";
        _lastUp = up;
        _lastDown = down;
        TotalTraffic = FormatBytes(up + down);
        ActiveConnections = _server.ActiveConnections;
        TotalConnections = Interlocked.Read(ref _server.TotalConnections);

        foreach (var s in _server.HostStats.Values.OrderByDescending(s => s.LastSeen))
        {
            var vm = HostStats.FirstOrDefault(h => h.Host == s.Host);
            if (vm is null)
            {
                vm = new HostStatViewModel { Host = s.Host };
                HostStats.Add(vm);
            }
            vm.Connections = Interlocked.Read(ref s.Connections).ToString();
            vm.Traffic = $"↑ {FormatBytes(Interlocked.Read(ref s.BytesUp))}   ↓ {FormatBytes(Interlocked.Read(ref s.BytesDown))}";
            vm.LastSeen = s.LastSeen.ToString("HH:mm:ss");
            vm.Error = s.LastError;
        }
    }

    public static string FormatBytes(long b)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double v = b;
        int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{v:0} {units[i]}" : $"{v:0.0} {units[i]}";
    }

    private async Task DetectAsync()
    {
        IsDetecting = true;
        DetectText = "正在扫描常见代理端口…";
        DetectedProxies.Clear();
        try
        {
            var list = await ProxyTools.DetectAsync();
            foreach (var d in list) DetectedProxies.Add(d);
            DetectText = list.Count == 0 ? "未检测到本地代理，请手动填写" : $"检测到 {list.Count} 个本地代理，点击即可使用";
            Log.Info(DetectText);
        }
        finally
        {
            IsDetecting = false;
        }
    }

    private void ApplyDetected(DetectedProxy d)
    {
        _proxyType = d.Type == Core.ProxyType.Socks5 ? "socks5" : "http";
        _proxyHost = d.Host;
        _proxyPort = d.Port.ToString();
        OnPropertyChanged(nameof(ProxyType));
        OnPropertyChanged(nameof(ProxyHost));
        OnPropertyChanged(nameof(ProxyPort));
        OnProxyChanged();
        Log.Info($"已选择代理：{d.Display}");
    }

    private async Task TestAsync()
    {
        var proxy = BuildProxy();
        if (proxy is null)
        {
            TestOk = false;
            TestResult = "代理配置无效";
            return;
        }
        IsTesting = true;
        TestOk = null;
        TestResult = "正在通过代理连接 oauth2.googleapis.com …";
        try
        {
            var (ok, msg, ms) = await ProxyTools.TestAsync(proxy);
            TestOk = ok;
            TestResult = ok ? $"{msg} · 延迟 {ms} ms" : msg;
            if (ok) Log.Success($"代理测试通过：{proxy.Display}，{ms} ms");
            else Log.Error($"代理测试失败：{msg}");
        }
        finally
        {
            IsTesting = false;
        }
    }

    private void RestoreHosts()
    {
        try
        {
            if (IsAccelerating)
            {
                _ = ToggleAsync();
                return;
            }
            if (!HostsManager.Restore()) Log.Info("hosts 中没有本程序写入的条目");
        }
        catch (Exception ex)
        {
            Log.Error($"还原 hosts 失败：{ex.Message}");
        }
    }

    private void BrowseAntigravity()
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择 Antigravity.exe",
            Filter = "Antigravity|Antigravity.exe|可执行文件|*.exe",
        };
        if (!string.IsNullOrEmpty(AntigravityPath) && File.Exists(AntigravityPath))
            dlg.InitialDirectory = Path.GetDirectoryName(AntigravityPath);
        if (dlg.ShowDialog() == true) AntigravityPath = dlg.FileName;
    }

    private string? EnsureAntigravityPath()
    {
        var exe = AntigravityLauncher.FindExecutable(AntigravityPath);
        if (exe is null)
        {
            Log.Error("未找到 Antigravity.exe，请在「启动器」页手动选择");
            SelectedPage = "launcher";
            return null;
        }
        if (exe != AntigravityPath) AntigravityPath = exe;
        return exe;
    }

    private bool ConfirmClose()
    {
        if (!AntigravityLauncher.IsRunning()) return true;
        var r = MessageBox.Show("Antigravity 正在运行，需要先关闭它。\n请确认已保存所有工作，是否继续？",
            "HarnessProxy", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        return r == MessageBoxResult.OK;
    }

    private async Task LaunchWithProxyAsync()
    {
        var proxy = BuildProxy();
        if (proxy is null) { Log.Error("代理配置无效"); SelectedPage = "proxy"; return; }
        var exe = EnsureAntigravityPath();
        if (exe is null || !ConfirmClose()) return;

        await AntigravityLauncher.CloseRunningAsync();
        AntigravityLauncher.Launch(exe, proxy);
    }

    private async Task RestartAntigravityAsync()
    {
        var exe = EnsureAntigravityPath();
        if (exe is null || !ConfirmClose()) return;
        await AntigravityLauncher.CloseRunningAsync();
        // 通过 explorer 以普通权限启动
        Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { exe }, UseShellExecute = false });
        Log.Success("已重启 Antigravity");
    }

    private static void OpenPath(string path, string? arg = null)
    {
        try
        {
            if (arg is null)
            {
                Directory.CreateDirectory(path);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            }
            else
            {
                Process.Start(new ProcessStartInfo(path, $"\"{arg}\"") { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex.Message);
        }
    }
}
