/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.Text.Json.Serialization;

namespace SiaFlasher.Models;

public sealed class ThemePalette
{
    public string Id { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public int Order { get; init; }
    public IReadOnlyList<string> Aliases { get; init; } = Array.Empty<string>();
    public string Bg { get; init; } = "";
    public string Panel { get; init; } = "";
    public string PanelAlt { get; init; } = "";
    public string Line { get; init; } = "";
    public string LineStrong { get; init; } = "";
    public string Text { get; init; } = "";
    public string Muted { get; init; } = "";
    public string Accent { get; init; } = "";
    public string AccentHover { get; init; } = "";
    public string AccentSoft { get; init; } = "";
    public string AccentText { get; init; } = "";
    public string Blue { get; init; } = "";
    public string Green { get; init; } = "";
    public string GreenSoft { get; init; } = "";
    public string Warn { get; init; } = "";
    public string Alarm { get; init; } = "";
    public string AlarmSoft { get; init; } = "";
    public string Header { get; init; } = "";
    public string HeaderText { get; init; } = "";
    public string InputBg { get; init; } = "";
    public string Selection { get; init; } = "";
    public string GridLine { get; init; } = "";
    public string PrimaryBg { get; init; } = "";
    public string PrimaryFg { get; init; } = "";
    public string PrimaryBorder { get; init; } = "";
    public string PrimaryHoverBg { get; init; } = "";
    public string PrimaryHoverBorder { get; init; } = "";
    public string LogoFg { get; init; } = "";
    public string CardShadow { get; init; } = "";
    public string ProgressGradientStart { get; init; } = "";
    public string ProgressGradientEnd { get; init; } = "";
    public string Monospace { get; init; } = "Consolas";
    public string UiFont { get; init; } = "Segoe UI";
    public double CardRadius { get; init; } = 12;
    public double ButtonRadius { get; init; } = 10;
    public double CardBorderThickness { get; init; } = 2;
    public double GridStep { get; init; } = 24;
    public bool IsHud { get; init; }
    public IReadOnlyDictionary<string, ThemeLabels> LabelsByLanguage { get; init; } =
        new Dictionary<string, ThemeLabels>(StringComparer.OrdinalIgnoreCase);

    public ThemeLabels GetLabels(string? language)
    {
        var code = (language ?? "").Trim().ToLowerInvariant();
        if (code.Length > 0)
        {
            if (LabelsByLanguage.TryGetValue(code, out var exact))
            {
                return exact;
            }

            var dash = code.IndexOf('-');
            if (dash > 0 && LabelsByLanguage.TryGetValue(code[..dash], out var prefix))
            {
                return prefix;
            }
        }

        if (LabelsByLanguage.TryGetValue("en", out var english))
        {
            return english;
        }

        if (LabelsByLanguage.TryGetValue("ru", out var russian))
        {
            return russian;
        }

        return LabelsByLanguage.Values.FirstOrDefault() ?? new ThemeLabels();
    }

    public static ThemePalette Empty { get; } = new();
}

public sealed class ThemeLabels
{
    public string HeaderSubtitle { get; init; } = "";
    public string ProgressCaption { get; init; } = "";
    public string IpCaption { get; init; } = "";
    public string WifiCaption { get; init; } = "";
    public string LogTitle { get; init; } = "";
    public string SerialCaption { get; init; } = "";
    public string ThemeTooltip { get; init; } = "";
    public string HideIpOn { get; init; } = "";
    public string HideIpOff { get; init; } = "";
    public string HideIpTooltip { get; init; } = "";
}

public sealed class BoardProfile
{
    public string Id { get; set; } = "esp32-s3";
    public string Name { get; set; } = "ESP32-S3";
    public string Chip { get; set; } = "esp32s3";
    public string BootloaderOffset { get; set; } = "0x0";
    public string PartitionsOffset { get; set; } = "0x8000";
    public string FirmwareOffset { get; set; } = "0x10000";
    public string NvsOffset { get; set; } = "0x9000";
    public string NvsSize { get; set; } = "0x5000";
    public string FlashMode { get; set; } = "keep";
    public string FlashFreq { get; set; } = "keep";
    public string FlashSize { get; set; } = "keep";

    [JsonIgnore]
    public string DisplayName => Name;

    public override string ToString() => Name;
}

public sealed class WifiNsSettings
{
    public string Method { get; set; } = "nvs";
    public string Namespace { get; set; } = "fbd-wifi";
    public string SsidKey { get; set; } = "ssid";
    public string PassKey { get; set; } = "pass";
    public string OriginKey { get; set; } = "origin";
    public string OriginValue { get; set; } = "user";
}

public sealed class WifiProfile
{
    public string Name { get; set; } = "";
    public string Ssid { get; set; } = "";

    /// <summary>Пароль: «dpapi:…» (зашифрован) или пустая строка. В API/логи не выводится.</summary>
    public string Password { get; set; } = "";

    public override string ToString() => Name;
}

public sealed class FlasherConfig
{
    public string Theme { get; set; } = "";
    public string Language { get; set; } = "";
    public int FontSize { get; set; } = 20;
    public double Zoom { get; set; } = 1.0;
    public bool StartInTray { get; set; } = false;
    public bool OpenMaximized { get; set; } = false;
    public string Port { get; set; } = "";
    public string BoardProfile { get; set; } = "esp32-s3";
    public string FirmwarePath { get; set; } = "";
    public string ImageMode { get; set; } = "auto";
    public int FlashBaud { get; set; } = 460800;
    public int FallbackFlashBaud { get; set; } = 460800;
    public int MonitorBaud { get; set; } = 115200;
    public List<int> FlashBaudOptions { get; set; } = new();
    public List<int> MonitorBaudOptions { get; set; } = new();
    public bool HideIp { get; set; } = true;
    public bool AutoScroll { get; set; } = true;
    public bool AutoMonitorAfterFlash { get; set; } = true;
    public string EsptoolPath { get; set; } = "esptool.exe";
    public bool MonitorDtr { get; set; } = false;
    public bool MonitorRts { get; set; } = false;
    public List<BoardProfile> BoardProfiles { get; set; } = new();
    public WifiNsSettings Wifi { get; set; } = new();

    public BoardProfile? FindBoard(string? id) =>
        BoardProfiles.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? BoardProfiles.FirstOrDefault();
}

public sealed class FlashRegion
{
    public required long Offset { get; init; }
    public required string FilePath { get; init; }
    public required long Size { get; init; }
    public string Label => Path.GetFileName(FilePath);
}

public sealed class FlashPlan
{
    public required string Kind { get; init; }
    public required string Summary { get; init; }
    public string Hint { get; init; } = "";
    public required IReadOnlyList<FlashRegion> Regions { get; init; }
    public long TotalBytes => Regions.Sum(r => r.Size);
}

public enum FlashStage
{
    Connect = 0,
    Erase = 1,
    Write = 2,
    Verify = 3,
    Reboot = 4,
}

public sealed record FlashProgress(
    int StageIndex,
    string StageTitle,
    double Percent,
    string Detail);

public sealed record EsptoolResult(
    bool Ok,
    string Message,
    int ExitCode,
    bool RolledBackBaud,
    int UsedBaud);

public sealed record WifiWriteResult(bool Ok, string Message);

public sealed record SerialPortInfo(string PortName, string FriendlyName, string DisplayName);

public enum LogKind
{
    Info,
    System,
    Success,
    Warning,
    Error,
    Ip,
    Monitor,
}
