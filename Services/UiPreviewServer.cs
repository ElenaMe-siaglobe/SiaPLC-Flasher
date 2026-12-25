/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using SiaFlasher.Models;
using SiaFlasher.ViewModels;

namespace SiaFlasher.Services;

/// <summary>
/// Отладочный веб-просмотрщик окна. Запускается ТОЛЬКО по флагу --ui-preview-port 0:
/// Windows выделяет свободный временный порт, и адрес печатается в консоль/журнал.
/// В обычной работе программа не открывает никаких сетевых портов.
/// </summary>
public sealed class UiPreviewServer : IDisposable
{
    private readonly MainViewModel _vm;
    private readonly IAppLogger _log;
    private readonly Func<string?, string?, Task<JsonObject>> _capture;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();

    public UiPreviewServer(MainViewModel vm, IAppLogger log, Func<string?, string?, Task<JsonObject>> capture, int port)
    {
        _vm = vm;
        _log = log;
        _capture = capture;
        _listener = new TcpListener(IPAddress.Loopback, port);
    }

    public int Port { get; private set; }
    public string Url => $"http://127.0.0.1:{Port}/";

    public void Start()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        var line = "UI preview: " + Url;
        _log.Info(line);
        try
        {
            Console.Out.WriteLine(line);
            Console.Out.Flush();
        }
        catch
        {
            // консоль может отсутствовать у WinExe — адрес есть в журнале
        }

        _ = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                _ = Task.Run(() => ServeAsync(client));
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.Warn("ui-preview: " + ex.Message);
                await Task.Delay(100);
            }
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8, false, 4096, leaveOpen: true);
            var requestLine = await reader.ReadLineAsync();
            if (string.IsNullOrWhiteSpace(requestLine))
            {
                return;
            }

            string? header;
            while (!string.IsNullOrEmpty(header = await reader.ReadLineAsync()))
            {
                // заголовки не нужны
            }

            var parts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var target = parts.Length > 1 ? parts[1] : "/";
            var queryStart = target.IndexOf('?');
            var path = queryStart >= 0 ? target.Substring(0, queryStart) : target;
            var query = queryStart >= 0 ? ParseQuery(target.Substring(queryStart + 1)) : new Dictionary<string, string>();

            if (path == "/" || path == "/index.html")
            {
                await WriteTextAsync(stream, "200 OK", "text/html; charset=utf-8", InspectorHtml());
                return;
            }

            if (path == "/api/shot" || path == "/shot.png")
            {
                var theme = query.TryGetValue("theme", out var t) ? t : null;
                var result = await _capture(theme, null);
                var file = result["path"]?.GetValue<string>();
                var ok = result["ok"]?.GetValue<bool>() ?? false;
                if (!ok || string.IsNullOrEmpty(file) || !File.Exists(file))
                {
                    await WriteTextAsync(stream, "500 Internal Server Error", "application/json; charset=utf-8", result.ToJsonString());
                    return;
                }

                // Та же снятая самой программой картинка может быть отдана как WebP.
                // ?format=webp&quality=78&out=<путь> сохраняет WebP и возвращает его байты.
                var format = (query.TryGetValue("format", out var f) ? f : "png").TrimStart('.').ToLowerInvariant();
                var outPath = query.TryGetValue("out", out var requested) ? requested.Trim() : "";
                if (format == "webp" || (outPath.Length > 0 && outPath.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)))
                {
                    if (outPath.Length == 0) outPath = Path.ChangeExtension(file, ".webp");
                    var quality = query.TryGetValue("quality", out var q) && int.TryParse(q, out var qv) ? qv : 100;
                    if (!UiCaptureService.TryWebp(file, outPath, quality, out var encodeError))
                    {
                        await WriteTextAsync(stream, "500 Internal Server Error", "application/json; charset=utf-8",
                            new JsonObject { ["ok"] = false, ["error"] = encodeError }.ToJsonString());
                        return;
                    }
                    file = outPath;
                }

                var bytes = await File.ReadAllBytesAsync(file);
                await WriteBytesAsync(stream, "200 OK",
                    file.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) ? "image/webp" : "image/png", bytes);
                return;
            }

            if (path == "/api/summary")
            {
                var theme = query.TryGetValue("theme", out var t) ? t : null;
                var result = await _capture(theme, null);
                await WriteTextAsync(stream, "200 OK", "application/json; charset=utf-8", result.ToJsonString());
                return;
            }

            if (path == "/api/action")
            {
                var action = query.TryGetValue("do", out var a) ? a : "";
                var theme = query.TryGetValue("theme", out var th) ? th : null;
                var result = await RunActionAsync(action, theme);
                await WriteTextAsync(stream, "200 OK", "application/json; charset=utf-8", result.ToJsonString());
                return;
            }

            await WriteTextAsync(stream, "404 Not Found", "text/plain; charset=utf-8", "not found");
        }
        catch (Exception ex)
        {
            _log.Warn("ui-preview: " + ex.Message);
        }
    }

    private Task<JsonObject> RunActionAsync(string action, string? theme)
    {
        var tcs = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                switch (action)
                {
                    case "flash_demo":
                        _vm.PreviewShowFlashing();
                        break;
                    case "monitor_demo":
                        _vm.PreviewShowMonitor();
                        break;
                    case "normal":
                        _vm.PreviewShowNormal();
                        break;
                    case "theme":
                        if (!string.IsNullOrWhiteSpace(theme))
                        {
                            _vm.ApplyTheme(theme!, persist: true);
                        }
                        break;
                    default:
                        if (!string.IsNullOrWhiteSpace(action))
                        {
                            _vm.ApplyTheme(action, persist: true);
                        }
                        break;
                }

                tcs.TrySetResult(new JsonObject { ["ok"] = true, ["action"] = action, ["theme"] = ThemeManager.Current.Id });
            }
            catch (Exception ex)
            {
                tcs.TrySetResult(new JsonObject { ["ok"] = false, ["error"] = ex.Message });
            }
        });
        return tcs.Task;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var key = eq >= 0 ? pair.Substring(0, eq) : pair;
            var value = eq >= 0 ? pair.Substring(eq + 1) : "";
            dict[Uri.UnescapeDataString(key)] = Uri.UnescapeDataString(value);
        }

        return dict;
    }

    private static async Task WriteTextAsync(NetworkStream stream, string status, string contentType, string text)
    {
        var body = Encoding.UTF8.GetBytes(text);
        await WriteBytesAsync(stream, status, contentType + "; charset=utf-8", body);
    }

    private static async Task WriteBytesAsync(NetworkStream stream, string status, string contentType, byte[] body)
    {
        var header = $"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
        var headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes);
        await stream.WriteAsync(body);
        await stream.FlushAsync();
    }

    private string InspectorHtml()
    {
        var buttons = new StringBuilder();
        foreach (var theme in ThemeManager.Themes)
        {
            buttons.Append("\n  <button data-theme=\"")
                .Append(WebUtility.HtmlEncode(theme.Id))
                .Append("\" onclick=\"act(this.dataset.theme)\">")
                .Append(WebUtility.HtmlEncode(theme.DisplayName))
                .Append("</button>");
        }

        var currentThemeJs = JsonSerializer.Serialize(ThemeManager.Current.Id);
        var langCode = WebUtility.HtmlEncode(Localization.Language);
        var title = WebUtility.HtmlEncode(Localization.T("preview.title"));
        var flashDemo = WebUtility.HtmlEncode(Localization.T("preview.flash_demo"));
        var monitorDemo = WebUtility.HtmlEncode(Localization.T("preview.monitor_demo"));
        var normal = WebUtility.HtmlEncode(Localization.T("preview.normal"));
        var refresh = WebUtility.HtmlEncode(Localization.T("preview.refresh"));
        var auto = WebUtility.HtmlEncode(Localization.T("preview.auto"));
        var alt = WebUtility.HtmlEncode(Localization.T("preview.alt"));
        var snapshotTitle = WebUtility.HtmlEncode(Localization.T("preview.snapshot_title"));
        var loading = WebUtility.HtmlEncode(Localization.T("preview.loading"));
        var jsLabels = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["errorPrefix"] = Localization.T("preview.error_prefix"),
            ["noData"] = Localization.T("preview.no_data"),
            ["themeLabel"] = Localization.T("preview.theme_label"),
            ["windowLabel"] = Localization.T("preview.window_label"),
            ["textsLabel"] = Localization.T("preview.texts_label"),
            ["shownLabel"] = Localization.T("preview.shown_label"),
            ["clippedLabel"] = Localization.T("preview.clipped_label"),
            ["trimNote"] = Localization.T("preview.trim_note"),
            ["connectionError"] = Localization.T("preview.connection_error"),
        });

        return $$"""
<!DOCTYPE html>
<html lang="{{langCode}}">
<head>
<meta charset="UTF-8">
<meta name="viewport" content="width=device-width, initial-scale=1.0">
<title>{{title}}</title>
<style>
  *{box-sizing:border-box}
  body{margin:0;background:#10151f;color:#e8eef8;font-family:Segoe UI,Arial,sans-serif;display:flex;flex-direction:column;height:100vh}
  header{padding:12px 18px;background:#0b1018;border-bottom:1px solid #263244;display:flex;gap:12px;align-items:center;flex-wrap:wrap}
  header h1{font-size:17px;margin:0 12px 0 0}
  button{padding:8px 14px;border:1px solid #3b4a61;background:#172131;color:#e8eef8;border-radius:8px;cursor:pointer;font-size:14px;font-weight:600}
  button:hover{border-color:#38bdf8;color:#38bdf8}
  button.on{border-color:#00e5ff;color:#00e5ff;background:#0f2e3d}
  main{flex:1;display:flex;min-height:0}
  .shot{flex:1;overflow:auto;padding:16px;background:#070b12}
  .shot img{max-width:100%;height:auto;display:block;border:1px solid #263244;box-shadow:0 8px 30px rgba(0,0,0,.45)}
  aside{width:380px;border-left:1px solid #263244;background:#0b1018;display:flex;flex-direction:column;min-height:0}
  aside h2{margin:0;padding:12px 14px;font-size:13px;text-transform:uppercase;letter-spacing:1px;color:#93a6bf;border-bottom:1px solid #263244}
  .meta{padding:10px 14px;font-size:13px;line-height:1.5;color:#c7d4e6;border-bottom:1px solid #263244}
  .labels{flex:1;overflow:auto;padding:8px 10px}
  .lbl{padding:6px 8px;margin:4px 0;border:1px solid #1e2a3a;border-radius:4px;font-size:12px;line-height:1.35;background:#0e1522}
  .lbl.clip{border-color:#ff5a5f;background:#32171b}
  .lbl .t{font-family:Consolas,monospace;color:#00e5ff}
  .lbl .m{color:#93a6bf;font-size:11px;margin-top:2px}
  .lbl.clip .m{color:#ff8a8d}
  .tag{display:inline-block;padding:2px 6px;border-radius:4px;font-size:11px;background:#172131;color:#93a6bf}
</style>
</head>
<body>
<header>
  <h1>{{title}}</h1>{{buttons}}
  <button onclick="act('flash_demo')">{{flashDemo}}</button>
  <button onclick="act('monitor_demo')">{{monitorDemo}}</button>
  <button onclick="act('normal')">{{normal}}</button>
  <button onclick="refresh()">{{refresh}}</button>
  <label style="margin-left:auto;font-size:13px"><input type="checkbox" id="auto" checked> {{auto}}</label>
</header>
<main>
  <div class="shot"><img id="img" alt="{{alt}}"></div>
  <aside>
    <h2>{{snapshotTitle}}</h2>
    <div class="meta" id="meta">{{loading}}</div>
    <div class="labels" id="labels"></div>
  </aside>
</main>
<script>
const L = {{jsLabels}};
let theme = {{currentThemeJs}};
let busy = false;
async function act(a){
  if (a === 'flash_demo' || a === 'monitor_demo' || a === 'normal') {
    await fetch('/api/action?do=' + a + '&theme=' + encodeURIComponent(theme), {cache:'no-store'});
  } else {
    theme = a;
    await fetch('/api/action?do=theme&theme=' + encodeURIComponent(a), {cache:'no-store'});
  }
  await refresh();
}
async function refresh(){
  if (busy) return; busy = true;
  try {
    const sum = await (await fetch('/api/summary?theme=' + encodeURIComponent(theme), {cache:'no-store'})).json();
    if (!sum.ok) { document.getElementById('meta').textContent = L.errorPrefix + (sum.error || L.noData); return; }
    theme = sum.theme;
    document.getElementById('img').src = '/api/shot?theme=' + encodeURIComponent(theme) + '&t=' + Date.now();
    const s = sum.summary;
    document.querySelectorAll('button[data-theme]').forEach(b => b.className = b.dataset.theme === sum.theme ? 'on' : '');
    document.getElementById('meta').innerHTML =
      esc(L.themeLabel) + '<b>' + esc(sum.theme_name) + '</b>' + esc(L.windowLabel) + sum.width + '×' + sum.height + ' px<br>' +
      esc(L.textsLabel) + s.text_blocks + esc(L.shownLabel) + s.listed + esc(L.clippedLabel) + '<b style="color:' + (s.clipped ? '#ff8a8d' : '#2ee6a6') + '">' + s.clipped + '</b><br>' +
      '<span class="tag">' + esc(sum.path) + '</span>';
    const box = document.getElementById('labels');
    box.innerHTML = '';
    for (const it of s.texts) {
      const d = document.createElement('div');
      d.className = 'lbl' + (it.clipped ? ' clip' : '');
      d.innerHTML = '<div class="t">' + esc(it.text) + '</div>' +
        '<div class="m">' + it.x + ',' + it.y + ' · ' + it.w + '×' + it.h + ' · ' + it.font_size + 'px · ' + it.foreground +
        (it.may_trim ? esc(L.trimNote) : '') + '</div>';
      box.appendChild(d);
    }
  } catch (e) {
    document.getElementById('meta').textContent = L.connectionError + e;
  } finally { busy = false; }
}
function esc(t){ return String(t).replace(/[&<>"]/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;'}[c])); }
setInterval(() => { if (document.getElementById('auto').checked) refresh(); }, 2500);
refresh();
</script>
</body>
</html>
""";
    }

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _listener.Stop();
        }
        catch
        {
            // уже остановлен
        }

        _stop.Dispose();
    }
}
