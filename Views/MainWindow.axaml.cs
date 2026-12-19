/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.ComponentModel;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using SiaFlasher.Controls;
using SiaFlasher.Models;
using SiaFlasher.Services;
using SiaFlasher.ViewModels;

namespace SiaFlasher.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly UiCaptureService _capture;
    private readonly DispatcherTimer _logRefreshTimer;
    private SettingsWindow? _settingsWindow;
    private bool _serialLogDirty;
    private bool _appLogDirty;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        WindowChrome.ApplyWorkAreaFit(this, 1400, 980, 1100, 700);
        _vm = vm;
        DataContext = vm;
        WindowChrome.AttachDrag(this, HeaderBar);

        _capture = new UiCaptureService(this, vm);
        vm.CaptureUiHandler = (theme, outPng) => _capture.CaptureAsync(theme, outPng);
        vm.CaptureSettingsHandler = CaptureSettingsAsync;
        vm.ShowSettingsHandler = ShowSettings;
        vm.CloseSettingsHandler = CloseSettings;
        vm.SettingsOpenHandler = () => _settingsWindow is { IsVisible: true };
        _logRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _logRefreshTimer.Tick += (_, _) => FlushLogEditors();
        vm.UiScaleChanged += OnUiScaleChanged;
        vm.SerialLines.CollectionChanged += OnSerialLinesChanged;
        vm.AppLog.CollectionChanged += OnAppLogChanged;
        vm.PropertyChanged += OnViewModelPropertyChanged;
        ThemeManager.ThemeApplied += OnThemeApplied;
        RefreshLogEditors(autoScroll: false);

        Closing += OnWindowClosing;
        PropertyChanged += OnWindowPropertyChanged;
        Opened += (_, _) =>
        {
            Loc.Apply(this);
            ApplyScale(_vm.UiScale);
        };
        Localization.LanguageChanged += OnLanguageChanged;
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == WindowStateProperty)
        {
        MaximizeGlyph.Data = StreamGeometry.Parse(
            WindowState == WindowState.Maximized ? "M9 9h10v10H9z M5 15V5h10" : "M5 5h14v14H5z");
        }
    }

    private void OnLanguageChanged()
    {
        Dispatcher.UIThread.Post(() => Loc.Apply(this));
    }

    private void OnUiScaleChanged()
    {
        Dispatcher.UIThread.Post(() => ApplyScale(_vm.UiScale));
    }

    private void ApplyScale(double scale)
    {
        try
        {
            ScaleHost.LayoutTransform = Math.Abs(scale - 1.0) < 0.001
                ? null
                : new ScaleTransform(scale, scale);
        }
        catch
        {
            // scale is not critical for operation
        }
    }

    private void OnSerialLinesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        _serialLogDirty = true;
        ScheduleLogRefresh();
    }

    private void OnAppLogChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        _appLogDirty = true;
        ScheduleLogRefresh();
    }

    private void ScheduleLogRefresh()
    {
        if (!_logRefreshTimer.IsEnabled)
        {
            _logRefreshTimer.Start();
        }
    }

    private void FlushLogEditors()
    {
        _logRefreshTimer.Stop();
        if (_serialLogDirty)
        {
            _serialLogDirty = false;
            SerialEditor.SetLines(_vm.SerialLines, _vm.AutoScroll);
        }

        if (_appLogDirty)
        {
            _appLogDirty = false;
            AppLogEditor.SetLines(_vm.AppLog, _vm.AutoScroll);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.HideIp))
        {
            RefreshLogEditors(autoScroll: false);
        }
    }

    private void OnThemeApplied(ThemePalette palette)
    {
        Dispatcher.UIThread.Post(() =>
        {
            SerialEditor.RefreshColors();
            AppLogEditor.RefreshColors();
        });
    }

    private void RefreshLogEditors(bool autoScroll)
    {
        _logRefreshTimer.Stop();
        _serialLogDirty = false;
        _appLogDirty = false;
        SerialEditor.SetLines(_vm.SerialLines, autoScroll);
        AppLogEditor.SetLines(_vm.AppLog, autoScroll);
    }

    private void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        ShowSettings();
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnMaximizeClick(object? sender, RoutedEventArgs e)
    {
        WindowChrome.ToggleMaximize(this);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    private void ShowSettings()
    {
        if (_settingsWindow is { IsVisible: true })
        {
            _settingsWindow.Activate();
            return;
        }

        var window = new SettingsWindow(_vm);
        _settingsWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_settingsWindow, window))
            {
                _settingsWindow = null;
            }
        };
        window.Show();
        window.Activate();
        _vm.AddAppLog(Localization.T("log.settings_opened"), LogKind.Info);
    }

    private void CloseSettings()
    {
        if (_settingsWindow is { } window)
        {
            window.Close();
            _settingsWindow = null;
        }
    }

    private async Task<JsonObject> CaptureSettingsAsync(string? theme, string? language, string? outPng)
    {
        if (!string.IsNullOrWhiteSpace(language))
        {
            _vm.SetLanguage(language, persist: true);
        }

        if (!string.IsNullOrWhiteSpace(theme))
        {
            _vm.ApplyThemeForCapture(theme);
        }

        ShowSettings();
        var window = _settingsWindow;
        if (window is null)
        {
            return new JsonObject { ["ok"] = false, ["error"] = Localization.T("msg.window_not_ready_capture") };
        }

        window.Activate();
        var result = await _capture.CaptureWindowAsync(window, theme, outPng, "settings");
        result["settings_open"] = _settingsWindow is { IsVisible: true };
        result["language"] = Localization.Language;
        return result;
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!App.IsExiting)
        {
            e.Cancel = true;
            if (_settingsWindow is { IsVisible: true })
            {
                _settingsWindow.Hide();
            }

            Hide();
            _vm.AddAppLog(Localization.T("log.window_minimized"), LogKind.Info);
            return;
        }

        _vm.UiScaleChanged -= OnUiScaleChanged;
        Localization.LanguageChanged -= OnLanguageChanged;
        _logRefreshTimer.Stop();
        _vm.SerialLines.CollectionChanged -= OnSerialLinesChanged;
        _vm.AppLog.CollectionChanged -= OnAppLogChanged;
        _vm.PropertyChanged -= OnViewModelPropertyChanged;
        ThemeManager.ThemeApplied -= OnThemeApplied;
        _vm.PersistNow();
    }
}
