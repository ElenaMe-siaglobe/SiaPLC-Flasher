/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using SiaFlasher.Models;
using SiaFlasher.Services;

namespace SiaFlasher.ViewModels;

public enum FlasherRunState
{
    Idle,
    Monitor,
    Flashing,
}

public sealed class MainViewModel : ObservableObject, IDisposable
{
    public const string ProgramId = "SiaPLC-Flasher";

    private readonly IConfigService _config;
    private readonly IWifiPrivateStore _wifiStore;
    private readonly ISerialPortDiscovery _portDiscovery;
    private readonly ISerialMonitor _monitor;
    private readonly IFlashService _flash;
    private readonly INvsImageBuilder _nvs;
    private readonly IPipeServer _pipe;
    private readonly IAppLogger _log;

    private readonly SemaphoreSlim _opGate = new(1, 1);
    private readonly DispatcherTimer _saveTimer;
    private readonly DispatcherTimer _portsTimer;
    private readonly DispatcherTimer _pipePulseTimer;

    private IClipboardService? _clipboard;
    private ILauncherService? _launcher;
    private IFileDialogService? _dialogs;
    private IWindowService? _windows;

    private ThemePalette _theme = ThemeManager.Current;
    private BoardProfile? _selectedBoard;
    private SerialPortInfo? _selectedPort;
    private int _selectedFlashBaud;
    private int _selectedMonitorBaud;
    private string _firmwarePath = "";
    private bool _forceFileSet;
    private string _imageSummary = Localization.T("ui.firmware_not_selected");
    private string _zipStatusText = "";
    private string _zipSavedFolder = "";
    private string _planError = "";
    private bool _hasPlanError;
    private FlashPlan? _plan;

    private FlasherRunState _state = FlasherRunState.Idle;
    private double _progressPercent;
    private string _progressTitle = Localization.T("ui.ready_to_flash");
    private string _progressDetail = Localization.T("ui.choose_bin_flash");
    private int _currentStageIndex;
    private bool _isMonitorOpen;
    private string _serialStatusText = Localization.T("ui.monitor_not_connected");
    private bool _autoScroll;

    private string _boardIp = "";
    private bool _hasBoardIp;
    private string _copyStatusText = "";

    private WifiProfile? _selectedWifiProfile;
    private string _wifiProfileName = "";
    private string _wifiSsid = "";
    private string _knownWifiSsid = "";
    private string _wifiPassword = "";
    private string _wifiStatusRaw = Localization.T("ui.wifi_intro");
    private bool _isWifiBusy;

    private bool _isPipeActive;
    private string _pipeLastCommand = "";
    private int _pipeCommandCount;
    private int _pipeConnections;
    private string _updateStatusKey = "update.status_ready";

    private bool _flashing;
    private bool _monitorDesired;
    private bool _loadingWifiProfile;
    private bool _initializing = true;
    private bool _disposed;
    private Task? _operationTask;
    private bool _lastOpOk;
    private string _lastOpMessage = "";
    private CancellationTokenSource? _operationCts;
    private readonly DateTime _startedAt = DateTime.Now;

    public MainViewModel(
        IConfigService config,
        IWifiPrivateStore wifiStore,
        ISerialPortDiscovery portDiscovery,
        ISerialMonitor monitor,
        IFlashService flash,
        INvsImageBuilder nvs,
        IPipeServer pipe,
        IAppLogger log)
    {
        _config = config;
        _wifiStore = wifiStore;
        _portDiscovery = portDiscovery;
        _monitor = monitor;
        _flash = flash;
        _nvs = nvs;
        _pipe = pipe;
        _log = log;

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            _config.Save();
        };

        _portsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };
        _portsTimer.Tick += (_, _) =>
        {
            if (!_flashing)
            {
                RefreshPorts(initial: false);
            }
        };

        _pipePulseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        _pipePulseTimer.Tick += (_, _) =>
        {
            _pipePulseTimer.Stop();
            IsPipeActive = false;
        };

        AppVersion = ReadVersion();
        _pipe.Activity += OnPipeActivity;
        _pipe.ConnectionsChanged += count =>
        {
            Dispatcher.UIThread.Post(() => PipeConnections = count);
        };
        _monitor.LineReceived += OnMonitorLine;
        _monitor.StateChanged += OnMonitorStateChanged;

        FlashCommand = new AsyncRelayCommand(() => StartFlashOperation(), () => !_flashing && SelectedPort is not null && _plan is not null);
        FormatBoardCommand = new AsyncRelayCommand(() => StartFormatOperation(), () => !_flashing && SelectedPort is not null);
        RestartBoardCommand = new AsyncRelayCommand(RestartBoardAsync, () => !_flashing && SelectedPort is not null);
        BrowseFirmwareCommand = new AsyncRelayCommand(BrowseFirmwareAsync);
        PackZipCommand = new AsyncRelayCommand(PackZipAsync, () => !_flashing && _plan is not null);
        RefreshPortsCommand = new RelayCommand(() => RefreshPorts(initial: false));
        CopyIpCommand = new AsyncRelayCommand(CopyIpAsync, () => HasBoardIp);
        OpenPanelCommand = new RelayCommand(OpenPanel, () => HasBoardIp);
        ClearLogCommand = new RelayCommand(() => AppLog.Clear());
        ClearSerialCommand = new RelayCommand(() => SerialLines.Clear());
        ToggleMonitorCommand = new RelayCommand(ToggleMonitor);
        SaveWifiProfileCommand = new RelayCommand(SaveWifiProfile);
        DeleteWifiProfileCommand = new RelayCommand(DeleteWifiProfile, () => SelectedWifiProfile is not null);
        WriteWifiCommand = new AsyncRelayCommand(() => StartWifiOperation(), () => !_flashing && SelectedPort is not null);
        foreach (var palette in ThemeManager.Themes)
        {
            ThemeOptions.Add(new ThemeOptionViewModel(palette, id => ApplyTheme(id, persist: true)));
        }

        ToggleAutoScrollCommand = new RelayCommand(() => AutoScroll = !AutoScroll);
        ToggleHideIpCommand = new RelayCommand(() => HideIp = !HideIp);
        ToggleForceFileSetCommand = new RelayCommand(() => ForceFileSet = !ForceFileSet);
        OpenUrlCommand = new RelayCommand(p => OpenUrl(p as string));
        CheckUpdatesCommand = new RelayCommand(CheckUpdates);
        BuildLanguageOptions();

        foreach (var title in new[]
                 {
                     Localization.T("stage.connect"),
                     Localization.T("stage.erase"),
                     Localization.T("stage.write"),
                     Localization.T("stage.verify"),
                     Localization.T("stage.reboot"),
                 })
        {
            Stages.Add(new StageViewModel(Stages.Count, title, "0" + (Stages.Count + 1)));
        }

        LoadFromConfig();
        _initializing = false;

        _portsTimer.Start();
        _pipe.Start(HandlePipeAsync);
        AddAppLog(Localization.F("log.app_started_fmt", AppVersion, @"\\.\pipe\" + _pipe.PipeName), LogKind.System);
        // COM-порт при запуске не открываем: монитор включает только пользователь.
    }

    public string ProgramTitle => "SiaPLC-Flasher";
    public string AppVersion { get; }
    public string VersionText => "v" + AppVersion;
    public FlasherConfig Config => _config.Config;
    public string ConfigPath => _config.ConfigPath;
    public string WifiPrivatePath => _wifiStore.FilePath;
    public string EsptoolPath => _config.ResolveEsptoolPath();
    public string LogPath => _log.FilePath;
    public string PipeDisplayName => @"\\.\pipe\" + _pipe.PipeName;

    public ObservableCollection<LanguageOption> LanguageOptions { get; } = new();
    public ObservableCollection<BoardProfile> Boards { get; } = new();
    public ObservableCollection<SerialPortInfo> Ports { get; } = new();
    public ObservableCollection<int> FlashBauds { get; } = new();
    public ObservableCollection<int> MonitorBauds { get; } = new();
    public ObservableCollection<StageViewModel> Stages { get; } = new();
    public ObservableCollection<WifiProfile> WifiProfiles { get; } = new();
    public ObservableCollection<LogLineViewModel> AppLog { get; } = new();
    public ObservableCollection<LogLineViewModel> SerialLines { get; } = new();
    public ObservableCollection<ThemeOptionViewModel> ThemeOptions { get; } = new();

    public AsyncRelayCommand FlashCommand { get; }
    public AsyncRelayCommand FormatBoardCommand { get; }
    public AsyncRelayCommand RestartBoardCommand { get; }
    public AsyncRelayCommand BrowseFirmwareCommand { get; }
    public AsyncRelayCommand PackZipCommand { get; }
    public RelayCommand RefreshPortsCommand { get; }
    public AsyncRelayCommand CopyIpCommand { get; }
    public RelayCommand OpenPanelCommand { get; }
    public RelayCommand ClearLogCommand { get; }
    public RelayCommand ClearSerialCommand { get; }
    public RelayCommand ToggleMonitorCommand { get; }
    public RelayCommand SaveWifiProfileCommand { get; }
    public RelayCommand DeleteWifiProfileCommand { get; }
    public AsyncRelayCommand WriteWifiCommand { get; }
    public RelayCommand ToggleAutoScrollCommand { get; }
    public RelayCommand ToggleHideIpCommand { get; }
    public RelayCommand ToggleForceFileSetCommand { get; }
    public RelayCommand OpenUrlCommand { get; }
    public RelayCommand CheckUpdatesCommand { get; }

    public Func<string?, string?, Task<JsonObject>>? CaptureUiHandler { get; set; }
    public Func<string?, string?, string?, Task<JsonObject>>? CaptureSettingsHandler { get; set; }
    public Action? ShowSettingsHandler { get; set; }
    public Action? CloseSettingsHandler { get; set; }
    public Func<bool>? SettingsOpenHandler { get; set; }

    public event Action? SerialScrollRequested;
    public event Action? UiScaleChanged;

    // ------------------------------------------------------------------ theme

    public bool IsHudTheme => _theme.IsHud;
    public string ThemeDisplayName => _theme.DisplayName;
    public string HeaderSubtitle => ThemeText("theme.header_subtitle", l => l.HeaderSubtitle);
    public string ProgressBarFont => _theme.Monospace;
    public string ProgressCardCaption => ThemeText("theme.progress_caption", l => l.ProgressCaption);
    public string IpCardCaption => ThemeText("theme.ip_caption", l => l.IpCaption);
    public string WifiCardCaption => ThemeText("theme.wifi_caption", l => l.WifiCaption);
    public string LogCardTitle => ThemeText("theme.log_title", l => l.LogTitle);
    public string SerialCardCaption => ThemeText("theme.serial_caption", l => l.SerialCaption);
    public string HideIpTooltip => ThemeText("theme.hide_ip_tooltip", l => l.HideIpTooltip);
    public string FooterBrand => Localization.T("footer.brand");
    public string FooterSiteLabel => Localization.T("footer.site_label");
    public string FooterSiteUrl => Localization.T("footer.site_url");
    public string FooterDeveloper => Localization.T("footer.developer");
    public string FooterAuthorLabel => Localization.T("footer.author_label");
    public string FooterAuthorUrl => Localization.T("footer.author_url");
    public string FooterLicense => Localization.T("footer.license");

    public string CurrentLanguage => Localization.Language;
    public string CurrentLanguageName => Localization.LanguageName;

    public string UpdateStatusText => Localization.T(_updateStatusKey);

    public string AboutProgramName => "SiaPLC-Flasher";
    public string AboutVersionText => Localization.F("about.version_fmt", AppVersion);
    public string AboutPurpose => Localization.T("about.purpose");
    public string AboutBrand => Localization.T("about.brand");
    public string AboutSiteLabel => Localization.T("about.site_label");
    public string AboutSiteUrl => Localization.T("about.site_url");
    public string AboutDeveloper => Localization.T("about.developer");
    public string AboutAuthorLabel => Localization.T("about.author_label");
    public string AboutAuthorUrl => Localization.T("about.author_url");
    public string AboutLicense => Localization.T("about.license");

    public double FontSize
    {
        get => _config.Config.FontSize;
        set
        {
            var next = Math.Clamp((int)Math.Round(value), 14, 32);
            if (_config.Config.FontSize == next)
            {
                return;
            }

            _config.Config.FontSize = next;
            ScheduleSave();
            OnPropertyChanged();
            OnPropertyChanged(nameof(FontSizeText));
            NotifyUiScaleChanged();
        }
    }

    public double Zoom
    {
        get => _config.Config.Zoom;
        set
        {
            var next = Math.Clamp(Math.Round(value / 0.05) * 0.05, 0.8, 1.4);
            if (Math.Abs(_config.Config.Zoom - next) < 0.0001)
            {
                return;
            }

            _config.Config.Zoom = next;
            ScheduleSave();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ZoomText));
            NotifyUiScaleChanged();
        }
    }

    public double UiScale => Math.Clamp(_config.Config.Zoom * (_config.Config.FontSize / 20.0), 0.7, 1.7);
    public string FontSizeText => Localization.F("settings.px_fmt", _config.Config.FontSize);
    public string ZoomText => Localization.F("settings.percent_fmt", Math.Round(_config.Config.Zoom * 100));
    public string UiScaleText => Localization.F("settings.scale_effective_fmt", Math.Round(UiScale * 100));

    public bool StartInTray
    {
        get => _config.Config.StartInTray;
        set
        {
            if (_config.Config.StartInTray == value)
            {
                return;
            }

            _config.Config.StartInTray = value;
            ScheduleSave();
            OnPropertyChanged();
        }
    }

    public bool OpenMaximized
    {
        get => _config.Config.OpenMaximized;
        set
        {
            if (_config.Config.OpenMaximized == value)
            {
                return;
            }

            _config.Config.OpenMaximized = value;
            if (_windows is not null)
            {
                _windows.OpenMaximized = value;
            }

            ScheduleSave();
            OnPropertyChanged();
        }
    }

    private ThemeLabels CurrentThemeLabels => _theme.GetLabels(Localization.Language);

    private string ThemeText(string key, Func<ThemeLabels, string> pick)
    {
        var value = pick(CurrentThemeLabels);
        return string.IsNullOrWhiteSpace(value) ? key : value;
    }

    public void ApplyTheme(string themeId, bool persist)
    {
        var resolved = ThemeManager.Resolve(themeId);
        var changed = !string.Equals(_config.Config.Theme, resolved.Id, StringComparison.OrdinalIgnoreCase);
        _theme = resolved;
        ThemeManager.Apply(_theme);
        _config.Config.Theme = _theme.Id;
        if (persist || changed)
        {
            ScheduleSave();
        }

        foreach (var option in ThemeOptions)
        {
            option.IsActive = string.Equals(option.Id, _theme.Id, StringComparison.OrdinalIgnoreCase);
        }

        OnPropertyChanged(nameof(IsHudTheme));
        OnPropertyChanged(nameof(ThemeDisplayName));
        OnPropertyChanged(nameof(HeaderSubtitle));
        OnPropertyChanged(nameof(ProgressBarFont));
        OnPropertyChanged(nameof(ProgressCardCaption));
        OnPropertyChanged(nameof(IpCardCaption));
        OnPropertyChanged(nameof(WifiCardCaption));
        OnPropertyChanged(nameof(LogCardTitle));
        OnPropertyChanged(nameof(SerialCardCaption));
        OnPropertyChanged(nameof(HideIpLabel));
        OnPropertyChanged(nameof(HideIpTooltip));
        OnPropertyChanged(nameof(FooterBrand));
        OnPropertyChanged(nameof(FooterSiteLabel));
        OnPropertyChanged(nameof(FooterSiteUrl));
        OnPropertyChanged(nameof(FooterDeveloper));
        OnPropertyChanged(nameof(FooterAuthorLabel));
        OnPropertyChanged(nameof(FooterAuthorUrl));
        OnPropertyChanged(nameof(FooterLicense));
    }

    public void ApplyThemeForCapture(string? themeId)
    {
        if (!string.IsNullOrWhiteSpace(themeId))
        {
            ApplyTheme(themeId!, persist: true);
        }
    }

    // ------------------------------------------------------------------ language and settings

    private void BuildLanguageOptions()
    {
        LanguageOptions.Clear();
        var preferred = new[] { "ru", "en", "zh" };
        var packs = Localization.Languages;
        var codes = preferred
            .Concat(packs.Select(p => p.Language).Where(c => !preferred.Contains(c, StringComparer.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in codes)
        {
            var code = raw;
            var pack = packs.FirstOrDefault(p => string.Equals(p.Language, code, StringComparison.OrdinalIgnoreCase));
            if (pack is null)
            {
                continue;
            }

            LanguageOptions.Add(new LanguageOption
            {
                Code = pack.Language,
                Name = pack.Name,
                SelectCommand = new RelayCommand(() => SetLanguage(pack.Language, persist: true)),
            });
        }

        UpdateLanguageSelection();
    }

    private void UpdateLanguageSelection()
    {
        foreach (var option in LanguageOptions)
        {
            option.IsActive = string.Equals(option.Code, Localization.Language, StringComparison.OrdinalIgnoreCase);
        }
    }

    public bool SetLanguage(string? code, bool persist)
    {
        if (!Localization.SetLanguage(code))
        {
            return false;
        }

        if (persist)
        {
            _config.Config.Language = Localization.Language;
            ScheduleSave();
        }

        RefreshLocalization();
        return true;
    }

    public void RefreshLocalization()
    {
        UpdateLanguageSelection();
        foreach (var option in ThemeOptions)
        {
            option.RefreshLocalization();
        }

        var stageKeys = new[] { "stage.connect", "stage.erase", "stage.write", "stage.verify", "stage.reboot" };
        for (var i = 0; i < Stages.Count && i < stageKeys.Length; i++)
        {
            Stages[i].SetTitle(Localization.T(stageKeys[i]));
        }

        if (!_flashing)
        {
            ProgressTitle = Localization.T("ui.ready_to_flash");
            RefreshPlan();
        }

        OnPropertyChanged(nameof(CurrentLanguage));
        OnPropertyChanged(nameof(CurrentLanguageName));
        OnPropertyChanged(nameof(HeaderSubtitle));
        OnPropertyChanged(nameof(ProgressCardCaption));
        OnPropertyChanged(nameof(IpCardCaption));
        OnPropertyChanged(nameof(WifiCardCaption));
        OnPropertyChanged(nameof(LogCardTitle));
        OnPropertyChanged(nameof(SerialCardCaption));
        OnPropertyChanged(nameof(ProgressCardCaption));
        OnPropertyChanged(nameof(HideIpLabel));
        OnPropertyChanged(nameof(HideIpTooltip));
        OnPropertyChanged(nameof(FooterBrand));
        OnPropertyChanged(nameof(FooterSiteLabel));
        OnPropertyChanged(nameof(FooterSiteUrl));
        OnPropertyChanged(nameof(FooterDeveloper));
        OnPropertyChanged(nameof(FooterAuthorLabel));
        OnPropertyChanged(nameof(FooterAuthorUrl));
        OnPropertyChanged(nameof(FooterLicense));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(MonitorPortLabel));
        OnPropertyChanged(nameof(MonitorToggleText));
        OnPropertyChanged(nameof(AutoScrollLabel));
        OnPropertyChanged(nameof(WifiSummaryText));
        OnPropertyChanged(nameof(PipeStatusText));
        OnPropertyChanged(nameof(PipeCommandCountText));
        OnPropertyChanged(nameof(UpdateStatusText));
        OnPropertyChanged(nameof(AboutVersionText));
        OnPropertyChanged(nameof(AboutPurpose));
        OnPropertyChanged(nameof(AboutBrand));
        OnPropertyChanged(nameof(AboutSiteLabel));
        OnPropertyChanged(nameof(AboutSiteUrl));
        OnPropertyChanged(nameof(AboutDeveloper));
        OnPropertyChanged(nameof(AboutAuthorLabel));
        OnPropertyChanged(nameof(AboutAuthorUrl));
        OnPropertyChanged(nameof(AboutLicense));
        OnPropertyChanged(nameof(FontSizeText));
        OnPropertyChanged(nameof(ZoomText));
        OnPropertyChanged(nameof(UiScaleText));
        OnPropertyChanged(nameof(ImageSummary));
        OnPropertyChanged(nameof(ProgressDetail));
    }

    private void CheckUpdates()
    {
        var started = UpdateService.Start(silent: false, _log);
        _updateStatusKey = started ? "update.status_started" : "update.status_missing";
        OnPropertyChanged(nameof(UpdateStatusText));
    }

    private void NotifyUiScaleChanged()
    {
        OnPropertyChanged(nameof(UiScale));
        OnPropertyChanged(nameof(UiScaleText));
        UiScaleChanged?.Invoke();
    }

    // ------------------------------------------------------------------ selection

    public BoardProfile? SelectedBoard
    {
        get => _selectedBoard;
        set
        {
            if (SetProperty(ref _selectedBoard, value) && !_initializing)
            {
                if (value is not null)
                {
                    _config.Config.BoardProfile = value.Id;
                }

                ScheduleSave();
                RefreshPlan();
                OnPropertyChanged(nameof(WifiSummaryText));
            }
        }
    }

    public SerialPortInfo? SelectedPort
    {
        get => _selectedPort;
        set
        {
            var oldName = _selectedPort?.PortName ?? "";
            if (SetProperty(ref _selectedPort, value))
            {
                var newName = value?.PortName ?? "";
                if (!_initializing)
                {
                    _config.Config.Port = newName;
                    ScheduleSave();
                    if (!_flashing && !string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase))
                    {
                        if (value is null)
                        {
                            CloseMonitorInternal();
                            SetState(FlasherRunState.Idle);
                        }
                        else if (IsMonitorOpen)
                        {
                            RestartMonitor();
                        }
                    }
                }

                OnPropertyChanged(nameof(MonitorPortLabel));
                RaiseCommandStates();
            }
        }
    }

    public int SelectedFlashBaud
    {
        get => _selectedFlashBaud;
        set
        {
            if (SetProperty(ref _selectedFlashBaud, value) && !_initializing)
            {
                _config.Config.FlashBaud = value;
                ScheduleSave();
            }
        }
    }

    public int SelectedMonitorBaud
    {
        get => _selectedMonitorBaud;
        set
        {
            if (SetProperty(ref _selectedMonitorBaud, value) && !_initializing)
            {
                _config.Config.MonitorBaud = value;
                ScheduleSave();
                OnPropertyChanged(nameof(MonitorPortLabel));
                if (!_flashing && IsMonitorOpen)
                {
                    RestartMonitor();
                }
            }
        }
    }

    public string FirmwarePath
    {
        get => _firmwarePath;
        set
        {
            if (SetProperty(ref _firmwarePath, value ?? ""))
            {
                if (!_initializing)
                {
                    _config.Config.FirmwarePath = _firmwarePath;
                    ScheduleSave();
                    RefreshPlan();
                }
            }
        }
    }

    public bool ForceFileSet
    {
        get => _forceFileSet;
        set
        {
            if (SetProperty(ref _forceFileSet, value) && !_initializing)
            {
                _config.Config.ImageMode = value ? "set" : "auto";
                ScheduleSave();
                RefreshPlan();
            }
        }
    }

    public string ImageSummary
    {
        get => _imageSummary;
        private set => SetProperty(ref _imageSummary, value);
    }

    public string ZipStatusText
    {
        get => _zipStatusText;
        private set
        {
            if (SetProperty(ref _zipStatusText, value))
            {
                OnPropertyChanged(nameof(HasZipStatus));
            }
        }
    }

    public bool HasZipStatus => !string.IsNullOrWhiteSpace(_zipStatusText);

    public string ZipSavedFolder
    {
        get => _zipSavedFolder;
        private set
        {
            if (SetProperty(ref _zipSavedFolder, value))
            {
                OnPropertyChanged(nameof(HasZipSaved));
            }
        }
    }

    public bool HasZipSaved => !string.IsNullOrWhiteSpace(_zipSavedFolder);

    public bool HasPlanError
    {
        get => _hasPlanError;
        private set => SetProperty(ref _hasPlanError, value);
    }

    public string PlanError
    {
        get => _planError;
        private set => SetProperty(ref _planError, value);
    }

    // ------------------------------------------------------------------ state

    public string StateId => _state switch
    {
        FlasherRunState.Monitor => "monitor",
        FlasherRunState.Flashing => "flashing",
        _ => "idle",
    };

    public string StateText => _state switch
    {
        FlasherRunState.Monitor => Localization.T("state.monitor"),
        FlasherRunState.Flashing => Localization.T("state.flashing"),
        _ => Localization.T("state.idle"),
    };

    public bool IsIdleState => _state == FlasherRunState.Idle;
    public bool IsMonitorState => _state == FlasherRunState.Monitor;
    public bool IsFlashingState => _state == FlasherRunState.Flashing;

    private void SetState(FlasherRunState state)
    {
        if (_state == state)
        {
            return;
        }

        _state = state;
        OnPropertyChanged(nameof(StateId));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(IsIdleState));
        OnPropertyChanged(nameof(IsMonitorState));
        OnPropertyChanged(nameof(IsFlashingState));
    }

    public double ProgressPercent
    {
        get => _progressPercent;
        private set
        {
            if (SetProperty(ref _progressPercent, value))
            {
                OnPropertyChanged(nameof(ProgressPercentText));
            }
        }
    }

    public string ProgressPercentText => Math.Round(_progressPercent) + "%";

    public string ProgressTitle
    {
        get => _progressTitle;
        private set => SetProperty(ref _progressTitle, value);
    }

    public string ProgressDetail
    {
        get => _progressDetail;
        private set => SetProperty(ref _progressDetail, value);
    }

    public int CurrentStageIndex
    {
        get => _currentStageIndex;
        private set => SetProperty(ref _currentStageIndex, value);
    }

    public string MonitorPortLabel => SelectedPort is null
        ? Localization.T("port.not_selected")
        : Localization.F("fmt.port_baud", SelectedPort.PortName, SelectedMonitorBaud);

    public bool IsMonitorOpen
    {
        get => _isMonitorOpen;
        private set
        {
            if (SetProperty(ref _isMonitorOpen, value))
            {
                OnPropertyChanged(nameof(MonitorToggleText));
            }
        }
    }

    public string MonitorToggleText => IsMonitorOpen
        ? Localization.T("monitor.close")
        : Localization.T("monitor.open");

    public string SerialStatusText
    {
        get => _serialStatusText;
        private set => SetProperty(ref _serialStatusText, value);
    }

    public bool AutoScroll
    {
        get => _autoScroll;
        set
        {
            if (SetProperty(ref _autoScroll, value))
            {
                OnPropertyChanged(nameof(AutoScrollLabel));
                if (!_initializing)
                {
                    _config.Config.AutoScroll = value;
                    ScheduleSave();
                }
            }
        }
    }

    public string AutoScrollLabel => _autoScroll
        ? Localization.T("autoscroll.on")
        : Localization.T("autoscroll.off");

    // ------------------------------------------------------------------ IP and Wi-Fi

    public bool HasBoardIp
    {
        get => _hasBoardIp;
        private set
        {
            if (SetProperty(ref _hasBoardIp, value))
            {
                OnPropertyChanged(nameof(BoardUrl));
                OnPropertyChanged(nameof(DisplayBoardUrl));
                OnPropertyChanged(nameof(NoBoardIp));
                CopyIpCommand.RaiseCanExecuteChanged();
                OpenPanelCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool NoBoardIp => !HasBoardIp;

    public string BoardIp
    {
        get => _boardIp;
        private set
        {
            if (SetProperty(ref _boardIp, value))
            {
                OnPropertyChanged(nameof(BoardUrl));
                OnPropertyChanged(nameof(DisplayBoardUrl));
            }
        }
    }

    /// <summary>Real board address for copy, dashboard and API.</summary>
    public string BoardUrl => HasBoardIp ? "http://" + BoardIp : "";

    /// <summary>Display address: masked as http://192.168.***.*** when Hide IP is on.</summary>
    public string DisplayBoardUrl => !HasBoardIp
        ? ""
        : "http://" + (HideIp ? BoardLogParser.MaskIp(BoardIp) : BoardIp);

    /// <summary>Header toggle: hide IP with asterisks. Enabled by default.</summary>
    public bool HideIp
    {
        get => _config.Config.HideIp;
        set
        {
            if (_config.Config.HideIp == value)
            {
                return;
            }

            _config.Config.HideIp = value;
            // Сначала перекрашиваем/маскируем строки, потом сообщаем форме:
            // обработчик HideIp перерисовывает текстовые поля из уже обновлённых строк.
            foreach (var line in AppLog)
            {
                line.ApplyMask(value);
            }

            foreach (var line in SerialLines)
            {
                line.ApplyMask(value);
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(HideIpLabel));
            OnPropertyChanged(nameof(DisplayBoardUrl));
            OnPropertyChanged(nameof(WifiSsidDisplay));
            OnPropertyChanged(nameof(WifiStatusText));
            RefreshWifiProfileDisplay();
            if (!string.IsNullOrEmpty(CopyStatusText))
            {
                CopyStatusText = Localization.F("ip.copied_fmt", value ? BoardLogParser.MaskIp(BoardIp) : BoardIp);
            }

            ScheduleSave();
            AddAppLog(value ? Localization.T("log.ip_hidden") : Localization.T("log.ip_shown"), LogKind.Info);
        }
    }

    public string HideIpLabel => HideIp
        ? ThemeText("theme.hide_ip_on", l => l.HideIpOn)
        : ThemeText("theme.hide_ip_off", l => l.HideIpOff);

    private string DisplaySsid(string? ssid) => HideIp ? BoardLogParser.MaskSsid(ssid) : (ssid ?? "").Trim();

    private string MaskSensitiveText(string text)
    {
        if (!HideIp || string.IsNullOrEmpty(text))
        {
            return text;
        }

        var masked = BoardLogParser.MaskIps(text);
        if (!string.IsNullOrWhiteSpace(_wifiSsid))
        {
            masked = BoardLogParser.MaskSsidInText(masked, _wifiSsid);
        }

        if (!string.IsNullOrWhiteSpace(_knownWifiSsid)
            && !string.Equals(_knownWifiSsid, _wifiSsid, StringComparison.Ordinal))
        {
            masked = BoardLogParser.MaskSsidInText(masked, _knownWifiSsid);
        }

        return masked;
    }

    private void RefreshWifiProfileDisplay()
    {
        var stored = _wifiStore.Load();
        var actual = !string.IsNullOrWhiteSpace(stored.Ssid) ? stored.Ssid : _wifiSsid;
        if (WifiProfiles.Count == 0 && string.IsNullOrWhiteSpace(stored.Ssid))
        {
            DeleteWifiProfileCommand.RaiseCanExecuteChanged();
            return;
        }

        var wasLoading = _loadingWifiProfile;
        _loadingWifiProfile = true;
        try
        {
            WifiProfiles.Clear();
            var profile = new WifiProfile { Name = DisplaySsid(actual), Ssid = actual };
            WifiProfiles.Add(profile);
            _selectedWifiProfile = profile;
            OnPropertyChanged(nameof(SelectedWifiProfile));
            WifiProfileName = profile.Name;
        }
        finally
        {
            _loadingWifiProfile = wasLoading;
        }

        DeleteWifiProfileCommand.RaiseCanExecuteChanged();
    }

    public string CopyStatusText
    {
        get => _copyStatusText;
        private set => SetProperty(ref _copyStatusText, value);
    }

    public WifiProfile? SelectedWifiProfile
    {
        get => _selectedWifiProfile;
        set
        {
            if (SetProperty(ref _selectedWifiProfile, value))
            {
                if (value is not null && !_loadingWifiProfile)
                {
                    _loadingWifiProfile = true;
                    try
                    {
                        var stored = _wifiStore.Load();
                        WifiSsid = string.IsNullOrWhiteSpace(value.Ssid) ? stored.Ssid : value.Ssid;
                        WifiProfileName = DisplaySsid(WifiSsid);
                        WifiPassword = string.Equals(stored.Ssid, WifiSsid, StringComparison.OrdinalIgnoreCase)
                            ? stored.Password
                            : _config.UnprotectSecret(value.Password);
                    }
                    finally
                    {
                        _loadingWifiProfile = false;
                    }
                }

                DeleteWifiProfileCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string WifiProfileName
    {
        get => _wifiProfileName;
        set => SetProperty(ref _wifiProfileName, value);
    }

    public string WifiSsid
    {
        get => _wifiSsid;
        set
        {
            var next = value ?? "";
            if (SetProperty(ref _wifiSsid, next))
            {
                if (!string.IsNullOrWhiteSpace(next))
                {
                    _knownWifiSsid = next.Trim();
                }

                OnPropertyChanged(nameof(WifiSsidDisplay));
            }
        }
    }

    /// <summary>Текст поля SSID: при включённом «Скрыть IP» имя сети показывается частично.</summary>
    public string WifiSsidDisplay
    {
        get => HideIp ? BoardLogParser.MaskSsid(_wifiSsid) : _wifiSsid;
        set
        {
            if (HideIp)
            {
                return;
            }

            WifiSsid = value ?? "";
        }
    }

    public string WifiPassword
    {
        get => _wifiPassword;
        set => SetProperty(ref _wifiPassword, value);
    }

    public string WifiStatusText
    {
        get => MaskSensitiveText(_wifiStatusRaw);
        private set
        {
            var next = value ?? "";
            if (string.Equals(_wifiStatusRaw, next, StringComparison.Ordinal))
            {
                OnPropertyChanged(nameof(WifiStatusText));
                return;
            }

            _wifiStatusRaw = next;
            OnPropertyChanged(nameof(WifiStatusText));
        }
    }

    public bool IsWifiBusy
    {
        get => _isWifiBusy;
        private set => SetProperty(ref _isWifiBusy, value);
    }

    public string WifiSummaryText
    {
        get
        {
            var board = SelectedBoard ?? _config.Config.FindBoard(_config.Config.BoardProfile);
            var wifi = _config.Config.Wifi;
            var offset = board?.NvsOffset ?? "0x9000";
            var size = board?.NvsSize ?? "0x5000";
            return Localization.F("wifi.summary_fmt", offset, size, wifi.Namespace, wifi.SsidKey, wifi.PassKey, wifi.OriginKey, wifi.OriginValue);
        }
    }

    // ------------------------------------------------------------------ pipe

    public bool IsPipeActive
    {
        get => _isPipeActive;
        private set
        {
            if (SetProperty(ref _isPipeActive, value))
            {
                OnPropertyChanged(nameof(PipeStatusText));
            }
        }
    }

    public string PipeLastCommand
    {
        get => _pipeLastCommand;
        private set
        {
            if (SetProperty(ref _pipeLastCommand, value))
            {
                OnPropertyChanged(nameof(PipeCommandCountText));
            }
        }
    }

    public int PipeCommandCount
    {
        get => _pipeCommandCount;
        private set
        {
            if (SetProperty(ref _pipeCommandCount, value))
            {
                OnPropertyChanged(nameof(PipeCommandCountText));
                OnPropertyChanged(nameof(PipeStatusText));
            }
        }
    }

    public int PipeConnections
    {
        get => _pipeConnections;
        private set => SetProperty(ref _pipeConnections, value);
    }

    public string PipeStatusText => IsPipeActive
        ? Localization.F("pipe.status_active_fmt", _pipe.PipeName, PipeLastCommand)
        : Localization.F("pipe.status_listening_fmt", _pipe.PipeName);

    public string PipeCommandCountText => Localization.F("pipe.command_count_fmt", PipeCommandCount);

    // ------------------------------------------------------------------ loading

    private void LoadFromConfig()
    {
        var cfg = _config.Config;
        ApplyTheme(cfg.Theme, persist: false);

        Boards.Clear();
        foreach (var b in cfg.BoardProfiles)
        {
            Boards.Add(b);
        }

        _selectedBoard = cfg.FindBoard(cfg.BoardProfile);
        OnPropertyChanged(nameof(SelectedBoard));

        FlashBauds.Clear();
        foreach (var b in cfg.FlashBaudOptions)
        {
            FlashBauds.Add(b);
        }

        MonitorBauds.Clear();
        foreach (var b in cfg.MonitorBaudOptions)
        {
            MonitorBauds.Add(b);
        }

        _selectedFlashBaud = FlashBauds.Contains(cfg.FlashBaud) ? cfg.FlashBaud : (FlashBauds.FirstOrDefault(460800));
        _selectedMonitorBaud = MonitorBauds.Contains(cfg.MonitorBaud) ? cfg.MonitorBaud : (MonitorBauds.FirstOrDefault(115200));
        OnPropertyChanged(nameof(SelectedFlashBaud));
        OnPropertyChanged(nameof(SelectedMonitorBaud));

        _firmwarePath = cfg.FirmwarePath ?? "";
        OnPropertyChanged(nameof(FirmwarePath));
        _forceFileSet = string.Equals(cfg.ImageMode, "set", StringComparison.OrdinalIgnoreCase);
        OnPropertyChanged(nameof(ForceFileSet));
        _autoScroll = cfg.AutoScroll;
        OnPropertyChanged(nameof(AutoScroll));
        OnPropertyChanged(nameof(HideIp));
        OnPropertyChanged(nameof(HideIpLabel));
        OnPropertyChanged(nameof(DisplayBoardUrl));

        WifiProfiles.Clear();
        var storedWifi = _wifiStore.Load();
        if (!string.IsNullOrWhiteSpace(storedWifi.Ssid))
        {
            var storedProfile = new WifiProfile { Name = DisplaySsid(storedWifi.Ssid), Ssid = storedWifi.Ssid };
            WifiProfiles.Add(storedProfile);
            _loadingWifiProfile = true;
            _selectedWifiProfile = storedProfile;
            OnPropertyChanged(nameof(SelectedWifiProfile));
            WifiProfileName = storedProfile.Name;
            WifiSsid = storedWifi.Ssid;
            WifiPassword = storedWifi.Password;
            _loadingWifiProfile = false;
        }

        RefreshPlan();
        RefreshPorts(initial: true);
    }

    private void RefreshPlan()
    {
        if (!_flashing)
        {
            ZipStatusText = "";
            ZipSavedFolder = "";
        }

        var board = SelectedBoard ?? _config.Config.FindBoard(_config.Config.BoardProfile) ?? new BoardProfile();
        if (string.IsNullOrWhiteSpace(_firmwarePath))
        {
            _plan = null;
            HasPlanError = false;
            PlanError = "";
            ImageSummary = Localization.T("ui.firmware_not_selected_choose");
            ProgressDetail = _state == FlasherRunState.Monitor ? Localization.T("ui.monitor_listening_choose") : Localization.T("ui.choose_bin_flash");
        }
        else
        {
            _plan = FirmwarePlanner.CreatePlan(_firmwarePath, board, _forceFileSet, out var error, out _);
            if (_plan is null)
            {
                HasPlanError = true;
                PlanError = error;
                ImageSummary = error;
            }
            else
            {
                HasPlanError = false;
                PlanError = "";
                ImageSummary = string.IsNullOrWhiteSpace(_plan.Hint)
                    ? _plan.Summary
                    : _plan.Summary + "\n" + _plan.Hint;
                if (!_flashing)
                {
                    ProgressDetail = _plan.Summary;
                }
            }
        }

        OnPropertyChanged(nameof(WifiSummaryText));
        RaiseCommandStates();
    }

    private void RefreshPorts(bool initial)
    {
        IReadOnlyList<SerialPortInfo> discovered;
        try
        {
            discovered = _portDiscovery.Discover();
        }
        catch (Exception ex)
        {
            _log.Warn(Localization.F("log.ports_enum_failed_fmt", ex.Message));
            return;
        }

        var same = discovered.Count == Ports.Count
            && discovered.Select((p, i) => p.DisplayName == Ports[i].DisplayName).All(x => x);
        if (!same)
        {
            Ports.Clear();
            foreach (var item in discovered)
            {
                Ports.Add(item);
            }
        }

        var wantedName = _selectedPort?.PortName ?? _config.Config.Port;
        SerialPortInfo? match = null;
        if (!string.IsNullOrWhiteSpace(wantedName))
        {
            match = discovered.FirstOrDefault(p => p.PortName.Equals(wantedName, StringComparison.OrdinalIgnoreCase));
        }

        if (match is null && (initial || _selectedPort is null) && discovered.Count > 0)
        {
            match = !string.IsNullOrWhiteSpace(_config.Config.Port)
                ? discovered.FirstOrDefault(p => p.PortName.Equals(_config.Config.Port, StringComparison.OrdinalIgnoreCase))
                : null;
            match ??= discovered[0];
        }

        var oldName = _selectedPort?.PortName ?? "";
        var newName = match?.PortName ?? "";
        if (!string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase)
            || (oldName.Length == 0 && match is not null))
        {
            _selectedPort = match;
            OnPropertyChanged(nameof(SelectedPort));
            OnPropertyChanged(nameof(MonitorPortLabel));
            if (!string.Equals(_config.Config.Port, newName, StringComparison.OrdinalIgnoreCase))
            {
                _config.Config.Port = newName;
                ScheduleSave();
            }

            if (!_initializing)
            {
                if (!_flashing)
                {
                    if (match is null)
                    {
                        CloseMonitorInternal();
                        SetState(FlasherRunState.Idle);
                    }
                    else if (IsMonitorOpen)
                    {
                        RestartMonitor();
                    }
                }
            }

            RaiseCommandStates();
        }
    }

    // ------------------------------------------------------------------ monitor

    private void RestartMonitor()
    {
        if (_flashing)
        {
            return;
        }

        CloseMonitorInternal();
        if (_monitorDesired && SelectedPort is not null)
        {
            OpenMonitorNow();
        }
        else
        {
            SetState(FlasherRunState.Idle);
        }
    }

    private void CloseMonitorInternal()
    {
        _monitor.Close();
        IsMonitorOpen = false;
    }

    private void OpenMonitorNow()
    {
        if (_flashing || SelectedPort is null)
        {
            return;
        }

        var port = SelectedPort.PortName;
        var baud = _selectedMonitorBaud;
        var opened = _monitor.Open(port, baud, _config.Config.MonitorDtr, _config.Config.MonitorRts);
        if (opened)
        {
            _monitorDesired = true;
            IsMonitorOpen = true;
            SetState(FlasherRunState.Monitor);
            SerialStatusText = Localization.F("status.monitor_open_fmt", port, baud);
            AddAppLog(Localization.F("log.monitor_open_fmt", port, baud), LogKind.Info);
        }
        else
        {
            IsMonitorOpen = false;
            SerialStatusText = Localization.F("status.monitor_open_failed_fmt", port);
            SetState(FlasherRunState.Idle);
            AddAppLog(Localization.F("log.monitor_open_failed_fmt", port), LogKind.Warning);
        }

        RaiseCommandStates();
    }

    private async Task OpenMonitorAfterResetAsync()
    {
        if (!_monitorDesired || SelectedPort is null)
        {
            return;
        }

        for (var attempt = 0; attempt < 14; attempt++)
        {
            if (_disposed)
            {
                return;
            }

            if (attempt > 0)
            {
                await Task.Delay(500);
            }

            RefreshPorts(initial: false);
            if (SelectedPort is null)
            {
                continue;
            }

            var port = SelectedPort.PortName;
            var baud = _selectedMonitorBaud;
            var dtr = _config.Config.MonitorDtr;
            var rts = _config.Config.MonitorRts;
            var opened = await Task.Run(() => _monitor.Open(port, baud, dtr, rts));
            if (opened)
            {
                IsMonitorOpen = true;
                SetState(FlasherRunState.Monitor);
                SerialStatusText = Localization.F("status.monitor_open_fmt", port, baud);
                AddAppLog(Localization.F("log.monitor_listening_fmt", port, baud), LogKind.Info);
                // Pulse reset with the monitor open to capture the full boot log and board IP.
                await Task.Run(() => _monitor.PulseReset());
                AddAppLog(Localization.T("log.board_rebooted_reading"), LogKind.Info);
                RaiseCommandStates();
                return;
            }
        }

        IsMonitorOpen = false;
        SetState(FlasherRunState.Idle);
        SerialStatusText = Localization.T("status.monitor_not_opened_after_reboot");
        AddAppLog(Localization.T("log.monitor_not_opened_after_reboot"), LogKind.Warning);
    }

    private void ToggleMonitor()
    {
        if (_flashing)
        {
            return;
        }

        if (IsMonitorOpen)
        {
            _monitorDesired = false;
            CloseMonitorInternal();
            SetState(FlasherRunState.Idle);
            SerialStatusText = Localization.T("status.monitor_stopped");
        }
        else
        {
            _monitorDesired = true;
            OpenMonitorNow();
        }
    }

    private void OnMonitorStateChanged(bool open, string message)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed)
            {
                return;
            }

            if (open)
            {
                IsMonitorOpen = true;
                SerialStatusText = message;
                if (!_flashing)
                {
                    SetState(FlasherRunState.Monitor);
                }
            }
            else
            {
                // A stale close event may arrive after a new open; do not disturb the live monitor.
                if (_flashing || _monitor.IsOpen)
                {
                    return;
                }

                var wasOpen = IsMonitorOpen;
                IsMonitorOpen = false;
                if (wasOpen)
                {
                    SerialStatusText = message;
                    SetState(FlasherRunState.Idle);
                    AddAppLog(Localization.F("log.monitor_closed_fmt", message), LogKind.Warning);
                }
            }
        });
    }

    private void OnMonitorLine(string line)
    {
        var ip = BoardLogParser.ExtractIp(line);
        var kind = BoardLogParser.Classify(line, ip is not null);
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed)
            {
                return;
            }

            AddSerialLine(line, kind);
            if (!string.IsNullOrEmpty(ip))
            {
                UpdateBoardIp(ip!);
            }
        });
    }

    private void AddSerialLine(string line, LogKind kind)
    {
        var text = line.Length > 1600 ? line.Substring(0, 1600) + "…" : line;
        SerialLines.Add(new LogLineViewModel(DateTime.Now.ToString("HH:mm:ss"), text, kind, HideIp, _knownWifiSsid));
        while (SerialLines.Count > 450)
        {
            SerialLines.RemoveAt(0);
        }

        if (_autoScroll)
        {
            SerialScrollRequested?.Invoke();
        }
    }

    private void UpdateBoardIp(string ip)
    {
        if (string.Equals(_boardIp, ip, StringComparison.Ordinal))
        {
            return;
        }

        BoardIp = ip;
        HasBoardIp = true;
        CopyStatusText = "";
        AddAppLog(Localization.F("log.board_online_fmt", ip), LogKind.Success);
        OnPropertyChanged(nameof(BoardUrl));
    }

    private void ClearBoardIp()
    {
        BoardIp = "";
        HasBoardIp = false;
        CopyStatusText = "";
    }

    // ------------------------------------------------------------------ log

    public void AddAppLog(string message, LogKind kind)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => AddAppLog(message, kind));
            return;
        }

        if (_disposed)
        {
            return;
        }

        AppLog.Add(new LogLineViewModel(DateTime.Now.ToString("HH:mm:ss"), message, kind, HideIp, _knownWifiSsid));
        while (AppLog.Count > 220)
        {
            AppLog.RemoveAt(0);
        }

        if (kind is LogKind.Error)
        {
            _log.Error(message);
        }
        else if (kind is LogKind.Warning)
        {
            _log.Warn(message);
        }
    }

    // ------------------------------------------------------------------ ZIP для переноса прошивки

    private async Task PackZipAsync()
    {
        var plan = _plan;
        if (plan is null)
        {
            return;
        }

        var folder = ResolvePackFolder(_firmwarePath);
        var zipPath = Path.Combine(folder, BuildZipName(_firmwarePath));
        await PackZipToPathAsync(zipPath, plan);
    }

    /// <summary>
    /// Сохраняет нужные для прошивки .bin рядом с ZIP в папке «Прошивка-для-дома»
    /// и упаковывает те же файлы с памяткой в архив.
    /// </summary>
    private async Task<(bool Ok, string Path, string Folder, long Size, string Error)> PackZipToPathAsync(string outputPath, FlashPlan? plan = null)
    {
        plan ??= _plan;
        if (plan is null)
        {
            var planError = string.IsNullOrWhiteSpace(PlanError)
                ? Localization.T("log.zip_no_plan")
                : PlanError;
            SetZipError(Localization.F("log.zip_failed_fmt", planError));
            AddAppLog(Localization.F("log.zip_failed_fmt", planError), LogKind.Error);
            return (false, outputPath, "", 0, planError);
        }

        string full;
        try
        {
            full = Path.GetFullPath(outputPath);
            if (!full.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                full += ".zip";
            }
        }
        catch (Exception ex)
        {
            SetZipError(Localization.F("log.zip_failed_fmt", ex.Message));
            AddAppLog(Localization.F("log.zip_failed_fmt", ex.Message), LogKind.Error);
            return (false, outputPath, "", 0, ex.Message);
        }

        var folder = Path.GetDirectoryName(full) ?? AppContext.BaseDirectory;
        SetZipError("");
        SetZipSavedFolder("");
        AddAppLog(Localization.F("log.zip_start_fmt", plan.Summary, full), LogKind.System);
        try
        {
            var size = await Task.Run(() =>
            {
                Directory.CreateDirectory(folder);

                // В собственной папке упаковки убираем остатки прошлой сборки,
                // чтобы не остались старые .bin от другого набора.
                if (Path.GetFileName(folder).Equals("Прошивка-для-дома", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var old in Directory.GetFiles(folder))
                    {
                        try
                        {
                            File.Delete(old);
                        }
                        catch
                        {
                            // файл мог быть занят
                        }
                    }
                }

                if (File.Exists(full))
                {
                    File.Delete(full);
                }

                var copied = new List<string>();
                foreach (var region in plan.Regions)
                {
                    var entryName = System.IO.Path.GetFileName(region.FilePath);
                    var dest = System.IO.Path.Combine(folder, entryName);
                    var same = string.Equals(System.IO.Path.GetFullPath(dest),
                        System.IO.Path.GetFullPath(region.FilePath), StringComparison.OrdinalIgnoreCase);
                    if (!same)
                    {
                        File.Copy(region.FilePath, dest, true);
                    }

                    copied.Add(dest);
                }

                var files = string.Join("\r\n", plan.Regions.Select(r => "  " + System.IO.Path.GetFileName(r.FilePath)));
                var readme = plan.Kind == "set"
                    ? Localization.F("zip.readme_set_fmt", files)
                    : Localization.F("zip.readme_merged_fmt", System.IO.Path.GetFileName(plan.Regions[0].FilePath));
                var readmeName = Localization.T("zip.readme_file");
                var readmePath = System.IO.Path.Combine(folder, readmeName);
                File.WriteAllText(readmePath, readme, new UTF8Encoding(false));

                using (var archive = ZipFile.Open(full, ZipArchiveMode.Create))
                {
                    foreach (var path in copied)
                    {
                        archive.CreateEntryFromFile(path, System.IO.Path.GetFileName(path), CompressionLevel.Optimal);
                    }

                    archive.CreateEntryFromFile(readmePath, readmeName, CompressionLevel.Optimal);
                }

                return new FileInfo(full).Length;
            });

            SetZipSavedFolder(folder);
            AddAppLog(Localization.F("log.zip_saved_fmt", full, BoardLogParser.FormatBytes(size)), LogKind.Success);
            return (true, full, folder, size, "");
        }
        catch (Exception ex)
        {
            _log.Error(Localization.T("log.zip_internal_error"), ex);
            SetZipError(Localization.F("log.zip_failed_fmt", ex.Message));
            AddAppLog(Localization.F("log.zip_failed_fmt", ex.Message), LogKind.Error);
            try
            {
                if (File.Exists(full))
                {
                    File.Delete(full);
                }
            }
            catch
            {
                // недописанный архив мог остаться занятым
            }

            return (false, full, folder, 0, ex.Message);
        }
    }

    private void SetZipStatus(string text)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => SetZipStatus(text));
            return;
        }

        ZipStatusText = text;
    }

    private void SetZipError(string text)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => SetZipError(text));
            return;
        }

        if (text.Length == 0)
        {
            ZipStatusText = "";
            return;
        }

        ZipSavedFolder = "";
        ZipStatusText = text;
    }

    private void SetZipSavedFolder(string folder)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => SetZipSavedFolder(folder));
            return;
        }

        ZipStatusText = "";
        ZipSavedFolder = folder;
    }

    private static string ResolvePackFolder(string firmwarePath)
    {
        try
        {
            var full = System.IO.Path.GetFullPath(firmwarePath);
            var dir = System.IO.Path.GetDirectoryName(full) ?? AppContext.BaseDirectory;
            var probe = dir;
            while (!string.IsNullOrEmpty(probe))
            {
                var segment = System.IO.Path.GetFileName(probe) ?? "";
                if (segment.Equals("firmware", StringComparison.OrdinalIgnoreCase))
                {
                    return System.IO.Path.Combine(probe, "Прошивка-для-дома");
                }

                probe = System.IO.Path.GetDirectoryName(probe);
            }

            return System.IO.Path.Combine(dir, "Прошивка-для-дома");
        }
        catch
        {
            return System.IO.Path.Combine(AppContext.BaseDirectory, "Прошивка-для-дома");
        }
    }

    private static string BuildZipName(string firmwarePath)
    {
        var project = "SiaPLC";
        try
        {
            var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(firmwarePath));
            while (!string.IsNullOrEmpty(dir))
            {
                var segment = System.IO.Path.GetFileName(dir) ?? "";
                if (segment.Equals("firmware", StringComparison.OrdinalIgnoreCase))
                {
                    var parent = System.IO.Path.GetDirectoryName(dir);
                    var name = string.IsNullOrWhiteSpace(parent) ? "" : System.IO.Path.GetFileName(parent) ?? "";
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        project = name.Trim();
                    }

                    break;
                }

                dir = System.IO.Path.GetDirectoryName(dir);
            }
        }
        catch
        {
            // имя по умолчанию
        }

        foreach (var ch in System.IO.Path.GetInvalidFileNameChars())
        {
            project = project.Replace(ch, '-');
        }

        return $"{project}-firmware.zip";
    }

    // ------------------------------------------------------------------ commands

    private async Task BrowseFirmwareAsync()
    {
        if (_dialogs is null)
        {
            return;
        }

        var initialDir = "";
        try
        {
            if (!string.IsNullOrWhiteSpace(_firmwarePath))
            {
                initialDir = Path.GetDirectoryName(_firmwarePath) ?? "";
            }
        }
        catch
        {
            // path may be invalid
        }

        var path = await _dialogs.PickBinFileAsync(initialDir);
        if (!string.IsNullOrWhiteSpace(path))
        {
            FirmwarePath = path!;
            AddAppLog(Localization.F("log.file_selected_fmt", path), LogKind.Info);
        }
    }

    private async Task CopyIpAsync()
    {
        if (!HasBoardIp || _clipboard is null)
        {
            return;
        }

        await _clipboard.SetTextAsync(BoardIp);
        CopyStatusText = Localization.F("ip.copied_fmt", HideIp ? BoardLogParser.MaskIp(BoardIp) : BoardIp);
    }

    private void OpenPanel()
    {
        if (HasBoardIp)
        {
            _launcher?.OpenUrl(BoardUrl);
            AddAppLog(Localization.F("log.opening_dashboard_fmt", BoardUrl), LogKind.Info);
        }
    }

    private void OpenUrl(string? url)
    {
        if (!string.IsNullOrWhiteSpace(url))
        {
            _launcher?.OpenUrl(url!);
        }
    }

    private void SaveWifiProfile()
    {
        var ssid = WifiSsid.Trim();
        if (ssid.Length == 0)
        {
            WifiStatusText = Localization.T("wifi.ssid_required");
            AddAppLog(Localization.T("log.wifi_profile_not_saved_empty_ssid"), LogKind.Warning);
            return;
        }

        try
        {
            _wifiStore.Save(ssid, WifiPassword);
        }
        catch (Exception ex)
        {
            WifiStatusText = Localization.F("status.error_fmt", ex.Message);
            AddAppLog(Localization.F("log.wifi_private_save_failed_fmt", ex.Message), LogKind.Error);
            return;
        }

        var existing = new WifiProfile { Name = DisplaySsid(ssid), Ssid = ssid, Password = "" };
        WifiProfiles.Clear();
        WifiProfiles.Add(existing);
        _loadingWifiProfile = true;
        SelectedWifiProfile = existing;
        _loadingWifiProfile = false;
        WifiProfileName = existing.Name;
        WifiStatusText = Localization.F("status.wifi_profile_saved_fmt", ssid);
        AddAppLog(Localization.F("log.wifi_profile_saved_fmt", ssid), LogKind.Success);
        DeleteWifiProfileCommand.RaiseCanExecuteChanged();
    }

    private void DeleteWifiProfile()
    {
        if (SelectedWifiProfile is null)
        {
            return;
        }

        var stored = _wifiStore.Load();
        var name = string.IsNullOrWhiteSpace(stored.Ssid)
            ? (SelectedWifiProfile.Ssid ?? "")
            : stored.Ssid;
        try
        {
            _wifiStore.Save("", "");
        }
        catch (Exception ex)
        {
            WifiStatusText = Localization.F("status.error_fmt", ex.Message);
            AddAppLog(Localization.F("log.wifi_private_save_failed_fmt", ex.Message), LogKind.Error);
            return;
        }

        WifiProfiles.Remove(SelectedWifiProfile);
        _loadingWifiProfile = true;
        SelectedWifiProfile = null;
        _loadingWifiProfile = false;
        WifiProfileName = "";
        WifiSsid = "";
        WifiPassword = "";
        WifiStatusText = Localization.F("status.wifi_profile_deleted_fmt", name);
        DeleteWifiProfileCommand.RaiseCanExecuteChanged();
    }

    // ------------------------------------------------------------------ flashing

    private Task StartFlashOperation()
    {
        if (_operationTask is { IsCompleted: false })
        {
            return _operationTask;
        }

        _operationTask = RunFlashAsync();
        return _operationTask;
    }

    private Task StartWifiOperation()
    {
        if (_operationTask is { IsCompleted: false })
        {
            return _operationTask;
        }

        _operationTask = RunWifiAsync();
        return _operationTask;
    }

    private Task StartFormatOperation()
    {
        if (_operationTask is { IsCompleted: false })
        {
            return _operationTask;
        }

        _operationTask = RunFormatAsync();
        return _operationTask;
    }

    /// <summary>Перезапуск платы импульсом RTS; при закрытом мониторе сначала открываем его.</summary>
    private async Task RestartBoardAsync()
    {
        if (_flashing || SelectedPort is null)
        {
            return;
        }

        if (!await _opGate.WaitAsync(0))
        {
            return;
        }

        try
        {
            var portName = SelectedPort.PortName;
            AddAppLog(Localization.F("log.board_restarting_fmt", portName), LogKind.System);
            if (!_monitor.IsOpen)
            {
                _monitorDesired = true;
                await OpenMonitorAfterResetAsync();
                if (_monitor.IsOpen)
                {
                    _lastOpOk = true;
                    _lastOpMessage = Localization.F("status.board_restarted_fmt", portName);
                }
                else
                {
                    _lastOpOk = false;
                    _lastOpMessage = Localization.T("status.monitor_not_opened_after_reboot");
                }
            }
            else
            {
                await Task.Run(() => _monitor.PulseReset());
                AddAppLog(Localization.T("log.board_rebooted_reading"), LogKind.Info);
                SerialStatusText = Localization.F("status.board_restarted_fmt", portName);
                _lastOpOk = true;
                _lastOpMessage = Localization.F("status.board_restarted_fmt", portName);
            }
        }
        catch (Exception ex)
        {
            _lastOpOk = false;
            _lastOpMessage = ex.Message;
            AddAppLog(Localization.F("log.board_restart_failed_fmt", ex.Message), LogKind.Error);
            _log.Error(Localization.T("log.board_restart_error"), ex);
        }
        finally
        {
            _opGate.Release();
            RaiseCommandStates();
        }
    }

    private async Task RunFormatAsync()
    {
        if (!await _opGate.WaitAsync(0))
        {
            return;
        }

        var board = SelectedBoard ?? _config.Config.FindBoard(_config.Config.BoardProfile) ?? new BoardProfile();
        var portInfo = SelectedPort;
        if (portInfo is null)
        {
            _opGate.Release();
            _lastOpOk = false;
            _lastOpMessage = Localization.T("msg.com_port_not_selected");
            AddAppLog(Localization.T("log.erase_not_started_no_port"), LogKind.Error);
            return;
        }

        _flashing = true;
        _operationCts = new CancellationTokenSource();
        IsWifiBusy = false;
        RaiseCommandStates();

        CloseMonitorInternal();
        ClearBoardIp();
        SetState(FlasherRunState.Flashing);
        ResetStages();
        ProgressPercent = 0;
        ProgressTitle = Localization.T("progress.erase_title");
        ProgressDetail = Localization.T("progress.erase_preparing");
        AddAppLog(Localization.F("log.erase_start_fmt", board.Name, portInfo.PortName, _selectedFlashBaud), LogKind.System);

        try
        {
            using var eraseTimeout = CancellationTokenSource.CreateLinkedTokenSource(_operationCts.Token);
            eraseTimeout.CancelAfter(TimeSpan.FromMinutes(3));
            var result = await _flash.EraseFlashAsync(
                board,
                portInfo.PortName,
                _selectedFlashBaud,
                _config.Config.FallbackFlashBaud,
                progress => Dispatcher.UIThread.Post(() => ApplyProgress(progress)),
                line => AddAppLog(line, LogKind.Info),
                eraseTimeout.Token);

            if (result.Ok)
            {
                if (result.RolledBackBaud)
                {
                    AddAppLog(Localization.F("log.baud_fallback_ok_fmt", result.UsedBaud), LogKind.Warning);
                }

                AddAppLog(Localization.T("log.erase_success"), LogKind.Success);
                CompleteStages();
                ProgressPercent = 100;
                ProgressTitle = Localization.T("progress.erase_done_title");
                ProgressDetail = Localization.T("progress.erase_done_detail");
                _lastOpOk = true;
                _lastOpMessage = Localization.T("progress.erase_done_detail");
            }
            else
            {
                AddAppLog(Localization.F("log.erase_failed_fmt", result.Message), LogKind.Error);
                MarkFailedStage(result.Message);
                _lastOpOk = false;
                _lastOpMessage = result.Message;
            }
        }
        catch (Exception ex)
        {
            _log.Error(Localization.T("log.erase_internal_error"), ex);
            AddAppLog(Localization.F("log.erase_failed_fmt", ex.Message), LogKind.Error);
            MarkFailedStage(ex.Message);
            _lastOpOk = false;
            _lastOpMessage = ex.Message;
        }
        finally
        {
            _operationCts?.Dispose();
            _operationCts = null;
            _flashing = false;
            _opGate.Release();
            RaiseCommandStates();
        }

        // После стирания flash плата пустая: монитор не открываем сами,
        // COM-порт остаётся свободным до явного действия пользователя.
        SetState(FlasherRunState.Idle);
        SerialStatusText = Localization.T("status.monitor_stopped");
    }

    private async Task RunFlashAsync()
    {
        if (!await _opGate.WaitAsync(0))
        {
            return;
        }

        var board = SelectedBoard ?? _config.Config.FindBoard(_config.Config.BoardProfile) ?? new BoardProfile();
        var portInfo = SelectedPort;
        var plan = _plan;
        if (portInfo is null)
        {
            _opGate.Release();
            AddAppLog(Localization.T("log.flash_not_started_no_port"), LogKind.Error);
            _lastOpOk = false;
            _lastOpMessage = Localization.T("msg.com_port_not_selected");
            return;
        }

        if (plan is null)
        {
            _opGate.Release();
            AddAppLog(string.IsNullOrWhiteSpace(PlanError)
                ? Localization.T("log.flash_not_started_choose_bin")
                : Localization.F("log.flash_not_started_reason_fmt", PlanError), LogKind.Error);
            _lastOpOk = false;
            _lastOpMessage = PlanError.Length > 0 ? PlanError : Localization.T("msg.firmware_not_selected");
            return;
        }

        _flashing = true;
        _operationCts = new CancellationTokenSource();
        IsWifiBusy = false;
        RaiseCommandStates();

        _monitorDesired = true;
        CloseMonitorInternal();
        ClearBoardIp();
        SetState(FlasherRunState.Flashing);
        ResetStages();
        ProgressPercent = 0;
        ProgressTitle = Localization.T("stage.connect");
        ProgressDetail = Localization.F("progress.preparing_port_fmt", portInfo.PortName);
        AddAppLog(Localization.F("log.flash_start_fmt", plan.Summary, portInfo.PortName, _selectedFlashBaud), LogKind.System);

        var ok = false;
        string message;
        try
        {
            var result = await _flash.WriteRegionsAsync(
                board,
                portInfo.PortName,
                _selectedFlashBaud,
                _config.Config.FallbackFlashBaud,
                plan.Regions,
                progress => Dispatcher.UIThread.Post(() => ApplyProgress(progress)),
                line => AddAppLog(line, LogKind.Info),
                _operationCts.Token);

            ok = result.Ok;
            message = result.Message;
            if (result.Ok)
            {
                if (result.RolledBackBaud)
                {
                    AddAppLog(Localization.F("log.baud_fallback_ok_fmt", result.UsedBaud), LogKind.Warning);
                }

                AddAppLog(Localization.T("log.flash_success"), LogKind.Success);
                CompleteStages();
                ProgressPercent = 100;
                ProgressTitle = Localization.T("progress.flash_done_title");
                ProgressDetail = Localization.T("progress.flash_done_detail");
                _lastOpOk = true;
                _lastOpMessage = Localization.T("msg.flash_success");
            }
            else
            {
                AddAppLog(Localization.F("log.flash_failed_fmt", result.Message), LogKind.Error);
                MarkFailedStage(result.Message);
                _lastOpOk = false;
                _lastOpMessage = result.Message;
            }
        }
        catch (Exception ex)
        {
            ok = false;
            message = ex.Message;
            _log.Error(Localization.T("log.flash_internal_error"), ex);
            AddAppLog(Localization.F("log.flash_failed_fmt", ex.Message), LogKind.Error);
            MarkFailedStage(ex.Message);
            _lastOpOk = false;
            _lastOpMessage = ex.Message;
        }
        finally
        {
            _operationCts?.Dispose();
            _operationCts = null;
            _flashing = false;
            _opGate.Release();
            RaiseCommandStates();
        }

        if (ok && _config.Config.AutoMonitorAfterFlash)
        {
            await Task.Delay(250);
            await OpenMonitorAfterResetAsync();
        }
        else if (_monitorDesired && !ok)
        {
            await OpenMonitorAfterResetAsync();
        }

        if (!IsMonitorOpen)
        {
            SetState(FlasherRunState.Idle);
        }
        _ = message;
    }

    private void ApplyProgress(FlashProgress progress)
    {
        if (_disposed || !_flashing)
        {
            return;
        }

        ProgressTitle = progress.StageTitle;
        ProgressDetail = progress.Detail;
        ProgressPercent = Math.Clamp(progress.Percent, 0, 100);
        if (progress.StageIndex != CurrentStageIndex)
        {
            CurrentStageIndex = progress.StageIndex;
        }

        for (var i = 0; i < Stages.Count; i++)
        {
            var active = i == progress.StageIndex && ProgressPercent < 100;
            var done = i < progress.StageIndex || (i == progress.StageIndex && ProgressPercent >= 100);
            Stages[i].Set(done, active);
        }
    }

    private void ResetStages()
    {
        foreach (var stage in Stages)
        {
            stage.Set(false, false);
        }

        CurrentStageIndex = 0;
        Stages[0].Set(false, true);
    }

    private void CompleteStages()
    {
        foreach (var stage in Stages)
        {
            stage.Set(true, false);
        }

        CurrentStageIndex = Stages.Count - 1;
    }

    private void MarkFailedStage(string message)
    {
        ProgressTitle = Localization.T("progress.flash_error_title");
        ProgressDetail = message;
        foreach (var stage in Stages)
        {
            stage.Set(stage.IsDone, false);
        }

        ProgressPercent = Math.Round(ProgressPercent);
    }

    // ------------------------------------------------------------------ Wi-Fi in NVS

    private async Task RunWifiAsync()
    {
        if (!await _opGate.WaitAsync(0))
        {
            return;
        }

        var ssid = WifiSsid.Trim();
        var password = WifiPassword;
        var portInfo = SelectedPort;
        var board = SelectedBoard ?? _config.Config.FindBoard(_config.Config.BoardProfile) ?? new BoardProfile();
        if (portInfo is null)
        {
            _opGate.Release();
            _lastOpOk = false;
            _lastOpMessage = Localization.T("msg.com_port_not_selected");
            WifiStatusText = Localization.T("status.choose_com_port");
            AddAppLog(Localization.T("log.wifi_not_started_no_port"), LogKind.Error);
            return;
        }

        if (ssid.Length == 0)
        {
            _opGate.Release();
            _lastOpOk = false;
            _lastOpMessage = Localization.T("wifi.ssid_required");
            WifiStatusText = Localization.T("wifi.ssid_required");
            AddAppLog(Localization.T("log.wifi_not_started_empty_ssid"), LogKind.Warning);
            return;
        }

        _flashing = true;
        _operationCts = new CancellationTokenSource();
        IsWifiBusy = true;
        RaiseCommandStates();
        _monitorDesired = true;
        CloseMonitorInternal();
        ClearBoardIp();
        SetState(FlasherRunState.Flashing);
        ResetStages();
        ProgressPercent = 0;
        ProgressTitle = Localization.T("progress.wifi_writing_title");
        ProgressDetail = Localization.F("status.wifi_preparing_fmt", _config.Config.Wifi.Namespace);
        WifiStatusText = Localization.T("status.wifi_writing");
        AddAppLog(Localization.F("log.wifi_start_fmt", board.NvsOffset, _config.Config.Wifi.Namespace, ssid, portInfo.PortName), LogKind.System);

        string? tempFile = null;
        var ok = false;
        string message = "";
        try
        {
            var size = (int)FirmwarePlanner.ParseHex(board.NvsSize, Localization.T("param.nvs_size"));
            var image = _nvs.BuildWifiImage(size, _config.Config.Wifi, ssid, password);
            var tempDir = Path.Combine(Path.GetTempPath(), "SiaPLC-Flasher");
            Directory.CreateDirectory(tempDir);
            tempFile = Path.Combine(tempDir, $"nvs_{DateTime.Now:yyyyMMdd_HHmmss}_{Environment.ProcessId}.bin");
            await File.WriteAllBytesAsync(tempFile, image, _operationCts.Token);
            AddAppLog(Localization.F("log.nvs_image_built_fmt", image.Length, _config.Config.Wifi.SsidKey, _config.Config.Wifi.PassKey, _config.Config.Wifi.OriginKey, _config.Config.Wifi.OriginValue), LogKind.Info);

            var region = new FlashRegion
            {
                Offset = FirmwarePlanner.ParseHex(board.NvsOffset, Localization.T("param.nvs_offset")),
                FilePath = tempFile,
                Size = image.Length,
            };

            var result = await _flash.WriteFileAtAsync(
                board,
                portInfo.PortName,
                _selectedFlashBaud,
                _config.Config.FallbackFlashBaud,
                region,
                progress => Dispatcher.UIThread.Post(() => ApplyProgress(progress)),
                line => AddAppLog(line, LogKind.Info),
                _operationCts.Token);

            ok = result.Ok;
            message = result.Message;
            if (ok)
            {
                CompleteStages();
                ProgressPercent = 100;
                ProgressTitle = Localization.T("progress.wifi_written_title");
                ProgressDetail = Localization.T("progress.wifi_written_detail");
                WifiStatusText = Localization.T("status.wifi_written");
                AddAppLog(Localization.T("log.wifi_written"), LogKind.Success);
                _lastOpOk = true;
                _lastOpMessage = Localization.F("msg.wifi_written_fmt", ssid);
            }
            else
            {
                WifiStatusText = Localization.F("status.wifi_write_error_fmt", result.Message);
                AddAppLog(Localization.F("log.wifi_failed_fmt", result.Message), LogKind.Error);
                MarkFailedStage(result.Message);
                _lastOpOk = false;
                _lastOpMessage = result.Message;
            }
        }
        catch (Exception ex)
        {
            message = ex.Message;
            WifiStatusText = Localization.F("status.error_fmt", ex.Message);
            AddAppLog(Localization.F("log.wifi_failed_fmt", ex.Message), LogKind.Error);
            MarkFailedStage(ex.Message);
            _lastOpOk = false;
            _lastOpMessage = ex.Message;
            _log.Error(Localization.T("log.wifi_nvs_error"), ex);
        }
        finally
        {
            _operationCts?.Dispose();
            _operationCts = null;
            if (tempFile is not null)
            {
                try
                {
                    File.Delete(tempFile);
                }
                catch
                {
                    // temporary file will be cleaned up later
                }
            }

            IsWifiBusy = false;
            _flashing = false;
            _opGate.Release();
            RaiseCommandStates();
        }

        _ = message;
        await Task.Delay(250);
        await OpenMonitorAfterResetAsync();
        if (!IsMonitorOpen)
        {
            SetState(FlasherRunState.Idle);
        }
    }

    // ------------------------------------------------------------------ debug preview

    /// <summary>Only for the debug web preview (--ui-preview-port 0): show flashing state without a board.</summary>
    public void PreviewShowFlashing()
    {
        if (_flashing)
        {
            return;
        }

        SetState(FlasherRunState.Flashing);
        ResetStages();
        CurrentStageIndex = 2;
        for (var i = 0; i < Stages.Count; i++)
        {
            Stages[i].Set(i < 2, i == 2);
        }

        ProgressTitle = Localization.T("stage.write");
        ProgressDetail = Localization.T("demo.block_detail");
        ProgressPercent = 67;
        if (!HasBoardIp)
        {
            BoardIp = "192.0.2.10";
            HasBoardIp = true;
            CopyStatusText = "";
            AddAppLog(Localization.T("demo.board_online"), LogKind.Success);
        }

        AddAppLog(Localization.T("log.preview_flash"), LogKind.Info);
        RaiseCommandStates();
    }

    public void PreviewShowMonitor()
    {
        if (_flashing)
        {
            return;
        }

        SetState(FlasherRunState.Monitor);
        ProgressTitle = Localization.T("ui.ready_to_flash");
        ProgressDetail = _plan?.Summary ?? Localization.T("ui.monitor_listening_choose");
        ProgressPercent = 100;
        CompleteStages();
        SerialStatusText = Localization.F("status.demo_open_fmt", SelectedPort?.PortName ?? Localization.T("port.com_default"), _selectedMonitorBaud);
        if (SerialLines.Count == 0)
        {
            AddSerialLine(Localization.T("demo.serial_ready"), LogKind.System);
            AddSerialLine(Localization.T("demo.serial_wifi"), LogKind.System);
            AddSerialLine(Localization.T("demo.serial_ip"), LogKind.Ip);
        }

        UpdateBoardIp("192.0.2.10");
        AddAppLog(Localization.T("log.preview_monitor"), LogKind.Info);
        RaiseCommandStates();
    }

    public void PreviewShowNormal()
    {
        if (_flashing)
        {
            return;
        }

        ProgressPercent = 0;
        ProgressTitle = Localization.T("ui.ready_to_flash");
        ProgressDetail = _plan?.Summary ?? Localization.T("ui.choose_bin_flash");
        foreach (var s in Stages)
        {
            s.Set(false, false);
        }

        CurrentStageIndex = 0;
        SetState(IsMonitorOpen ? FlasherRunState.Monitor : FlasherRunState.Idle);
        RaiseCommandStates();
    }

    // ------------------------------------------------------------------ pipe

    private void OnPipeActivity(string command)
    {
        Dispatcher.UIThread.Post(() =>
        {
            PipeCommandCount++;
            PipeLastCommand = command;
            IsPipeActive = true;
            _pipePulseTimer.Stop();
            _pipePulseTimer.Start();
        });
    }

    private async Task<JsonObject> HandlePipeAsync(JsonObject request, CancellationToken ct)
    {
        var cmd = (request["cmd"]?.GetValue<string>() ?? "").Trim().ToLowerInvariant();
        switch (cmd)
        {
            case "ping":
                return new JsonObject
                {
                    ["ok"] = true,
                    ["pong"] = true,
                    ["program"] = ProgramId,
                    ["version"] = AppVersion,
                    ["pid"] = Environment.ProcessId,
                    ["pipe"] = @"\\.\pipe\" + _pipe.PipeName,
                };

            case "state":
            case "info":
                return await OnUiAsync(() => BuildStateJson());

            case "show":
            case "window":
                return await OnUiAsync(async () =>
                {
                    if (_windows is not null)
                    {
                        await _windows.ShowWindowAsync();
                    }

                    var state = BuildStateJson();
                    state["shown"] = true;
                    return state;
                });

            case "set_theme":
            {
                var theme = request["theme"]?.GetValue<string>();
                return await OnUiAsync(() =>
                {
                    if (!string.IsNullOrWhiteSpace(theme))
                    {
                        ApplyTheme(theme!, persist: true);
                    }

                    return BuildStateJson();
                });
            }

            case "set_hide_ip":
            {
                var hide = TryBool(request, "hide") ?? TryBool(request, "hide_ip");
                return await OnUiAsync(() =>
                {
                    if (hide.HasValue)
                    {
                        HideIp = hide.Value;
                    }

                    return BuildStateJson();
                });
            }

            case "set_language":
            case "set_lang":
            {
                var language = TryString(request, "language") ?? TryString(request, "lang") ?? TryString(request, "value");
                return await OnUiAsync(() =>
                {
                    if (string.IsNullOrWhiteSpace(language) || !SetLanguage(language, persist: true))
                    {
                        return new JsonObject
                        {
                            ["ok"] = false,
                            ["error"] = Localization.F("msg.unknown_language_fmt", language ?? ""),
                            ["language"] = Localization.Language,
                        };
                    }

                    return BuildStateJson();
                });
            }

            case "set_display":
            {
                var fontSize = TryInt(request, "fontSize") ?? TryInt(request, "font_size");
                var zoom = TryDouble(request, "zoom");
                return await OnUiAsync(() =>
                {
                    if (fontSize.HasValue)
                    {
                        FontSize = fontSize.Value;
                    }

                    if (zoom.HasValue)
                    {
                        Zoom = zoom.Value;
                    }

                    return BuildStateJson();
                });
            }

            case "open_settings":
                return await OnUiAsync(() =>
                {
                    ShowSettingsHandler?.Invoke();
                    var state = BuildStateJson();
                    state["settings_open"] = SettingsOpenHandler?.Invoke() ?? false;
                    return state;
                });

            case "close_settings":
                return await OnUiAsync(() =>
                {
                    CloseSettingsHandler?.Invoke();
                    var state = BuildStateJson();
                    state["settings_open"] = SettingsOpenHandler?.Invoke() ?? false;
                    return state;
                });

            case "capture_settings":
            {
                var theme = TryString(request, "theme");
                var language = TryString(request, "language") ?? TryString(request, "lang");
                var outPng = TryString(request, "outPng") ?? TryString(request, "out_png");
                return await OnUiAsync(async () =>
                {
                    if (CaptureSettingsHandler is null)
                    {
                        return new JsonObject { ["ok"] = false, ["error"] = Localization.T("msg.window_not_ready_capture") };
                    }

                    return await CaptureSettingsHandler(theme, language, outPng);
                });
            }

            case "load_and_flash":
            {
                var binPath = TryString(request, "binPath") ?? TryString(request, "bin_path");
                var port = TryString(request, "port");
                var baud = TryInt(request, "flashBaud") ?? TryInt(request, "flash_baud");
                var autoStart = TryBool(request, "autoStart") ?? TryBool(request, "auto_start") ?? false;
                var wait = TryBool(request, "wait") ?? false;

                return await OnUiAsync(async () =>
                {
                    if (!string.IsNullOrWhiteSpace(binPath))
                    {
                        FirmwarePath = binPath!;
                    }

                    if (!string.IsNullOrWhiteSpace(port))
                    {
                        SelectPortByName(port!);
                    }

                    if (baud.HasValue && FlashBauds.Contains(baud.Value))
                    {
                        SelectedFlashBaud = baud.Value;
                    }

                    RefreshPlan();
                    if (_plan is null)
                    {
                        return BuildStateJson(false, string.IsNullOrWhiteSpace(PlanError) ? Localization.T("msg.firmware_not_found") : PlanError);
                    }

                    if (!autoStart)
                    {
                        var ready = BuildStateJson();
                        ready["accepted"] = true;
                        ready["autoStart"] = false;
                        return ready;
                    }

                    if (SelectedPort is null)
                    {
                        return BuildStateJson(false, Localization.T("msg.com_port_not_selected"));
                    }

                    AddAppLog(Localization.F("log.pipe_cmd_load_flash_fmt", _plan.Summary, SelectedPort.PortName), LogKind.System);
                    var task = StartFlashOperation();
                    if (wait)
                    {
                        await task;
                        return BuildStateJson(_lastOpOk, _lastOpMessage);
                    }

                    var started = BuildStateJson();
                    started["accepted"] = true;
                    started["autoStart"] = true;
                    started["wait"] = false;
                    return started;
                });
            }

            case "set_wifi":
            {
                var ssid = TryString(request, "ssid");
                var password = TryString(request, "password") ?? TryString(request, "pass") ?? "";
                var port = TryString(request, "port");
                var baud = TryInt(request, "baud") ?? TryInt(request, "flashBaud");
                var wait = TryBool(request, "wait") ?? true;

                return await OnUiAsync(async () =>
                {
                    if (ssid is not null)
                    {
                        WifiSsid = ssid;
                    }

                    WifiPassword = password;
                    if (!string.IsNullOrWhiteSpace(port))
                    {
                        SelectPortByName(port!);
                    }

                    if (baud.HasValue && FlashBauds.Contains(baud.Value))
                    {
                        SelectedFlashBaud = baud.Value;
                    }

                    if (SelectedPort is null)
                    {
                        return BuildStateJson(false, Localization.T("msg.com_port_not_selected"));
                    }

                    if (string.IsNullOrWhiteSpace(WifiSsid))
                    {
                        return BuildStateJson(false, Localization.T("msg.ssid_not_specified"));
                    }

                    AddAppLog(Localization.F("log.pipe_cmd_set_wifi_fmt", WifiSsid.Trim(), SelectedPort.PortName), LogKind.System);
                    var task = StartWifiOperation();
                    if (wait)
                    {
                        await task;
                        return BuildStateJson(_lastOpOk, _lastOpMessage);
                    }

                    var started = BuildStateJson();
                    started["accepted"] = true;
                    started["wait"] = false;
                    return started;
                });
            }

            case "format_board":
            {
                var port = TryString(request, "port");
                var baud = TryInt(request, "baud") ?? TryInt(request, "flashBaud");
                var wait = TryBool(request, "wait") ?? true;
                return await OnUiAsync(async () =>
                {
                    if (!string.IsNullOrWhiteSpace(port))
                    {
                        SelectPortByName(port!);
                    }

                    if (baud.HasValue && FlashBauds.Contains(baud.Value))
                    {
                        SelectedFlashBaud = baud.Value;
                    }

                    if (SelectedPort is null)
                    {
                        return BuildStateJson(false, Localization.T("msg.com_port_not_selected"));
                    }

                    var task = StartFormatOperation();
                    if (wait)
                    {
                        await task;
                        return BuildStateJson(_lastOpOk, _lastOpMessage);
                    }

                    var started = BuildStateJson();
                    started["accepted"] = true;
                    started["wait"] = false;
                    return started;
                });
            }

            case "restart_board":
            {
                var port = TryString(request, "port");
                var wait = TryBool(request, "wait") ?? true;
                return await OnUiAsync(async () =>
                {
                    if (!string.IsNullOrWhiteSpace(port))
                    {
                        SelectPortByName(port!);
                    }

                    if (SelectedPort is null)
                    {
                        return BuildStateJson(false, Localization.T("msg.com_port_not_selected"));
                    }

                    var task = RestartBoardAsync();
                    if (wait)
                    {
                        await task;
                        return BuildStateJson(_lastOpOk, _lastOpMessage);
                    }

                    var started = BuildStateJson();
                    started["accepted"] = true;
                    started["wait"] = false;
                    return started;
                });
            }

            case "pack_zip":
            {
                var outPath = TryString(request, "outPath") ?? TryString(request, "out_path");
                return await OnUiAsync(async () =>
                {
                    if (_plan is null)
                    {
                        var error = string.IsNullOrWhiteSpace(PlanError)
                            ? Localization.T("log.zip_no_plan")
                            : PlanError;
                        return new JsonObject { ["ok"] = false, ["error"] = error };
                    }

                    if (string.IsNullOrWhiteSpace(outPath))
                    {
                        outPath = Path.Combine(ResolvePackFolder(_firmwarePath), BuildZipName(_firmwarePath));
                    }

                    var packed = await PackZipToPathAsync(outPath!, _plan);
                    var state = BuildStateJson(packed.Ok,
                        packed.Ok ? Localization.F("zip.status_ready_fmt", packed.Path) : packed.Error);
                    state["zip_path"] = packed.Path;
                    state["zip_folder"] = packed.Folder;
                    state["zip_size"] = packed.Size;
                    if (!packed.Ok)
                    {
                        state["error"] = packed.Error;
                    }

                    return state;
                });
            }

            case "capture_ui":
            {
                var theme = TryString(request, "theme");
                var outPng = TryString(request, "outPng") ?? TryString(request, "out_png");
                return await OnUiAsync(async () =>
                {
                    if (CaptureUiHandler is null)
                    {
                        return new JsonObject { ["ok"] = false, ["error"] = Localization.T("msg.window_not_ready_capture") };
                    }

                    return await CaptureUiHandler(theme, outPng);
                });
            }

            default:
                return new JsonObject
                {
                    ["ok"] = false,
                    ["error"] = Localization.F("msg.unknown_command_fmt", cmd),
                    ["known"] = new JsonArray("ping", "state", "info", "load_and_flash", "set_wifi", "format_board", "restart_board", "pack_zip", "capture_ui", "capture_settings", "show", "set_theme", "set_hide_ip", "set_language", "set_display", "open_settings", "close_settings"),
                };
        }
    }

    private void SelectPortByName(string port)
    {
        var match = Ports.FirstOrDefault(p => p.PortName.Equals(port, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            RefreshPorts(initial: false);
            match = Ports.FirstOrDefault(p => p.PortName.Equals(port, StringComparison.OrdinalIgnoreCase));
        }

        if (match is not null)
        {
            if (!ReferenceEquals(match, SelectedPort))
            {
                if (_selectedPort?.PortName.Equals(port, StringComparison.OrdinalIgnoreCase) == true)
                {
                    _selectedPort = match;
                    OnPropertyChanged(nameof(SelectedPort));
                }
                else
                {
                    SelectedPort = match;
                }
            }
        }
        else
        {
            _config.Config.Port = port;
            ScheduleSave();
        }
    }

    private JsonObject BuildStateJson(bool? overrideOk = null, string? overrideMessage = null)
    {
        var pipeName = @"\\.\pipe\" + _pipe.PipeName;
        var themeIds = new JsonArray();
        foreach (var option in ThemeOptions)
        {
            themeIds.Add(option.Id);
        }

        var languageIds = new JsonArray();
        foreach (var option in LanguageOptions)
        {
            languageIds.Add(option.Code);
        }

        return new JsonObject
        {
            ["ok"] = overrideOk ?? true,
            ["program"] = ProgramId,
            ["version"] = AppVersion,
            ["pid"] = Environment.ProcessId,
            ["uptime_s"] = Math.Round((DateTime.Now - _startedAt).TotalSeconds, 1),
            ["port"] = SelectedPort?.PortName ?? _config.Config.Port,
            ["port_name"] = SelectedPort?.FriendlyName ?? "",
            ["state"] = StateId,
            ["state_label"] = StateText,
            ["board_ip"] = BoardIp,
            ["board_url"] = HasBoardIp ? BoardUrl : "",
            ["hide_ip"] = HideIp,
            ["last_operation_ok"] = _lastOpOk,
            ["last_operation_message"] = overrideMessage ?? _lastOpMessage,
            ["theme"] = _theme.Id,
            ["theme_name"] = _theme.DisplayName,
            ["themes"] = themeIds,
            ["language"] = Localization.Language,
            ["language_name"] = Localization.LanguageName,
            ["languages"] = languageIds,
            ["font_size"] = _config.Config.FontSize,
            ["zoom"] = _config.Config.Zoom,
            ["ui_scale"] = Math.Round(UiScale, 2),
            ["start_in_tray"] = _config.Config.StartInTray,
            ["open_maximized"] = _config.Config.OpenMaximized,
            ["settings_open"] = SettingsOpenHandler?.Invoke() ?? false,
            ["update"] = new JsonObject
            {
                ["status"] = UpdateStatusText,
                ["updater"] = Path.Combine(AppContext.BaseDirectory, "SiaUpdater.exe"),
            },
            ["hide_ip_tooltip"] = HideIpTooltip,
            ["footer"] = new JsonObject
            {
                ["brand"] = FooterBrand,
                ["site_url"] = FooterSiteUrl,
                ["author_url"] = FooterAuthorUrl,
                ["license"] = FooterLicense,
            },
            ["firmware_path"] = FirmwarePath,
            ["firmware_summary"] = ImageSummary,
            ["flash"] = new JsonObject
            {
                ["percent"] = Math.Round(ProgressPercent, 1),
                ["stage"] = ProgressTitle,
                ["stage_index"] = CurrentStageIndex,
                ["detail"] = ProgressDetail,
                ["baud"] = SelectedFlashBaud,
                ["monitor_baud"] = SelectedMonitorBaud,
            },
            ["monitor"] = new JsonObject
            {
                ["open"] = IsMonitorOpen,
                ["status"] = SerialStatusText,
                ["lines"] = SerialLines.Count,
            },
            ["wifi"] = new JsonObject
            {
                ["method"] = _config.Config.Wifi.Method,
                ["namespace"] = _config.Config.Wifi.Namespace,
                ["profiles"] = WifiProfiles.Count,
                ["ssid"] = WifiSsid,
                ["status"] = WifiStatusText,
                ["busy"] = IsWifiBusy,
            },
            ["pipe"] = new JsonObject
            {
                ["name"] = pipeName,
                ["listening"] = true,
                ["active"] = IsPipeActive,
                ["requests"] = PipeCommandCount,
                ["connections"] = PipeConnections,
                ["last_command"] = PipeLastCommand,
            },
            ["config_path"] = _config.ConfigPath,
        };
    }

    private static string? TryString(JsonObject request, string key)
    {
        try
        {
            if (request[key] is JsonValue value && value.TryGetValue<string>(out var s))
            {
                return s;
            }

            if (request[key] is JsonNode node)
            {
                return node.ToString();
            }
        }
        catch
        {
            // value of another type
        }

        return null;
    }

    private static int? TryInt(JsonObject request, string key)
    {
        try
        {
            if (request[key] is JsonValue value)
            {
                if (value.TryGetValue<int>(out var i))
                {
                    return i;
                }

                if (value.TryGetValue<long>(out var l))
                {
                    return (int)l;
                }

                if (value.TryGetValue<double>(out var d))
                {
                    return (int)d;
                }

                if (value.TryGetValue<string>(out var s) && int.TryParse(s, out var p))
                {
                    return p;
                }
            }
        }
        catch
        {
            // not a number
        }

        return null;
    }

    private static double? TryDouble(JsonObject request, string key)
    {
        try
        {
            if (request[key] is JsonValue value)
            {
                if (value.TryGetValue<double>(out var d))
                {
                    return d;
                }

                if (value.TryGetValue<long>(out var l))
                {
                    return l;
                }

                if (value.TryGetValue<string>(out var s)
                    && double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var p))
                {
                    return p;
                }
            }
        }
        catch
        {
            // not a number
        }

        return null;
    }

    private static bool? TryBool(JsonObject request, string key)
    {
        try
        {
            if (request[key] is JsonValue value)
            {
                if (value.TryGetValue<bool>(out var b))
                {
                    return b;
                }

                if (value.TryGetValue<string>(out var s) && bool.TryParse(s, out var p))
                {
                    return p;
                }

                if (value.TryGetValue<int>(out var i))
                {
                    return i != 0;
                }
            }
        }
        catch
        {
            // not a bool
        }

        return null;
    }

    // ------------------------------------------------------------------ UI thread

    private Task<T> OnUiAsync<T>(Func<T> action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            return Task.FromResult(action());
        }

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                tcs.TrySetResult(action());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    private Task<T> OnUiAsync<T>(Func<Task<T>> action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            return action();
        }

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var result = await action();
                tcs.TrySetResult(result);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    // ------------------------------------------------------------------ window services

    public void AttachWindowServices(
        IClipboardService clipboard,
        ILauncherService launcher,
        IFileDialogService dialogs,
        IWindowService windows)
    {
        _clipboard = clipboard;
        _launcher = launcher;
        _dialogs = dialogs;
        _windows = windows;
        _windows.OpenMaximized = _config.Config.OpenMaximized;
    }

    public void RaiseCommandStates()
    {
        FlashCommand.RaiseCanExecuteChanged();
        FormatBoardCommand.RaiseCanExecuteChanged();
        RestartBoardCommand.RaiseCanExecuteChanged();
        PackZipCommand.RaiseCanExecuteChanged();
        WriteWifiCommand.RaiseCanExecuteChanged();
        BrowseFirmwareCommand.RaiseCanExecuteChanged();
        CopyIpCommand.RaiseCanExecuteChanged();
        OpenPanelCommand.RaiseCanExecuteChanged();
        DeleteWifiProfileCommand.RaiseCanExecuteChanged();
    }

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void PersistNow()
    {
        _saveTimer.Stop();
        _config.Config.FirmwarePath = _firmwarePath;
        _config.Config.Port = SelectedPort?.PortName ?? _config.Config.Port;
        _config.Save();
    }

    public void RequestSerialScroll()
    {
        if (AutoScroll)
        {
            SerialScrollRequested?.Invoke();
        }
    }

    private static string ReadVersion()
    {
        try
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(path))
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                var version = info.ProductVersion ?? info.FileVersion ?? "0.0.0";
                var plus = version.IndexOf('+');
                return plus > 0 ? version.Substring(0, plus) : version;
            }
        }
        catch
        {
            // assembly version fallback below
        }

        return typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _portsTimer.Stop();
        _saveTimer.Stop();
        _pipePulseTimer.Stop();
        _operationCts?.Cancel();
        _monitor.LineReceived -= OnMonitorLine;
        _monitor.StateChanged -= OnMonitorStateChanged;
        _monitor.Dispose();
        _pipe.Dispose();
        _opGate.Dispose();
    }
}
