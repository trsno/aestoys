using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace Aestoys.Features.Tools;

/// <summary>
/// Windows' built-in OCR (Windows.Media.Ocr). Every WinRT type stays in this class, so the Windows
/// SDK projection is only loaded the first time text is read.
/// </summary>
internal static class WindowsOcr
{
    /// <summary>OCR languages installed in Windows, as (tag, display name).</summary>
    public static IReadOnlyList<(string Tag, string Name)> Languages()
    {
        try { return OcrEngine.AvailableRecognizerLanguages.Select(l => (l.LanguageTag, l.DisplayName)).ToList(); }
        catch { return Array.Empty<(string, string)>(); }
    }

    public sealed record Result(string Text, string Language);

    public static async Task<Result> RecognizeAsync(Bitmap image, string language)
    {
        var engine = Create(language) ?? throw new InvalidOperationException("No OCR language is installed in Windows.");
        string tag = engine.RecognizerLanguage.LanguageTag;

        // Small text reads much better scaled up (9 pt at 100 %: most lines wrong as is, all right
        // at 2x), but scaling bigger text can hurt. Read once; if the lines are small, read again at 2x.
        var first = await Read(engine, image, 1);
        if (first.Lines.Count > 0 && MedianLineHeight(first) < 18)
        {
            int factor = 2;
            if (Math.Max(image.Width, image.Height) * factor <= OcrEngine.MaxImageDimension)
                return new Result(Format(await Read(engine, image, factor), tag), tag);
        }
        return new Result(Format(first, tag), tag);
    }

    private static OcrEngine? Create(string language)
    {
        if (!string.IsNullOrWhiteSpace(language))
            try
            {
                var lang = new Language(language);
                if (OcrEngine.IsLanguageSupported(lang)) return OcrEngine.TryCreateFromLanguage(lang);
            }
            catch { }
        return OcrEngine.TryCreateFromUserProfileLanguages()
            ?? OcrEngine.AvailableRecognizerLanguages.Select(OcrEngine.TryCreateFromLanguage).FirstOrDefault(e => e is not null);
    }

    private static async Task<OcrResult> Read(OcrEngine engine, Bitmap image, int factor)
    {
        using var scaled = factor == 1 ? null : Scale(image, factor);
        var src = scaled ?? image;
        int w = src.Width, h = src.Height;
        var data = src.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        byte[] bytes;
        try
        {
            bytes = new byte[w * h * 4];
            for (int y = 0; y < h; y++) Marshal.Copy(data.Scan0 + y * data.Stride, bytes, y * w * 4, w * 4);
        }
        finally { src.UnlockBits(data); }
        using var bmp = SoftwareBitmap.CreateCopyFromBuffer(CryptographicBuffer.CreateFromByteArray(bytes), BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Premultiplied);
        return await engine.RecognizeAsync(bmp);
    }

    private static Bitmap Scale(Bitmap image, int factor)
    {
        var b = new Bitmap(image.Width * factor, image.Height * factor, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(b);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(image, new Rectangle(0, 0, b.Width, b.Height));
        return b;
    }

    private static Windows.Foundation.Rect Bounds(OcrLine line)
    {
        double l = double.MaxValue, t = double.MaxValue, r = double.MinValue, b = double.MinValue;
        foreach (var w in line.Words)
        {
            var x = w.BoundingRect;
            l = Math.Min(l, x.X); t = Math.Min(t, x.Y); r = Math.Max(r, x.X + x.Width); b = Math.Max(b, x.Y + x.Height);
        }
        return l > r ? default : new Windows.Foundation.Rect(l, t, r - l, b - t);
    }

    private static double MedianLineHeight(OcrResult r)
    {
        var hs = r.Lines.Select(l => Bounds(l).Height).Where(h => h > 0).OrderBy(h => h).ToList();
        return hs.Count == 0 ? 0 : hs[hs.Count / 2];
    }

    /// <summary>
    /// One line of text per OCR line, a blank line where there is a clear gap between paragraphs, and
    /// no spaces between characters in Chinese and Japanese (Windows puts them between words).
    /// </summary>
    private static string Format(OcrResult r, string tag)
    {
        bool noSpaces = tag.StartsWith("zh", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("ja", StringComparison.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        Windows.Foundation.Rect? prev = null;
        foreach (var line in r.Lines)
        {
            var box = Bounds(line);
            if (prev is { } p && sb.Length > 0)
            {
                double gap = box.Y - (p.Y + p.Height);
                sb.Append('\n');
                if (gap > Math.Max(p.Height, box.Height) * 1.5) sb.Append('\n');
            }
            sb.Append(noSpaces ? string.Concat(line.Words.Select(w => w.Text)) : line.Text);
            prev = box;
        }
        return sb.ToString().Trim();
    }
}
