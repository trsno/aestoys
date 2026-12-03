// <copyright file="PresetDefinition.cs" company="AAllard">License: http://www.gnu.org/licenses/gpl.html GPL version 3.</copyright>

namespace FileConverterExtension
{
    using System.Xml.Serialization;

    [XmlRoot("ConversionPreset")]
    [XmlType("ConversionPreset")]
    public class PresetReference
    {
        private string fullName;

        private PresetReference()
        {
        }

        [XmlAttribute("Name")]
        public string FullName
        {
            get => this.fullName;
            set
            {
                this.fullName = value;

                if (!string.IsNullOrEmpty(this.fullName))
                {
                    string[] folders = this.fullName.Split('/');
                    if (folders.Length > 0)
                    {
                        this.Name = folders[folders.Length - 1];
                        System.Array.Resize(ref folders, folders.Length - 1);
                        this.Folders = folders;
                    }
                }
            }
        }

        [XmlAttribute("OutputType")]
        public string OutputType
        {
            get;
            set;
        }

        [XmlElement]
        public string[] InputTypes
        {
            get;
            set;
        }

        [XmlElement("Settings")]
        public PresetSetting[] Settings
        {
            get;
            set;
        }

        /// <summary>
        /// The preset merges the whole selection into one file (Combine to Pdf): only offered for several files.
        /// </summary>
        [XmlIgnore]
        public bool CombinesFiles => this.Settings != null && System.Array.Exists(
            this.Settings,
            setting => setting.Key == "PdfCombineFiles" && string.Equals(setting.Value, "True", System.StringComparison.OrdinalIgnoreCase));

        [XmlIgnore]
        public string Name
        {
            get;
            private set;
        }

        [XmlIgnore]
        public string[] Folders
        {
            get;
            private set;
        }
    }

    public class PresetSetting
    {
        [XmlAttribute]
        public string Key
        {
            get;
            set;
        }

        [XmlAttribute]
        public string Value
        {
            get;
            set;
        }
    }
}
