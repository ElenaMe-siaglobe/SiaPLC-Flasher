/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.Diagnostics;

namespace SiaFlasher.Services;

/// <summary>Launches the ecosystem SiaUpdater.exe next to the program; never downloads archives itself.</summary>
public static class UpdateService
{
    public static bool Start(bool silent, IAppLogger? log = null)
    {
        try
        {
            var dir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            var updater = Path.Combine(dir, "SiaUpdater.exe");
            if (!File.Exists(updater))
            {
                log?.Warn(Localization.T("update.log_missing"));
                return false;
            }

            var exePath = Environment.ProcessPath ?? Path.Combine(dir, "SiaPLC-Flasher.exe");
            var psi = new ProcessStartInfo
            {
                FileName = updater,
                WorkingDirectory = dir,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var arg in new[]
                     {
                         "--check", "--id", Program.ProgramId, "--dir", dir,
                         "--exe", exePath, "--pid", Environment.ProcessId.ToString(),
                         "--version", AppInfo.Version, "--mode", AppInfo.BuildMode,
                         "--name", "SiaPLC-Flasher", "--kill", "SiaPLC-Flasher.exe",
                         "--log", silent ? "--auto" : "--show",
                     })
            {
                psi.ArgumentList.Add(arg);
            }

            log?.Info(Localization.T(silent ? "app.log_update_check" : "update.log_manual_start"));
            Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            log?.Warn(Localization.F("update.log_failed_fmt", ex.Message));
            return false;
        }
    }
}
