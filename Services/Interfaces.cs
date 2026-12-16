/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.Text.Json.Nodes;
using SiaFlasher.Models;

namespace SiaFlasher.Services;

public interface IAppLogger
{
    string FilePath { get; }
    void Info(string message);
    void Warn(string message);
    void Error(string message, Exception? exception = null);
}

public interface IConfigService
{
    FlasherConfig Config { get; }
    string ConfigPath { get; }
    void Load();
    void Save();
    string ProtectSecret(string plain);
    string UnprotectSecret(string stored);
    string DefaultEsptoolPath { get; }
    string ResolveEsptoolPath();
}

public interface IWifiPrivateStore
{
    string PrivateDir { get; }
    string FilePath { get; }
    void EnsureFolder();
    (string Ssid, string Password) Load();
    void Save(string ssid, string password);
}

public interface ISerialPortDiscovery
{
    IReadOnlyList<SerialPortInfo> Discover();
}

public interface ISerialMonitor : IDisposable
{
    bool IsOpen { get; }
    string? PortName { get; }
    int Baud { get; }
    event Action<string>? LineReceived;
    event Action<bool, string>? StateChanged;
    bool Open(string portName, int baud, bool dtr, bool rts);
    void PulseReset();
    void Close();
}

public interface IFlashService
{
    Task<EsptoolResult> WriteRegionsAsync(
        BoardProfile board,
        string portName,
        int baud,
        int fallbackBaud,
        IReadOnlyList<FlashRegion> regions,
        Action<FlashProgress>? progress,
        Action<string>? log,
        CancellationToken cancellationToken);

    Task<EsptoolResult> WriteFileAtAsync(
        BoardProfile board,
        string portName,
        int baud,
        int fallbackBaud,
        FlashRegion region,
        Action<FlashProgress>? progress,
        Action<string>? log,
        CancellationToken cancellationToken);

    Task<EsptoolResult> EraseFlashAsync(
        BoardProfile board,
        string portName,
        int baud,
        int fallbackBaud,
        Action<FlashProgress>? progress,
        Action<string>? log,
        CancellationToken cancellationToken);
}

public interface INvsImageBuilder
{
    byte[] BuildWifiImage(
        int partitionSizeBytes,
        WifiNsSettings settings,
        string ssid,
        string password);
}

public interface IClipboardService
{
    Task SetTextAsync(string text);
}

public interface ILauncherService
{
    void OpenUrl(string url);
}

public interface IFileDialogService
{
    Task<string?> PickBinFileAsync(string? initialPath);
}

public interface IWindowService
{
    bool OpenMaximized { get; set; }
    Task ShowWindowAsync();
}

public interface IPipeServer : IDisposable
{
    string PipeName { get; }
    event Action<string>? Activity;
    event Action<int>? ConnectionsChanged;
    void Start(Func<JsonObject, CancellationToken, Task<JsonObject>> handler);
}
