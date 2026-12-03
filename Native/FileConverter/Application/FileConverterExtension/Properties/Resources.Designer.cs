// <copyright file="Resources.Designer.cs" company="AAllard">License: http://www.gnu.org/licenses/gpl.html GPL version 3.</copyright>

namespace FileConverterExtension.Properties
{
    using System.Drawing;

    /// <summary>
    /// Icons embedded as raw .ico manifest resources (no binary-serialized resx, so the
    /// extension has no dependency on System.Resources.Extensions inside Explorer).
    /// </summary>
    internal static class Resources
    {
        internal static Icon ApplicationIcon => Load("ApplicationIcon.ico");

        internal static Icon FolderIcon => Load("FolderIcon.ico");

        internal static Icon PresetIcon => Load("PresetIcon.ico");

        internal static Icon SettingsIcon => Load("SettingsIcon.ico");

        private static Icon Load(string name)
        {
            using (var stream = typeof(Resources).Assembly.GetManifestResourceStream("FileConverterExtension.Resources." + name))
            {
                return new Icon(stream);
            }
        }
    }
}
