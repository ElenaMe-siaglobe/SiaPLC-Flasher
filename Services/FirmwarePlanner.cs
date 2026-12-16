/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.Globalization;
using System.Text;
using SiaFlasher.Models;

namespace SiaFlasher.Services;

public static class FirmwarePlanner
{
    public static long ParseHex(string value, string what)
    {
        var text = (value ?? "").Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (long.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
        }
        else if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var dec))
        {
            return dec;
        }

        throw new FormatException(Localization.F("planner.invalid_address_fmt", what, value));
    }

    public static FlashPlan? CreatePlan(string? firmwarePath, BoardProfile board, bool forceFileSet, out string error, out bool isSet)
    {
        isSet = false;
        error = "";
        if (string.IsNullOrWhiteSpace(firmwarePath))
        {
            error = Localization.T("planner.firmware_not_selected");
            return null;
        }

        string full;
        try
        {
            full = Path.GetFullPath(firmwarePath);
        }
        catch (Exception ex)
        {
            error = Localization.F("planner.invalid_path_fmt", ex.Message);
            return null;
        }

        if (!File.Exists(full))
        {
            error = Localization.F("planner.file_not_found_fmt", full);
            return null;
        }

        var dir = Path.GetDirectoryName(full)!;
        var fileName = Path.GetFileName(full);
        var nameMerged = fileName.Contains("merged", StringComparison.OrdinalIgnoreCase);
        var bootPath = Path.Combine(dir, "bootloader.bin");
        var partPath = Path.Combine(dir, "partitions.bin");
        var firmwarePathInDir = Path.Combine(dir, "firmware.bin");
        var hasSiblings = File.Exists(bootPath) && File.Exists(partPath) && File.Exists(firmwarePathInDir);
        var nameInSet = fileName.Equals("bootloader.bin", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("partitions.bin", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("firmware.bin", StringComparison.OrdinalIgnoreCase);
        var useSet = forceFileSet || (!nameMerged && hasSiblings && nameInSet);

        try
        {
            if (useSet)
            {
                if (!File.Exists(bootPath) || !File.Exists(partPath))
                {
                    error = Localization.T("planner.set_requires_files");
                    return null;
                }

                var appPath = nameInSet && !fileName.Equals("bootloader.bin", StringComparison.OrdinalIgnoreCase)
                    && !fileName.Equals("partitions.bin", StringComparison.OrdinalIgnoreCase)
                    ? full
                    : firmwarePathInDir;
                if (!File.Exists(appPath))
                {
                    error = Localization.T("planner.set_no_firmware");
                    return null;
                }

                var regions = new List<FlashRegion>
                {
                    new() { Offset = ParseHex(board.BootloaderOffset, "bootloader"), FilePath = bootPath, Size = new FileInfo(bootPath).Length },
                    new() { Offset = ParseHex(board.PartitionsOffset, "partitions"), FilePath = partPath, Size = new FileInfo(partPath).Length },
                    new() { Offset = ParseHex(board.FirmwareOffset, "firmware"), FilePath = appPath, Size = new FileInfo(appPath).Length },
                };

                // Образ данных LittleFS (панель, шаблоны, настройки) лежит рядом с firmware.bin.
                // Адрес берём из partitions.bin, чтобы не зависеть от конкретной раскладки платы.
                var littlefsPath = Path.Combine(dir, "littlefs.bin");
                if (File.Exists(littlefsPath))
                {
                    var partition = FindLittleFsPartition(partPath);
                    if (partition is null)
                    {
                        error = Localization.T("planner.littlefs_no_partition");
                        return null;
                    }

                    var lfsSize = new FileInfo(littlefsPath).Length;
                    if (lfsSize > partition.Value.Size)
                    {
                        error = Localization.F("planner.littlefs_too_big_fmt",
                            BoardLogParser.FormatBytes(lfsSize), BoardLogParser.FormatBytes(partition.Value.Size));
                        return null;
                    }

                    regions.Add(new FlashRegion { Offset = partition.Value.Offset, FilePath = littlefsPath, Size = lfsSize });
                }

                isSet = true;
                var total = regions.Sum(r => r.Size);
                var fileNames = string.Join(" · ", regions.Select(r => Path.GetFileName(r.FilePath)));
                var summary = Localization.F("planner.summary_set_files_fmt", regions.Count, fileNames,
                    BoardLogParser.FormatBytes(total));
                var hint = Localization.F("planner.hint_set_files_fmt", regions.Count);
                return new FlashPlan { Kind = "set", Summary = summary, Hint = hint, Regions = regions };
            }

            var single = new List<FlashRegion>
            {
                new() { Offset = 0, FilePath = full, Size = new FileInfo(full).Length },
            };
            var singleSummary = Localization.F("planner.summary_merged_fmt", fileName, BoardLogParser.FormatBytes(single[0].Size));
            var mergedHint = Localization.T("planner.hint_merged");
            return new FlashPlan { Kind = "merged", Summary = singleSummary, Hint = mergedHint, Regions = single };
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    /// <summary>Находит раздел данных LittleFS/SPIFFS в бинарнике таблицы разделов ESP-IDF.</summary>
    private static (long Offset, long Size)? FindLittleFsPartition(string partitionsPath)
    {
        var data = File.ReadAllBytes(partitionsPath);
        for (var i = 0; i + 32 <= data.Length; i += 32)
        {
            if (data[i] != 0xAA || data[i + 1] != 0x50)
            {
                continue;
            }

            var type = data[i + 2];
            var subtype = data[i + 3];
            var offset = BitConverter.ToUInt32(data, i + 4);
            var size = BitConverter.ToUInt32(data, i + 8);
            var label = Encoding.ASCII.GetString(data, i + 12, 16).TrimEnd('\0');
            var isData = type == 0x01;
            var isLittleFs = subtype == 0x82
                || label.Equals("littlefs", StringComparison.OrdinalIgnoreCase)
                || label.Equals("spiffs", StringComparison.OrdinalIgnoreCase);
            if (isData && isLittleFs && size > 0)
            {
                return (offset, size);
            }
        }

        return null;
    }
}
