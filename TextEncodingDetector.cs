using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace PeekScope;

/// <summary>
/// Определение кодировки текста: BOM → строгий UTF-8 → системная ANSI-кодировка.
/// </summary>
public static class TextEncodingDetector
{
    private static bool _providerRegistered;

    private static void EnsureProvider()
    {
        if (_providerRegistered) return;
        _providerRegistered = true;
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { }
    }

    public static Encoding Detect(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return new UTF8Encoding(true);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            if (bytes.Length >= 4 && bytes[2] == 0 && bytes[3] == 0) return new UTF32Encoding(false, true);
            return new UnicodeEncoding(false, true);
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return new UnicodeEncoding(true, true);

        // Строгий UTF-8: если есть невалидные последовательности — не UTF-8.
        try
        {
            var strict = new UTF8Encoding(false, true);
            strict.GetString(bytes);
            return new UTF8Encoding(false);
        }
        catch { }

        EnsureProvider();
        int cp = 0;
        try { cp = CultureInfo.CurrentCulture.TextInfo.ANSICodePage; } catch { }
        if (cp > 0 && cp != 65001)
        {
            try { return Encoding.GetEncoding(cp); } catch { }
        }
        try { return Encoding.GetEncoding(1252); } catch { }
        return Encoding.UTF8;
    }

    public static StreamReader OpenReader(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        var encoding = Detect(bytes);
        var ms = new MemoryStream(bytes, writable: false);
        return new StreamReader(ms, encoding, detectEncodingFromByteOrderMarks: true);
    }
}
