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
