using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using FileConverter;
using FileConverter.ConversionJobs;
using static Aestoys.Tests.Program;

namespace Aestoys.Tests;

/// <summary>Word and PowerPoint files, made and converted by the real programs (hidden).</summary>
internal static partial class FileConverterTests
{
    private static int Count(string exe) => Process.GetProcessesByName(exe).Length;
    private static bool Gone(string exe) { for (int i = 0; i < 75 && Count(exe) > 0; i++) Thread.Sleep(200); return Count(exe) == 0; }

    /// <summary>Runs <paramref name="use"/> with an Office program of the test's own.</summary>
    private static void WithOffice(string progId, Action<dynamic> use)
    {
        dynamic app = Activator.CreateInstance(Type.GetTypeFromProgID(progId, true));
        try { use(app); }
        finally { try { app.Quit(); } catch (COMException) { } Marshal.FinalReleaseComObject(app); GC.Collect(); GC.WaitForPendingFinalizers(); }
    }

    private static void OfficeRun()
    {
        Office("Word", "WINWORD", "doc.docx", f => WithOffice("Word.Application", app =>
        {
            app.DisplayAlerts = 0;
            dynamic doc = app.Documents.Add();
            doc.Content.Text = "first page";
            doc.Range(doc.Content.End - 1).InsertBreak(7);   // wdPageBreak
            doc.Content.InsertAfter("second page");
            doc.SaveAs2(f, 16);
            doc.Close(false);
        }));
        Office("PowerPoint", "POWERPNT", "talk.pptx", f => WithOffice("PowerPoint.Application", app =>
        {
            dynamic deck = app.Presentations.Add(0);   // no window
            deck.Slides.Add(1, 1).Shapes[1].TextFrame.TextRange.Text = "first";
            deck.Slides.Add(2, 1).Shapes[1].TextFrame.TextRange.Text = "second";
            deck.SaveAs(f, 24);
            deck.Close();
        }));

        // There is one PowerPoint process for everyone: a conversion mustn't close what is open in it.
        if (Count("POWERPNT") > 0) { Skip("an open presentation survives a conversion", "PowerPoint is open"); return; }
        string d = Dir("ppt-open"), other = d + "\\talk.pptx";
        File.Copy(Dir("PowerPoint") + "\\talk.pptx", other);
        WithOffice("PowerPoint.Application", app =>
        {
            dynamic mine = app.Presentations.Add(0);
            var j = Run(Preset(OutputType.Pdf), other);
            int open = 0;
            try { open = app.Presentations.Count; mine.Close(); } catch (COMException) { }
            Check("an open presentation survives a conversion", j[0].State == ConversionState.Done && open == 1, $"{St(j)} open {open}");
        });
        Check("PowerPoint closes after that", Gone("POWERPNT"));
    }

    private static void Office(string name, string exe, string file, Action<string> make)
    {
        if (Count(exe) > 0) { Skip(name, name + " is open"); return; }
        string d = Dir(name), f = Path.Combine(d, file);
        make(f);
        if (!Gone(exe)) { Check($"{name} closes after making the test file", false); return; }

        var j = Run(Preset(OutputType.Pdf), f);
        Check($"{name} to pdf", j[0].State == ConversionState.Done && Directory.GetFiles(d, "*.pdf").Length == 1 && Gone(exe), St(j) + " " + Ls(d));
        j = Run(Preset(OutputType.Png), f);
        Check($"{name} to images, one per page", j[0].State == ConversionState.Done && Directory.GetFiles(d, "*.png").Length == 2 && Gone(exe), St(j) + " " + Ls(d));

        string bad = Path.Combine(Dir(name + "-bad"), "bad" + Path.GetExtension(file));
        File.WriteAllBytes(bad, [80, 75, 3, 4, 0, 0, 1, 2, 3]);
        j = Run(Preset(OutputType.Pdf), bad);
        Check($"a damaged {name} file fails and nothing stays open", j[0].State == ConversionState.Failed && Gone(exe), St(j));

        var job = ConversionJobFactory.Create(Preset(OutputType.Png), f);
        job.PrepareConversion();
        bool opened = Count(exe) == 1;
        job.Abandon();
        Check($"a removed {name} job closes its hidden {name}", opened && Gone(exe), $"opened {opened}, {job.ErrorMessage}");
    }
}
