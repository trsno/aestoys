using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Aestoys.ShellExt;
using ImageMagick;
using SkiaSharp;
using Svg.Skia;
using static Aestoys.Tests.Program;

namespace Aestoys.Tests;

internal static class PreviewTests
{
    public static void Run()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int hits = 0;
        _ = Task.Run(async () => { while (true) { using var c = await listener.AcceptTcpClientAsync(); Interlocked.Increment(ref hits); } });
        string web = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";
        string dir = Dir("svg"), png = Path.Combine(dir, "red.png");
        using (var b = new SKBitmap(10, 10)) { b.Erase(SKColors.Red); using var d = b.Encode(SKEncodedImageFormat.Png, 100); File.WriteAllBytes(png, d.ToArray()); }
        string data = "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(png));

        SKColor Draw(string inner)
        {
            using var svg = new SKSvg();
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes($"<svg xmlns='http://www.w3.org/2000/svg' xmlns:xlink='http://www.w3.org/1999/xlink' width='10' height='10'>{inner}</svg>"));
            svg.Load(ms, Render.SvgOptions);
            using var bmp = new SKBitmap(10, 10);
            using var canvas = new SKCanvas(bmp);
            canvas.Clear();
            if (svg.Picture is { } p) canvas.DrawPicture(p);
            return bmp.GetPixel(5, 5);
        }
        string Image(string href) => $"<image width='10' height='10' href='{href}' xlink:href='{href}'/>";
        Draw(Image(web + "a.png"));
        Draw($"<style>@import url('{web}i.css'); @font-face{{font-family:z;src:url('{web}f.ttf')}}</style><text y='9' font-family='z'>a</text>");
        Draw($"<use href='{web}s.svg#r' xlink:href='{web}s.svg#r'/>");
        Thread.Sleep(400);
        Check("an svg never goes on the network", hits == 0, $"{hits} requests");
        Check("an svg can't show other files", Draw(Image(new Uri(png).AbsoluteUri)) != SKColors.Red);
        Check("pictures inside the svg still show", Draw(Image(data)) == SKColors.Red);
        listener.Stop();

        using (var u = new SKBitmap(new SKImageInfo(1, 1, SKColorType.Rgba8888, SKAlphaType.Unpremul)))
        {
            u.SetPixel(0, 0, new SKColor(200, 100, 50, 128));
            using var bmp = Bitmaps.FromSkia(u);
            var c = bmp.GetPixel(0, 0);
            Check("half-transparent colours stay right", Math.Abs(c.R - 200) <= 2 && Math.Abs(c.G - 100) <= 2 && Math.Abs(c.B - 50) <= 2 && c.A == 128, c.ToString());
        }

        string pdf = Path.Combine(Dir("pdf"), "p.pdf");
        using (var pages = new MagickImageCollection())
        {
            for (int i = 0; i < 40; i++) pages.Add(new MagickImage(i == 20 ? MagickColors.Blue : MagickColors.Green, 100, 140));
            pages.Write(pdf);
        }
        var doc = PdfRender.Open(File.ReadAllBytes(pdf));
        int drawn = 0;
        using var view = new PagesView(Enumerable.Repeat(new Size(300, 420), 30), i => { drawn++; using var b = PdfRender.Page(doc, (uint)i, 300); return Bitmaps.FromSkia(b); }, Color.White, true) { Size = new Size(320, 500) };
        using var shot = new Bitmap(320, 500);
        view.CreateControl();
        view.DrawToBitmap(shot, new Rectangle(0, 0, 320, 500));
        int first = drawn;
        view.AutoScrollPosition = new Point(0, 20 * (view.AutoScrollMinSize.Height - 10) / 30);
        view.DrawToBitmap(shot, new Rectangle(0, 0, 320, 500));
        int scrolled = -view.AutoScrollPosition.Y;
        var mid = shot.GetPixel(150, 200);
        for (int y = 0; y < 30; y++) { view.AutoScrollPosition = new Point(0, y * 430); view.DrawToBitmap(shot, new Rectangle(0, 0, 320, 500)); }
        Check("pdf pages are drawn when scrolled to", first is > 0 and <= 3 && mid.B > 200 && mid.G < 60, $"{first} at first, colour {mid}, scrolled {scrolled} of {view.AutoScrollMinSize.Height}, visible {view.Visible}, {drawn} drawn");
        Check("only a few pdf pages stay in memory", view.LoadedPages <= 6, $"{view.LoadedPages}");

        int slides = 0;   // wide, low pages in a tall pane: more than 6 in view at once
        using var tall = new PagesView(Enumerable.Repeat(new Size(300, 40), 30), i => { slides++; return new Bitmap(30, 4); }, Color.White, true) { Size = new Size(320, 500) };
        tall.CreateControl();
        tall.DrawToBitmap(shot, new Rectangle(0, 0, 320, 500));
        int once = slides;
        tall.DrawToBitmap(shot, new Rectangle(0, 0, 320, 500));
        Check("pages in view aren't drawn again on a repaint", once > 6 && slides == once, $"{once} pages, {slides} drawn");
    }
}
