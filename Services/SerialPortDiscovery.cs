/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.IO.Ports;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using SiaFlasher.Models;

namespace SiaFlasher.Services;

public sealed class SerialPortDiscovery : ISerialPortDiscovery
{
    public IReadOnlyList<SerialPortInfo> Discover()
    {
        var friendly = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
            if (usb is not null)
            {
                foreach (var vidName in usb.GetSubKeyNames())
                {
                    using var vid = usb.OpenSubKey(vidName);
                    if (vid is null)
                    {
                        continue;
                    }

                    foreach (var instanceName in vid.GetSubKeyNames())
                    {
                        using var instance = vid.OpenSubKey(instanceName);
                        if (instance is null)
                        {
                            continue;
                        }

                        using var deviceParams = instance.OpenSubKey("Device Parameters");
                        if (deviceParams?.GetValue("PortName") is string port && port.StartsWith("COM", StringComparison.OrdinalIgnoreCase))
                        {
                            var name = instance.GetValue("FriendlyName") as string;
                            if (!string.IsNullOrWhiteSpace(name))
                            {
                                friendly[port] = CleanFriendly(name!, port);
                            }
                        }
                    }
                }
            }
        }
        catch
        {
            // реестр недоступен — останутся имена COM-портов
        }

        // Актуальные порты берём из SERIALCOMM (SerialPort.GetPortNames), а реестр USB —
        // только для человекочитаемого имени моста: там бывают записи отключённых устройств.
        var active = new List<string>();
        try
        {
            foreach (var port in SerialPort.GetPortNames())
            {
                if (!string.IsNullOrWhiteSpace(port))
                {
                    active.Add(port.Trim());
                }
            }
        }
        catch
        {
            // перечисление портов недоступно
        }

        if (active.Count == 0)
        {
            active.AddRange(friendly.Keys);
        }

        var names = new HashSet<string>(active, StringComparer.OrdinalIgnoreCase);

        return names
            .OrderBy(ComNumber)
            .Select(port =>
            {
                var title = friendly.TryGetValue(port, out var f) && !string.IsNullOrWhiteSpace(f)
                    ? f
                    : Localization.T("port.serial_default");
                return new SerialPortInfo(port, title, $"{port} · {title}");
            })
            .ToList();
    }

    private static string CleanFriendly(string raw, string port)
    {
        var text = raw.Trim();
        text = Regex.Replace(text, @"\s*\(COM\d+\)\s*$", "", RegexOptions.IgnoreCase).Trim();
        return text.Length == 0 ? Localization.T("port.usb_uart") : text;
    }

    private static int ComNumber(string port)
    {
        var digits = new string(port.Where(char.IsDigit).ToArray());
        return int.TryParse(digits, out var n) ? n : int.MaxValue;
    }
}
