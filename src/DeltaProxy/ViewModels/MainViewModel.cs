using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using DeltaProxy.Controls;
using DeltaProxy.Core;
using DeltaProxy.Themes;
using Microsoft.Win32;

namespace DeltaProxy.ViewModels;

public enum ServicePingState
{
    None,
    Testing,
    Success,
    Failed
}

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

    public DomainServiceViewModel? Service { get; internal set; }
    public DomainGroupDefinition Definition { get; }
    public string Id => Definition.Id;
    public string Name => Definition.Name;
    public string Description => Definition.Description;
    public string Glyph => Definition.Glyph;
    public SolidColorBrush Brush { get; }
    public SolidColorBrush SoftBrush { get; }
    public IReadOnlyList<string> Hosts => Definition.Hosts;
    public string CountText => $"{Hosts.Count} 个域名";
    public IReadOnlyList<string> PreviewHosts =>
        Hosts.Count <= GeoSiteCatalog.MaxPreviewHosts
            ? Hosts
            : Hosts.Take(GeoSiteCatalog.MaxPreviewHosts).ToList();
    public bool HasMoreHosts => Hosts.Count > GeoSiteCatalog.MaxPreviewHosts;
    public string MoreHostsText => $"+ 其余 {Hosts.Count - GeoSiteCatalog.MaxPreviewHosts} 个域名";

    internal void SetEnabledSilent(bool value) => Set(ref _isEnabled, value, nameof(IsEnabled));

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (Set(ref _isEnabled, value))
            {
                Service?.OnChildGroupToggled();
                _owner.OnGroupsChanged();
            }
        }
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set => Set(ref _isExpanded, value);
    }
}

public sealed class DomainServiceViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private bool _isExpanded;
    private bool _isVisibleInCategory = true;
    private HashSet<string> _lastEnabledGroupIds;
    private ServicePingState _pingState = ServicePingState.None;
    private long? _pingMs;
    private string _pingText = "";
    private string _pingDetail = "";

    public DomainServiceViewModel(
        MainViewModel owner,
        DomainServiceDefinition def,
        IEnumerable<DomainGroupViewModel> groups,
        bool isRemovable = false,
        string? sourceTag = null)
    {
        _owner = owner;
        Definition = def;
        IsRemovable = isRemovable;
        SourceTag = sourceTag;
        _isExpanded = def.DefaultExpanded;
        Brush = (SolidColorBrush)new BrushConverter().ConvertFromString(def.Color)!;
        Brush.Freeze();
        SoftBrush = new SolidColorBrush(Color.FromArgb(0x26, Brush.Color.R, Brush.Color.G, Brush.Color.B));
        SoftBrush.Freeze();
        Groups = new ObservableCollection<DomainGroupViewModel>(groups);
        _lastEnabledGroupIds = Groups.Where(g => g.IsEnabled).Select(g => g.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public DomainServiceDefinition Definition { get; }
    public bool IsRemovable { get; }
    public string? SourceTag { get; }
    public string Id => Definition.Id;
    public string CategoryId => Definition.CategoryId;
    public string Name => Definition.Name;
    public string Badge => Definition.Badge;
    public string Description => Definition.Description;
    public string Glyph => Definition.Glyph;
    public SolidColorBrush Brush { get; }
    public SolidColorBrush SoftBrush { get; }
    public ObservableCollection<DomainGroupViewModel> Groups { get; }

    public int EnabledGroupCount => Groups.Count(g => g.IsEnabled);
    public int TotalGroupCount => Groups.Count;
    public int EnabledHostCount => Groups.Where(g => g.IsEnabled).SelectMany(g => g.Hosts).Distinct(StringComparer.OrdinalIgnoreCase).Count();
    public int TotalHostCount => Groups.SelectMany(g => g.Hosts).Distinct(StringComparer.OrdinalIgnoreCase).Count();

    public string StatusText => IsEnabled
        ? $"已启用 {EnabledGroupCount}/{TotalGroupCount} 项 · {EnabledHostCount} 个域名"
        : $"未启用 · 共 {TotalGroupCount} 项 / {TotalHostCount} 个域名";

    public bool IsExpanded
    {
        get => _isExpanded;
        set => Set(ref _isExpanded, value);
    }

    public bool IsVisibleInCategory
    {
        get => _isVisibleInCategory;
        internal set => Set(ref _isVisibleInCategory, value);
    }

    public bool IsEnabled
    {
        get => Groups.Any(g => g.IsEnabled);
        set
        {
            if (value == IsEnabled) return;
            if (!value)
            {
                _lastEnabledGroupIds = Groups.Where(g => g.IsEnabled).Select(g => g.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var g in Groups) g.SetEnabledSilent(false);
            }
            else
            {
                var targetIds = _lastEnabledGroupIds.Count > 0
                    ? _lastEnabledGroupIds
                    : Groups.Where(g => g.Definition.DefaultEnabled).Select(g => g.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (targetIds.Count == 0)
                    targetIds = Groups.Select(g => g.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var g in Groups) g.SetEnabledSilent(targetIds.Contains(g.Id));
            }
            NotifyStateChanged();
            _owner.OnGroupsChanged();
        }
    }

    internal void OnChildGroupToggled()
    {
        if (Groups.Any(g => g.IsEnabled))
            _lastEnabledGroupIds = Groups.Where(g => g.IsEnabled).Select(g => g.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        NotifyStateChanged();
    }

    public void SelectAllGroups()
    {
        foreach (var g in Groups) g.SetEnabledSilent(true);
        _lastEnabledGroupIds = Groups.Select(g => g.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        NotifyStateChanged();
        _owner.OnGroupsChanged();
    }

    public void ResetDefaultGroups()
    {
        foreach (var g in Groups) g.SetEnabledSilent(g.Definition.DefaultEnabled);
        if (Groups.Any(g => g.IsEnabled))
            _lastEnabledGroupIds = Groups.Where(g => g.IsEnabled).Select(g => g.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        else
            _lastEnabledGroupIds.Clear();
        NotifyStateChanged();
        _owner.OnGroupsChanged();
    }

    private void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(IsEnabled));
        OnPropertyChanged(nameof(EnabledGroupCount));
        OnPropertyChanged(nameof(EnabledHostCount));
        OnPropertyChanged(nameof(StatusText));
    }

    public ServicePingState PingState
    {
        get => _pingState;
        private set
        {
            if (Set(ref _pingState, value))
            {
                OnPropertyChanged(nameof(HasPingBadge));
                OnPropertyChanged(nameof(PingLevel));
            }
        }
    }

    public long? PingMs
    {
        get => _pingMs;
        private set
        {
            if (Set(ref _pingMs, value))
                OnPropertyChanged(nameof(PingLevel));
        }
    }

    public string PingText { get => _pingText; private set => Set(ref _pingText, value); }
    public string PingDetail { get => _pingDetail; private set => Set(ref _pingDetail, value); }
    public bool HasPingBadge => _pingState != ServicePingState.None;

    public string PingLevel => _pingState switch
    {
        ServicePingState.None => "none",
        ServicePingState.Testing => "testing",
        ServicePingState.Success => _pingMs switch
        {
            < 300 => "good",
            < 800 => "warn",
            _ => "bad"
        },
        _ => "bad"
    };

    public string? PickProbeHost() =>
        Groups.Where(g => g.IsEnabled)
              .SelectMany(g => g.Hosts)
              .FirstOrDefault(DomainCatalog.IsValidHost)
        ?? Groups.SelectMany(g => g.Hosts)
                 .FirstOrDefault(DomainCatalog.IsValidHost);

    public void SetPingTesting(string host)
    {
        PingMs = null;
        PingText = "";
        PingDetail = $"正在通过代理测试 {host} …";
        PingState = ServicePingState.Testing;
    }

    public void SetPingSuccess(string host, long ms, string detail)
    {
        PingMs = ms;
        PingText = $"{ms} ms";
        PingDetail = $"{host} · {detail} · {ms} ms";
        PingState = ServicePingState.Success;
    }

    public void SetPingFailed(string host, string reason, bool isTimeout)
    {
        PingMs = null;
        PingText = isTimeout ? "超时" : "失败";
        PingDetail = $"{host} · {reason}";
        PingState = ServicePingState.Failed;
    }

    public void ClearPing()
    {
        PingMs = null;
        PingText = "";
        PingDetail = "";
        PingState = ServicePingState.None;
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

public sealed class CatalogSearchItemViewModel : ObservableObject
{
    private bool _isAdded;
    private bool _isExpanded;

    public CatalogSearchItemViewModel(GeoSiteSearchMatch match, bool isAdded)
    {
        Match = match;
        _isAdded = isAdded;
    }

    public GeoSiteSearchMatch Match { get; }
    public GeoSiteEntry Entry => Match.Entry;
    public string Tag => Entry.Tag;
    public string DisplayName => Match.DisplayName;
    public string Badge => Match.Badge;
    public string SourceLabel => Match.SourceLabel;
    public string Description => Match.Description;
    public int TotalUsableHosts => Match.TotalUsableHosts;
    public bool IsLargeList => TotalUsableHosts > 1000;
    public string HostSummaryText => Match.CnHostCount > 0
        ? $"{Match.TotalUsableHosts} 个域名（含 {Match.CnHostCount} 个 @cn）"
        : $"{Match.TotalUsableHosts} 个域名";
    public string SampleHostsText => string.Join(" · ", Match.SampleHosts);
    public IReadOnlyList<string> PreviewHosts => Match.PreviewHosts;
    public bool HasMorePreviewHosts => Match.TotalUsableHosts > Match.PreviewHosts.Count;
    public string MorePreviewText => $"+ 其余 {Match.TotalUsableHosts - Match.PreviewHosts.Count} 个域名";

    public bool IsAdded
    {
        get => _isAdded;
        set => Set(ref _isAdded, value);
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set => Set(ref _isExpanded, value);
    }
}

public sealed class MainViewModel : ObservableObject
{
    private readonly AppConfig _config;
    private readonly ForwardServer _server = new();
    private readonly GeoSiteCatalog _geoSiteCatalog = new();
    private readonly DispatcherTimer _timer;
    private long _lastUp, _lastDown;
    private bool _loading = true;

    public MainViewModel()
    {
        _config = AppConfig.Load();

        foreach (var svcDef in DomainCatalog.Services)
            AddServiceDefinition(svcDef, isRemovable: false, sourceTag: null);

        foreach (var userSvc in _config.UserServices)
        {
            if (Services.Any(s => string.Equals(s.Id, userSvc.Id, StringComparison.OrdinalIgnoreCase)))
                continue;
            AddServiceDefinition(userSvc.ToDefinition(), isRemovable: true, sourceTag: userSvc.SourceTag);
        }

        _customEnabled = _config.CustomEnabled;
        _customHostsText = string.Join(Environment.NewLine, _config.CustomHosts);

        var p = _config.Proxy;
        _proxyType = p.Type == Core.ProxyType.Socks5 ? "socks5" : "http";
        _proxyHost = p.Host;
        _proxyPort = p.Port.ToString();
        _proxyUser = p.Username ?? "";
        _proxyPass = p.Password ?? "";

        _autoStartOnBoot = _config.AutoStartOnBoot;
        _minimizeToTray = _config.MinimizeToTray;
        _autoAccelerate = _config.AutoAccelerateOnStart;
        _startMinimized = _config.StartMinimized;
        _showWindowOnManualLaunch = _config.ShowWindowOnManualLaunch;
        _enableHttpPort80 = _config.EnableHttpPort80;
        _theme = string.Equals(_config.Theme, "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";
        ThemeManager.ApplyPalette(_theme);

        Log.Written += OnLog;

        ToggleCommand = RelayCommand.Async(() => ToggleAsync());
        NavigateCommand = new RelayCommand(p => SelectedPage = p?.ToString() ?? "home");
        DetectCommand = RelayCommand.Async(DetectAsync);
        PingServicesCommand = RelayCommand.Async(PingServicesAsync);
        ApplyDetectedCommand = new RelayCommand(p => { if (p is DetectedProxy d) ApplyDetected(d); });
        ClearLogsCommand = new RelayCommand(() => Logs.Clear());
        OpenLogFolderCommand = new RelayCommand(() => OpenPath(Log.LogDirectory));
        OpenHostsCommand = new RelayCommand(() => OpenPath("notepad.exe", HostsManager.HostsPath));
        OpenDataFolderCommand = new RelayCommand(() => OpenPath(AppPaths.DataDirectory));
        RestoreHostsCommand = new RelayCommand(RestoreHosts);
        RestartAntigravityCommand = RelayCommand.Async(RestartAntigravityAsync);
        ResetStatsCommand = new RelayCommand(() => { _server.ResetStats(); _lastUp = _lastDown = 0; HostStats.Clear(); ResetTrafficHistory(seedZero: IsAccelerating); });
        ToggleGroupExpandCommand = new RelayCommand(p => { if (p is DomainGroupViewModel g) g.IsExpanded = !g.IsExpanded; });
        ToggleServiceExpandCommand = new RelayCommand(p => { if (p is DomainServiceViewModel s) s.IsExpanded = !s.IsExpanded; });
        SelectAllServiceGroupsCommand = new RelayCommand(p => { if (p is DomainServiceViewModel s) s.SelectAllGroups(); });
        ResetServiceGroupsCommand = new RelayCommand(p => { if (p is DomainServiceViewModel s) s.ResetDefaultGroups(); });
        ExpandAllServicesCommand = new RelayCommand(() => { foreach (var s in FilteredServices) s.IsExpanded = true; });
        CollapseAllServicesCommand = new RelayCommand(() => { foreach (var s in FilteredServices) s.IsExpanded = false; });
        ToggleThemeCommand = new RelayCommand(() => Theme = IsDarkTheme ? "light" : "dark");

        UpdateGeoSiteCommand = RelayCommand.Async(UpdateGeoSiteAsync);
        ImportGeoSiteFileCommand = RelayCommand.Async(ImportGeoSiteFileAsync);
        AddCatalogEntryCommand = new RelayCommand(p => { if (p is CatalogSearchItemViewModel item) AddCatalogEntry(item); });
        RemoveCatalogEntryCommand = new RelayCommand(p => { if (p is CatalogSearchItemViewModel item) RemoveCatalogEntry(item); });
        AddQuickDomainServiceCommand = new RelayCommand(AddQuickDomainService);
        RemoveServiceCommand = new RelayCommand(p => { if (p is DomainServiceViewModel svc) RemoveService(svc); });
        ToggleCatalogItemExpandCommand = new RelayCommand(p => { if (p is CatalogSearchItemViewModel item) item.IsExpanded = !item.IsExpanded; });
        ApplyQuickTagCommand = new RelayCommand(p =>
        {
            if (p is string tag)
            {
                _searchQuery = tag;
                OnPropertyChanged(nameof(SearchQuery));
                ScheduleCatalogSearch(immediate: true);
            }
        });
        ClearSearchCommand = new RelayCommand(() =>
        {
            _searchQuery = "";
            OnPropertyChanged(nameof(SearchQuery));
            ScheduleCatalogSearch(immediate: true);
        });

        _geoSiteCatalog.LoadBuiltIn();
        UpdateCatalogStatus();
        ScheduleCatalogSearch(immediate: true);
        if (File.Exists(AppPaths.GeoSiteCacheFile))
            _ = LoadGeoSiteCacheAsync();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => RefreshStats();
        _timer.Start();

        _loading = false;
        UpdateSummary();
        _ = SyncAutoStartStateAsync();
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

    private string _selectedCategory = "all";
    public string SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (Set(ref _selectedCategory, value))
            {
                UpdateCategoryVisibility();
                OnPropertyChanged(nameof(FilteredServices));
            }
        }
    }

    private void UpdateCategoryVisibility()
    {
        bool showAll = string.Equals(_selectedCategory, "all", StringComparison.OrdinalIgnoreCase);
        foreach (var s in Services)
            s.IsVisibleInCategory = showAll || string.Equals(s.CategoryId, _selectedCategory, StringComparison.OrdinalIgnoreCase);
    }

    public ObservableCollection<DomainServiceViewModel> Services { get; } = new();
    public IEnumerable<DomainServiceViewModel> FilteredServices =>
        string.Equals(_selectedCategory, "all", StringComparison.OrdinalIgnoreCase)
            ? Services
            : Services.Where(s => string.Equals(s.CategoryId, _selectedCategory, StringComparison.OrdinalIgnoreCase));

    public ObservableCollection<DomainGroupViewModel> Groups { get; } = new();

    // ===================== 规则库（GeoSite） =====================
    private string _catalogStatusText = "";
    private string _catalogDetailText = "";
    private bool _isUpdatingCatalog;
    private bool _isCatalogError;
    private string _searchQuery = "";
    private string _searchStatsText = "";
    private bool _canQuickAddDomain;
    private string _quickAddDomainHost = "";
    private string _quickAddDomainText = "";
    private CancellationTokenSource? _searchCts;
    private IReadOnlyList<CatalogSearchItemViewModel> _searchResults = Array.Empty<CatalogSearchItemViewModel>();

    public string CatalogStatusText { get => _catalogStatusText; private set => Set(ref _catalogStatusText, value); }
    public string CatalogDetailText { get => _catalogDetailText; private set => Set(ref _catalogDetailText, value); }
    public bool IsUpdatingCatalog
    {
        get => _isUpdatingCatalog;
        private set
        {
            if (Set(ref _isUpdatingCatalog, value))
                OnPropertyChanged(nameof(UpdateCatalogButtonText));
        }
    }
    public string UpdateCatalogButtonText => IsUpdatingCatalog ? "更新中…" : "更新 v2fly 规则库";
    public bool IsCatalogError { get => _isCatalogError; private set => Set(ref _isCatalogError, value); }

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (Set(ref _searchQuery, value))
                ScheduleCatalogSearch(immediate: false);
        }
    }

    public IReadOnlyList<CatalogSearchItemViewModel> SearchResults
    {
        get => _searchResults;
        private set => Set(ref _searchResults, value);
    }
    public string SearchStatsText { get => _searchStatsText; private set => Set(ref _searchStatsText, value); }
    public IReadOnlyList<string> QuickSearchTags => GeoSiteCatalog.DefaultQuickTags;
    public bool CanQuickAddDomain { get => _canQuickAddDomain; private set => Set(ref _canQuickAddDomain, value); }
    public string QuickAddDomainHost { get => _quickAddDomainHost; private set => Set(ref _quickAddDomainHost, value); }
    public string QuickAddDomainText { get => _quickAddDomainText; private set => Set(ref _quickAddDomainText, value); }

    // ===================== 统计 =====================
    public const int TrafficHistoryCapacity = 60;
    private readonly List<TrafficSample> _trafficHistory = new(TrafficHistoryCapacity);
    private int _trafficHistoryVersion;
    private string _trafficPeakText = "0 B/s";
    private string _upSpeed = "0 B/s", _downSpeed = "0 B/s", _totalTraffic = "0 B";
    private int _activeConnections;
    private long _totalConnections;
    public IReadOnlyList<TrafficSample> TrafficHistory => _trafficHistory;
    public int TrafficHistoryVersion { get => _trafficHistoryVersion; private set => Set(ref _trafficHistoryVersion, value); }
    public string TrafficPeakText { get => _trafficPeakText; private set => Set(ref _trafficPeakText, value); }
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
    public bool IsDetecting
    {
        get => _isDetecting;
        private set
        {
            if (Set(ref _isDetecting, value))
                OnPropertyChanged(nameof(DetectButtonText));
        }
    }
    public string DetectButtonText => IsDetecting ? "检测中…" : "自动检测本地代理";
    public string DetectText { get => _detectText; private set => Set(ref _detectText, value); }
    public ObservableCollection<DetectedProxy> DetectedProxies { get; } = new();

    private bool _isPinging;
    private CancellationTokenSource? _pingCts;
    private ServicePingState _customPingState = ServicePingState.None;
    private long? _customPingMs;
    private string _customPingText = "";
    private string _customPingDetail = "";

    public bool IsPinging { get => _isPinging; private set => Set(ref _isPinging, value); }
    public ServicePingState CustomPingState
    {
        get => _customPingState;
        private set
        {
            if (Set(ref _customPingState, value))
            {
                OnPropertyChanged(nameof(HasCustomPingBadge));
                OnPropertyChanged(nameof(CustomPingLevel));
            }
        }
    }
    public long? CustomPingMs
    {
        get => _customPingMs;
        private set
        {
            if (Set(ref _customPingMs, value))
                OnPropertyChanged(nameof(CustomPingLevel));
        }
    }
    public string CustomPingText { get => _customPingText; private set => Set(ref _customPingText, value); }
    public string CustomPingDetail { get => _customPingDetail; private set => Set(ref _customPingDetail, value); }
    public bool HasCustomPingBadge => _customPingState != ServicePingState.None;
    public string CustomPingLevel => _customPingState switch
    {
        ServicePingState.None => "none",
        ServicePingState.Testing => "testing",
        ServicePingState.Success => _customPingMs switch
        {
            < 300 => "good",
            < 800 => "warn",
            _ => "bad"
        },
        _ => "bad"
    };

    // ===================== 设置 =====================
    private bool _autoStartOnBoot, _isAutoStartBusy, _autoStartToggledByUser;
    private CancellationTokenSource? _startWaitCts;
    private bool _minimizeToTray, _autoAccelerate, _startMinimized, _showWindowOnManualLaunch, _enableHttpPort80;

    public bool CanToggleAutoStart => !_isAutoStartBusy;
    public bool AutoStartOnBoot
    {
        get => _autoStartOnBoot;
        set
        {
            if (_autoStartOnBoot == value || _isAutoStartBusy) return;
            _autoStartToggledByUser = true;
            if (Set(ref _autoStartOnBoot, value) && !_loading)
                _ = ApplyAutoStartAsync(value);
        }
    }

    public bool MinimizeToTray { get => _minimizeToTray; set { if (Set(ref _minimizeToTray, value)) SaveSettings(); } }
    public bool AutoAccelerateOnStart { get => _autoAccelerate; set { if (Set(ref _autoAccelerate, value)) SaveSettings(); } }
    public bool StartMinimized { get => _startMinimized; set { if (Set(ref _startMinimized, value)) SaveSettings(); } }
    public bool ShowWindowOnManualLaunch { get => _showWindowOnManualLaunch; set { if (Set(ref _showWindowOnManualLaunch, value)) SaveSettings(); } }
    public bool EnableHttpPort80 { get => _enableHttpPort80; set { if (Set(ref _enableHttpPort80, value)) SaveSettings(); } }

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
    public RelayCommand PingServicesCommand { get; }
    public RelayCommand ApplyDetectedCommand { get; }
    public RelayCommand ClearLogsCommand { get; }
    public RelayCommand OpenLogFolderCommand { get; }
    public RelayCommand OpenHostsCommand { get; }
    public RelayCommand OpenDataFolderCommand { get; }
    public RelayCommand RestoreHostsCommand { get; }
    public RelayCommand RestartAntigravityCommand { get; }
    public RelayCommand ResetStatsCommand { get; }
    public RelayCommand ToggleGroupExpandCommand { get; }
    public RelayCommand ToggleServiceExpandCommand { get; }
    public RelayCommand SelectAllServiceGroupsCommand { get; }
    public RelayCommand ResetServiceGroupsCommand { get; }
    public RelayCommand ExpandAllServicesCommand { get; }
    public RelayCommand CollapseAllServicesCommand { get; }
    public RelayCommand ToggleThemeCommand { get; }
    public RelayCommand UpdateGeoSiteCommand { get; }
    public RelayCommand ImportGeoSiteFileCommand { get; }
    public RelayCommand AddCatalogEntryCommand { get; }
    public RelayCommand RemoveCatalogEntryCommand { get; }
    public RelayCommand AddQuickDomainServiceCommand { get; }
    public RelayCommand RemoveServiceCommand { get; }
    public RelayCommand ToggleCatalogItemExpandCommand { get; }
    public RelayCommand ApplyQuickTagCommand { get; }
    public RelayCommand ClearSearchCommand { get; }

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
        CancelAndClearPings();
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
        _config.AutoStartOnBoot = _autoStartOnBoot;
        _config.MinimizeToTray = _minimizeToTray;
        _config.AutoAccelerateOnStart = _autoAccelerate;
        _config.StartMinimized = _startMinimized;
        _config.ShowWindowOnManualLaunch = _showWindowOnManualLaunch;
        _config.EnableHttpPort80 = _enableHttpPort80;
        _config.Theme = _theme;
        _config.Save();
    }

    private async Task SyncAutoStartStateAsync()
    {
        try
        {
            bool actualEnabled = await Task.Run(() => AutoStartManager.SyncExecutablePathIfEnabled());
            if (!_autoStartToggledByUser && !_isAutoStartBusy && _autoStartOnBoot != actualEnabled)
            {
                _autoStartOnBoot = actualEnabled;
                OnPropertyChanged(nameof(AutoStartOnBoot));
                _config.AutoStartOnBoot = actualEnabled;
                _config.Save();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"检查开机自启状态失败：{ex.Message}");
        }
    }

    private async Task ApplyAutoStartAsync(bool enable)
    {
        _isAutoStartBusy = true;
        OnPropertyChanged(nameof(CanToggleAutoStart));
        try
        {
            await Task.Run(() =>
            {
                if (enable) AutoStartManager.Enable();
                else AutoStartManager.Disable();
            });
            _config.AutoStartOnBoot = enable;
            _config.Save();
            if (enable) Log.Success("已开启开机自动启动");
            else Log.Info("已关闭开机自动启动");
        }
        catch (Exception ex)
        {
            _autoStartOnBoot = !enable;
            OnPropertyChanged(nameof(AutoStartOnBoot));
            Log.Error($"{(enable ? "开启" : "关闭")}开机自启失败：{ex.Message}");
            MessageBox.Show($"设置开机自启失败：\n{ex.Message}",
                "DeltaProxy", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _isAutoStartBusy = false;
            OnPropertyChanged(nameof(CanToggleAutoStart));
        }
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
        SummaryText = $"已启用 {Services.Count(s => s.IsEnabled)}/{Services.Count} 个服务（{Groups.Count(g => g.IsEnabled)} 个子项） · 共 {count} 个域名";
    }

    public async Task ToggleAsync(int waitForProxySeconds = 0)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            if (IsAccelerating) await StopAsync();
            else await StartAsync(waitForProxySeconds);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task StartAsync(int waitForProxySeconds = 0)
    {
        var proxy = BuildProxy();
        if (proxy is null)
        {
            Fail("代理配置无效", "请在「设置」中填写正确的代理地址和端口");
            SelectedPage = "settings";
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

        bool proxyReady = await UpstreamConnector.IsPortOpenAsync(proxy.Host, proxy.Port, 1500);
        if (!proxyReady && waitForProxySeconds > 0)
        {
            _startWaitCts?.Cancel();
            _startWaitCts?.Dispose();
            using var waitCts = new CancellationTokenSource();
            _startWaitCts = waitCts;
            StatusDetail = $"开机自启中，正在等待本地代理 {proxy.Host}:{proxy.Port} 就绪…";
            var deadline = DateTime.UtcNow.AddSeconds(waitForProxySeconds);
            try
            {
                while (!waitCts.IsCancellationRequested && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(1500, waitCts.Token);
                    proxyReady = await UpstreamConnector.IsPortOpenAsync(proxy.Host, proxy.Port, 1500);
                    if (proxyReady) break;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                if (ReferenceEquals(_startWaitCts, waitCts))
                    _startWaitCts = null;
            }
        }

        if (!proxyReady)
        {
            Fail("无法连接本地代理", $"{proxy.Display} 未响应，请确认 Clash / v2rayN 等代理软件已启动，或在「设置」中点击「自动检测」");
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
        ResetTrafficHistory(seedZero: true);
        IsStatusError = false;
        IsAccelerating = true;
        StatusText = "加速中";
        StatusDetail = $"已接管 {hosts.Count} 个域名 → {proxy.Display}，若目标客户端已在运行建议重启以生效";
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
        try { _startWaitCts?.Cancel(); } catch { }
        try { _pingCts?.Cancel(); } catch { }
        try { _timer.Stop(); } catch { }
        try { if (_server.IsRunning || HostsManager.HasEntries()) HostsManager.Restore(); } catch { }
        try { _server.Stop(); } catch { }
    }

    private void RefreshStats()
    {
        long up = Interlocked.Read(ref _server.BytesUp);
        long down = Interlocked.Read(ref _server.BytesDown);
        long upDelta = Math.Max(0, up - _lastUp);
        long downDelta = Math.Max(0, down - _lastDown);
        UpSpeed = FormatBytes(upDelta) + "/s";
        DownSpeed = FormatBytes(downDelta) + "/s";
        _lastUp = up;
        _lastDown = down;
        TotalTraffic = FormatBytes(up + down);
        ActiveConnections = _server.ActiveConnections;
        TotalConnections = Interlocked.Read(ref _server.TotalConnections);

        if (IsAccelerating)
            RecordTrafficSample(downDelta, upDelta);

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

    internal void ResetTrafficHistory(bool seedZero = false)
    {
        _trafficHistory.Clear();
        if (seedZero)
            _trafficHistory.Add(new TrafficSample(DateTime.Now, 0, 0));
        TrafficPeakText = "0 B/s";
        TrafficHistoryVersion++;
    }

    internal void RecordTrafficSample(long downBytesPerSec, long upBytesPerSec)
    {
        long safeDown = Math.Max(0, downBytesPerSec);
        long safeUp = Math.Max(0, upBytesPerSec);
        _trafficHistory.Add(new TrafficSample(DateTime.Now, safeDown, safeUp));
        while (_trafficHistory.Count > TrafficHistoryCapacity)
            _trafficHistory.RemoveAt(0);

        long peak = 0;
        for (int i = 0; i < _trafficHistory.Count; i++)
        {
            var s = _trafficHistory[i];
            if (s.DownBytesPerSec > peak) peak = s.DownBytesPerSec;
            if (s.UpBytesPerSec > peak) peak = s.UpBytesPerSec;
        }

        TrafficPeakText = FormatBytes(peak) + "/s";
        TrafficHistoryVersion++;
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

    private void CancelAndClearPings()
    {
        try { _pingCts?.Cancel(); } catch { }
        foreach (var s in Services) s.ClearPing();
        ClearCustomPing();
    }

    private void ClearCustomPing()
    {
        CustomPingMs = null;
        CustomPingText = "";
        CustomPingDetail = "";
        CustomPingState = ServicePingState.None;
    }

    private async Task PingServicesAsync()
    {
        var proxy = BuildProxy();
        if (proxy is null)
        {
            Fail("代理配置无效", "请在「设置」中填写正确的代理地址和端口");
            Log.Error("Ping 测速失败：代理配置无效");
            return;
        }

        _pingCts?.Cancel();
        _pingCts?.Dispose();
        var cts = new CancellationTokenSource();
        _pingCts = cts;
        var ct = cts.Token;

        IsStatusError = false;
        IsPinging = true;

        var targets = Services
            .Select(s => (Service: s, Host: s.PickProbeHost()))
            .Where(t => !string.IsNullOrEmpty(t.Host))
            .Select(t => (t.Service, Host: t.Host!))
            .ToList();

        var customHost = ParseCustomHosts().FirstOrDefault();

        foreach (var (svc, host) in targets)
            svc.SetPingTesting(host);

        if (!string.IsNullOrEmpty(customHost))
        {
            CustomPingMs = null;
            CustomPingText = "";
            CustomPingDetail = $"正在通过代理测试 {customHost} …";
            CustomPingState = ServicePingState.Testing;
        }
        else
        {
            ClearCustomPing();
        }

        try
        {
            bool proxyReady = await UpstreamConnector.IsPortOpenAsync(proxy.Host, proxy.Port, 1500);
            if (ct.IsCancellationRequested) return;

            if (!proxyReady)
            {
                var err = $"无法连接本地代理 {proxy.Display}";
                foreach (var (svc, host) in targets)
                    svc.SetPingFailed(host, err, isTimeout: false);
                if (!string.IsNullOrEmpty(customHost))
                {
                    CustomPingMs = null;
                    CustomPingText = "失败";
                    CustomPingDetail = $"{customHost} · {err}";
                    CustomPingState = ServicePingState.Failed;
                }
                Log.Error($"Ping 测速失败：{err}");
                return;
            }

            int total = targets.Count + (string.IsNullOrEmpty(customHost) ? 0 : 1);
            int okCount = 0;
            using var gate = new SemaphoreSlim(6);

            var tasks = targets.Select(async t =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    var (ok, msg, ms) = await ProxyTools.TestAsync(proxy, t.Host, timeoutMs: 8000, ct);
                    if (ct.IsCancellationRequested) return;
                    if (ok)
                    {
                        t.Service.SetPingSuccess(t.Host, ms, msg);
                        Interlocked.Increment(ref okCount);
                    }
                    else
                    {
                        t.Service.SetPingFailed(t.Host, msg, msg.Contains("超时", StringComparison.Ordinal));
                    }
                }
                catch (OperationCanceledException)
                {
                    // 已被新一次测速或代理变更取消
                }
                finally
                {
                    gate.Release();
                }
            }).ToList();

            if (!string.IsNullOrEmpty(customHost))
            {
                var ch = customHost;
                tasks.Add(Task.Run(async () =>
                {
                    await gate.WaitAsync(ct);
                    try
                    {
                        var (ok, msg, ms) = await ProxyTools.TestAsync(proxy, ch, timeoutMs: 8000, ct);
                        if (ct.IsCancellationRequested) return;
                        Application.Current?.Dispatcher.Invoke(() =>
                        {
                            if (ct.IsCancellationRequested) return;
                            if (ok)
                            {
                                CustomPingMs = ms;
                                CustomPingText = $"{ms} ms";
                                CustomPingDetail = $"{ch} · {msg} · {ms} ms";
                                CustomPingState = ServicePingState.Success;
                                Interlocked.Increment(ref okCount);
                            }
                            else
                            {
                                CustomPingMs = null;
                                CustomPingText = msg.Contains("超时", StringComparison.Ordinal) ? "超时" : "失败";
                                CustomPingDetail = $"{ch} · {msg}";
                                CustomPingState = ServicePingState.Failed;
                            }
                        });
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    finally
                    {
                        gate.Release();
                    }
                }, ct));
            }

            await Task.WhenAll(tasks);
            if (!ct.IsCancellationRequested && total > 0)
                Log.Info($"代理测速完成：{okCount}/{total} 项连通（{proxy.Display}）");
        }
        finally
        {
            if (ReferenceEquals(_pingCts, cts))
            {
                _pingCts = null;
                cts.Dispose();
                IsPinging = false;
            }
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

    private string? EnsureAntigravityPath()
    {
        var exe = AntigravityLauncher.FindExecutable(_config.AntigravityPath);
        if (exe is null)
        {
            var dlg = new OpenFileDialog
            {
                Title = "选择 Antigravity.exe",
                Filter = "Antigravity|Antigravity.exe|可执行文件|*.exe",
            };
            if (dlg.ShowDialog() != true)
            {
                Log.Warn("未选择 Antigravity.exe，已取消重启");
                return null;
            }
            exe = dlg.FileName;
        }
        if (exe != _config.AntigravityPath)
        {
            _config.AntigravityPath = exe;
            _config.Save();
        }
        return exe;
    }

    private bool ConfirmClose()
    {
        if (!AntigravityLauncher.IsRunning()) return true;
        var r = MessageBox.Show("Antigravity 正在运行，需要先关闭它。\n请确认已保存所有工作，是否继续？",
            "DeltaProxy", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        return r == MessageBoxResult.OK;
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

    // ===================== 规则库与动态服务管理 =====================

    private void AddServiceDefinition(DomainServiceDefinition svcDef, bool isRemovable, string? sourceTag)
    {
        var childVms = new List<DomainGroupViewModel>(svcDef.Groups.Count);
        foreach (var def in svcDef.Groups)
        {
            var enabled = _config.Groups.TryGetValue(def.Id, out var e) ? e : def.DefaultEnabled;
            var gvm = new DomainGroupViewModel(this, def, enabled);
            Groups.Add(gvm);
            childVms.Add(gvm);
        }
        var svm = new DomainServiceViewModel(this, svcDef, childVms, isRemovable, sourceTag);
        foreach (var gvm in childVms) gvm.Service = svm;
        Services.Add(svm);
        UpdateCategoryVisibility();
    }

    private bool IsServiceIdAdded(string serviceId) =>
        Services.Any(s => string.Equals(s.Id, serviceId, StringComparison.OrdinalIgnoreCase));

    private void UpdateCatalogStatus(string? customDetail = null, bool isError = false)
    {
        IsCatalogError = isError;
        CatalogStatusText = _geoSiteCatalog.SourceSummary;
        if (!string.IsNullOrEmpty(customDetail))
        {
            CatalogDetailText = customDetail;
        }
        else if (_geoSiteCatalog.LastUpdated is { } dt)
        {
            CatalogDetailText = $"本地缓存更新时间：{dt:yyyy-MM-dd HH:mm:ss}（%APPDATA%\\DeltaProxy\\dlc.dat）";
        }
        else
        {
            CatalogDetailText = "当前使用内置离线精选库；点击「更新 v2fly 规则库」可拉取完整社区规则（1,400+ 网站与软件）";
        }
    }

    private async Task LoadGeoSiteCacheAsync()
    {
        try
        {
            await Task.Run(() => _geoSiteCatalog.LoadFromCacheOrBuiltIn());
            UpdateCatalogStatus();
            ScheduleCatalogSearch(immediate: true);
        }
        catch (Exception ex)
        {
            Log.Warn($"异步加载规则库缓存失败：{ex.Message}");
        }
    }

    private void ScheduleCatalogSearch(bool immediate = false)
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _searchCts = cts;

        var query = _searchQuery;
        RefreshQuickAddState();
        _ = RunCatalogSearchAsync(query, immediate, cts.Token);
    }

    private async Task RunCatalogSearchAsync(string query, bool immediate, CancellationToken ct)
    {
        try
        {
            if (!immediate)
                await Task.Delay(120, ct);

            var (items, totalMatched) = await Task.Run(() => _geoSiteCatalog.Search(query, limit: 40, ct), ct);
            if (ct.IsCancellationRequested) return;

            var addedIds = Services
                .Select(s => s.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var vms = new List<CatalogSearchItemViewModel>(items.Count);
            foreach (var match in items)
            {
                var id = $"geosite:{match.Entry.Tag.ToLowerInvariant()}";
                vms.Add(new CatalogSearchItemViewModel(match, addedIds.Contains(id)));
            }

            SearchResults = vms;
            SearchStatsText = string.IsNullOrWhiteSpace(query)
                ? $"热门推荐 · 显示 {items.Count} / {totalMatched} 个可用规则（支持中文名、服务名、域名反查）"
                : $"匹配到 {totalMatched} 个结果" + (totalMatched > items.Count ? $"（显示前 {items.Count} 个）" : "");
        }
        catch (OperationCanceledException)
        {
            // 新输入已取消当前搜索
        }
    }

    private void RefreshCatalogAddedStates()
    {
        foreach (var item in SearchResults)
            item.IsAdded = IsServiceIdAdded($"geosite:{item.Tag.ToLowerInvariant()}");
        RefreshQuickAddState();
    }

    private void RefreshQuickAddState()
    {
        var host = DomainCatalog.NormalizeHost(_searchQuery ?? "");
        bool valid = !string.IsNullOrWhiteSpace(host) && DomainCatalog.IsValidHost(host);
        if (valid && !IsServiceIdAdded($"custom:{host}"))
        {
            CanQuickAddDomain = true;
            QuickAddDomainHost = host;
            QuickAddDomainText = $"直接将 \"{host}\" 添加为自定义加速服务（自动补充 www 子域）";
        }
        else
        {
            CanQuickAddDomain = false;
            QuickAddDomainHost = "";
            QuickAddDomainText = "";
        }
    }

    private async Task UpdateGeoSiteAsync()
    {
        if (IsUpdatingCatalog) return;
        IsUpdatingCatalog = true;
        UpdateCatalogStatus("正在下载最新 v2fly/domain-list-community 规则库（优先通过本地代理）…", isError: false);
        try
        {
            var proxy = BuildProxy();
            var (entryCount, ruleCount, usedUrl) = await _geoSiteCatalog.DownloadLatestAsync(proxy, CancellationToken.None);
            UpdateCatalogStatus($"更新成功：{entryCount} 个服务（{ruleCount:N0} 条规则），来源：{usedUrl}", isError: false);
            Log.Success($"v2fly GeoSite 规则库已更新：{entryCount} 个服务，{ruleCount:N0} 条规则");
            ScheduleCatalogSearch(immediate: true);
        }
        catch (Exception ex)
        {
            UpdateCatalogStatus($"更新失败：{ex.Message}", isError: true);
            Log.Error($"更新 v2fly 规则库失败：{ex.Message}");
        }
        finally
        {
            IsUpdatingCatalog = false;
        }
    }

    private async Task ImportGeoSiteFileAsync()
    {
        var dlg = new OpenFileDialog
        {
            Title = "导入 GeoSite 规则文件（dlc.dat / geosite.dat 或 domain-list-community 文本文件）",
            Filter = "GeoSite 规则文件 (*.dat;*.txt;*)|*.dat;*.txt;*.*",
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            var (isDat, count, singleEntry) = await _geoSiteCatalog.ImportFileAsync(dlg.FileName);
            if (isDat)
            {
                UpdateCatalogStatus($"已导入本地 GeoSite 数据库：{count} 个服务（{_geoSiteCatalog.TotalRuleCount:N0} 条规则）", isError: false);
                Log.Success($"已导入本地 GeoSite 数据库：{dlg.FileName}（{count} 个服务）");
                ScheduleCatalogSearch(immediate: true);
            }
            else if (singleEntry is not null)
            {
                var svcCfg = GeoSiteCatalog.BuildUserService(singleEntry);
                if (svcCfg.Groups.Count == 0)
                {
                    Log.Warn($"规则文件 {Path.GetFileName(dlg.FileName)} 中没有可用的合法域名");
                    UpdateCatalogStatus($"导入的规则文件 {Path.GetFileName(dlg.FileName)} 中没有可用的合法域名", isError: true);
                    return;
                }
                AddOrReplaceUserService(svcCfg);
                UpdateCatalogStatus($"已从文本规则导入服务：{svcCfg.Name}", isError: false);
            }
        }
        catch (Exception ex)
        {
            UpdateCatalogStatus($"导入规则失败：{ex.Message}", isError: true);
            Log.Error($"导入规则文件失败：{ex.Message}");
        }
    }

    private void AddCatalogEntry(CatalogSearchItemViewModel item)
    {
        if (item.IsAdded)
        {
            RemoveCatalogEntry(item);
            return;
        }

        if (item.TotalUsableHosts > 1500)
        {
            var r = MessageBox.Show(
                $"「{item.DisplayName}」包含 {item.TotalUsableHosts:N0} 个域名，写入系统 hosts 后条目较多，可能会略微增加系统 DNS 解析开销。\n\n确定要添加到加速列表吗？",
                "DeltaProxy",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning);
            if (r != MessageBoxResult.OK) return;
        }

        var cfg = GeoSiteCatalog.BuildUserService(item.Entry);
        if (cfg.Groups.Count == 0)
        {
            Log.Warn($"规则 {item.Tag} 中没有可写入 hosts 的有效域名");
            return;
        }

        AddOrReplaceUserService(cfg);
    }

    private void RemoveCatalogEntry(CatalogSearchItemViewModel item)
    {
        var id = $"geosite:{item.Tag.ToLowerInvariant()}";
        var svc = Services.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
        if (svc is not null) RemoveService(svc);
    }

    private void AddQuickDomainService()
    {
        if (!CanQuickAddDomain || string.IsNullOrWhiteSpace(QuickAddDomainHost)) return;
        var cfg = GeoSiteCatalog.BuildQuickDomainService(QuickAddDomainHost);
        AddOrReplaceUserService(cfg);
        SearchQuery = "";
    }

    private void AddOrReplaceUserService(UserServiceConfig cfg)
    {
        var existingSvc = Services.FirstOrDefault(s => string.Equals(s.Id, cfg.Id, StringComparison.OrdinalIgnoreCase));
        if (existingSvc is not null)
        {
            RemoveService(existingSvc);
        }

        _config.UserServices.Add(cfg);
        AddServiceDefinition(cfg.ToDefinition(), isRemovable: true, sourceTag: cfg.SourceTag);

        UpdateCategoryVisibility();
        OnPropertyChanged(nameof(FilteredServices));
        RefreshCatalogAddedStates();
        OnGroupsChanged();

        var hostCount = cfg.Groups.Where(g => g.DefaultEnabled).SelectMany(g => g.Hosts).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        Log.Success($"已添加加速服务：{cfg.Name}（默认启用 {hostCount} 个域名）");
    }

    private void RemoveService(DomainServiceViewModel svc)
    {
        if (!svc.IsRemovable) return;

        foreach (var g in svc.Groups.ToList())
        {
            Groups.Remove(g);
            _config.Groups.Remove(g.Id);
        }

        Services.Remove(svc);
        _config.UserServices.RemoveAll(u => string.Equals(u.Id, svc.Id, StringComparison.OrdinalIgnoreCase));

        OnPropertyChanged(nameof(FilteredServices));
        RefreshCatalogAddedStates();
        OnGroupsChanged();
        Log.Info($"已移除加速服务：{svc.Name}");
    }
}
