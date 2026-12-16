/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using SiaFlasher.Models;
using SiaFlasher.Services;

namespace SiaFlasher.ViewModels;

/// <summary>Theme switcher button built from the themes/*.json catalog.</summary>
public sealed class ThemeOptionViewModel : ObservableObject
{
    private readonly ThemePalette _palette;
    private bool _isActive;
    private string _tooltip;

    public ThemeOptionViewModel(ThemePalette palette, Action<string> select)
    {
        _palette = palette;
        Id = palette.Id;
        DisplayName = palette.DisplayName;
        _tooltip = ResolveTooltip();
        SelectCommand = new RelayCommand(() => select(Id));
    }

    public string Id { get; }
    public string DisplayName { get; }
    public RelayCommand SelectCommand { get; }

    public string Tooltip
    {
        get => _tooltip;
        private set => SetProperty(ref _tooltip, value);
    }

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    public void RefreshLocalization()
    {
        Tooltip = ResolveTooltip();
    }

    private string ResolveTooltip()
    {
        var tooltip = _palette.GetLabels(Localization.Language).ThemeTooltip;
        return string.IsNullOrWhiteSpace(tooltip) ? _palette.DisplayName : tooltip;
    }
}
