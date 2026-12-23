// <copyright file="ConversionJob_Office.cs" company="AAllard">License: http://www.gnu.org/licenses/gpl.html GPL version 3.</copyright>

namespace FileConverter.ConversionJobs
{
    public abstract class ConversionJob_Office : ConversionJob
    {
        protected ConversionJob_Office() : base()
        {
        }

        protected ConversionJob_Office(ConversionPreset conversionPreset, string inputFilePath) : base(conversionPreset, inputFilePath)
        {
        }

        public enum ApplicationName
        {
            None,

            Word,
            Excel,
            PowerPoint
        }

        protected abstract ApplicationName Application
        {
            get;
        }

        protected override bool IsCancelable() => false;

        protected override void Initialize()
        {
            base.Initialize();

            if (!Helpers.IsMicrosoftOfficeApplicationAvailable(this.Application))
            {
                switch (this.Application)
                {
                    case ApplicationName.Word:
                        this.ConversionFailed(Properties.Resources.ErrorMicrosoftWordIsNotAvailable);
                        return;

                    case ApplicationName.PowerPoint:
                        this.ConversionFailed(Properties.Resources.ErrorMicrosoftPowerPointIsNotAvailable);
                        return;

                    case ApplicationName.Excel:
                        this.ConversionFailed(Properties.Resources.ErrorMicrosoftExcelIsNotAvailable);
                        return;

                    default:
                        this.ConversionFailed(Properties.Resources.ErrorMicrosoftOfficeIsNotAvailable);
                        return;
                }
            }
        }

        protected override void OnConversionFailed()
        {
            base.OnConversionFailed();

            this.ReleaseOfficeApplicationInstanceIfNeeded();
        }

        private static ConversionJob_Office keptOpen;

        /// <summary>
        /// Every job of a batch counts its pages before the first one runs. Only one keeps its document open until then:
        /// otherwise there would be a hidden Word or Excel for each file.
        /// </summary>
        protected void ReleaseAfterCounting()
        {
            if (keptOpen == null || (keptOpen.State != ConversionState.Unknown && keptOpen.State != ConversionState.Ready))
            {
                keptOpen = this;
                return;
            }

            this.ReleaseOfficeApplicationInstanceIfNeeded();
        }

        public override void Abandon()
        {
            try
            {
                base.Abandon();
            }
            finally
            {
                // The document was opened to count its pages; nothing else would close this hidden Office.
                this.ReleaseOfficeApplicationInstanceIfNeeded();
            }
        }

        protected abstract void InitializeOfficeApplicationInstanceIfNecessary();

        protected abstract void ReleaseOfficeApplicationInstanceIfNeeded();
    }
}