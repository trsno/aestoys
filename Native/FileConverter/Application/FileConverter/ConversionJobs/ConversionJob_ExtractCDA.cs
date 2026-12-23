// <copyright file="ConversionJob_ExtractCDA.cs" company="AAllard">License: http://www.gnu.org/licenses/gpl.html GPL version 3.</copyright>

namespace FileConverter.ConversionJobs
{
    using System;
    using System.IO;
    using System.Threading;

    using Diagnostics;
    using Ripper;
    using WaveLib;
    using Yeti.MMedia;

    public class ConversionJob_ExtractCDA : ConversionJob
    {
        private Ripper.CDDrive diskDrive;
        private int cdaTrackNumber = -1;
        private WaveWriter waveWriter;
        private string intermediateFilePath;
        private ConversionJob compressionConversionJob;
        private System.Threading.Thread compressionThread;

        public ConversionJob_ExtractCDA() : base()
        {
        }

        public ConversionJob_ExtractCDA(ConversionPreset conversionPreset, string inputFilePath) : base(conversionPreset, inputFilePath)
        {
        }

        protected override InputPostConversionAction InputPostConversionAction
        {
            get
            {
                return InputPostConversionAction.None;
            }
        }

        public override void Cancel()
        {
            base.Cancel();

            this.compressionConversionJob?.Cancel();
        }

        protected override void Initialize()
        {
            base.Initialize();

            if (this.ConversionPreset == null)
            {
                throw new Exception("The conversion preset must be valid.");
            }

            // Retrieve and check drive letter.
            string pathDriveLetter = PathHelpers.GetPathDriveLetter(this.InputFilePath);
            if (pathDriveLetter.Length == 0)
            {
                this.ConversionFailed(Properties.Resources.ErrorFailToRetrieveInputPathDriveLetter);
                return;
            }

            char driveLetter = pathDriveLetter[0];

            this.diskDrive = new Ripper.CDDrive();
            this.diskDrive.CDRemoved += new EventHandler(this.CdDriveCdRemoved);

            bool driveLetterFound = false;
            char[] driveLetters = Ripper.CDDrive.GetCDDriveLetters();
            for (int index = 0; index < driveLetters.Length; index++)
            {
                driveLetterFound |= driveLetters[index] == driveLetter;
            }

            if (!driveLetterFound)
            {
                Debug.Log($"Invalid drive letter {driveLetter}.");
                this.ConversionFailed(Properties.Resources.ErrorFailToRetrieveInputPathDriveLetter);
                return;
            }

            // Retrieve and track number.
            try
            {
                this.cdaTrackNumber = PathHelpers.GetCDATrackNumber(this.InputFilePath);
            }
            catch (Exception)
            {
                Debug.Log($"Input path: '{this.InputFilePath}'.");
                this.ConversionFailed(Properties.Resources.ErrorFailToRetrieveTrackNumber);
                return;
            }

            if (this.diskDrive.IsOpened)
            {
                this.ConversionFailed(Properties.Resources.ErrorFailToUseCDDriveOpen);
                return;
            }

            if (!this.diskDrive.Open(driveLetter))
            {
                this.ConversionFailed(string.Format(Properties.Resources.ErrorFailToReadCDDrive, driveLetter));
                return;
            }

            // Generate intermediate file path.
            string fileName = Path.GetFileName(this.OutputFilePath);
            string tempPath = Path.GetTempPath();
            this.intermediateFilePath = this.ReserveTemporaryPath(tempPath + fileName + ".wav");

            // Sub conversion job (for compression).
            this.compressionConversionJob = ConversionJobFactory.Create(this.ConversionPreset, this.intermediateFilePath);
            this.compressionConversionJob.PrepareConversion(this.OutputFilePath);
            if (this.FailsWithStep(this.compressionConversionJob))
            {
                return;
            }

            this.compressionThread = Helpers.InstantiateThread("CDACompressionThread", this.CompressAsync);
        }

        public override void Abandon()
        {
            try
            {
                base.Abandon();
            }
            finally
            {
                this.CloseDrive();
            }
        }

        private void CloseDrive()
        {
            if (this.diskDrive != null && this.diskDrive.IsOpened)
            {
                this.diskDrive.Close();
            }
        }

        protected override void Convert()
        {
            try
            {
                if (!this.ExtractTrack())
                {
                    return;
                }
            }
            finally
            {
                this.CloseDrive();
            }

            this.Compress();
        }

        private bool ExtractTrack()
        {
            if (this.ConversionPreset == null)
            {
                throw new Exception("The conversion preset must be valid.");
            }

            Debug.Log("Starting CDA extraction.");

            this.UserState = Properties.Resources.ConversionStateExtraction;

            if (!this.diskDrive.IsCDReady())
            {
                this.ConversionFailed(Properties.Resources.ErrorCDDriveNotReady);
                return false;
            }

            if (!this.diskDrive.Refresh())
            {
                Debug.Log("Can't refresh CD drive data.");
                this.ConversionFailed(Properties.Resources.ErrorCDDriveNotReady);
                return false;
            }

            if (!this.diskDrive.LockCD())
            {
                Debug.Log("Can\'t lock cd.");
                this.ConversionFailed(Properties.Resources.ErrorCDDriveNotReady);
                return false;
            }

            try
            {
                WaveFormat waveFormat = new WaveFormat(44100, 16, 2);

                using (Stream waveStream = new FileStream(this.intermediateFilePath, FileMode.Create, FileAccess.Write))
                using (this.waveWriter = new WaveWriter(waveStream, waveFormat, this.diskDrive.TrackSize(this.cdaTrackNumber)))
                {
                    this.diskDrive.ReadTrack(this.cdaTrackNumber, this.WriteWaveData, this.CdReadProgress);
                }
            }
            finally
            {
                this.waveWriter = null;
                this.diskDrive.UnLockCD();
            }

            this.CloseDrive();

            this.StateFlags = ConversionFlags.None;

            if (this.CancelIsRequested || this.State == ConversionState.Failed)
            {
                // Cancelled, or the CD was ejected: don't encode half a track.
                return false;
            }

            if (!File.Exists(this.intermediateFilePath))
            {
                this.ConversionFailed(Properties.Resources.ErrorCDAExtractionFailed);
                return false;
            }

            return true;
        }

        private void Compress()
        {
            Debug.Log($"CDA extracted to {this.intermediateFilePath}.");
            Debug.Log(string.Empty);
            Debug.Log("Start compression.");

            this.UserState = Properties.Resources.ConversionStateConversion;

            this.compressionThread.Start();

            while (this.compressionConversionJob.State != ConversionState.Done &&
                this.compressionConversionJob.State != ConversionState.Failed)
            {
                this.Progress = this.compressionConversionJob.Progress;
                Thread.Sleep(40);
            }

            this.compressionThread.Join(5000); // ffmpeg lets go of the temporary file.

            if (this.compressionConversionJob.State == ConversionState.Failed)
            {
                this.ConversionFailed(this.compressionConversionJob.ErrorMessage);
            }
        }

        private void WriteWaveData(object sender, DataReadEventArgs eventArgs)
        {
            this.waveWriter?.Write(eventArgs.Data, 0, (int)eventArgs.DataSize);
        }

        private void CdReadProgress(object sender, ReadProgressEventArgs eventArgs)
        {
            if (this.CancelIsRequested)
            {
                eventArgs.CancelRead = true;
                return;
            }

            this.Progress = (float)eventArgs.BytesRead / (float)eventArgs.Bytes2Read;

            eventArgs.CancelRead |= this.State != ConversionState.InProgress;
        }

        private void CdDriveCdRemoved(object sender, System.EventArgs eventArgs)
        {
            this.ConversionFailed("The CD has been ejected.");
        }

        private void CompressAsync()
        {
            try
            {
                this.compressionConversionJob.StartConversion();
            }
            catch (Exception exception)
            {
                Debug.Log(exception.ToString());
                this.compressionConversionJob.Abandon();
            }
        }
    }
}
