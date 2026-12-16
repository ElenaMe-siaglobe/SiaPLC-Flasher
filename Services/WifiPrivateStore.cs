/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SiaFlasher.Services;

/// <summary>
/// Приватные настройки Wi-Fi рядом с программой: _private/Network.private.json.
/// Формат повторяет SiaPLC-FBD-Mini (ssid/password), папка _private не попадает в git.
/// Старый _private/secrets.json (entries wifi.sta.ssid / wifi.sta.password) читается
/// только как запасной источник, пока Network.private.json ещё не заведён.
/// Значения не печатаются в журнал и не отдаются наружу.
/// </summary>
public sealed class WifiPrivateStore : IWifiPrivateStore
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly IAppLogger _log;
    private readonly string _privateDir;

    public WifiPrivateStore(IAppLogger log, string? baseDir = null)
    {
        _log = log;
        var root = string.IsNullOrWhiteSpace(baseDir) ? AppContext.BaseDirectory : Path.GetFullPath(baseDir);
        _privateDir = Path.Combine(root, "_private");
    }

    public string PrivateDir => _privateDir;

    public string FilePath => Path.Combine(_privateDir, "Network.private.json");

    public void EnsureFolder()
    {
        try
        {
            Directory.CreateDirectory(_privateDir);
        }
        catch (Exception ex)
        {
            _log.Warn(Localization.F("log.wifi_private_read_failed_fmt", ex.Message));
        }
    }

    public (string Ssid, string Password) Load()
    {
        var fromNetwork = LoadNetworkFile();
        if (!string.IsNullOrWhiteSpace(fromNetwork.Ssid) || !string.IsNullOrEmpty(fromNetwork.Password))
        {
            return fromNetwork;
        }

        return LoadLegacySecretsFile();
    }

    public void Save(string ssid, string password)
    {
        Directory.CreateDirectory(_privateDir);
        JsonObject root;
        try
        {
            root = File.Exists(FilePath) && JsonNode.Parse(File.ReadAllText(FilePath, Encoding.UTF8)) is JsonObject existing
                ? existing
                : new JsonObject();
        }
        catch
        {
            root = new JsonObject();
        }

        root["ssid"] = ssid ?? "";
        root["password"] = password ?? "";

        var json = root.ToJsonString(WriteOptions);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, json, new UTF8Encoding(false));
        File.Move(tmp, FilePath, overwrite: true);
    }

    private (string Ssid, string Password) LoadNetworkFile()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return (string.Empty, string.Empty);
            }

            if (JsonNode.Parse(File.ReadAllText(FilePath, Encoding.UTF8)) is not JsonObject network)
            {
                return (string.Empty, string.Empty);
            }

            var ssid = network["ssid"]?.GetValue<string>()?.Trim() ?? string.Empty;
            var password = network["password"]?.GetValue<string>() ?? string.Empty;
            return (ssid, password);
        }
        catch (Exception ex)
        {
            _log.Warn(Localization.F("log.wifi_private_read_failed_fmt", ex.Message));
            return (string.Empty, string.Empty);
        }
    }

    private (string Ssid, string Password) LoadLegacySecretsFile()
    {
        var ssid = string.Empty;
        var password = string.Empty;
        var legacyPath = Path.Combine(_privateDir, "secrets.json");
        try
        {
            if (!File.Exists(legacyPath)
                || JsonNode.Parse(File.ReadAllText(legacyPath, Encoding.UTF8)) is not JsonObject secrets
                || secrets["entries"] is not JsonArray entries)
            {
                return (ssid, password);
            }

            foreach (var entry in entries.OfType<JsonObject>())
            {
                var id = entry["id"]?.GetValue<string>();
                var value = entry["value"]?.GetValue<string>() ?? string.Empty;
                if (id == "wifi.sta.ssid")
                {
                    ssid = value.Trim();
                }
                else if (id == "wifi.sta.password")
                {
                    password = value;
                }
            }
        }
        catch (Exception ex)
        {
            _log.Warn(Localization.F("log.wifi_private_read_failed_fmt", ex.Message));
        }

        return (ssid, password);
    }
}
