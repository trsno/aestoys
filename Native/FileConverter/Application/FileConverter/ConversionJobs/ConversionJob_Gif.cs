// <copyright file="ConversionJob_Gif.cs" company="AAllard">License: http://www.gnu.org/licenses/gpl.html GPL version 3.</copyright>

namespace FileConverter.ConversionJobs
{
    using System;
    using System.IO;
    using System.Threading.Tasks;

    public class ConversionJob_Gif : ConversionJob
    {
        private string intermediateFilePath = string.Empty;
        private ConversionJob pngConversionJob = null;
        private ConversionJob gifConversionJob = null;

        public ConversionJob_Gif(ConversionPreset conversionPreset, string inputFilePath) : base(conversionPreset, inputFilePath)
        {
        }

        public override void Cancel()
        {
            base.Cancel();

            this.pngConversionJob?.Cancel(); // Only used for images other than png.
            this.gifConversionJob?.Cancel();
        }

        protected override void Initialize()
        {
            base.Initialize();

            if (this.ConversionPreset == null)
            {
                throw new Exception("The conversion preset must be valid.");
            }

            string extension = System.IO.Path.GetExtension(this.InputFilePath);
            extension = extension.ToLowerInvariant().Substring(1, extension.Length - 1);

            string inputFilePath = string.Empty;

            // If the output is an image start to convert it into png before send it to ffmpeg.
            if (Helpers.GetExtensionCategory(extension) == Helpers.InputCategoryNames.Image && extension != "png")
            {
                // Generate intermediate file path.
                string fileName = Path.GetFileName(this.OutputFilePath);
                string tempPath = Path.GetTempPath();
                this.intermediateFilePath = this.ReserveTemporaryPath(tempPath + fileName + ".png");

                // Convert input in png file to send it to ffmpeg for the gif conversion.
                ConversionPreset intermediatePreset = new ConversionPreset("To compatible image", OutputType.Png, this.ConversionPreset.InputTypes.ToArray());
                this.pngConversionJob = ConversionJobFactory.Create(intermediatePreset, this.InputFilePath);
                KeepFirstPage(this.pngConversionJob);
                this.pngConversionJob.PrepareConversion(this.intermediateFilePath);
                if (this.FailsWithStep(this.pngConversionJob))
                {
                    return;
                }

                inputFilePath = this.intermediateFilePath;
            }
            else
            {
                inputFilePath = this.InputFilePath;
            }

            // Convert png file into ico.
            this.gifConversionJob = new ConversionJob_FFMPEG(this.ConversionPreset, inputFilePath);
            this.gifConversionJob.PrepareConversion(this.OutputFilePath);
            this.FailsWithStep(this.gifConversionJob);
        }

        protected override void Convert()
        {
            if (this.ConversionPreset == null)
            {
                throw new Exception("The conversion preset must be valid.");
            }

            Task updateProgress = this.UpdateProgress();

            if (this.pngConversionJob != null)
            {
                this.UserState = Properties.Resources.ConversionStateReadIntputImage;

                Diagnostics.Debug.Log(string.Empty);
                Diagnostics.Debug.Log("Convert image to PNG (intermediate format).");
                this.pngConversionJob.StartConversion();

                if (this.pngConversionJob.State != ConversionState.Done)
                {
                    this.ConversionFailed(this.pngConversionJob.ErrorMessage);
                    return;
                }

                this.KeepInput |= this.pngConversionJob.KeepInput;
            }

            Diagnostics.Debug.Log(string.Empty);
            Diagnostics.Debug.Log("Convert png intermediate image to gif.");
            this.gifConversionJob.StartConversion();

            if (this.gifConversionJob.State != ConversionState.Done)
            {
                this.ConversionFailed(this.gifConversionJob.ErrorMessage);
                return;
            }

            this.KeepInput |= this.gifConversionJob.KeepInput;

            updateProgress.Wait();
        }

        internal static void KeepFirstPage(ConversionJob step)
        {
            if (step is ConversionJob_ImageMagick image)
            {
                image.OnlyFirstPage = true;
            }
        }

        private async Task UpdateProgress()
        {
            while (this.State == ConversionState.InProgress &&
                   this.gifConversionJob.State != ConversionState.Done &&
                   this.gifConversionJob.State != ConversionState.Failed)
            {
                if (this.pngConversionJob != null && this.pngConversionJob.State == ConversionState.InProgress)
                {
                    this.Progress = this.pngConversionJob.Progress;
                }

                if (this.gifConversionJob != null && this.gifConversionJob.State == ConversionState.InProgress)
                {
                    this.Progress = this.gifConversionJob.Progress;
                    this.UserState = this.gifConversionJob.UserState;
                }

                await Task.Delay(40);
            }
        }
    }
}
