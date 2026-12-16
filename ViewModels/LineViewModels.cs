/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using SiaFlasher.Models;
using SiaFlasher.Services;

namespace SiaFlasher.ViewModels;

public sealed class LogLineViewModel : ObservableObject
{
    private string _text;

    public LogLineViewModel(string time, string text, LogKind kind, bool hideIp = true, string? ssid = null)
    {
        Time = time;
        RawText = text;
        MaskedText = BoardLogParser.MaskText(text, ssid);
        _text = hideIp ? MaskedText : RawText;
        Kind = kind;
    }

    public string Time { get; }
    public string RawText { get; }
    public string MaskedText { get; }
    public LogKind Kind { get; }

    /// <summary>Line text for display: full or with masked IP addresses.</summary>
    public string Text
    {
        get => _text;
        private set => SetProperty(ref _text, value);
    }

    public void ApplyMask(bool hideIp)
    {
        var next = hideIp ? MaskedText : RawText;
        if (!string.Equals(_text, next, StringComparison.Ordinal))
        {
            Text = next;
        }
    }
    public string DecoratedText => Kind == LogKind.Monitor ? Text : Text;

    public bool IsInfo => Kind == LogKind.Info;
    public bool IsSystem => Kind == LogKind.System;
    public bool IsSuccess => Kind == LogKind.Success;
    public bool IsWarning => Kind == LogKind.Warning;
    public bool IsError => Kind == LogKind.Error;
    public bool IsIp => Kind == LogKind.Ip;
    public bool IsMonitor => Kind == LogKind.Monitor;
}

public sealed class StageViewModel : ObservableObject
{
    private bool _isDone;
    private bool _isActive;
    private string _title;

    public StageViewModel(int number, string title, string code)
    {
        Number = number;
        _title = title;
        Code = code;
    }

    public int Number { get; }
    public string Code { get; }

    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    public void SetTitle(string title) => Title = title;

    public bool IsDone
    {
        get => _isDone;
        private set
        {
            if (SetProperty(ref _isDone, value))
            {
                OnPropertyChanged(nameof(IsPending));
                OnPropertyChanged(nameof(StateText));
            }
        }
    }

    public bool IsActive
    {
        get => _isActive;
        private set
        {
            if (SetProperty(ref _isActive, value))
            {
                OnPropertyChanged(nameof(IsPending));
                OnPropertyChanged(nameof(StateText));
            }
        }
    }

    public bool IsPending => !IsDone && !IsActive;

    public string StateText => IsDone ? "✓" : IsActive ? "●" : (Number + 1).ToString();

    public void Set(bool done, bool active)
    {
        IsDone = done;
        IsActive = active;
    }
}
