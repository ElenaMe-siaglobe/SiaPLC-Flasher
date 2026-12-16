/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.IO.Ports;
using System.Text;

namespace SiaFlasher.Services;

/// <summary>Живой Serial-монитор: 8-N-1, построчное чтение в фоновом потоке.</summary>
public sealed class SerialMonitor : ISerialMonitor
{
    private readonly object _gate = new();
    private SerialPort? _port;
    private Thread? _reader;
    private volatile bool _running;

    public event Action<string>? LineReceived;
    public event Action<bool, string>? StateChanged;

    public bool IsOpen
    {
        get
        {
            lock (_gate)
            {
                return _port?.IsOpen == true;
            }
        }
    }

    public string? PortName
    {
        get
        {
            lock (_gate)
            {
                return _port?.PortName;
            }
        }
    }

    public int Baud { get; private set; }

    public bool Open(string portName, int baud, bool dtr, bool rts)
    {
        if (string.IsNullOrWhiteSpace(portName))
        {
            StateChanged?.Invoke(false, Localization.T("serial.port_not_selected"));
            return false;
        }

        CloseCore(notify: false);
        try
        {
            var port = new SerialPort(portName, baud, Parity.None, 8, StopBits.One)
            {
                DtrEnable = dtr,
                RtsEnable = rts,
                Handshake = Handshake.None,
                NewLine = "\n",
                ReadTimeout = 200,
                WriteTimeout = 500,
                Encoding = new UTF8Encoding(false),
            };
            port.Open();
            lock (_gate)
            {
                _port = port;
                _running = true;
            }

            Baud = baud;
            _reader = new Thread(ReadLoop) { IsBackground = true, Name = "SiaFlasher-Serial" };
            _reader.Start(port);
            StateChanged?.Invoke(true, Localization.F("serial.state_open_fmt", portName, baud));
            return true;
        }
        catch (Exception ex)
        {
            StateChanged?.Invoke(false, Localization.F("serial.state_open_failed_fmt", portName, ex.Message));
            return false;
        }
    }

    public void Close() => CloseCore(notify: true);

    private void CloseCore(bool notify)
    {
        SerialPort? port;
        Thread? reader;
        lock (_gate)
        {
            _running = false;
            port = _port;
            _port = null;
            reader = _reader;
            _reader = null;
        }

        if (reader is not null && reader != Thread.CurrentThread)
        {
            try
            {
                reader.Join(600);
            }
            catch
            {
                // поток мог уже завершиться
            }
        }

        try
        {
            port?.Close();
            port?.Dispose();
        }
        catch
        {
            // порт мог быть уже закрыт
        }

        if (notify)
        {
            StateChanged?.Invoke(false, Localization.T("serial.state_closed"));
        }
    }

    public void PulseReset()
    {
        SerialPort? port;
        lock (_gate)
        {
            port = _port;
        }

        if (port is null || !port.IsOpen)
        {
            return;
        }

        try
        {
            // CH343/CH340 на платах ESP32: RTS дёргает EN (активный низкий), DTR держим отпущенным.
            port.DtrEnable = false;
            port.RtsEnable = true;
            Thread.Sleep(140);
            port.RtsEnable = false;
            Thread.Sleep(60);
        }
        catch
        {
            // плата могла уже перезагрузиться сама
        }
    }

    private void ReadLoop(object? state)
    {
        var port = (SerialPort)state!;
        var line = new List<byte>(256);
        var buffer = new byte[512];

        while (_running)
        {
            try
            {
                var count = port.Read(buffer, 0, buffer.Length);
                for (var i = 0; i < count; i++)
                {
                    var b = buffer[i];
                    if (b == (byte)'\n')
                    {
                        if (line.Count > 0 && line[^1] == (byte)'\r')
                        {
                            line.RemoveAt(line.Count - 1);
                        }

                        var text = Encoding.UTF8.GetString(line.ToArray());
                        line.Clear();
                        if (text.Length > 0)
                        {
                            LineReceived?.Invoke(text);
                        }
                    }
                    else
                    {
                        line.Add(b);
                        if (line.Count > 4096)
                        {
                            var text = Encoding.UTF8.GetString(line.ToArray());
                            line.Clear();
                            LineReceived?.Invoke(text);
                        }
                    }
                }
            }
            catch (TimeoutException)
            {
                // нормальный таймаут чтения: даём шанс закрыться
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                if (_running)
                {
                    StateChanged?.Invoke(false, Localization.F("serial.state_port_closed_fmt", ex.Message));
                }

                break;
            }
        }

        if (line.Count > 0)
        {
            LineReceived?.Invoke(Encoding.UTF8.GetString(line.ToArray()));
        }
    }

    public void Dispose() => Close();
}
