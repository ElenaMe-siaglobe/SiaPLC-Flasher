/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using SiaFlasher.Controls;
using SiaFlasher.Models;

namespace SiaFlasher.Services;

/// <summary>
/// Иконка окна и трея из палитры активной темы: квадрат цвета accent и молния цвета logo_fg.
/// Вовне отдаётся обычный ICO (PNG-кадры 16/32/48), поэтому Windows рисует её без
/// зашитых в ресурс цветов и обновляет вместе со сменой темы.
/// </summary>
public static class ThemeIconFactory
{
    private static readonly int[] Sizes = { 16, 32, 48 };

    public static WindowIcon Create(ThemePalette palette)
    {
        var plate = new SolidColorBrush(Color.Parse(palette.Accent));
        var glyph = new SolidColorBrush(Color.Parse(palette.LogoFg));
        var frames = new byte[Sizes.Length][];
        for (var i = 0; i < Sizes.Length; i++)
        {
            frames[i] = RenderPng(plate, glyph, Sizes[i]);
        }

        using var ico = new MemoryStream();
        WriteIco(ico, Sizes, frames);
        ico.Position = 0;
        return new WindowIcon(ico);
    }

    private static byte[] RenderPng(IBrush plate, IBrush glyph, int size)
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
        using (var context = bitmap.CreateDrawingContext())
        {
            LogoMark.Draw(context, new Rect(0, 0, size, size), plate, glyph);
        }

        using var png = new MemoryStream();
        bitmap.Save(png, PngBitmapEncoderOptions.Default);
        return png.ToArray();
    }

    private static void WriteIco(Stream stream, int[] sizes, byte[][] frames)
    {
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write((ushort)0); // reserved
        writer.Write((ushort)1); // type: icon
        writer.Write((ushort)sizes.Length);

        var offset = 6 + 16 * sizes.Length;
        for (var i = 0; i < sizes.Length; i++)
        {
            var size = sizes[i];
            writer.Write((byte)(size >= 256 ? 0 : size));
            writer.Write((byte)(size >= 256 ? 0 : size));
            writer.Write((byte)0); // palette
            writer.Write((byte)0); // reserved
            writer.Write((ushort)1); // planes
            writer.Write((ushort)32); // bpp
            writer.Write((uint)frames[i].Length);
            writer.Write((uint)offset);
            offset += frames[i].Length;
        }

        for (var i = 0; i < frames.Length; i++)
        {
            writer.Write(frames[i]);
        }
    }
}
