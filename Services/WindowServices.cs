/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace SiaFlasher.Services;

public sealed class WindowClipboardService : IClipboardService
{
    private Window? _window;

    public void Attach(Window window) => _window = window;

    public async Task SetTextAsync(string text)
    {
        if (_window?.Clipboard is null)
        {
            return;
        }

        await _window.Clipboard.SetTextAsync(text);
    }
}

public sealed class SystemLauncherService : ILauncherService
{
    public void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // браузер мог не открыться — не роняем программу
        }
    }
}

public sealed class WindowFileDialogService : IFileDialogService
{
    private Window? _window;

    public void Attach(Window window) => _window = window;

    public async Task<string?> PickBinFileAsync(string? initialPath)
    {
        if (_window?.StorageProvider is not { } storage)
        {
            return null;
        }

        var start = default(IStorageFolder?);
        try
        {
            if (!string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath))
            {
                start = await storage.TryGetFolderFromPathAsync(initialPath!);
            }
        }
        catch
        {
            start = null;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Localization.T("dialog.pick_firmware_title"),
            AllowMultiple = false,
            SuggestedStartLocation = start,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(Localization.T("dialog.firmware_filetype")) { Patterns = new[] { "*.bin" } },
                new FilePickerFileType(Localization.T("dialog.all_files")) { Patterns = new[] { "*.*" } },
            },
        });

        if (files.Count == 0)
        {
            return null;
        }

        return files[0].TryGetLocalPath();
    }
}

public sealed class MainWindowService : IWindowService
{
    private Window? _window;

    public bool OpenMaximized { get; set; }
    public event Action? Shown;

    public void Attach(Window window) => _window = window;

    public Task ShowWindowAsync()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_window is null)
            {
                return;
            }

            if (!_window.IsVisible)
            {
                _window.Show();
            }

            if (OpenMaximized)
            {
                _window.WindowState = WindowState.Maximized;
            }
            else if (_window.WindowState == WindowState.Minimized)
            {
                _window.WindowState = WindowState.Normal;
            }

            _window.Activate();
            Shown?.Invoke();
        });
        return Task.CompletedTask;
    }
}
