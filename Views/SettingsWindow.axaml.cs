/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using SiaFlasher.Controls;
using SiaFlasher.Services;
using SiaFlasher.ViewModels;

namespace SiaFlasher.Views;

public partial class SettingsWindow : Window
{
    private readonly MainViewModel _vm;

    public SettingsWindow(MainViewModel vm)
    {
        InitializeComponent();
        WindowChrome.ApplyWorkAreaFit(this, 940, 880, 760, 620);
        _vm = vm;
        DataContext = vm;
        WindowChrome.AttachDrag(this, TitleBar);
        Opened += (_, _) =>
        {
            Loc.Apply(this);
            ApplyScale(_vm.UiScale);
        };
        PropertyChanged += OnWindowPropertyChanged;
        Closed += OnWindowClosed;
        _vm.UiScaleChanged += OnUiScaleChanged;
        Localization.LanguageChanged += OnLanguageChanged;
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
            SettingsScaleHost.LayoutTransform = Math.Abs(scale - 1.0) < 0.001
                ? null
                : new ScaleTransform(scale, scale);
        }
        catch
        {
            // scale is not critical for operation
        }
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == WindowStateProperty)
        {
            MaximizeGlyph.Text = WindowState == WindowState.Maximized ? "❐" : "□";
        }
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

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _vm.UiScaleChanged -= OnUiScaleChanged;
        Localization.LanguageChanged -= OnLanguageChanged;
    }
}
