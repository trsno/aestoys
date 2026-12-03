// <copyright file="PathPartConverter.cs" company="AAllard">License: http://www.gnu.org/licenses/gpl.html GPL version 3.</copyright>

namespace FileConverter.ValueConverters.Generic
{
    using System;
    using System.Globalization;
    using System.IO;
    using System.Windows.Data;

    /// <summary>
    /// Returns a part of a file path: the file name (default) or, with ConverterParameter=Directory, its folder.
    /// As a multi-value converter it uses the first non-empty path (e.g. output path, falling back to the input path).
    /// </summary>
    public class PathPartConverter : IValueConverter, IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            foreach (object value in values)
            {
                if (value is string path && !string.IsNullOrEmpty(path))
                {
                    return this.Convert(path, targetType, parameter, culture);
                }
            }

            return string.Empty;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not string path || string.IsNullOrEmpty(path))
            {
                return string.Empty;
            }

            try
            {
                return parameter as string == "Directory" ? Path.GetDirectoryName(path) : Path.GetFileName(path);
            }
            catch (ArgumentException)
            {
                return path;
            }
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
