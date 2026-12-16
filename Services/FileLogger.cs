/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.Text;

namespace SiaFlasher.Services;

public sealed class FileLogger : IAppLogger
{
    private readonly object _gate = new();
    private readonly string _path;

    public FileLogger(string programId = "SiaPLC-Flasher")
    {
        var baseDir = AppContext.BaseDirectory;
        var fileName = programId + ".log";
        var primary = Path.Combine(baseDir, fileName);
        try
        {
            var probe = Path.Combine(baseDir, ".write-probe-" + Environment.ProcessId);
            File.WriteAllText(probe, "", new UTF8Encoding(false));
            File.Delete(probe);
            _path = primary;
        }
        catch
        {
            var folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SiaGlobe", programId);
            Directory.CreateDirectory(folder);
            _path = Path.Combine(folder, fileName);
        }
    }

    public string FilePath => _path;

    public void Info(string message) => Write("INFO", message);

    public void Warn(string message) => Write("WARN", message);

    public void Error(string message, Exception? exception = null) =>
        Write("ERROR", exception is null ? message : message + " — " + exception);

    private void Write(string level, string message)
    {
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {level} {message}{Environment.NewLine}";
        lock (_gate)
        {
            try
            {
                File.AppendAllText(_path, line, new UTF8Encoding(false));
            }
            catch
            {
                // журнал не должен ронять программу
            }
        }
    }
}
