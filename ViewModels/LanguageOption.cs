/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
namespace SiaFlasher.ViewModels;

/// <summary>Language item for header and settings selectors.</summary>
public sealed class LanguageOption : ObservableObject
{
    private bool _isActive;

    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string CodeUpper => Code.ToUpperInvariant();
    public string Display => CodeUpper + " · " + Name;
    public RelayCommand? SelectCommand { get; init; }

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }
}
