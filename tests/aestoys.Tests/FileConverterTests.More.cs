using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using FileConverter;
using FileConverter.ConversionJobs;
using static Aestoys.Tests.Program;

namespace Aestoys.Tests;

internal static partial class FileConverterTests
{
    private static void ExtraRun(bool office)
    {
        // Damage the middle of an mp3: ffmpeg reports errors but converts the rest (exit code 0).
        string d = Dir("damaged"), f = d + "\\s.mp3";
        FF($"-f lavfi -i sine=d=5 \"{f}\"");
        var bytes = File.ReadAllBytes(f);
        for (int i = bytes.Length / 2; i < bytes.Length / 2 + 3000; i++) bytes[i] = (byte)(i * 31);
        File.WriteAllBytes(f, bytes);
        var j = Run(Preset(OutputType.Ogg, InputPostConversionAction.Delete), f);
        Check("a sound with a damaged part converts, and its source stays", j[0].State == ConversionState.Done && File.Exists(f) && File.Exists(d + "\\s.ogg"), St(j) + " " + Ls(d));

        d = Dir("abandon");
        Img(d + "\\a.png");
        var job = ConversionJobFactory.Create(Preset(OutputType.Jpg, InputPostConversionAction.Delete), d + "\\a.png");
        job.PrepareConversion();
        job.Abandon();
        Check("a job taken off the queue leaves its file alone", job.State == ConversionState.Failed && Ls(d) == "a.png");

        // Another File Converter made the file while this job was waiting.
        d = Dir("taken");
        Img(d + "\\a.png");
        job = ConversionJobFactory.Create(Preset(OutputType.Jpg, InputPostConversionAction.Delete), d + "\\a.png");
        job.PrepareConversion();
        File.WriteAllText(d + "\\a.jpg", "someone else's");
        job.StartConversion();
        Check("a file made meanwhile is neither overwritten nor deleted", job.State == ConversionState.Failed && Ls(d) == "a.jpg, a.png" && File.ReadAllText(d + "\\a.jpg") == "someone else's", St([job]) + " " + Ls(d));

        d = Dir("stopped");
        Img(d + "\\a.png"); Img(d + "\\b.png");
        var service = new FileConverter.Services.ConversionService(CommunityToolkit.Mvvm.DependencyInjection.Ioc.Default.GetService(typeof(FileConverter.Services.ISettingsService)) as FileConverter.Services.ISettingsService);
        var waiting = new[] { "a", "b" }.Select(n => ConversionJobFactory.Create(Preset(OutputType.Jpg, InputPostConversionAction.Delete), $"{d}\\{n}.png")).ToList();
        waiting.ForEach(service.RegisterConversionJob);
        waiting[0].PrepareConversion();   // one ready, one not prepared yet
        using (var ended = new ManualResetEventSlim())
        {
            service.ConversionJobsTerminated += (_, _) => ended.Set();
            service.Stop();
            service.ConvertFilesAsync();
            Check("nothing is converted once the window is closed", ended.Wait(10000) && waiting.All(x => x.State == ConversionState.Failed) && Ls(d) == "a.png, b.png", St(waiting) + " " + Ls(d));
        }

        d = Dir("percent");
        Img(d + "\\plain.png");
        File.Move(d + "\\plain.png", d + "\\20%off 5%d.png");   // (ImageMagick would change the name here too)
        j = Run(Preset(OutputType.Jpg), d + "\\20%off 5%d.png");
        Check("a file name with % signs stays as it is", j[0].State == ConversionState.Done && Ls(d) == "20%off 5%d.jpg, 20%off 5%d.png", St(j) + " " + Ls(d));
        j = Run(Preset(OutputType.Gif), d + "\\20%off 5%d.png");
        Check("also for a gif", j[0].State == ConversionState.Done && File.Exists(d + "\\20%off 5%d.gif"), St(j) + " " + Ls(d));

        d = Dir("pages");
        using (var pages = new ImageMagick.MagickImageCollection())
        {
            pages.Add(new ImageMagick.MagickImage(ImageMagick.MagickColors.Red, 64, 64));
            pages.Add(new ImageMagick.MagickImage(ImageMagick.MagickColors.Blue, 64, 64));
            pages.Write(d + "\\first-page.tif");
        }
        j = Run(Preset(OutputType.Ico), d + "\\first-page.tif");
        bool red = false;
        if (File.Exists(d + "\\first-page.ico")) using (var icon = new ImageMagick.MagickImage(d + "\\first-page.ico")) { var c = icon.GetPixels().GetPixel(20, 20).ToColor(); red = c.R > 60000 && c.B < 5000; }
        Check("an icon is made from a tiff's first page, no temporary file left", red && Directory.GetFiles(Path.GetTempPath(), "first-page.ico*").Length == 0, St(j) + " " + Ls(d));

        d = Dir("cut");
        using (var photo = new ImageMagick.MagickImage("plasma:", new ImageMagick.MagickReadSettings { Width = 400, Height = 400 })) photo.Write(d + "\\p.jpg");
        bytes = File.ReadAllBytes(d + "\\p.jpg");
        File.WriteAllBytes(d + "\\p.jpg", bytes[..(bytes.Length / 2)]);
        j = Run(Preset(OutputType.Png, InputPostConversionAction.Delete), d + "\\p.jpg");
        Check("a picture cut short converts, and its source stays", j[0].State == ConversionState.Done && Ls(d) == "p.jpg, p.png", St(j) + " " + Ls(d));

        d = Dir("case");
        Img(d + "\\Photo.JPG");
        j = Run(Preset(OutputType.Jpg, InputPostConversionAction.Delete), d + "\\Photo.JPG");
        Check("Photo.JPG to jpg keeps its name", j[0].State == ConversionState.Done && Ls(d) == "Photo.jpg", St(j) + " " + Ls(d));

        string odd = null;
        try { odd = FileConverter.PathHelpers.GenerateFilePathFromTemplate(d + "\\x.png", OutputType.Jpg, "(p)(f)(d:H)", 1, 1); } catch (FormatException) { }
        Check("an unfinished date in the output template is no crash", odd != null && !FileConverter.PathHelpers.IsPathValid(odd), odd);

        FileConverter.Registry.SetValue(FileConverter.Registry.Keys.ImportInitialFolder, d);
        string remembered = Path.Combine(FileConverterExtension.PathHelpers.GetUserDataFolderPath, "Registry.xml");
        Check("the import folder is remembered at once", File.Exists(remembered) && File.ReadAllText(remembered).Contains("case"));

        if (!office) { Skip("Excel, Word and PowerPoint", "run with --office"); return; }
        OfficeRun();
        if (Process.GetProcessesByName("EXCEL").Length > 0) { Skip("Excel to images", "Excel is open"); return; }
        d = Dir("excel");
        f = d + "\\book.xls";
        // An Excel 2003 XML workbook with 3 sheets.
        File.WriteAllText(f, "<?xml version=\"1.0\"?><?mso-application progid=\"Excel.Sheet\"?><Workbook xmlns=\"urn:schemas-microsoft-com:office:spreadsheet\" xmlns:ss=\"urn:schemas-microsoft-com:office:spreadsheet\">"
            + string.Concat(Enumerable.Range(1, 3).Select(i => $"<Worksheet ss:Name=\"S{i}\"><Table><Row><Cell><Data ss:Type=\"String\">sheet {i}</Data></Cell></Row></Table></Worksheet>")) + "</Workbook>");
        job = ConversionJobFactory.Create(Preset(OutputType.Png), f);
        job.PrepareConversion();
        bool opened = Process.GetProcessesByName("EXCEL").Length == 1;
        job.Abandon();
        for (int i = 0; i < 50 && Process.GetProcessesByName("EXCEL").Length > 0; i++) Thread.Sleep(200);
        Check("a removed Excel job closes its hidden Excel", opened && Process.GetProcessesByName("EXCEL").Length == 0, $"opened {opened}, {job.ErrorMessage}");
        j = Run(Preset(OutputType.Png), f);
        for (int i = 0; i < 50 && Process.GetProcessesByName("EXCEL").Length > 0; i++) Thread.Sleep(200);
        Check("every sheet becomes an image", j[0].State == ConversionState.Done && Directory.GetFiles(d, "*.png").Length == 3 && Process.GetProcessesByName("EXCEL").Length == 0, St(j) + " " + Ls(d));
    }
}
