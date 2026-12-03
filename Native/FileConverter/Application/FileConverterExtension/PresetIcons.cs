// <copyright file="PresetIcons.cs" company="AAllard">License: http://www.gnu.org/licenses/gpl.html GPL version 3.</copyright>

namespace FileConverterExtension
{
    using System;
    using System.Collections.Generic;
    using System.Drawing;
    using System.Drawing.Drawing2D;
    using System.Globalization;

    /// <summary>
    /// Menu icons for presets, by kind of output (image, animation, video, audio, PDF, combine): filled Fluent System Icons
    /// (MIT, Microsoft) drawn as vector paths at the system small icon size, in the same solid style as the folder icons.
    /// Disabled presets get a dimmed icon.
    /// </summary>
    internal static class PresetIcons
    {
        // Fluent System Icons, Filled, 24 units (from the font bundled with WPF-UI).
        private const string ImagePath = "M11.57 13.63L11.47 13.73L4.56 20.5C5.07 20.85 5.63 21.01 6.24 20.98L17.76 20.98C18.37 20.98 18.93 20.82 19.44 20.5L12.43 13.63C12.3 13.54 12.16 13.49 12 13.49C11.84 13.49 11.7 13.54 11.57 13.63ZM21.02 6.24C21.02 5.34 20.7 4.58 20.06 3.94C19.42 3.3 18.66 2.98 17.76 2.98L6.24 2.98C5.34 2.98 4.58 3.3 3.96 3.94C3.34 4.58 3.02 5.34 3.02 6.24L3.02 17.76C2.99 18.37 3.15 18.93 3.5 19.44L10.56 12.53C10.98 12.18 11.46 12 12 12C12.54 12 13.02 12.18 13.44 12.53L20.5 19.44C20.85 18.93 21.01 18.37 20.98 17.76L20.98 6.24ZM15.26 10.75C14.91 10.75 14.58 10.66 14.26 10.49C13.94 10.31 13.69 10.06 13.51 9.74C13.34 9.42 13.25 9.09 13.25 8.74C13.25 8.38 13.34 8.06 13.51 7.75C13.69 7.45 13.94 7.21 14.26 7.03C14.58 6.86 14.91 6.77 15.26 6.77C15.81 6.77 16.27 6.96 16.66 7.34C17.04 7.73 17.23 8.2 17.23 8.76C17.23 9.32 17.04 9.79 16.66 10.18C16.27 10.56 15.81 10.75 15.26 10.75Z";
        private const string GifPath = "M18.77 3.5C19.66 3.5 20.42 3.82 21.05 4.46C21.67 5.1 21.98 5.87 21.98 6.77L21.98 17.23C21.98 18.13 21.67 18.9 21.05 19.54C20.42 20.18 19.66 20.5 18.77 20.5L5.23 20.5C4.34 20.5 3.58 20.18 2.95 19.54C2.33 18.9 2.02 18.13 2.02 17.23L2.02 6.77C2.02 5.87 2.33 5.1 2.95 4.46C3.58 3.82 4.34 3.5 5.23 3.5ZM8.02 8.88C7.22 8.88 6.56 9.18 6.05 9.79C5.54 10.4 5.28 11.14 5.28 12C5.28 12.86 5.54 13.6 6.05 14.21C6.56 14.82 7.22 15.12 8.02 15.12C8.46 15.12 8.88 15.02 9.26 14.81C9.65 14.6 9.94 14.3 10.13 13.92L10.22 13.58L10.22 11.9C10.19 11.62 10.03 11.44 9.74 11.38L8.54 11.38C8.22 11.41 8.05 11.58 8.02 11.9L8.02 12.1C8.02 12.22 8.06 12.34 8.16 12.43C8.26 12.53 8.38 12.59 8.54 12.62L9.02 12.62L8.98 13.39C8.78 13.71 8.46 13.87 8.02 13.87C7.57 13.87 7.21 13.7 6.94 13.34C6.66 12.99 6.53 12.54 6.53 12C6.53 11.46 6.66 11.01 6.94 10.66C7.21 10.3 7.55 10.13 7.97 10.13C8.38 10.13 8.72 10.19 8.98 10.32C9.14 10.38 9.3 10.38 9.46 10.32C9.62 10.26 9.73 10.15 9.79 10.01C9.86 9.86 9.86 9.71 9.82 9.55C9.77 9.39 9.66 9.26 9.5 9.17C9.09 8.98 8.59 8.88 8.02 8.88ZM12.62 8.98C12.46 8.98 12.33 9.03 12.22 9.14C12.1 9.26 12.03 9.38 12 9.5L12 14.5C12.03 14.62 12.1 14.74 12.22 14.86C12.33 14.97 12.46 15.02 12.62 15.02C12.78 15.02 12.92 14.97 13.03 14.86C13.14 14.74 13.22 14.62 13.25 14.5L13.25 9.5C13.22 9.38 13.14 9.26 13.03 9.14C12.92 9.03 12.78 8.98 12.62 8.98ZM17.62 8.98L15.65 8.98C15.49 8.98 15.34 9.03 15.22 9.14C15.09 9.26 15.02 9.38 15.02 9.5L15.02 14.45C15.02 14.58 15.07 14.69 15.17 14.78C15.26 14.88 15.38 14.94 15.5 14.98L15.7 14.98C15.86 14.98 15.98 14.93 16.08 14.83C16.18 14.74 16.22 14.61 16.22 14.45L16.22 13.25L17.47 13.25C17.6 13.22 17.71 13.15 17.81 13.06C17.9 12.96 17.97 12.85 18 12.72L18 12.53C17.94 12.24 17.76 12.06 17.47 12L16.22 12L16.22 10.22L17.71 10.22C17.87 10.22 18 10.16 18.1 10.03C18.19 9.9 18.24 9.77 18.24 9.62C18.24 9.48 18.19 9.34 18.1 9.22C18 9.09 17.87 9.02 17.71 9.02L15.65 8.98Z";
        private const string VideoPath = "M2.02 8.26C2.02 7.36 2.33 6.59 2.95 5.95C3.58 5.31 4.34 4.99 5.23 4.99L11.76 4.99C12.66 4.99 13.42 5.31 14.06 5.95C14.7 6.59 15.02 7.36 15.02 8.26L15.02 15.74C15.02 16.64 14.7 17.41 14.06 18.05C13.42 18.69 12.66 19.01 11.76 19.01L5.23 19.01C4.34 19.01 3.58 18.69 2.95 18.05C2.33 17.41 2.02 16.64 2.02 15.74ZM19.25 17.66L15.98 15.46L15.98 8.54L19.25 6.34C19.63 6.05 20.04 5.94 20.47 6C20.9 6.06 21.26 6.26 21.55 6.58C21.84 6.9 21.98 7.3 21.98 7.78L21.98 16.22C21.98 16.7 21.84 17.1 21.55 17.42C21.26 17.74 20.9 17.94 20.47 18C20.04 18.06 19.63 17.95 19.25 17.66Z";
        private const string AudioPath = "M20.02 2.74C20.02 2.48 19.91 2.28 19.7 2.14C19.5 1.99 19.28 1.95 19.06 2.02L9.02 5.04C8.86 5.07 8.74 5.16 8.64 5.3C8.54 5.45 8.5 5.6 8.5 5.76L8.5 15.65C7.82 15.17 7.08 14.95 6.26 15C5.45 15.05 4.74 15.34 4.15 15.89C3.56 16.43 3.19 17.1 3.05 17.9C2.9 18.7 3.03 19.46 3.43 20.18C3.83 20.9 4.41 21.42 5.16 21.72C5.91 22.02 6.68 22.07 7.46 21.86C8.25 21.66 8.87 21.22 9.34 20.54C9.8 19.87 10.02 19.14 9.98 18.34L9.98 10.32L18.48 7.78L18.48 13.63C17.84 13.15 17.11 12.94 16.3 13.01C15.48 13.07 14.77 13.38 14.16 13.92C13.55 14.46 13.18 15.14 13.06 15.94C12.93 16.74 13.06 17.49 13.44 18.19C13.82 18.9 14.39 19.41 15.14 19.73C15.9 20.05 16.66 20.1 17.45 19.87C18.23 19.65 18.86 19.21 19.34 18.55C19.82 17.9 20.05 17.15 20.02 16.32Z";
        private const string PdfPath = "M3.74 14.98C4.45 14.98 5.04 15.22 5.52 15.72C6 16.22 6.24 16.81 6.24 17.5C6.24 18.18 6 18.78 5.52 19.27C5.04 19.77 4.45 20.02 3.74 20.02L2.5 20.02L2.5 21.26C2.5 21.46 2.42 21.62 2.28 21.77C2.14 21.91 1.96 21.98 1.75 21.98C1.54 21.98 1.37 21.91 1.22 21.77C1.08 21.62 1.01 21.46 1.01 21.26L1.01 15.74C1.01 15.55 1.08 15.38 1.22 15.22C1.37 15.06 1.54 14.98 1.73 14.98ZM2.5 18.48L3.74 18.48C4.03 18.48 4.27 18.38 4.46 18.19C4.66 18 4.75 17.77 4.75 17.5C4.75 17.22 4.66 16.99 4.46 16.8C4.27 16.61 4.03 16.51 3.74 16.51L2.5 16.51ZM9.26 14.98C10 14.98 10.64 15.25 11.18 15.79C11.73 16.34 12 16.99 12 17.76L12 19.25C12 20.02 11.73 20.66 11.18 21.19C10.64 21.72 10 21.98 9.26 21.98L7.73 21.98C7.54 21.98 7.37 21.91 7.22 21.77C7.08 21.62 7.01 21.46 7.01 21.26L7.01 15.74C7.01 15.55 7.08 15.38 7.22 15.22C7.37 15.06 7.54 14.98 7.73 14.98ZM8.5 20.5L9.26 20.5C9.58 20.5 9.87 20.38 10.13 20.14C10.38 19.9 10.51 19.6 10.51 19.25L10.51 17.76C10.51 17.41 10.38 17.11 10.13 16.87C9.87 16.63 9.58 16.51 9.26 16.51L8.5 16.51ZM16.75 14.98C16.94 14.98 17.12 15.06 17.28 15.22C17.44 15.38 17.52 15.56 17.52 15.77C17.52 15.98 17.44 16.15 17.28 16.3C17.12 16.44 16.94 16.51 16.75 16.51L14.5 16.51L14.5 18L16.27 18C16.46 18 16.63 18.07 16.78 18.22C16.92 18.36 16.99 18.54 16.99 18.74C16.99 18.95 16.92 19.13 16.78 19.27C16.63 19.42 16.46 19.49 16.27 19.49L14.5 19.49L14.5 21.26C14.5 21.46 14.42 21.62 14.28 21.77C14.14 21.91 13.96 21.98 13.75 21.98C13.54 21.98 13.37 21.91 13.22 21.77C13.08 21.62 13.01 21.46 13.01 21.26L13.01 15.74C13.01 15.55 13.08 15.38 13.22 15.22C13.37 15.06 13.54 14.98 13.73 14.98ZM12 8.02C12 8.56 12.19 9.02 12.58 9.41C12.96 9.79 13.44 9.98 14.02 9.98L20.02 9.98L20.02 20.02C20.02 20.56 19.82 21.02 19.42 21.41C19.02 21.79 18.54 21.98 18 21.98L15.31 21.98C15.44 21.76 15.5 21.52 15.5 21.26L15.5 20.5L16.27 20.5C16.62 20.5 16.95 20.39 17.26 20.18C17.56 19.98 17.78 19.7 17.9 19.34C18.03 18.99 18.05 18.64 17.95 18.29C17.86 17.94 17.66 17.63 17.38 17.38C17.76 17.25 18.06 17 18.26 16.63C18.47 16.26 18.54 15.87 18.48 15.46C18.42 15.04 18.22 14.7 17.88 14.42C17.54 14.15 17.17 14.02 16.75 14.02L13.73 14.02C13.34 14.02 13 14.13 12.7 14.35C12.39 14.58 12.18 14.88 12.05 15.26C11.7 14.88 11.28 14.58 10.8 14.35C10.32 14.13 9.81 14.02 9.26 14.02L7.73 14.02C7.41 14.02 7.1 14.1 6.82 14.28C6.53 14.46 6.32 14.69 6.19 14.98C5.58 14.4 4.85 14.08 3.98 14.02L3.98 3.98C3.98 3.44 4.18 2.98 4.58 2.59C4.98 2.21 5.46 2.02 6 2.02L12 2.02ZM19.49 8.5L14.02 8.5C13.86 8.5 13.73 8.45 13.63 8.35C13.54 8.26 13.49 8.14 13.49 8.02L13.49 2.5Z";
        private const string CombinePath = "M3.98 4.27C3.98 3.63 4.21 3.1 4.66 2.66C5.1 2.23 5.63 2.02 6.24 2.02L10.51 2.02L10.51 6.77C10.51 7.38 10.73 7.9 11.16 8.33C11.59 8.76 12.13 8.98 12.77 8.98L17.52 8.98L17.52 17.23C17.52 17.87 17.3 18.41 16.85 18.84C16.4 19.27 15.87 19.49 15.26 19.49L6.24 19.49C5.63 19.49 5.1 19.27 4.66 18.84C4.21 18.41 3.98 17.87 3.98 17.23ZM12 6.77L12 2.45L12.24 2.64L16.85 7.3L17.04 7.49L12.77 7.49C12.54 7.49 12.36 7.42 12.22 7.27C12.07 7.13 12 6.96 12 6.77ZM8.74 21.98C8.26 21.98 7.82 21.85 7.44 21.58C7.06 21.3 6.78 20.94 6.62 20.5L15.26 20.5C16.16 20.5 16.92 20.18 17.54 19.54C18.17 18.9 18.48 18.13 18.48 17.23L18.48 8.93L19.34 9.79C19.79 10.21 20.02 10.74 20.02 11.38L20.02 17.23C20.02 17.87 19.9 18.48 19.66 19.06C19.42 19.63 19.07 20.14 18.62 20.59C18.18 21.04 17.66 21.38 17.06 21.62C16.47 21.86 15.87 21.98 15.26 21.98Z";
        private const string DocumentPath = "M12 2.02L12 8.02C12 8.56 12.19 9.02 12.58 9.41C12.96 9.79 13.44 9.98 14.02 9.98L20.02 9.98L20.02 20.02C20.02 20.56 19.82 21.02 19.42 21.41C19.02 21.79 18.54 21.98 18 21.98L6 21.98C5.46 21.98 4.98 21.79 4.58 21.41C4.18 21.02 3.98 20.56 3.98 20.02L3.98 3.98C3.98 3.44 4.18 2.98 4.58 2.59C4.98 2.21 5.46 2.02 6 2.02ZM13.49 2.5L13.49 8.02C13.49 8.14 13.54 8.26 13.63 8.35C13.73 8.45 13.86 8.5 14.02 8.5L19.49 8.5Z";

        private static readonly Dictionary<string, Bitmap> Cache = new Dictionary<string, Bitmap>();

        private enum Kind
        {
            Image,
            Animation,
            Video,
            Audio,
            Pdf,
            Combine,
            Other,
        }

        public static Bitmap Get(PresetReference preset, bool enabled, Size size)
        {
            Kind kind = preset.CombinesFiles ? Kind.Combine : GetKind(preset.OutputType);
            string key = $"{kind}|{enabled}|{size.Width}x{size.Height}";
            lock (Cache)
            {
                if (!Cache.TryGetValue(key, out Bitmap bitmap))
                {
                    bitmap = Draw(kind, enabled, size);
                    Cache[key] = bitmap;
                }

                // Each menu item gets its own copy: Explorer disposes menus and may build them on other threads.
                return (Bitmap)bitmap.Clone();
            }
        }

        private static Kind GetKind(string outputType)
        {
            switch (outputType)
            {
                case "Avif":
                case "Bmp":
                case "Ico":
                case "Jpg":
                case "Png":
                case "Tiff":
                case "Webp":
                    return Kind.Image;

                case "Gif":
                case "AnimatedWebp":
                    return Kind.Animation;

                case "Avi":
                case "Mkv":
                case "Mp4":
                case "Ogv":
                case "Webm":
                    return Kind.Video;

                case "Aac":
                case "Flac":
                case "Mp3":
                case "Ogg":
                case "Wav":
                    return Kind.Audio;

                case "Pdf":
                    return Kind.Pdf;

                default:
                    return Kind.Other;
            }
        }

        private static Bitmap Draw(Kind kind, bool enabled, Size size)
        {
            // A color per kind of output, readable on light and dark menus.
            string path;
            Color color;
            switch (kind)
            {
                case Kind.Image:
                    path = ImagePath;
                    color = Color.FromArgb(0x2B, 0xA8, 0x4A);
                    break;
                case Kind.Animation:
                    path = GifPath;
                    color = Color.FromArgb(0xF0, 0x7C, 0x12);
                    break;
                case Kind.Video:
                    path = VideoPath;
                    color = Color.FromArgb(0x8E, 0x5C, 0xF2);
                    break;
                case Kind.Audio:
                    path = AudioPath;
                    color = Color.FromArgb(0xE5, 0x4B, 0x93);
                    break;
                case Kind.Pdf:
                    path = PdfPath;
                    color = Color.FromArgb(0xE5, 0x40, 0x40);
                    break;
                case Kind.Combine:
                    path = CombinePath;
                    color = Color.FromArgb(0xE5, 0x40, 0x40);
                    break;
                default:
                    path = DocumentPath;
                    color = Color.FromArgb(0x78, 0x8C, 0x9E);
                    break;
            }

            if (!enabled)
            {
                // Opaque: the menu bitmap loses partial transparency (blended over black), so a translucent grey went
                // nearly black on dark menus. This grey sits between the light and dark disabled text colors.
                color = Color.FromArgb(0x8A, 0x8A, 0x8A);
            }

            var bitmap = new Bitmap(size.Width, size.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics graphics = Graphics.FromImage(bitmap))
            using (GraphicsPath shape = ParsePath(path, Math.Min(size.Width, size.Height) / 24f))
            using (var brush = new SolidBrush(color))
            {
                graphics.Clear(Color.Transparent);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.FillPath(brush, shape);
            }

            return bitmap;
        }

        /// <summary>
        /// Parses the absolute M/L/C/Z path data above into a GDI+ path, scaled from the 24-unit icon box.
        /// </summary>
        private static GraphicsPath ParsePath(string data, float scale)
        {
            var path = new GraphicsPath(FillMode.Winding);
            var numbers = new List<float>(8);
            PointF current = PointF.Empty;
            int i = 0;
            while (i < data.Length)
            {
                char command = data[i++];
                numbers.Clear();
                while (i < data.Length && !char.IsLetter(data[i]))
                {
                    int start = i;
                    while (i < data.Length && (char.IsDigit(data[i]) || data[i] == '.' || data[i] == '-'))
                    {
                        i++;
                    }

                    if (i > start)
                    {
                        numbers.Add(float.Parse(data.Substring(start, i - start), CultureInfo.InvariantCulture) * scale);
                    }
                    else
                    {
                        i++;
                    }
                }

                switch (command)
                {
                    case 'M':
                        path.StartFigure();
                        current = new PointF(numbers[0], numbers[1]);
                        break;
                    case 'L':
                        var to = new PointF(numbers[0], numbers[1]);
                        path.AddLine(current, to);
                        current = to;
                        break;
                    case 'C':
                        var end = new PointF(numbers[4], numbers[5]);
                        path.AddBezier(current, new PointF(numbers[0], numbers[1]), new PointF(numbers[2], numbers[3]), end);
                        current = end;
                        break;
                    case 'Z':
                        path.CloseFigure();
                        break;
                }
            }

            return path;
        }
    }
}
