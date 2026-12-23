// <copyright file="ISettingsService.cs" company="AAllard">License: http://www.gnu.org/licenses/gpl.html GPL version 3.</copyright>

namespace FileConverter.Services
{
    public interface ISettingsService
    {
        Settings Settings
        {
            get;
        }

        bool PostInstallationInitialization();

        /// <summary>False if they couldn't be written (the user has been told).</summary>
        bool SaveSettings();

        void RevertSettings();

        void ResetSettings();
    }
}
