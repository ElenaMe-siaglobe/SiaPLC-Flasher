/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SiaFlasher.Models;

namespace SiaFlasher.Services;

public sealed class ConfigService : IConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private readonly IAppLogger _log;
    private readonly string _configPath;

    public ConfigService(IAppLogger log, string? configPath = null)
    {
        _log = log;
        _configPath = string.IsNullOrWhiteSpace(configPath)
            ? Path.Combine(AppContext.BaseDirectory, "flasher.config.json")
            : Path.GetFullPath(configPath);
        Config = new FlasherConfig();
    }

    public FlasherConfig Config { get; private set; }

    public string ConfigPath => _configPath;

    public string DefaultEsptoolPath => Path.Combine(AppContext.BaseDirectory, "esptool.exe");

    public string ResolveEsptoolPath()
    {
        var configured = Config.EsptoolPath;
        if (string.IsNullOrWhiteSpace(configured))
        {
            configured = "esptool.exe";
        }

        var candidate = Path.IsPathRooted(configured)
            ? configured
            : Path.Combine(AppContext.BaseDirectory, configured);
        if (File.Exists(candidate))
        {
            return candidate;
        }

        var inTools = Path.Combine(AppContext.BaseDirectory, "tools", configured);
        if (File.Exists(inTools))
        {
            return inTools;
        }

        return DefaultEsptoolPath;
    }

    public void Load()
    {
        var defaults = LoadEmbeddedDefaults();
        try
        {
            if (File.Exists(_configPath))
            {
                var json = File.ReadAllText(_configPath, Encoding.UTF8);
                var loaded = JsonSerializer.Deserialize<FlasherConfig>(json, JsonOptions);
                if (loaded is not null)
                {
                    Config = MergeDefaults(loaded, defaults);
                }
                else
                {
                    Config = defaults;
                }
            }
            else
            {
                Config = defaults;
                Directory.CreateDirectory(Path.GetDirectoryName(_configPath)!);
                Save();
            }
        }
        catch (Exception ex)
        {
            _log.Warn(Localization.F("log.config_read_failed_fmt", ex.Message));
            try
            {
                if (File.Exists(_configPath))
                {
                    File.Copy(_configPath, _configPath + ".bak", overwrite: true);
                }
            }
            catch
            {
                // резервная копия не обязательна
            }

            Config = defaults;
        }

        Normalize(Config);
    }

    public void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(_configPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(Config, JsonOptions);
            var tmp = _configPath + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, _configPath, overwrite: true);
        }
        catch (Exception ex)
        {
            _log.Warn(Localization.F("log.config_save_failed_fmt", ex.Message));
        }
    }

    public string ProtectSecret(string plain)
    {
        if (string.IsNullOrEmpty(plain))
        {
            return "";
        }

        if (plain.StartsWith("dpapi:", StringComparison.Ordinal))
        {
            return plain;
        }

        try
        {
            var bytes = Encoding.UTF8.GetBytes(plain);
            var protectedBytes = Dpapi.Protect(bytes);
            return "dpapi:" + Convert.ToBase64String(protectedBytes);
        }
        catch (Exception ex)
        {
            _log.Warn(Localization.F("log.dpapi_unavailable_fmt", ex.Message));
            return plain;
        }
    }

    public string UnprotectSecret(string stored)
    {
        if (string.IsNullOrEmpty(stored))
        {
            return "";
        }

        if (!stored.StartsWith("dpapi:", StringComparison.Ordinal))
        {
            return stored;
        }

        try
        {
            var bytes = Convert.FromBase64String(stored.Substring(6));
            return Encoding.UTF8.GetString(Dpapi.Unprotect(bytes));
        }
        catch (Exception ex)
        {
            _log.Warn(Localization.F("log.dpapi_decrypt_failed", ex.Message));
            return "";
        }
    }

    private static FlasherConfig LoadEmbeddedDefaults()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var name = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith("flasher.defaults.json", StringComparison.OrdinalIgnoreCase));
        if (name is null)
        {
            return new FlasherConfig();
        }

        using var stream = assembly.GetManifestResourceStream(name);
        if (stream is null)
        {
            return new FlasherConfig();
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        var json = reader.ReadToEnd();
        return JsonSerializer.Deserialize<FlasherConfig>(json, JsonOptions) ?? new FlasherConfig();
    }

    private static FlasherConfig MergeDefaults(FlasherConfig loaded, FlasherConfig defaults)
    {
        if (loaded.FlashBaudOptions.Count == 0)
        {
            loaded.FlashBaudOptions = defaults.FlashBaudOptions.ToList();
        }

        if (loaded.MonitorBaudOptions.Count == 0)
        {
            loaded.MonitorBaudOptions = defaults.MonitorBaudOptions.ToList();
        }

        if (loaded.BoardProfiles.Count == 0)
        {
            loaded.BoardProfiles = defaults.BoardProfiles.Select(CloneBoard).ToList();
        }

        loaded.Wifi ??= defaults.Wifi;
        if (string.IsNullOrWhiteSpace(loaded.Theme))
        {
            loaded.Theme = defaults.Theme;
        }

        if (string.IsNullOrWhiteSpace(loaded.Language))
        {
            loaded.Language = defaults.Language;
        }

        if (loaded.FontSize <= 0)
        {
            loaded.FontSize = defaults.FontSize;
        }

        if (loaded.Zoom <= 0)
        {
            loaded.Zoom = defaults.Zoom;
        }

        if (string.IsNullOrWhiteSpace(loaded.BoardProfile))
        {
            loaded.BoardProfile = defaults.BoardProfile;
        }

        if (string.IsNullOrWhiteSpace(loaded.EsptoolPath))
        {
            loaded.EsptoolPath = defaults.EsptoolPath;
        }

        if (loaded.FlashBaud <= 0)
        {
            loaded.FlashBaud = defaults.FlashBaud;
        }

        if (loaded.FallbackFlashBaud <= 0)
        {
            loaded.FallbackFlashBaud = defaults.FallbackFlashBaud;
        }

        if (loaded.MonitorBaud <= 0)
        {
            loaded.MonitorBaud = defaults.MonitorBaud;
        }

        if (string.IsNullOrWhiteSpace(loaded.ImageMode))
        {
            loaded.ImageMode = "auto";
        }

        return loaded;
    }

    private static BoardProfile CloneBoard(BoardProfile p) => new()
    {
        Id = p.Id,
        Name = p.Name,
        Chip = p.Chip,
        BootloaderOffset = p.BootloaderOffset,
        PartitionsOffset = p.PartitionsOffset,
        FirmwareOffset = p.FirmwareOffset,
        NvsOffset = p.NvsOffset,
        NvsSize = p.NvsSize,
        FlashMode = p.FlashMode,
        FlashFreq = p.FlashFreq,
        FlashSize = p.FlashSize,
    };

    private static void Normalize(FlasherConfig config)
    {
        config.FontSize = Math.Clamp(config.FontSize, 14, 32);
        config.Zoom = Math.Clamp(Math.Round(config.Zoom / 0.05) * 0.05, 0.8, 1.4);

        if (!config.FlashBaudOptions.Contains(config.FlashBaud))
        {
            config.FlashBaudOptions.Add(config.FlashBaud);
            config.FlashBaudOptions.Sort();
        }

        if (!config.MonitorBaudOptions.Contains(config.MonitorBaud))
        {
            config.MonitorBaudOptions.Add(config.MonitorBaud);
            config.MonitorBaudOptions.Sort();
        }

        if (config.FindBoard(config.BoardProfile) is null)
        {
            config.BoardProfiles.Add(new BoardProfile());
        }

        config.BoardProfile = config.FindBoard(config.BoardProfile)?.Id ?? "esp32-s3";
    }
}

internal static class Dpapi
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SiaPLC-Flasher/NVS/2026");

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static byte[] Protect(byte[] data) => Transform(data, protect: true);

    public static byte[] Unprotect(byte[] data) => Transform(data, protect: false);

    private static byte[] Transform(byte[] data, bool protect)
    {
        var input = new DataBlob { cbData = data.Length, pbData = Marshal.AllocHGlobal(data.Length) };
        var entropy = new DataBlob { cbData = Entropy.Length, pbData = Marshal.AllocHGlobal(Entropy.Length) };
        try
        {
            Marshal.Copy(data, 0, input.pbData, data.Length);
            Marshal.Copy(Entropy, 0, entropy.pbData, Entropy.Length);
            DataBlob output;
            var ok = protect
                ? CryptProtectData(ref input, "SiaPLC-Flasher Wi-Fi", ref entropy, IntPtr.Zero, IntPtr.Zero, 0, out output)
                : CryptUnprotectData(ref input, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero, 0, out output);
            if (!ok)
            {
                throw new InvalidOperationException("DPAPI error " + Marshal.GetLastWin32Error());
            }

            try
            {
                var result = new byte[output.cbData];
                Marshal.Copy(output.pbData, result, 0, output.cbData);
                return result;
            }
            finally
            {
                LocalFree(output.pbData);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(input.pbData);
            Marshal.FreeHGlobal(entropy.pbData);
        }
    }
}
