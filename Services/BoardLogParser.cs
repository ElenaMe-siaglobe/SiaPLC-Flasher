/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.Text.RegularExpressions;
using SiaFlasher.Models;

namespace SiaFlasher.Services;

public static class BoardLogParser
{
    private static readonly Regex FbdIp = new(@"FBD:IP\s*=\s*([0-9]{1,3}(?:\.[0-9]{1,3}){3})", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex LabeledIp = new(@"(?:STA\s*IP|IP[-\s]?адрес|IP|Локальный\s+IP)\s*[:=]\s*([0-9]{1,3}(?:\.[0-9]{1,3}){3})", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex UrlIp = new(@"https?://([0-9]{1,3}(?:\.[0-9]{1,3}){3})", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex AnyIpv4 = new(@"(?<![0-9.])([0-9]{1,3}(?:\.[0-9]{1,3}){3})(?![0-9.])", RegexOptions.Compiled);

    public static string? ExtractIp(string line)
    {
        foreach (var source in new[] { FbdIp.Match(line), LabeledIp.Match(line), UrlIp.Match(line) })
        {
            if (source.Success && IsBoardAddress(source.Groups[1].Value))
            {
                return source.Groups[1].Value;
            }
        }

        foreach (Match match in AnyIpv4.Matches(line))
        {
            if (IsBoardAddress(match.Groups[1].Value))
            {
                return match.Groups[1].Value;
            }
        }

        return null;
    }

    private static bool IsBoardAddress(string ip)
    {
        if (!System.Net.IPAddress.TryParse(ip, out var address))
        {
            return false;
        }

        var b = address.GetAddressBytes();
        if (b.Length != 4)
        {
            return false;
        }

        if (b[0] == 0 || b[0] == 127 || b[0] >= 224)
        {
            return false;
        }

        if (b[0] == 255 && b[1] == 255 && b[2] == 255 && b[3] == 255)
        {
            return false;
        }

        // Адрес должен быть из частных диапазонов или 169.254/192.168/10/172.16-31
        return b[0] == 10
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 169 && b[1] == 254);
    }

    public static LogKind Classify(string line, bool lineHasIp)
    {
        if (lineHasIp)
        {
            return LogKind.Ip;
        }

        var lower = line.ToLowerInvariant();
        if (lower.Contains("error") || lower.Contains("fatal") || lower.Contains("panic")
            || lower.Contains("assert") || lower.Contains("failed") || lower.Contains("fail ")
            || lower.Contains(" guru meditation") || lower.Contains("abort()") || lower.Contains("exception"))
        {
            return LogKind.Error;
        }

        if (lower.Contains("warn") || lower.Contains("warning") || lower.Contains("retry") || lower.Contains("таймаут"))
        {
            return LogKind.Warning;
        }

        if (lower.Contains("fbd:") || lower.Contains("siaplc") || lower.Contains("wi-fi")
            || lower.Contains("wifi") || lower.StartsWith("сеть") || lower.Contains("sta ")
            || lower.Contains("ap ") || lower.Contains("готово") || lower.Contains("ready")
            || lower.Contains("хэш") || lower.Contains("ip"))
        {
            return LogKind.System;
        }

        if (lower.Contains("hash of data verified") || lower.Contains("wrote ") || lower.Contains("stub running")
            || lower.Contains("hard resetting") || lower.Contains("успешно") || lower.Contains("verified")
            || lower.Contains("connected") || lower.Contains("подключ"))
        {
            return LogKind.Success;
        }

        return LogKind.Monitor;
    }

    /// <summary>Маска IP (эталон SiaDeskClient): первые два октета видны, остальные — ***.</summary>
    public static string MaskIp(string ip)
    {
        if (string.IsNullOrWhiteSpace(ip))
        {
            return "";
        }

        var parts = ip.Trim().Split('.');
        if (parts.Length != 4)
        {
            return "***.***.***.***";
        }

        return $"{parts[0]}.{parts[1]}.***.***";
    }

    /// <summary>Маскирует все IPv4-адреса в строке: http://192.0.2.10 → http://192.168.***.***.</summary>
    public static string MaskIps(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? "";
        }

        return AnyIpv4.Replace(text, match => MaskIp(match.Value));
    }

    /// <summary>Частичная маска имени сети: начало и конец видны, середина — ***.</summary>
    public static string MaskSsid(string? ssid)
    {
        if (string.IsNullOrWhiteSpace(ssid))
        {
            return "";
        }

        var value = ssid.Trim();
        if (value.Length <= 2)
        {
            return new string('*', value.Length);
        }

        if (value.Length <= 4)
        {
            return value[..1] + "***" + value[^1..];
        }

        return value[..2] + "***" + value[^2..];
    }

    /// <summary>Маскирует вхождения имени сети в строке (если имя известно).</summary>
    public static string MaskSsidInText(string text, string? ssid)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrWhiteSpace(ssid))
        {
            return text ?? "";
        }

        var key = ssid.Trim();
        if (key.Length == 0)
        {
            return text;
        }

        var masked = text.Replace(key, MaskSsid(key), StringComparison.Ordinal);
        if (!string.Equals(ssid, key, StringComparison.Ordinal))
        {
            masked = masked.Replace(ssid, MaskSsid(key), StringComparison.Ordinal);
        }

        return masked;
    }

    public static string MaskText(string text, string? ssid) =>
        MaskSsidInText(MaskIps(text), ssid);

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return bytes + Localization.T("unit.bytes");
        }

        if (bytes < 1024 * 1024)
        {
            return (bytes / 1024.0).ToString("0.#") + Localization.T("unit.kb");
        }

        return (bytes / (1024.0 * 1024.0)).ToString("0.##") + Localization.T("unit.mb");
    }
}
