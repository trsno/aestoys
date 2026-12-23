using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using FileConverter;
using FileConverter.ConversionJobs;
using FileConverter.Services;
using ImageMagick;
using Microsoft.Extensions.DependencyInjection;
using static Aestoys.Tests.Program;

namespace Aestoys.Tests;

/// <summary>Real conversions of small generated files, through File Converter's own queue.</summary>
internal static partial class FileConverterTests
{
    private static string ff;

    static string Ls(string d) => string.Join(", ", Directory.GetFiles(d, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(d, f)).Order());
    static void FF(string a) { using var p = Process.Start(new ProcessStartInfo(ff, "-loglevel error -y " + a) { UseShellExecute = false }); p.WaitForExit(); }
    static ConversionPreset Preset(OutputType t, InputPostConversionAction act = 0, params (string, string)[] s) { var p = new ConversionPreset("t", t, "png", "bmp"); p.InputPostConversionAction = act; foreach (var (k, v) in s) p.SetSettingsValue(k, v); return p; }
    static List<ConversionJob> Run(ConversionPreset p, params string[] files) { var svc = new ConversionService(Ioc.Default.GetRequiredService<ISettingsService>()); var jobs = files.Select(f => ConversionJobFactory.Create(p, f)).ToList(); jobs.ForEach(svc.RegisterConversionJob);
     using var done = new ManualResetEventSlim(); svc.ConversionJobsTerminated += (_, _) => done.Set(); svc.ConvertFilesAsync(); if (!done.Wait(40000)) Console.WriteLine("  TIMEOUT"); return jobs; }
    static string St(List<ConversionJob> j) => string.Join("/", j.Select(x => x.State + (x.State == ConversionState.Failed ? $"({x.ErrorMessage})" : "")));
    static void Img(string f, uint w = 40, uint h = 20, MagickColor c = null) { using var i = new MagickImage(c ?? MagickColors.Red, w, h); i.Write(f); }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PostMessage(nint h, uint m, nint w, nint l);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern nint FindWindowEx(nint p, nint a, string c, string t);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    static IEnumerable<nint> Boxes() { nint h = 0; while ((h = FindWindowEx(0, h, "#32770", null)) != 0) { GetWindowThreadProcessId(h, out uint pid); if (pid == Environment.ProcessId) yield return h; } }

    public static void Run(bool office)
    {
        ff = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        string installed = Environment.GetEnvironmentVariable("AESTOYS_FFMPEG") ?? @"C:\Warez\aestoys\fileconverter\ffmpeg.exe";
        if (!File.Exists(ff) && File.Exists(installed)) File.Copy(installed, ff);
        if (!File.Exists(ff)) { Skip("file converter", "no ffmpeg.exe (set AESTOYS_FFMPEG to one)"); return; }
        if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "gswin64c.exe"))) { Skip("file converter", "no Ghostscript next to the tests"); return; }

        Ioc.Default.ConfigureServices(new ServiceCollection().AddSingleton<ISettingsService, SettingsService>().BuildServiceProvider());
        // Answers File Converter's own error boxes, so the run isn't blocked.
        new Thread(() => { while (true) { Thread.Sleep(200); foreach (var w in Boxes()) PostMessage(w, 0x10, 0, 0); } }) { IsBackground = true }.Start();

        const InputPostConversionAction Del = InputPostConversionAction.Delete, Arc = InputPostConversionAction.MoveInArchiveFolder;
        var d = Dir("a");
        Img(d + "\\a.png");
        Img(d + "\\A.bmp", c: MagickColors.Blue);
        var j = Run(Preset(OutputType.Jpg, Del), d + "\\a.png", d + "\\A.bmp");
        Check("same output name, Delete", Directory.GetFiles(d).Length == 2 && Directory.GetFiles(d, "*.jpg").Length == 2, St(j) + " " + Ls(d));
        d = Dir("b");
        Img(d + "\\g.jpg");
        File.WriteAllText(d + "\\bad.jpg", "nope");
        j = Run(Preset(OutputType.Jpg, Del), d + "\\g.jpg", d + "\\bad.jpg");
        Check("jpg to jpg, Delete; damaged one keeps its name", Ls(d) == "bad.jpg, g.jpg" && File.ReadAllText(d + "\\bad.jpg") == "nope", St(j) + " " + Ls(d));
        d = Dir("c");
        Img(d + "\\g.png");
        File.WriteAllText(d + "\\bad.tiff", "nope");
        File.WriteAllText(d + "\\README", "x");
        File.WriteAllText(d + "\\bad.pdf", "x");
        j = Run(Preset(OutputType.Jpg), d + "\\bad.tiff", d + "\\README", d + "\\bad.pdf", d + "\\g.png");
        Check("bad files don't stop the batch", j[3].State == ConversionState.Done && j.Take(3).All(x => x.State == ConversionState.Failed), St(j));
        d = Dir("e");
        FF($"-f lavfi -i sine=d=1 -metadata title=\"Error 404\" \"{d}\\s.wav\"");
        FF($"-f lavfi -i sine=d=1 \"{d}\\s.flac\"");
        j = Run(Preset(OutputType.Ogg), d + "\\s.wav", d + "\\s.flac");
        Check("title 'Error 404'; two sounds, one name", j.All(x => x.State == ConversionState.Done) && Directory.GetFiles(d, "*.ogg").Length == 2, St(j) + " " + Ls(d));
        j = Run(Preset(OutputType.Wav, 0, ("AudioEncodingMode", "Wav8")), d + "\\s.flac");
        Check("8-bit wav", j[0].State == ConversionState.Done, St(j));
        File.WriteAllText(d + "\\x.wav", "nope");
        j = Run(Preset(OutputType.Ogg), d + "\\x.wav");
        Check("damaged sound still fails", j[0].State == ConversionState.Failed, St(j));
        d = Dir("f");
        using (var c = new MagickImageCollection()) { for (int i = 0; i < 3; i++) c.Add(new MagickImage(MagickColors.Green, 100, 100)); c.Write(d + "\\p.pdf"); }
        j = Run(Preset(OutputType.Png), d + "\\p.pdf");
        Check("3-page pdf to png", Directory.GetFiles(d, "*.png").Length == 3, St(j) + " " + Ls(d));
        d = Dir("f2");
        File.Copy(Root + "\\f\\p.pdf", d + "\\p.pdf");
        j = Run(Preset(OutputType.Pdf), d + "\\p.pdf");
        Check("pdf to pdf", j[0].State == ConversionState.Done, St(j) + " " + Ls(d));
        foreach (var act in new[] { Arc, Del }) { d = Dir("g" + act); Img(d + "\\p.png"); Img(d + "\\q.bmp"); j = Run(Preset(OutputType.Gif, act), d + "\\p.png", d + "\\q.bmp"); Check("to gif, " + act, j.All(x => x.State == ConversionState.Done) && Directory.GetFiles(d).Length == 2, St(j) + " " + Ls(d)); }
        d = Dir("h");
        using (var i = new MagickImage(MagickColors.Red, 40, 20)) { typeof(MagickImage).GetProperty("Orientation").SetValue(i, Enum.ToObject(typeof(MagickImage).GetProperty("Orientation").PropertyType, 6)); var x = new ExifProfile(); x.SetValue(ExifTag.Orientation, (ushort)6); i.SetProfile(x); i.Write(d + "\\p.jpg"); }
        using (var o = new MagickImage(d + "\\p.jpg")) Check("(test photo has its tag)", o.Orientation.ToString() == "RightTop");
        j = Run(Preset(OutputType.Bmp), d + "\\p.jpg");
        using (var o = new MagickImage(j[0].OutputFilePath)) Check("phone photo upright", o.Width == 20 && o.Height == 40, $"{o.Width}x{o.Height}");
        d = Dir("h2");
        File.Copy(Root + "\\h\\p.jpg", d + "\\p.jpg");
        j = Run(Preset(OutputType.Jpg), d + "\\p.jpg");
        using (var o = new MagickImage(j[0].OutputFilePath)) Check("phone photo jpg to jpg, tag reset", o.Width == 20 && o.Height == 40 && o.Orientation.ToString() is "TopLeft" or "Undefined", $"{o.Width}x{o.Height} {o.Orientation} exif={o.GetExifProfile()?.GetValue(ExifTag.Orientation)?.Value}");
        d = Dir("m");
        Img(d + "\\s.jpg");
        long len = new FileInfo(d + "\\s.jpg").Length;
        var rj = ConversionJobFactory.Create(Preset(OutputType.Jpg, Del), d + "\\s.jpg");
        rj.PrepareConversion();
        File.WriteAllText(d + "\\s_TEMP.jpg", "in the way");
        rj.StartConversion();
        Check("rename fails: source survives", rj.State == ConversionState.Failed && File.Exists(d + "\\s.jpg") && new FileInfo(d + "\\s.jpg").Length == len, Ls(d));
        d = Dir("i");
        Img(d + "\\r.png");
        File.SetAttributes(d + "\\r.png", FileAttributes.ReadOnly);
        j = Run(Preset(OutputType.Jpg, Del), d + "\\r.png");
        File.SetAttributes(d + "\\r.png", FileAttributes.Normal);
        Check("read-only source ends the job", j[0].State == ConversionState.Failed && Ls(d) == "r.jpg, r.png", St(j));
        d = Dir("k");
        FF($"-f lavfi -i testsrc=d=20:s=1280x720 \"{d}\\v.mp4\"");
        var gj = ConversionJobFactory.Create(Preset(OutputType.Gif), d + "\\v.mp4");
        gj.PrepareConversion();
        var th = new Thread(gj.StartConversion);
        th.Start();
        while (gj.State != ConversionState.InProgress) Thread.Sleep(5);
        Thread.Sleep(300);
        string ce = "";
        try { gj.Cancel(); }
        catch (Exception e) { ce = e.GetType().Name; }
        th.Join(20000);
        Check("cancel video to gif", ce == "" && gj.State == ConversionState.Failed && Ls(d) == "v.mp4", ce + Ls(d));
        var ss = Ioc.Default.GetRequiredService<ISettingsService>();
        string us = Path.Combine(Root, "fileconverter-data", "Settings.user.xml");
        ss.SaveSettings();
        string good = File.ReadAllText(us);
        ss.Settings.ConversionPresets.Add(new ConversionPreset("bad\u0001name", OutputType.Png, "png"));
        ss.SaveSettings();
        Check("failed save keeps settings", File.ReadAllText(us) == good, $"{good.Length} chars");
        using (File.Open(us, FileMode.Open, FileAccess.Read, FileShare.None)) ss.PostInstallationInitialization();
        Check("locked settings untouched", File.ReadAllText(us) == good);
        File.WriteAllText(us, "<broken");
        bool r = ss.PostInstallationInitialization();
        Check("damaged settings kept as .bak", r && File.ReadAllText(us + ".bak") == "<broken" && File.Exists(us));

        ExtraRun(office);
    }
}
