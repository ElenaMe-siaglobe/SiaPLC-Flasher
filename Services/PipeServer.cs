/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

namespace SiaFlasher.Services;

/// <summary>
/// Локальный транспорт без IP-портов: именованный канал \\.\pipe\sia.flasher.
/// Протокол — одна строка JSON на команду, ответ — одна строка JSON.
/// </summary>
public sealed class PipeServer : IPipeServer
{
    private readonly CancellationTokenSource _stop = new();
    private readonly IAppLogger _log;
    private Func<JsonObject, CancellationToken, Task<JsonObject>>? _handler;
    private int _connections;

    public PipeServer(string pipeName, IAppLogger log)
    {
        PipeName = pipeName;
        _log = log;
    }

    public string PipeName { get; }

    public event Action<string>? Activity;
    public event Action<int>? ConnectionsChanged;

    public void Start(Func<JsonObject, CancellationToken, Task<JsonObject>> handler)
    {
        _handler = handler;
        _ = Task.Run(LoopAsync);
        _log.Info(Localization.F("pipe.log_listening_fmt", @"\\.\pipe\" + PipeName));
    }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var server = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.InOut,
                    maxNumberOfServerInstances: 4,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(_stop.Token);
                Interlocked.Increment(ref _connections);
                ConnectionsChanged?.Invoke(Volatile.Read(ref _connections));
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await ServeAsync(server);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _connections);
                        ConnectionsChanged?.Invoke(Volatile.Read(ref _connections));
                    }
                });
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.Warn(Localization.F("pipe.log_warn_fmt", ex.Message));
                await Task.Delay(200);
            }
        }
    }

    private async Task ServeAsync(NamedPipeServerStream server)
    {
        try
        {
            using var reader = new StreamReader(server, new UTF8Encoding(false), false, 8192, leaveOpen: true);
            using var writer = new StreamWriter(server, new UTF8Encoding(false), 8192, leaveOpen: true) { AutoFlush = true };
            while (server.IsConnected && !_stop.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync();
                if (line is null)
                {
                    break;
                }

                if (line.Trim().Length == 0)
                {
                    continue;
                }

                JsonObject answer;
                try
                {
                    var request = JsonNode.Parse(line) as JsonObject ?? new JsonObject();
                    var command = request["cmd"]?.GetValue<string>() ?? "";
                    Activity?.Invoke(command);
                    _log.Info(Localization.F("pipe.log_command_fmt", command));
                    if (_handler is null)
                    {
                        answer = new JsonObject { ["ok"] = false, ["error"] = Localization.T("pipe.error_handler_not_ready") };
                    }
                    else
                    {
                        var result = await _handler(request, _stop.Token);
                        answer = result ?? new JsonObject { ["ok"] = false, ["error"] = Localization.T("pipe.error_empty_response") };
                    }
                }
                catch (Exception ex)
                {
                    answer = new JsonObject { ["ok"] = false, ["error"] = Localization.F("pipe.error_command_fmt", ex.Message) };
                    _log.Warn(Localization.F("pipe.log_warn_fmt", ex.Message));
                }

                await writer.WriteLineAsync(answer.ToJsonString());
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            _log.Info(Localization.F("pipe.log_client_disconnected_fmt", ex.Message));
        }
        finally
        {
            try
            {
                server.Dispose();
            }
            catch
            {
                // закрывать уже закрытое — не ошибка
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
