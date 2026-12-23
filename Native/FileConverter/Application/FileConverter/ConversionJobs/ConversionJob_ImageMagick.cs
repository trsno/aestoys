// <copyright file="ConversionJob_ImageMagick.cs" company="AAllard">License: http://www.gnu.org/licenses/gpl.html GPL version 3.</copyright>

namespace FileConverter.ConversionJobs
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Text.RegularExpressions;

    using FileConverter.Diagnostics;
    using ImageMagick;

    public class ConversionJob_ImageMagick : ConversionJob
    {
        private const float BaseDpiForPdfConversion = 200f;
        private const int PdfSuperSamplingRatio = 1;

        private bool isInputFilePdf;
        private int pageCount;

        // Share of the progress bar used by Ghostscript rendering the PDF pages (the rest is the image conversion).
        private float progressOffset;
        private System.Diagnostics.Process ghostscriptProcess;

        private static string GhostscriptPath => Path.Combine(AppContext.BaseDirectory, "gswin64c.exe");

        private bool IsInputFileTiff
        {
            get
            {
                string extension = System.IO.Path.GetExtension(this.InputFilePath);
                return string.Equals(extension, ".tif", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(extension, ".tiff", StringComparison.OrdinalIgnoreCase);
            }
        }

        public ConversionJob_ImageMagick() : base()
        {
        }

        public ConversionJob_ImageMagick(ConversionPreset conversionPreset, string inputFilePath) : base(conversionPreset, inputFilePath)
        {
        }

        protected override void Initialize()
        {
            base.Initialize();

            SetupGhostscriptDirectory();

            this.isInputFilePdf = System.IO.Path.GetExtension(this.InputFilePath).ToLowerInvariant() == ".pdf";

            if (this.ConversionPreset == null)
            {
                throw new Exception("The conversion preset must be valid.");
            }
        }

        private static void SetupGhostscriptDirectory()
        {
            string applicationDirectory = System.AppContext.BaseDirectory;
            MagickNET.SetGhostscriptDirectory(applicationDirectory);
        }

        /// <summary>Set for a step that needs one picture: a tiff or pdf can have more pages.</summary>
        internal bool OnlyFirstPage
        {
            get;
            set;
        }

        /// <summary>A damaged picture still opens, partly grey: convert it, but don't delete or archive the source.</summary>
        private void Image_Warning(object sender, WarningEventArgs eventArgs)
        {
            Debug.Log($"ImageMagick: {eventArgs.Message}");
            if (eventArgs.Exception is MagickCorruptImageWarningException)
            {
                this.KeepInput = true;
            }
        }

        protected override int GetOutputFilesCount()
        {
            if (this.IsInputFileTiff)
            {
                using (MagickImageCollection images = new MagickImageCollection())
                {
                    images.Ping(this.InputFilePath);
                    return images.Count;
                }
            }

            if (System.IO.Path.GetExtension(this.InputFilePath).ToLowerInvariant() == ".pdf")
            {
                int count = CountPdfPages(this.InputFilePath);
                if (count > 0)
                {
                    return count;
                }

                // PrepareConversion() calls GetOutputFilesCount() before Initialize(),
                // so the Ghostscript directory has to be configured here too.
                SetupGhostscriptDirectory();

                using (MagickImageCollection images = new MagickImageCollection())
                {
                    images.Read(this.InputFilePath);

                    return images.Count;
                }
            }

            return 1;
        }

        protected override void Convert()
        {
            if (this.ConversionPreset == null)
            {
                throw new Exception("The conversion preset must be valid.");
            }

            this.CurrentOutputFilePathIndex = 0;

            if (this.isInputFilePdf)
            {
                this.ConvertPdf();
            }
            else if (this.IsInputFileTiff)
            {
                this.ConvertTiff();
            }
            else
            {
                this.pageCount = 1;
                MagickReadSettings readSettings = new MagickReadSettings();

                string inputExtension = System.IO.Path.GetExtension(this.InputFilePath).ToLowerInvariant();
                switch (inputExtension)
                {
                    case ".avif":
                        // Explicitly set AVIF format for proper reading
                        readSettings.Format = MagickFormat.Avif;
                        break;

                    case ".cr2":
                        // Requires an explicit image format otherwise the image is interpreted as a TIFF image.
                        readSettings.Format = MagickFormat.Cr2;
                        break;

                    case ".dng":
                        // Requires an explicit image format otherwise the image is interpreted as a TIFF image.
                        readSettings.Format = MagickFormat.Dng;
                        break;

                    case ".gif":
                        // Get the first frame of the gif for conversion.
                        // Maybe in the future make this user selectable.
                        readSettings.FrameIndex = 0;
                        break;

                    case ".svg":
                        readSettings.BackgroundColor = this.ConversionPreset.OutputType == OutputType.Jpg
                            ? MagickColors.White
                            : MagickColors.Transparent;
                        break;

                    default:
                        break;
                }

                using (MagickImage image = new MagickImage())
                {
                    image.Warning += this.Image_Warning;
                    image.Read(this.InputFilePath, readSettings);
                    Debug.Log($"Load image {this.InputFilePath} succeed.");
                    this.ConvertImage(image);
                }
            }
        }

        private void ConvertTiff()
        {
            this.UserState = Properties.Resources.ConversionStateReadDocument;

            using (MagickImageCollection images = new MagickImageCollection())
            {
                images.Warning += this.Image_Warning;
                images.Read(this.InputFilePath);
                Debug.Log($"Load TIFF {this.InputFilePath} succeed.");
                this.pageCount = images.Count;
                this.UserState = Properties.Resources.ConversionStateConversion;

                foreach (MagickImage image in images)
                {
                    if (this.CancelIsRequested || (this.OnlyFirstPage && this.CurrentOutputFilePathIndex > 0))
                    {
                        return;
                    }

                    Debug.Log($"Write page {this.CurrentOutputFilePathIndex + 1}/{this.pageCount}.");
                    this.ConvertImage(image);
                    this.CurrentOutputFilePathIndex++;
                }
            }
        }

        private void ConvertPdf()
        {
            // Pages are rendered by the bundled Ghostscript, one image file per page: Magick.NET's PDF reader returned only
            // the first page, and it kept every page of the document in memory at once.
            float dpi = BaseDpiForPdfConversion;
            float scaleFactor = this.ConversionPreset.IsRelevantSetting(ConversionPreset.ConversionSettingKeys.ImageScale)
                ? this.ConversionPreset.GetSettingsValue<float>(ConversionPreset.ConversionSettingKeys.ImageScale)
                : 1f; // Pdf presets have no scale; 0 would ask Ghostscript for 0 dpi.
            if (Math.Abs(scaleFactor - 1f) >= 0.005f)
            {
                Debug.Log($"Apply scale factor: {scaleFactor * 100}%.");

                dpi *= scaleFactor;
            }

            Debug.Log($"Density: {dpi}dpi.");

            this.UserState = Properties.Resources.ConversionStateReadDocument;

            string tempFolder = Path.Combine(Path.GetTempPath(), "FileConverter-pages-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempFolder);
            try
            {
                this.pageCount = Math.Max(1, this.OutputFilePaths.Length);
                this.progressOffset = 0.4f;
                if (!this.RenderPdfPages(this.InputFilePath, tempFolder, dpi * PdfSuperSamplingRatio))
                {
                    return;
                }

                string[] pages = Directory.GetFiles(tempFolder, "page*.png").OrderBy(page => page, StringComparer.Ordinal).ToArray();
                Debug.Log($"Load pdf {this.InputFilePath} succeed: {pages.Length} pages.");
                if (pages.Length == 0)
                {
                    throw new Exception(Properties.Resources.ErrorCantReadPdf);
                }

                if (pages.Length != this.OutputFilePaths.Length)
                {
                    Debug.Log($"Warning: {pages.Length} pages rendered, {this.OutputFilePaths.Length} expected.");
                    if (this.ghostscriptFailed)
                    {
                        // It stopped on the way (disk full, damaged page): not a finished conversion.
                        throw new Exception($"{Properties.Resources.ErrorCantReadPdf} ({pages.Length}/{this.OutputFilePaths.Length})");
                    }

                    // The number of pages was only an estimate (Office documents, a pdf that couldn't be counted).
                    this.SetOutputFilesCount(pages.Length);
                }

                int count = pages.Length;
                this.pageCount = count;
                this.UserState = Properties.Resources.ConversionStateConversion;

                for (int index = 0; index < count; index++)
                {
                    if (this.CancelIsRequested)
                    {
                        return;
                    }

                    Debug.Log($"Write page {this.CurrentOutputFilePathIndex + 1}/{this.pageCount}.");
                    using (MagickImage image = new MagickImage(pages[index]))
                    {
                        if (PdfSuperSamplingRatio > 1)
                        {
#pragma warning disable CS0162 // Unreachable code detected
                            image.Scale(new Percentage(100 / PdfSuperSamplingRatio));
#pragma warning restore CS0162 // Unreachable code detected
                        }

                        this.ConvertImage(image, true);
                    }

                    File.Delete(pages[index]);
                    this.CurrentOutputFilePathIndex++;
                }
            }
            finally
            {
                this.progressOffset = 0f;
                try
                {
                    Directory.Delete(tempFolder, true);
                }
                catch (Exception exception)
                {
                    Debug.Log($"Can't delete temporary folder {tempFolder}: {exception.Message}");
                }
            }
        }

        /// <summary>
        /// Number of pages of a PDF, from Ghostscript (fast: nothing is rendered). 0 if it can't be read.
        /// </summary>
        private static int CountPdfPages(string pdfPath)
        {
            try
            {
                // PostScript string: forward slashes, parentheses and backslashes escaped.
                string escaped = pdfPath.Replace("\\", "/").Replace("(", "\\(").Replace(")", "\\)");
                var startInfo = new System.Diagnostics.ProcessStartInfo(GhostscriptPath)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                };

                foreach (string argument in new[] { "-q", "-dNODISPLAY", "-dSAFER", "--permit-file-read=" + pdfPath.Replace("\\", "/"), "-c", $"({escaped}) (r) file runpdfbegin pdfpagecount = quit" })
                {
                    startInfo.ArgumentList.Add(argument);
                }

                using (System.Diagnostics.Process process = System.Diagnostics.Process.Start(startInfo))
                {
                    ChildProcessJob.Add(process);
                    System.Threading.Tasks.Task<string> error = process.StandardError.ReadToEndAsync();
                    string output = process.StandardOutput.ReadToEnd();
                    if (!process.WaitForExit(60000))
                    {
                        process.Kill();
                        return 0;
                    }

                    string last = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
                    if (int.TryParse(last?.Trim(), out int count) && count > 0)
                    {
                        Debug.Log($"Pdf {pdfPath}: {count} pages.");
                        return count;
                    }

                    Debug.Log($"Can't count the pages of {pdfPath}: {output} {error.Result}");
                    return 0;
                }
            }
            catch (Exception exception)
            {
                Debug.Log($"Can't count the pages of {pdfPath}: {exception.Message}");
                return 0;
            }
        }

        private bool ghostscriptFailed;

        private bool RenderPdfPages(string pdfPath, string outputFolder, float dpi)
        {
            var arguments = new List<string>
            {
                "-dNOPAUSE", "-dBATCH", "-dSAFER",
                "-sDEVICE=png16m",
                "-r" + Math.Round(dpi).ToString(System.Globalization.CultureInfo.InvariantCulture),
                "-dTextAlphaBits=4", "-dGraphicsAlphaBits=4",
                "-dLastPage=" + (this.OnlyFirstPage ? 1 : int.MaxValue).ToString(System.Globalization.CultureInfo.InvariantCulture),
                "-sOutputFile=" + Path.Combine(outputFolder, "page%05d.png"),
                pdfPath,
            };

            var startInfo = new System.Diagnostics.ProcessStartInfo(GhostscriptPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                WorkingDirectory = outputFolder,
            };

            foreach (string argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            Debug.Log($"Execute command: {GhostscriptPath} {string.Join(" ", arguments.Select(argument => "\"" + argument + "\""))}");

            var errors = new StringBuilder();
            var pageLine = new Regex(@"^Page (\d+)$");
            using (System.Diagnostics.Process process = System.Diagnostics.Process.Start(startInfo))
            {
                this.ghostscriptProcess = process;
                ChildProcessJob.Add(process);

                process.OutputDataReceived += (sender, args) =>
                {
                    if (args.Data == null)
                    {
                        return;
                    }

                    // Ghostscript prints "Page N" when it starts a page.
                    Match match = pageLine.Match(args.Data);
                    if (match.Success && !this.CancelIsRequested)
                    {
                        int page = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                        this.Progress = this.progressOffset * (page - 1) / this.pageCount;
                    }
                };
                process.ErrorDataReceived += (sender, args) => { if (args.Data != null) { errors.AppendLine(args.Data); } };
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                while (!process.WaitForExit(200))
                {
                    if (this.CancelIsRequested)
                    {
                        try
                        {
                            process.Kill();
                        }
                        catch (InvalidOperationException)
                        {
                        }
                    }
                }

                process.WaitForExit();
                this.ghostscriptProcess = null;

                if (this.CancelIsRequested)
                {
                    return false;
                }

                this.ghostscriptFailed = process.ExitCode != 0;
                if (process.ExitCode != 0)
                {
                    Debug.Log($"Ghostscript failed ({process.ExitCode}): {errors}");
                    if (!Directory.EnumerateFiles(outputFolder, "page*.png").Any())
                    {
                        throw new Exception(Properties.Resources.ErrorCantReadPdf);
                    }
                }
                else if (errors.Length > 0)
                {
                    Debug.Log($"Ghostscript: {errors}");
                }
            }

            return true;
        }

        private void ConvertImage(MagickImage image, bool ignoreScale = false)
        {
            image.Progress += this.Image_Progress;

            // Turn the pixels as the camera's orientation tag says: bmp and pdf can't hold the tag.
            image.AutoOrient();

            if (!ignoreScale && this.ConversionPreset.IsRelevantSetting(ConversionPreset.ConversionSettingKeys.ImageScale))
            {
                float scaleFactor = this.ConversionPreset.GetSettingsValue<float>(ConversionPreset.ConversionSettingKeys.ImageScale);
                if (Math.Abs(scaleFactor - 1f) >= 0.005f)
                {
                    Debug.Log($"Apply scale factor: {scaleFactor * 100}%.");

                    image.Scale(new Percentage(scaleFactor * 100f));
                }
            }

            if (this.ConversionPreset.IsRelevantSetting(ConversionPreset.ConversionSettingKeys.ImageRotation))
            {
                float rotateAngleInDegrees = this.ConversionPreset.GetSettingsValue<float>(ConversionPreset.ConversionSettingKeys.ImageRotation);
                if (Math.Abs(rotateAngleInDegrees - 0f) >= 0.05f)
                {
                    Debug.Log($"Apply rotation: {rotateAngleInDegrees}°.");

                    // ImageMagick rotates clockwise for positive angles, the app expects
                    // counter-clockwise (video path uses ffmpeg transpose=2 for 90°).
                    image.Rotate(-rotateAngleInDegrees);
                }
            }

            if (this.ConversionPreset.IsRelevantSetting(ConversionPreset.ConversionSettingKeys.ImageClampSizePowerOf2))
            {
                bool clampSizeToPowerOf2 = this.ConversionPreset.GetSettingsValue<bool>(ConversionPreset.ConversionSettingKeys.ImageClampSizePowerOf2);
                if (clampSizeToPowerOf2)
                {
                    uint referenceSize = System.Math.Min(image.Width, image.Height);
                    uint size = 2;
                    while (size * 2 <= referenceSize)
                    {
                        size *= 2;
                    }

                    Debug.Log($"Clamp size to the nearest power of 2 size (from {image.Width}x{image.Height} to {size}x{size}).");

                    image.Scale(size, size);
                }
            }

            if (this.ConversionPreset.IsRelevantSetting(ConversionPreset.ConversionSettingKeys.ImageMaximumSize))
            {
                uint maximumSize = this.ConversionPreset.GetSettingsValue<uint>(ConversionPreset.ConversionSettingKeys.ImageMaximumSize);
                if (maximumSize > 0)
                {
                    uint width = System.Math.Min(image.Width, maximumSize);
                    uint height = System.Math.Min(image.Height, maximumSize);

                    Debug.Log($"Clamp size to maximum size of {width}x{width} (from {image.Width}x{image.Height} to {width}x{height}).");

                    image.Scale(width, height);
                }
            }

            Debug.Log($"Convert image (output: {this.OutputFilePath}).");
            switch (this.ConversionPreset.OutputType)
            {
                case OutputType.Avif:
                    image.Quality = this.ConversionPreset.GetSettingsValue<uint>(ConversionPreset.ConversionSettingKeys.ImageQuality);
                    break;

                case OutputType.Bmp:
                    break;

                case OutputType.Png:
                    // http://stackoverflow.com/questions/27267073/imagemagick-lossless-max-compression-for-png
                    image.Quality = 95;
                    break;

                case OutputType.Tiff:
                    break;

                case OutputType.Jpg:
                    if (image.HasAlpha)
                    {
                        // JPEG has no alpha channel: flatten on white instead of letting transparent areas turn black (upstream #627, #782).
                        image.BackgroundColor = MagickColors.White;
                        image.Alpha(AlphaAction.Remove);
                    }

                    image.Quality = this.ConversionPreset.GetSettingsValue<uint>(ConversionPreset.ConversionSettingKeys.ImageQuality);
                    image.Settings.Interlace = this.ConversionPreset.GetSettingsValue<bool>(ConversionPreset.ConversionSettingKeys.ImageProgressive) ? Interlace.Plane : Interlace.NoInterlace;
                    break;

                case OutputType.Pdf:
                    Debug.Log($"Density: {BaseDpiForPdfConversion}dpi.");
                    image.Density = new Density(BaseDpiForPdfConversion);
                    break;

                case OutputType.Webp:
                    image.Quality = this.ConversionPreset.GetSettingsValue<uint>(ConversionPreset.ConversionSettingKeys.ImageQuality);
                    break;

                default:
                    this.ConversionFailed(string.Format(Properties.Resources.ErrorUnsupportedOutputFormat, this.ConversionPreset.OutputType));
                    image.Progress -= this.Image_Progress;
                    return;
            }

            if (this.OutputFilePath.Contains('%'))
            {
                // ImageMagick reads %d, %o and %x in a file name as a page number.
                using (FileStream stream = new FileStream(this.OutputFilePath, FileMode.Create, FileAccess.Write))
                {
                    image.Write(stream, Enum.Parse<MagickFormat>(this.ConversionPreset.OutputType.ToString(), true));
                }
            }
            else
            {
                image.Write(this.OutputFilePath);
            }

            image.Progress -= this.Image_Progress;
        }

        private void Image_Progress(object sender, ProgressEventArgs eventArgs)
        {
            if (this.CancelIsRequested)
            {
                eventArgs.Cancel = true;
                return;
            }

            float alreadyCompletedPages = this.CurrentOutputFilePathIndex / (float)this.pageCount;
            float imageProgress = alreadyCompletedPages + ((float)eventArgs.Progress.ToDouble() / (100f * this.pageCount));
            this.Progress = this.progressOffset + ((1f - this.progressOffset) * imageProgress);
        }
    }
}
