using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Aestoys.Features.Tools;

/// <summary>
/// Rotates images and PDFs in place, for the right-click "Rotate" menu (aestoys.exe --rotate 90|180|270 files…).
/// Angles are clockwise. PDFs go through the bundled qpdf, which only changes the pages' /Rotate, so nothing is re-rendered; JPEGs whose
/// size is a multiple of 16 are turned losslessly, other images are re-encoded (JPEG at quality 95).
/// </summary>
internal static class Rotate
{
    public static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".gif", ".tif", ".tiff" };

    /// <summary>Rotates the files; failures are listed in one message box. Returns the exit code.</summary>
    public static int Run(IEnumerable<string> args)
    {
        var list = args.ToList();
        if (list.Count == 0 || list[0] is not ("90" or "180" or "270"))
        {
            MessageBox.Show("Usage: aestoys.exe --rotate <90|180|270> <file> [<file> …]", "Rotate", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 2;
        }
        int angle = int.Parse(list[0]);
        var errors = new List<string>();
        foreach (var f in list.Skip(1).Where(f => !string.IsNullOrWhiteSpace(f)))
        {
            try
            {
                if (!File.Exists(f)) throw new IOException("File not found.");
                string ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext == ".pdf") RotatePdf(f, angle);
                else if (ImageExtensions.Contains(ext)) RotateImage(f, angle);
                else throw new NotSupportedException("Not an image or PDF.");
            }
            catch (Exception ex)
            {
                App.Log($"rotate {f}: {ex}");
                errors.Add($"{Path.GetFileName(f)}\n   {ex.Message}");
            }
        }
        if (errors.Count == 0) return 0;
        MessageBox.Show(string.Join("\n\n", errors), "Rotate - some files failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return 1;
    }

    /// <summary>qpdf.exe shipped next to aestoys.exe (built from Native\qpdf).</summary>
    private static string QpdfPath => Path.Combine(AppContext.BaseDirectory, "qpdf.exe");

    public static void RotatePdf(string path, int angle)
    {
        if (!File.Exists(QpdfPath)) throw new FileNotFoundException("qpdf.exe is missing next to aestoys.exe.");
        var psi = new ProcessStartInfo(QpdfPath)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true, RedirectStandardOutput = true,
        };
        foreach (var a in new[] { $"--rotate=+{angle}", "--replace-input", "--", path }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        string err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        // qpdf renames the original away, then the rotated file into place. If it failed in between,
        // the backup is the only copy of the PDF: put it back ("#" = there were no warnings).
        if (!File.Exists(path))
            foreach (var kept in new[] { path + ".~qpdf-orig", path + ".~qpdf-orig#" })
                if (File.Exists(kept)) { File.Move(kept, path); break; }
        // qpdf: 0 = ok, 3 = ok with warnings, anything else = failure.
        if (p.ExitCode is not (0 or 3))
            throw new IOException(string.IsNullOrWhiteSpace(err) ? $"qpdf failed ({p.ExitCode})." : err.Trim());
        // The original, which qpdf keeps next to the file when it had warnings.
        try { File.Delete(path + ".~qpdf-orig"); } catch { }
        if (p.ExitCode == 3) App.Log($"rotate {path}: qpdf warnings: {err.Trim()}");
        _ = stdout.Result;
    }

    public static void RotateImage(string path, int angle)
    {
        string tmp = path + ".rotating.tmp";
        try
        {
            using (var ms = new MemoryStream(File.ReadAllBytes(path)))
            using (var img = Image.FromStream(ms))
            {
                var dim = new FrameDimension(img.FrameDimensionsList[0]);
                if (img.GetFrameCount(dim) > 1) throw new NotSupportedException("Animated or multi-page images are not supported.");

                var format = img.RawFormat;
                var codec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == format.Guid)
                    ?? throw new NotSupportedException("Unsupported image format.");
                bool jpeg = format.Guid == ImageFormat.Jpeg.Guid;

                // Bake any EXIF orientation into the pixels so viewers don't rotate twice.
                int orientation = img.PropertyIdList.Contains(0x0112) ? img.GetPropertyItem(0x0112)!.Value![0] : 1;

                if (jpeg && orientation <= 1 && img.Width % 16 == 0 && img.Height % 16 == 0)
                {
                    var t = angle switch { 90 => EncoderValue.TransformRotate90, 180 => EncoderValue.TransformRotate180, _ => EncoderValue.TransformRotate270 };
                    using var ep = new EncoderParameters(1);
                    ep.Param[0] = new EncoderParameter(Encoder.Transformation, (long)t);
                    img.Save(tmp, codec, ep);
                }
                else
                {
                    if (orientation > 1)
                    {
                        RotateFlipType? fix = orientation switch
                        {
                            2 => RotateFlipType.RotateNoneFlipX, 3 => RotateFlipType.Rotate180FlipNone,
                            4 => RotateFlipType.Rotate180FlipX, 5 => RotateFlipType.Rotate90FlipX,
                            6 => RotateFlipType.Rotate90FlipNone, 7 => RotateFlipType.Rotate270FlipX,
                            8 => RotateFlipType.Rotate270FlipNone, _ => null,
                        };
                        if (fix is { } r) img.RotateFlip(r);
                        img.RemovePropertyItem(0x0112);
                    }
                    img.RotateFlip(angle switch { 90 => RotateFlipType.Rotate90FlipNone, 180 => RotateFlipType.Rotate180FlipNone, _ => RotateFlipType.Rotate270FlipNone });
                    if (jpeg)
                    {
                        using var ep = new EncoderParameters(1);
                        ep.Param[0] = new EncoderParameter(Encoder.Quality, 95L);
                        img.Save(tmp, codec, ep);
                    }
                    else img.Save(tmp, codec, null);
                }
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }
    }
}
