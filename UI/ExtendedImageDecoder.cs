#if EXTENDED
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Media.Imaging;
using ImageMagick;

namespace PeekScope.UI;

/// <summary>
/// Декодирование дополнительных форматов изображений через Magick.NET
/// (WebP, AVIF, HEIC/HEIF, SVG, PSD, TIFF/ICO и др.).
/// </summary>
internal static class ExtendedImageDecoder
{
    // Форматы, которые WPF/WIC декодирует нативно (их оставляем на стандартном пути).
    private static readonly HashSet<string> NativeWpfExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".ico", ".wdp", ".hdp", ".jxr"
    };

    public static bool ShouldUseMagick(string path)
    {
        var ext = Path.GetExtension(path);
        return !NativeWpfExtensions.Contains(ext);
    }

    public static (BitmapImage? Image, int OrigWidth, int OrigHeight) Load(
        string path, double baseWindowWidth, double baseWindowHeight,
        double dpiX, double dpiY, CancellationToken token)
    {
        if (token.IsCancellationRequested) return (null, 0, 0);

        var settings = new MagickReadSettings();
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".svg")
        {
            settings.Density = new Density(96, 96);
        }

        using var img = new MagickImage(path, settings);
        token.ThrowIfCancellationRequested();

        int ow = (int)img.Width;
        int oh = (int)img.Height;

        img.AutoOrient();
        ow = (int)img.Width;
        oh = (int)img.Height;

        int maxW = (int)Math.Clamp(baseWindowWidth * dpiX, 1, 4000);
        int maxH = (int)Math.Clamp(baseWindowHeight * dpiY, 1, 4000);
        if (ow > 0 && oh > 0)
        {
            double scale = Math.Min(1.0, Math.Min(maxW / (double)ow, maxH / (double)oh));
            int dw = Math.Max(1, (int)Math.Round(ow * scale));
            int dh = Math.Max(1, (int)Math.Round(oh * scale));
            if (dw < ow || dh < oh)
            {
                img.Resize(new MagickGeometry((uint)dw, (uint)dh) { IgnoreAspectRatio = false });
            }
        }

        img.Strip();
        img.Format = MagickFormat.Png;
        byte[] bytes = img.ToByteArray();
        token.ThrowIfCancellationRequested();

        var bmp = new BitmapImage();
        using (var ms = new MemoryStream(bytes))
        {
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
        }
        bmp.Freeze();
        return (bmp, ow, oh);
    }
}
#endif
