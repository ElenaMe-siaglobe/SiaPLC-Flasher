/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SiaFlasher.Models;

namespace SiaFlasher.Services;

public sealed class EsptoolFlashService : IFlashService
{
    private static readonly Regex WritePercent = new(@"Writing at\s+0x[0-9a-fA-F]+\.\.\.\s*\((\d+)\s*%\)", RegexOptions.Compiled);
    private static readonly Regex Compressed = new(@"Compressed\s+\d+\s+bytes", RegexOptions.Compiled);
    private static readonly Regex WroteBytes = new(@"Wrote\s+\d+\s+bytes", RegexOptions.Compiled);

    private readonly IConfigService _config;
    private readonly IAppLogger _log;

    public EsptoolFlashService(IConfigService config, IAppLogger log)
    {
        _config = config;
        _log = log;
    }

    public Task<EsptoolResult> WriteRegionsAsync(
        BoardProfile board,
        string portName,
        int baud,
        int fallbackBaud,
        IReadOnlyList<FlashRegion> regions,
        Action<FlashProgress>? progress,
        Action<string>? log,
        CancellationToken cancellationToken)
        => WriteWithRollbackAsync(board, portName, baud, fallbackBaud, regions, progress, log, cancellationToken);

    public Task<EsptoolResult> WriteFileAtAsync(
        BoardProfile board,
        string portName,
        int baud,
        int fallbackBaud,
        FlashRegion region,
        Action<FlashProgress>? progress,
        Action<string>? log,
        CancellationToken cancellationToken)
        => WriteWithRollbackAsync(board, portName, baud, fallbackBaud, new[] { region }, progress, log, cancellationToken);

    public Task<EsptoolResult> EraseFlashAsync(
        BoardProfile board,
        string portName,
        int baud,
        int fallbackBaud,
        Action<FlashProgress>? progress,
        Action<string>? log,
        CancellationToken cancellationToken)
        => EraseWithRollbackAsync(board, portName, baud, fallbackBaud, progress, log, cancellationToken);

    private async Task<EsptoolResult> EraseWithRollbackAsync(
        BoardProfile board,
        string portName,
        int baud,
        int fallbackBaud,
        Action<FlashProgress>? progress,
        Action<string>? log,
        CancellationToken cancellationToken)
    {
        var first = await RunEraseOnceAsync(board, portName, baud, progress, log, cancellationToken);
        if (first.Ok)
        {
            return first;
        }

        // Если резервная скорость не ниже текущей (частый случай 460800/460800),
        // для стирания пробуем медленный 115200 — так плата отвечает надёжнее.
        var retryBaud = fallbackBaud;
        if (retryBaud >= baud && baud > 115200)
        {
            retryBaud = 115200;
        }

        if (baud > retryBaud && LooksLikeSyncFailure(first.Message))
        {
            log?.Invoke(Localization.F("esptool.fallback_log_fmt", baud, retryBaud));
            _log.Warn(Localization.F("esptool.fallback_warn_fmt", baud, retryBaud, first.Message));
            var second = await RunEraseOnceAsync(board, portName, retryBaud, progress, log, cancellationToken);
            return second with { RolledBackBaud = true };
        }

        return first;
    }

    private async Task<EsptoolResult> RunEraseOnceAsync(
        BoardProfile board,
        string portName,
        int baud,
        Action<FlashProgress>? progress,
        Action<string>? log,
        CancellationToken cancellationToken)
    {
        var esptool = _config.ResolveEsptoolPath();
        if (!File.Exists(esptool))
        {
            var msg = Localization.F("esptool.not_found_fmt", esptool);
            log?.Invoke(msg);
            _log.Error(msg);
            return new EsptoolResult(false, msg, -1, false, baud);
        }

        if (string.IsNullOrWhiteSpace(portName))
        {
            return new EsptoolResult(false, Localization.T("esptool.port_not_selected"), -2, false, baud);
        }

        var outputTail = new StringBuilder();
        var psi = new ProcessStartInfo
        {
            FileName = esptool,
            WorkingDirectory = Path.GetDirectoryName(esptool) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("--chip");
        psi.ArgumentList.Add(board.Chip);
        psi.ArgumentList.Add("--port");
        psi.ArgumentList.Add(portName);
        psi.ArgumentList.Add("--baud");
        psi.ArgumentList.Add(baud.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("--before");
        psi.ArgumentList.Add("default_reset");
        psi.ArgumentList.Add("--after");
        psi.ArgumentList.Add("hard_reset");
        psi.ArgumentList.Add("erase_flash");

        _log.Info(Localization.F("esptool.log_erase_start_fmt", board.Chip, portName, baud));
        progress?.Invoke(new FlashProgress(0, Localization.T("stage.connect"), 3,
            Localization.F("esptool.progress_start_detail_fmt", portName, baud)));

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
            {
                return new EsptoolResult(false, Localization.T("esptool.not_started"), -3, false, baud);
            }
        }
        catch (Exception ex)
        {
            var msg = Localization.F("esptool.start_error_fmt", ex.Message);
            log?.Invoke(msg);
            _log.Error(Localization.T("esptool.log_start_error"), ex);
            return new EsptoolResult(false, msg, -3, false, baud);
        }

        void OnLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                return;
            }

            outputTail.AppendLine(line);
            if (outputTail.Length > 4000)
            {
                outputTail.Remove(0, outputTail.Length - 3000);
            }

            var lower = line.ToLowerInvariant();
            if (lower.Contains("connecting") || lower.Contains("failed to connect"))
            {
                progress?.Invoke(new FlashProgress(0, Localization.T("stage.connect"),
                    lower.Contains("failed") ? 3 : 6, Localization.T("esptool.progress_syncing")));
            }
            else if (lower.Contains("chip is") || lower.Contains("detecting chip"))
            {
                progress?.Invoke(new FlashProgress(0, Localization.T("stage.connect"), 9, line.Trim()));
            }
            else if (lower.Contains("chip erase completed") || lower.Contains("erase completed"))
            {
                progress?.Invoke(new FlashProgress(1, Localization.T("progress.erase_title"), 90,
                    Localization.T("esptool.erase_progress_done")));
                log?.Invoke(Localization.T("esptool.log_erase_done"));
            }
            else if (lower.Contains("erasing flash") || lower.Contains("erasing"))
            {
                progress?.Invoke(new FlashProgress(1, Localization.T("progress.erase_title"), 25,
                    Localization.T("esptool.erase_progress_erasing")));
                log?.Invoke(Localization.T("esptool.log_erasing"));
            }
            else if (lower.Contains("leaving") || lower.Contains("hard resetting"))
            {
                progress?.Invoke(new FlashProgress(4, Localization.T("stage.reboot"), 97,
                    Localization.T("esptool.progress_rebooting")));
                if (lower.Contains("hard resetting"))
                {
                    log?.Invoke(Localization.T("esptool.log_rebooting"));
                }
            }

            if (lower.Contains("fatal error") || lower.Contains("error:") || lower.Contains("warning:") || lower.Contains("failed"))
            {
                log?.Invoke("esptool: " + line.Trim());
            }
        }

        var outTask = PumpAsync(process.StandardOutput, OnLine);
        var errTask = PumpAsync(process.StandardError, OnLine);

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // процесс уже завершился
            }

            return new EsptoolResult(false, Localization.T("esptool.erase_cancelled"), -4, false, baud);
        }

        await Task.WhenAll(outTask, errTask);
        var exit = process.ExitCode;
        if (exit == 0)
        {
            progress?.Invoke(new FlashProgress(4, Localization.T("stage.reboot"), 100,
                Localization.T("esptool.erase_result_success")));
            return new EsptoolResult(true, Localization.T("esptool.erase_result_success"), 0, false, baud);
        }

        var tail = outputTail.ToString().Trim();
        var lastLine = tail.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .LastOrDefault(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)
                || l.Contains("failed", StringComparison.OrdinalIgnoreCase)
                || l.Contains("timed out", StringComparison.OrdinalIgnoreCase))
            ?? tail.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim()
            ?? Localization.T("esptool.unknown_error");
        var message = Localization.F("esptool.erase_exit_code_fmt", exit, lastLine);
        _log.Warn(message);
        log?.Invoke(Localization.F("esptool.log_flash_error_fmt", lastLine));
        return new EsptoolResult(false, message, exit, false, baud);
    }

    private async Task<EsptoolResult> WriteWithRollbackAsync(
        BoardProfile board,
        string portName,
        int baud,
        int fallbackBaud,
        IReadOnlyList<FlashRegion> regions,
        Action<FlashProgress>? progress,
        Action<string>? log,
        CancellationToken cancellationToken)
    {
        var first = await RunOnceAsync(board, portName, baud, regions, progress, log, cancellationToken);
        if (first.Ok)
        {
            return first;
        }

        // Умный автооткат: высокая скорость не синхронизировалась — пробуем резервную.
        if (baud > fallbackBaud && LooksLikeSyncFailure(first.Message))
        {
            log?.Invoke(Localization.F("esptool.fallback_log_fmt", baud, fallbackBaud));
            _log.Warn(Localization.F("esptool.fallback_warn_fmt", baud, fallbackBaud, first.Message));
            var second = await RunOnceAsync(board, portName, fallbackBaud, regions, progress, log, cancellationToken);
            return second with { RolledBackBaud = true };
        }

        return first;
    }

    private static bool LooksLikeSyncFailure(string message)
    {
        var text = message.ToLowerInvariant();
        return text.Contains("failed to connect")
            || text.Contains("timed out waiting for packet")
            || text.Contains("no serial data received")
            || text.Contains("invalid head of packet")
            || text.Contains("failed to sync")
            || text.Contains("sync")
            || text.Contains("packet header");
    }

    private async Task<EsptoolResult> RunOnceAsync(
        BoardProfile board,
        string portName,
        int baud,
        IReadOnlyList<FlashRegion> regions,
        Action<FlashProgress>? progress,
        Action<string>? log,
        CancellationToken cancellationToken)
    {
        var esptool = _config.ResolveEsptoolPath();
        if (!File.Exists(esptool))
        {
            var msg = Localization.F("esptool.not_found_fmt", esptool);
            log?.Invoke(msg);
            _log.Error(msg);
            return new EsptoolResult(false, msg, -1, false, baud);
        }

        if (string.IsNullOrWhiteSpace(portName))
        {
            return new EsptoolResult(false, Localization.T("esptool.port_not_selected"), -2, false, baud);
        }

        var totalBytes = Math.Max(1, regions.Sum(r => r.Size));
        var completedBytes = 0L;
        var regionIndex = -1;
        var outputTail = new StringBuilder();

        var psi = new ProcessStartInfo
        {
            FileName = esptool,
            WorkingDirectory = Path.GetDirectoryName(esptool) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("--chip");
        psi.ArgumentList.Add(board.Chip);
        psi.ArgumentList.Add("--port");
        psi.ArgumentList.Add(portName);
        psi.ArgumentList.Add("--baud");
        psi.ArgumentList.Add(baud.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("--before");
        psi.ArgumentList.Add("default_reset");
        psi.ArgumentList.Add("--after");
        psi.ArgumentList.Add("hard_reset");
        psi.ArgumentList.Add("write_flash");
        psi.ArgumentList.Add("--flash_mode");
        psi.ArgumentList.Add(board.FlashMode);
        psi.ArgumentList.Add("--flash_freq");
        psi.ArgumentList.Add(board.FlashFreq);
        psi.ArgumentList.Add("--flash_size");
        psi.ArgumentList.Add(board.FlashSize);
        psi.ArgumentList.Add("-z");
        foreach (var region in regions)
        {
            psi.ArgumentList.Add("0x" + region.Offset.ToString("X", CultureInfo.InvariantCulture));
            psi.ArgumentList.Add(region.FilePath);
        }

        _log.Info(Localization.F("esptool.log_start_fmt", board.Chip, portName, baud, regions.Count, totalBytes));
        progress?.Invoke(new FlashProgress(0, Localization.T("stage.connect"), 3, Localization.F("esptool.progress_start_detail_fmt", portName, baud)));

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
            {
                return new EsptoolResult(false, Localization.T("esptool.not_started"), -3, false, baud);
            }
        }
        catch (Exception ex)
        {
            var msg = Localization.F("esptool.start_error_fmt", ex.Message);
            log?.Invoke(msg);
            _log.Error(Localization.T("esptool.log_start_error"), ex);
            return new EsptoolResult(false, msg, -3, false, baud);
        }

        void OnLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                return;
            }

            outputTail.AppendLine(line);
            if (outputTail.Length > 4000)
            {
                outputTail.Remove(0, outputTail.Length - 3000);
            }

            var lower = line.ToLowerInvariant();
            if (Compressed.IsMatch(line))
            {
                regionIndex = Math.Min(regionIndex + 1, regions.Count - 1);
                if (regionIndex < 0)
                {
                    regionIndex = 0;
                }

                progress?.Invoke(new FlashProgress(2, Localization.T("stage.write"), MapWriting(completedBytes, regions[regionIndex], 0, totalBytes), Localization.F("esptool.progress_writing_detail_fmt", regions[regionIndex].Label)));
                return;
            }

            var percentMatch = WritePercent.Match(line);
            if (percentMatch.Success && int.TryParse(percentMatch.Groups[1].Value, out var percent))
            {
                if (regionIndex < 0)
                {
                    regionIndex = 0;
                }

                var region = regions[Math.Min(regionIndex, regions.Count - 1)];
                var done = completedBytes + (long)(region.Size * (percent / 100.0));
                var detail = Localization.F("esptool.progress_writing_detail2_fmt", region.Label, percent, BoardLogParser.FormatBytes(done), BoardLogParser.FormatBytes(totalBytes));
                progress?.Invoke(new FlashProgress(2, Localization.T("stage.write"), MapWriting(completedBytes, region, percent, totalBytes), detail));
                return;
            }

            if (WroteBytes.IsMatch(line))
            {
                var idx = Math.Min(Math.Max(regionIndex, 0), regions.Count - 1);
                completedBytes += regions[idx].Size;
                regionIndex = idx + 1;
                return;
            }

            if (lower.Contains("connecting") || lower.Contains("failed to connect"))
            {
                progress?.Invoke(new FlashProgress(0, Localization.T("stage.connect"), lower.Contains("failed") ? 3 : 6, Localization.T("esptool.progress_syncing")));
            }
            else if (lower.Contains("chip is") || lower.Contains("detecting chip"))
            {
                progress?.Invoke(new FlashProgress(0, Localization.T("stage.connect"), 9, line.Trim()));
            }
            else if (lower.Contains("uploading stub") || lower.Contains("running stub") || lower.Contains("stub running"))
            {
                progress?.Invoke(new FlashProgress(0, Localization.T("stage.connect"), 12, Localization.T("esptool.progress_loader_started")));
                if (lower.Contains("stub running"))
                {
                    log?.Invoke(Localization.T("esptool.log_loader_activated"));
                }
            }
            else if (lower.Contains("changing baud") || lower.Contains("changed."))
            {
                progress?.Invoke(new FlashProgress(0, Localization.T("stage.connect"), 15, Localization.F("esptool.progress_speed_fmt", baud)));
            }
            else if (lower.Contains("flash will be erased") || lower.Contains("erasing flash"))
            {
                progress?.Invoke(new FlashProgress(1, Localization.T("stage.erase"), 20, line.Trim()));
                log?.Invoke(Localization.T("esptool.log_erasing"));
            }
            else if (lower.Contains("hash of data verified"))
            {
                progress?.Invoke(new FlashProgress(3, Localization.T("stage.verify"), 93, Localization.T("esptool.progress_hash_verified")));
                log?.Invoke(Localization.T("esptool.log_verify_ok"));
            }
            else if (lower.Contains("leaving") || lower.Contains("hard resetting"))
            {
                progress?.Invoke(new FlashProgress(4, Localization.T("stage.reboot"), 97, Localization.T("esptool.progress_rebooting")));
                if (lower.Contains("hard resetting"))
                {
                    log?.Invoke(Localization.T("esptool.log_rebooting"));
                }
            }

            if (lower.Contains("fatal error") || lower.Contains("error:") || lower.Contains("warning:") || lower.Contains("failed"))
            {
                log?.Invoke("esptool: " + line.Trim());
            }
        }

        var outTask = PumpAsync(process.StandardOutput, OnLine);
        var errTask = PumpAsync(process.StandardError, OnLine);

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // процесс уже завершился
            }

            return new EsptoolResult(false, Localization.T("esptool.cancelled"), -4, false, baud);
        }

        await Task.WhenAll(outTask, errTask);
        var exit = process.ExitCode;
        if (exit == 0)
        {
            progress?.Invoke(new FlashProgress(4, Localization.T("stage.reboot"), 100, Localization.T("esptool.progress_done")));
            return new EsptoolResult(true, Localization.T("esptool.result_success"), 0, false, baud);
        }

        var tail = outputTail.ToString().Trim();
        var lastLine = tail.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .LastOrDefault(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)
                || l.Contains("failed", StringComparison.OrdinalIgnoreCase)
                || l.Contains("timed out", StringComparison.OrdinalIgnoreCase))
            ?? tail.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim()
            ?? Localization.T("esptool.unknown_error");
        var message = Localization.F("esptool.exit_code_fmt", exit, lastLine);
        _log.Warn(message);
        log?.Invoke(Localization.F("esptool.log_flash_error_fmt", lastLine));
        return new EsptoolResult(false, message, exit, false, baud);
    }

    private static double MapWriting(long completedBytes, FlashRegion region, int currentPercent, long totalBytes)
    {
        var done = completedBytes + region.Size * Math.Clamp(currentPercent, 0, 100) / 100.0;
        return 25.0 + 65.0 * Math.Clamp(done / Math.Max(1, totalBytes), 0, 1);
    }

    private static async Task PumpAsync(StreamReader reader, Action<string> onLine)
    {
        try
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                onLine(line);
            }
        }
        catch
        {
            // процесс мог завершиться
        }
    }
}
