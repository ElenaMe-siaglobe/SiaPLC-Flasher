/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Avalonia;

namespace SiaFlasher;

internal static class Program
{
    public const string ProgramId = "SiaPLC-Flasher";
    private const string MutexName = @"Local\SiaPLC-Flasher_SingleInstance";

    public static string? ConfigPathArg { get; private set; }
    public static int? PreviewPort { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        ParseArgs(args);
        var pipeName = ReadPipeName();

        using var mutex = new Mutex(initiallyOwned: true, MutexName, out var created);
        if (!created)
        {
            RequestShowing(pipeName);
            return;
        }

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            try
            {
                mutex.ReleaseMutex();
            }
            catch
            {
                // мьютекс уже освобождён
            }
        }
    }

    private static void ParseArgs(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.Equals("--ui-preview-port", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length && int.TryParse(args[i + 1], out var port) && port >= 0 && port <= 65535)
                {
                    PreviewPort = port;
                    i++;
                }
                else
                {
                    PreviewPort = 0;
                }
            }
            else if (arg.StartsWith("--ui-preview-port=", StringComparison.OrdinalIgnoreCase)
                     && int.TryParse(arg.Substring("--ui-preview-port=".Length), out var port2)
                     && port2 >= 0 && port2 <= 65535)
            {
                PreviewPort = port2;
            }
            else if (arg.Equals("--config", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length)
                {
                    ConfigPathArg = args[++i];
                }
            }
            else if (arg.StartsWith("--config=", StringComparison.OrdinalIgnoreCase))
            {
                ConfigPathArg = arg.Substring("--config=".Length);
            }
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();

    private static string ReadPipeName()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "config.json");
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
                if (doc.RootElement.TryGetProperty("pipe_name", out var value)
                    && value.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(value.GetString()))
                {
                    return value.GetString()!.Trim();
                }
            }
        }
        catch
        {
            // битый config.json — берём имя канала по умолчанию из контракта
        }

        return "sia.flasher";
    }

    private static void RequestShowing(string pipeName)
    {
        var line = "{\"cmd\":\"show\"}" + "\n";
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                client.Connect(400);
                using var writer = new StreamWriter(client, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
                using var reader = new StreamReader(client, new UTF8Encoding(false), false, 1024, leaveOpen: true);
                writer.Write(line);
                reader.ReadLine();
                return;
            }
            catch
            {
                Thread.Sleep(300);
            }
        }
    }
}
