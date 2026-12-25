/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SiaFlasher.Models;
using SiaFlasher.ViewModels;
using SkiaSharp;

namespace SiaFlasher.Services;

/// <summary>Снимок настоящего окна Avalonia через RenderTargetBitmap + сводка по видимым подписям.</summary>
public sealed class UiCaptureService
{
    private readonly Window _window;
    private readonly MainViewModel _vm;

    public UiCaptureService(Window window, MainViewModel vm)
    {
        _window = window;
        _vm = vm;
    }

    public Task<JsonObject> CaptureAsync(string? theme, string? outPng)
    {
        // HTTP-слушатель живёт в фоновом потоке, а RenderTargetBitmap и привязки окна — в UI.
        // Раньше запрос /api/shot из фона ронял программу обращением не из той нити.
        if (Dispatcher.UIThread.CheckAccess()) return CaptureWindowAsync(_window, theme, outPng, "main");
        var done = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(async () =>
        {
            try { done.TrySetResult(await CaptureWindowAsync(_window, theme, outPng, "main")); }
            catch (Exception ex) { done.TrySetException(ex); }
        });
        return done.Task;
    }

    /// <summary>Перекодировать уже снятый этой программой PNG в WebP — без внешнего инструмента.</summary>
    public static bool TryWebp(string pngPath, string webpPath, int quality, out string error)
    {
        error = "";
        try
        {
            using var source = SKBitmap.Decode(pngPath);
            if (source is null) { error = "PNG не прочитан"; return false; }
            using var image = SKImage.FromBitmap(source);
            using var data = image.Encode(SKEncodedImageFormat.Webp, Math.Clamp(quality, 1, 100));
            if (data is null) { error = "WebP не закодирован"; return false; }
            var directory = Path.GetDirectoryName(webpPath);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            using var output = File.Create(webpPath);
            data.SaveTo(output);
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }


    public async Task<JsonObject> CaptureWindowAsync(Window window, string? theme, string? outPng, string suffix = "window")
    {
        // Snapshots always use masked IPs: previews and screenshots show only http://192.168.***.***.
        var previousHideIp = _vm.HideIp;
        if (!previousHideIp)
        {
            _vm.HideIp = true;
        }

        if (!string.IsNullOrWhiteSpace(theme))
        {
            _vm.ApplyThemeForCapture(theme);
        }

        await Task.Delay(320);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        await Task.Delay(80);

        var width = Math.Max(1, (int)Math.Round(window.Bounds.Width));
        var height = Math.Max(1, (int)Math.Round(window.Bounds.Height));
        var themeId = ThemeManager.Current.Id;
        var path = string.IsNullOrWhiteSpace(outPng)
            ? Path.Combine(Path.GetTempPath(), string.Format("sia-flasher-{0}-{1}-{2:yyyyMMdd-HHmmss-fff}.png", suffix, themeId, DateTime.Now))
            : Path.GetFullPath(outPng!);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        using (var rtb = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96)))
        {
            rtb.Render(window);
            rtb.Save(path);
        }
        var redacted = RedactPrivateText(window, path, width, height);

        var texts = new JsonArray();
        var clipped = new JsonArray();
        var total = 0;
        foreach (var block in window.GetVisualDescendants().OfType<TextBlock>())
        {
            if (!block.IsEffectivelyVisible)
            {
                continue;
            }

            var text = block.Text ?? "";
            if (text.Length == 0)
            {
                continue;
            }

            var matrix = block.TransformToVisual(window);
            var rect = new Rect(0, 0, block.Bounds.Width, block.Bounds.Height);
            if (matrix is { } m)
            {
                rect = TransformRect(rect, m);
            }

            total++;
            var item = new JsonObject
            {
                ["name"] = block.Name ?? "",
                ["text"] = text.Length > 140 ? text.Substring(0, 140) + "…" : text,
                ["x"] = Math.Round(rect.X, 1),
                ["y"] = Math.Round(rect.Y, 1),
                ["w"] = Math.Round(rect.Width, 1),
                ["h"] = Math.Round(rect.Height, 1),
                ["font_size"] = Math.Round(block.FontSize, 1),
                ["foreground"] = ColorHex(block.Foreground),
                ["background"] = ColorHex(window.Background),
                ["font_weight"] = block.FontWeight.ToString(),
                ["may_trim"] = block.TextTrimming != TextTrimming.None && block.TextWrapping == TextWrapping.NoWrap,
            };

            var isClipped = rect.Left < -0.5 || rect.Top < -0.5
                || rect.Right > width + 0.5 || rect.Bottom > height + 0.5;
            item["clipped"] = isClipped;
            if (isClipped)
            {
                clipped.Add(item.DeepClone());
            }

            if (texts.Count < 220)
            {
                texts.Add(item);
            }
        }

        var palette = ThemeManager.Current;
        var result = new JsonObject
        {
            ["ok"] = true,
            ["path"] = path,
            ["width"] = width,
            ["height"] = height,
            ["theme"] = themeId,
            ["theme_name"] = palette.DisplayName,
            ["language"] = Localization.Language,
            ["hide_ip"] = _vm.HideIp,
            ["privacy_redacted"] = redacted,
            ["window_title"] = window.Title ?? "",
            ["summary"] = new JsonObject
            {
                ["text_blocks"] = total,
                ["listed"] = texts.Count,
                ["clipped"] = clipped.Count,
                ["clipped_items"] = clipped,
                ["palette"] = new JsonObject
                {
                    ["bg"] = palette.Bg,
                    ["panel"] = palette.Panel,
                    ["line"] = palette.Line,
                    ["text"] = palette.Text,
                    ["muted"] = palette.Muted,
                    ["accent"] = palette.Accent,
                    ["header"] = palette.Header,
                    ["header_text"] = palette.HeaderText,
                },
                ["texts"] = texts,
            },
        };
        if (!previousHideIp)
        {
            _vm.HideIp = false;
        }

        return result;
    }

    /// <summary>
    /// Перед выдачей публичного кадра закрашивает в самой картинке пути и IP-адреса,
    /// найденные в видимых TextBlock/TextBox. Setter'ы ViewModel не вызываются, рабочая
    /// форма и конфиг не меняются; закрашивается только область уже снятого текста.
    /// </summary>
    private static int RedactPrivateText(Window window, string path, int width, int height)
    {
        static bool Private(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            return Regex.IsMatch(text, @"(?i)(?:^|[^a-z0-9])[a-z]:[\\/]")
                || Regex.IsMatch(text, @"\\\\[A-Za-z0-9_.-]+\\")
                || Regex.IsMatch(text, @"(?<![\d.])(?:25[0-5]|2[0-4]\d|1?\d?\d)(?:\.(?:25[0-5]|2[0-4]\d|1?\d?\d)){3}(?![\d.])");
        }

        var boxes = new List<(Rect Rect, bool Field)>();
        foreach (var control in window.GetVisualDescendants())
        {
            if (!control.IsEffectivelyVisible) continue;
            string? text = control switch
            {
                TextBox box => box.Text,
                TextBlock block => block.Text,
                _ => null
            };
            if (!Private(text)) continue;
            var origin = control.TranslatePoint(new Point(0, 0), window);
            if (origin is null || control.Bounds.Width <= 0 || control.Bounds.Height <= 0) continue;
            var r = new Rect(origin.Value, control.Bounds.Size);
            r = r.Intersect(new Rect(0, 0, width, height));
            if (r.Width < 1 || r.Height < 1) continue;
            boxes.Add((r, control is TextBox));
        }
        if (boxes.Count == 0) return 0;

        using var src = SKBitmap.Decode(path);
        if (src is null) return 0;
        using var surface = SKSurface.Create(new SKImageInfo(src.Width, src.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface is null) return 0;
        var canvas = surface.Canvas;
        canvas.DrawBitmap(src, 0, 0);
        var sx = src.Width / (double)width;
        var sy = src.Height / (double)height;
        using var paint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = false };
        foreach (var item in boxes)
        {
            // Поле закрашиваем внутри рамки, текст — с запасом по краям глифов.
            var r = item.Field ? item.Rect.Deflate(1.5) : item.Rect.Inflate(1.0);
            var px = Math.Clamp((int)Math.Floor(r.Left * sx), 0, src.Width - 1);
            var py = Math.Clamp((int)Math.Floor(r.Top * sy), 0, src.Height - 1);
            var pw = Math.Clamp((int)Math.Ceiling(r.Width * sx), 1, src.Width - px);
            var ph = Math.Clamp((int)Math.Ceiling(r.Height * sy), 1, src.Height - py);
            // Цвет фона берём рядом с текстом из уже отрисованного кадра — заплатка
            // остаётся родного цвета темы, без чужой плашки или декора.
            var bx = Math.Clamp(px + (item.Field ? 3 : Math.Max(1, Math.Min(pw - 1, 2))), 0, src.Width - 1);
            var by = Math.Clamp(py + Math.Max(1, ph / 2), 0, src.Height - 1);
            if (!item.Field)
            {
                bx = Math.Clamp(px - 2, 0, src.Width - 1);
                by = Math.Clamp(py + ph / 2, 0, src.Height - 1);
            }
            var bg = src.GetPixel(bx, by);
            paint.Color = new SKColor(bg.Red, bg.Green, bg.Blue, 255);
            canvas.DrawRect(new SKRect(px, py, px + pw, py + ph), paint);
        }
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        if (data is null) return 0;
        using var output = File.Create(path);
        data.SaveTo(output);
        return boxes.Count;
    }

    private static Rect TransformRect(Rect rect, Matrix m)
    {
        Point Map(double x, double y) => new(x * m.M11 + y * m.M21 + m.M31, x * m.M12 + y * m.M22 + m.M32);
        var p1 = Map(rect.X, rect.Y);
        var p2 = Map(rect.Right, rect.Y);
        var p3 = Map(rect.X, rect.Bottom);
        var p4 = Map(rect.Right, rect.Bottom);
        var minX = Math.Min(Math.Min(p1.X, p2.X), Math.Min(p3.X, p4.X));
        var minY = Math.Min(Math.Min(p1.Y, p2.Y), Math.Min(p3.Y, p4.Y));
        var maxX = Math.Max(Math.Max(p1.X, p2.X), Math.Max(p3.X, p4.X));
        var maxY = Math.Max(Math.Max(p1.Y, p2.Y), Math.Max(p3.Y, p4.Y));
        return new Rect(minX, minY, Math.Max(0, maxX - minX), Math.Max(0, maxY - minY));
    }

    private static string ColorHex(IBrush? brush)
    {
        if (brush is ISolidColorBrush solid)
        {
            var c = solid.Color;
            return $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
        }

        return "";
    }
}
