/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SiaFlasher.Models;
using SiaFlasher.ViewModels;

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

    public Task<JsonObject> CaptureAsync(string? theme, string? outPng) =>
        CaptureWindowAsync(_window, theme, outPng, "main");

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
