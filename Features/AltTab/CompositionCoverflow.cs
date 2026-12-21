using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Aestoys.Interop;
using Aestoys.Services;
using Windows.Graphics.DirectX;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;
using Forms = System.Windows.Forms;
using WpfPixelFormats = System.Windows.Media.PixelFormats;

namespace Aestoys.Features.AltTab;

/// <summary>
/// Coverflow drawn with the Windows compositor (Windows.UI.Composition) instead of a WPF 3D view.
///
/// Why: WPF's GPU renderer and the graphics driver it loads cost ~105 MB of private memory once any
/// WPF window is drawn on the GPU (measured), and WPF draws every animation frame on aestoys's UI
/// thread, so a busy UI thread or a slow frame shows as a hitch. Here the cards are composition
/// visuals with key-frame animations: the compositor (in DWM) runs them on its own, every refresh,
/// whatever aestoys's threads are doing. A D3D11 device (~29 MB, measured) only uploads snapshots.
///
/// Same layouts, settings and behaviour as <see cref="CoverflowWindow"/>, which stays available
/// (a "coverflow-wpf" file next to the settings) for comparison.
/// </summary>
internal sealed class CompositionCoverflow : ISwitcherView
{
    /// <summary>The default; a "coverflow-wpf" file next to the settings brings back the WPF version.</summary>
    public static bool Wanted => !System.IO.File.Exists(System.IO.Path.Combine(AppSettings.Dir, "coverflow-wpf"));

    public event Action<int>? ItemClicked;
    public event Action? CancelRequested;
    public event Action<int>? Scrolled;

    private struct Pose
    {
        public double X, Y, Z, Angle, Pivot, Scale, Opacity;
    }

    private sealed class Node
    {
        public required SwitchItem Item;
        public required SpriteVisual Visual;
        public double W, H;
        public Pose To;
    }

    private static CoverflowSettings S => App.Settings.Coverflow;

    private readonly Host _host;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly Compositor _comp;
    private readonly DesktopWindowTarget _target;
    private readonly ContainerVisual _root, _scene;
    private readonly SpriteVisual _backdrop, _dim, _title, _overlayIcon;
    private readonly ShapeVisual _frame, _hoverFrame;
    private readonly CompositionRoundedRectangleGeometry _frameGeometry, _hoverGeometry;
    private readonly CompositionSpriteShape _frameShape, _hoverShape;
    /// <summary>The card under the mouse (-1: none); only a border, the selection doesn't change.</summary>
    private int _hover = -1;
    /// <summary>Where the cursor was (client pixels) when the view opened or the selection last changed:
    /// a "move" there is Windows reporting a still cursor, not the user moving the mouse.</summary>
    private Native.POINT _mouseAnchor;
    private bool _mouseMoved, _trackingLeave;
    private int _monLeft, _monTop;
    private readonly DropShadow _titleShadow;
    private readonly CompositionEasingFunction _linear;
    private object? _queueController;
    private IntPtr _d3d, _d3dContext;
    private CompositionGraphicsDevice? _gfx;
    private CompositionDrawingSurface? _titleSurface, _iconSurface;
    /// <summary>
    /// Each window's snapshot surface and the bitmap it was made from, kept between opens until the
    /// view is released: reopening reuses them instead of copying every snapshot to the GPU again.
    /// </summary>
    private readonly Dictionary<IntPtr, (BitmapSource Source, CompositionDrawingSurface Surface)> _surfaces = new();

    private readonly List<Node> _nodes = new();
    /// <summary>Images waiting to go to the GPU; a null bitmap means "the cached snapshot or a placeholder".</summary>
    private readonly Queue<(Node node, BitmapSource? bmp)> _textures = new();
    private CompositionColorBrush? _pending;
    private readonly DispatcherTimer _uploadTimer;
    private readonly Random _rng = new();
    private int _selected;
    private volatile int _session;
    private double _scale = 1, _width, _height, _camZ;
    private long _settleAt;
    private bool _light, _shown;
    private static bool _wasBusy;

    public bool IsShown => _shown;

    private static string Mem()
    {
        using var p = System.Diagnostics.Process.GetCurrentProcess();
        return $"private {p.PrivateMemorySize64 >> 20} MB";
    }

    public CompositionCoverflow()
    {
        long t0 = Perf.Now;
        EnsureDispatcherQueue();
        _host = new Host(this);
        _comp = new Compositor();
        _target = CreateTarget(_comp, _host.Handle);
        _linear = _comp.CreateLinearEasingFunction();

        _root = _comp.CreateContainerVisual();
        _root.RelativeSizeAdjustment = Vector2.One;
        _target.Root = _root;

        _backdrop = _comp.CreateSpriteVisual();
        _backdrop.RelativeSizeAdjustment = Vector2.One;
        _dim = _comp.CreateSpriteVisual();
        _dim.RelativeSizeAdjustment = Vector2.One;
        _dim.Brush = _comp.CreateColorBrush(Windows.UI.Color.FromArgb(255, 0, 0, 0));
        _scene = _comp.CreateContainerVisual();
        _overlayIcon = _comp.CreateSpriteVisual();
        _title = _comp.CreateSpriteVisual();
        _titleShadow = _comp.CreateDropShadow();
        _titleShadow.BlurRadius = 12;
        _titleShadow.Opacity = 0.9f;
        _titleShadow.Color = Windows.UI.Color.FromArgb(255, 0, 0, 0);
        _titleShadow.SourcePolicy = CompositionDropShadowSourcePolicy.InheritFromVisualContent;

        _frameGeometry = _comp.CreateRoundedRectangleGeometry();
        _frameShape = _comp.CreateSpriteShape(_frameGeometry);
        _frame = _comp.CreateShapeVisual();
        _frame.Shapes.Add(_frameShape);
        // The hover border: thinner and neutral, so it never reads as the selection.
        _hoverGeometry = _comp.CreateRoundedRectangleGeometry();
        _hoverShape = _comp.CreateSpriteShape(_hoverGeometry);
        _hoverShape.StrokeBrush = _comp.CreateColorBrush(Windows.UI.Color.FromArgb(190, 255, 255, 255));
        _hoverFrame = _comp.CreateShapeVisual();
        _hoverFrame.Shapes.Add(_hoverShape);

        _root.Children.InsertAtTop(_backdrop);
        _root.Children.InsertAtTop(_dim);
        _root.Children.InsertAtTop(_scene);
        _root.Children.InsertAtTop(_overlayIcon);
        _root.Children.InsertAtTop(_title);

        _uploadTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Background, (_, _) => UploadOne(), _dispatcher) { IsEnabled = false };
        // Made here, during Alt+Tab's show delay, rather than when the view opens (~70 ms).
        EnsureDevice();
        Perf.Log($"composition coverflow: created in {Perf.Ms(t0):0.0} ms");
    }

    // ---------------------------------------------------------------- show / hide

    public void ShowOn(IntPtr monitor, IReadOnlyList<SwitchItem> items, int index)
    {
        _session++;
        long t0 = Perf.Now;
        ClearScene();
        if (Perf.Enabled) Perf.Log("composition coverflow: before device " + Mem());
        EnsureDevice();
        if (Perf.Enabled) Perf.Log("composition coverflow: after device " + Mem());

        var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        Native.GetMonitorInfo(monitor, ref mi);
        var mon = mi.rcMonitor;
        _monLeft = mon.Left; _monTop = mon.Top;
        ResetMouse();
        _scale =Native.GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 ? dpi / 96.0 : 1.0;
        _width = mon.Width / _scale;
        _height = mon.Height / _scale;
        _camZ = _width / 2 / Math.Tan(25 * Math.PI / 180);

        if (!_shown) { _light = ChooseLight(); }
        _root.Scale = new Vector3((float)_scale, (float)_scale, 1);
        // Perspective around the screen centre, the same camera as the WPF version (50° field of view).
        float cx = (float)(_width / 2), cy = (float)(_height / 2);
        var persp = Matrix4x4.Identity;
        persp.M34 = (float)(-1 / _camZ);
        _scene.TransformMatrix = Matrix4x4.CreateTranslation(-cx, -cy, 0) * persp * Matrix4x4.CreateTranslation(cx, cy, 0);

        // DWM's blur behind the window, as in the WPF version (the compositor's own backdrop brush
        // goes solid while the window isn't active, and this one never is).
        Native.SetBlurBehind(_host.Handle, S.BlurBackground && !_light);
        double dim = Math.Clamp(S.DimFactor, 0, 1) * 0.85;
        if (_light && S.BlurBackground) dim = Math.Min(0.9, dim + 0.15);   // stands in for the blur
        _dim.Opacity = (float)dim;

        WindowCapture.Prune();
        foreach (var gone in _surfaces.Keys.Where(h => !Native.IsWindow(h)).ToList()) { _surfaces[gone].Surface.Dispose(); _surfaces.Remove(gone); }
        var accent = AccentColor.Get();
        _frameShape.StrokeBrush = _comp.CreateColorBrush(Windows.UI.Color.FromArgb(255, accent.R, accent.G, accent.B));
        // Only the cards near the selection get their image now; the others start as a plain tile
        // and fill in from the upload timer (copying 20+ snapshots up front took ~300 ms).
        _selected = index < 0 ? 0 : index;
        _pending ??= _comp.CreateColorBrush(Windows.UI.Color.FromArgb(255, 0x2B, 0x2B, 0x2B));
        for (int i = 0; i < items.Count; i++) _nodes.Add(CreateNode(items[i], near: NearSelection(i, items.Count)));
        if (Perf.Enabled) Perf.Log($"composition coverflow: {_nodes.Count} cards " + Mem());
        Layout(initial: true);
        UpdateCaption();
        if (Perf.Enabled) Perf.Log("composition coverflow: caption " + Mem());

        // Shown after the scene is built; the opening animation fades the cards in from nothing.
        Native.SetWindowPos(_host.Handle, Win32.HWND_TOPMOST, mon.Left, mon.Top, mon.Width, mon.Height, Native.SWP_NOACTIVATE | 0x40 /* SWP_SHOWWINDOW */);
        _shown = true;
        Perf.Log($"composition coverflow: shown {_nodes.Count} windows on {mon.Width}x{mon.Height} @ {_scale:0.##} in {Perf.Ms(t0):0.0} ms{(_light ? " (light)" : "")}");
        StartCaptures(mon);
        if (System.IO.File.Exists(System.IO.Path.Combine(AppSettings.Dir, "demo-hover"))) DemoHover();
    }

    public void Select(int index)
    {
        if (_nodes.Count == 0) return;
        long t0 = Perf.Now;
        _selected = index;
        // Keyboard (or wheel): the cards slide under a still cursor, so the hover border goes until
        // the mouse moves again.
        ResetMouse();
        Layout(initial: false);
        UpdateCaption();
        if (Perf.Enabled) Perf.Log($"composition coverflow: select {Perf.Ms(t0):0.0} ms ({_nodes.Count} cards)");
    }

    public void HideView()
    {
        _session++;
        _shown = false;
        _trackingLeave = false;
        _uploadTimer.Stop();
        Native.ShowWindow(_host.Handle, 0 /* SW_HIDE */);
        ClearScene();
    }

    public void CloseView()
    {
        HideView();
        foreach (var e in _surfaces.Values) e.Surface.Dispose();
        _surfaces.Clear();
        _titleSurface?.Dispose(); _titleSurface = null;
        _iconSurface?.Dispose(); _iconSurface = null;
        _gfx?.Dispose(); _gfx = null;
        if (_d3dContext != IntPtr.Zero) { Marshal.Release(_d3dContext); _d3dContext = IntPtr.Zero; }
        if (_d3d != IntPtr.Zero) { Marshal.Release(_d3d); _d3d = IntPtr.Zero; }
        _target.Dispose();
        _comp.Dispose();
        _host.DestroyHandle();
    }

    private void ClearScene()
    {
        _textures.Clear();
        _frame.Parent?.Children.Remove(_frame);
        _hoverFrame.Parent?.Children.Remove(_hoverFrame);
        _hover = -1;
        _scene.Children.RemoveAll();
        foreach (var n in _nodes) n.Visual.Dispose();
        _nodes.Clear();
        _title.Brush = null;
        _overlayIcon.Brush = null;
    }

    private bool ChooseLight()
    {
        var mode = CoverflowWindow.DemoForce ?? S.Performance;
        if (mode != CoverflowPerformance.Auto) return mode == CoverflowPerformance.Speed;
        double? cpu = CpuLoad.SinceMark();
        if (cpu is { } c) _wasBusy = c > (_wasBusy ? 0.45 : 0.60);
        return _wasBusy;
    }

    // ---------------------------------------------------------------- snapshots

    private bool NearSelection(int i, int count)
    {
        int d = Math.Abs(i - _selected);
        return Math.Min(d, count - d) <= 3;
    }

    private Node CreateNode(SwitchItem item, bool near)
    {
        double w = 800, h = 500;
        if (!item.IsMinimized && Native.DwmGetWindowAttribute(item.Hwnd, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out Native.RECT fr, Marshal.SizeOf<Native.RECT>()) == 0 && fr.Width > 0)
        { w = fr.Width / _scale; h = fr.Height / _scale; }
        else
        {
            var wp = new Native.WINDOWPLACEMENT { length = Marshal.SizeOf<Native.WINDOWPLACEMENT>() };
            if (Native.GetWindowPlacement(item.Hwnd, ref wp) && wp.rcNormalPosition.Width > 0)
            { w = wp.rcNormalPosition.Width / _scale; h = wp.rcNormalPosition.Height / _scale; }
        }
        w = Math.Max(w, 120); h = Math.Max(h, 80);

        var visual = _comp.CreateSpriteVisual();
        visual.Size = new Vector2((float)w, (float)h);
        visual.RotationAxis = new Vector3(0, 1, 0);
        visual.BackfaceVisibility = CompositionBackfaceVisibility.Visible;
        var node = new Node { Item = item, Visual = visual, W = w, H = h };
        var cached = WindowCapture.Cached(item.Hwnd, w / h);
        if (_surfaces.TryGetValue(item.Hwnd, out var kept) && (cached is null || ReferenceEquals(kept.Source, cached)))
            Show(node, kept.Surface);   // same snapshot as last time (or nothing newer): no upload
        else if (near)
            SetImage(node, cached ?? WindowCapture.Placeholder(item, w / h));
        else
        {
            node.Visual.Brush = _pending;
            _textures.Enqueue((node, cached));
            _uploadTimer.Start();
        }
        return node;
    }

    private void SetImage(Node node, BitmapSource bmp)
    {
        var surface = Upload(bmp);
        if (surface is null) return;
        Show(node, surface);
        if (_surfaces.TryGetValue(node.Item.Hwnd, out var old)) old.Surface.Dispose();
        _surfaces[node.Item.Hwnd] = (bmp, surface);
    }

    private void Show(Node node, CompositionDrawingSurface surface)
    {
        var brush = _comp.CreateSurfaceBrush(surface);
        brush.Stretch = CompositionStretch.Fill;
        node.Visual.Brush = brush;
    }

    /// <summary>Same as the WPF version: two worker threads, nearest to the selection first.</summary>
    private void StartCaptures(Native.RECT mon)
    {
        int session = _session;
        double r = Math.Clamp(S.PreviewToMonitorRatio, 0.05, 1);
        int maxSide = (int)Math.Clamp(Math.Max(mon.Width, mon.Height) * r * 1.15, 480, 1600);
        var queue = new System.Collections.Concurrent.ConcurrentQueue<(Node node, IntPtr hwnd)>(
            _nodes.Select((n, i) => (n, i))
                  .Where(t => t.n.To.Opacity > 0)
                  .OrderBy(t => Math.Min(Math.Abs(t.i - _selected), _nodes.Count - Math.Abs(t.i - _selected)))
                  .Select(t => (t.n, t.n.Item.Hwnd)));
        for (int w = 0; w < 2; w++)
        {
            System.Threading.Tasks.Task.Run(() =>
            {
                while (session == _session && queue.TryDequeue(out var job))
                {
                    var bmp = WindowCapture.Capture(job.hwnd, maxSide);
                    if (bmp is null) continue;
                    _dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
                    {
                        if (session != _session) return;
                        _textures.Enqueue((job.node, bmp));
                        _uploadTimer.Start();
                    });
                }
            });
        }
    }

    /// <summary>
    /// New snapshots go in one per tick once the cards have stopped moving: an upload of a few MB
    /// can make the integrated GPU miss a refresh. The compositor keeps animating regardless, but
    /// there's no reason to compete with it.
    /// </summary>
    private void UploadOne()
    {
        if (Perf.Now < _settleAt) return;
        long start = Perf.Now;
        while (_textures.Count > 0 && Perf.Ms(start) < 8)   // a few per tick, ~8 ms of work at most
        {
            var (node, bmp) = _textures.Dequeue();
            if (!_nodes.Contains(node)) continue;
            bmp ??= WindowCapture.Cached(node.Item.Hwnd, node.W / node.H) ?? WindowCapture.Placeholder(node.Item, node.W / node.H);
            SetImage(node, bmp);
            if (Perf.Enabled) Perf.Log($"composition coverflow: uploaded {bmp.PixelWidth}x{bmp.PixelHeight} " + Mem());
        }
        if (_textures.Count == 0) _uploadTimer.Stop();
    }

    // ---------------------------------------------------------------- layout and animation

    private double Fit(Node n)
    {
        double r = Math.Clamp(S.PreviewToMonitorRatio, 0.05, 1);
        return Math.Min(Math.Min(r * _width / n.W, r * _height / n.H), 1.5);
    }

    private void Layout(bool initial)
    {
        int count = _nodes.Count;
        if (count == 0) return;
        double yc = -S.VerticalOffset;
        double longest = 0;
        for (int i = 0; i < count; i++)
        {
            var n = _nodes[i];
            var to = S.Style == CoverflowStyle.Timeline ? TimelinePose(i, count, yc) : CoverflowPose(i, count, yc);
            bool wasHidden = !initial && n.To.Opacity <= 0.01;
            n.To = to;
            if (wasHidden && to.Opacity <= 0.01) continue;   // out of view before and after: nothing to animate
            double duration = Math.Max(0.01, S.AnimationTime) * (S.RandomizeAnimationTimes ? 0.5 + _rng.NextDouble() * 0.5 : 1);
            longest = Math.Max(longest, duration);
            Animate(n, to, initial, duration);
        }
        _settleAt = Perf.Now + (long)(longest * System.Diagnostics.Stopwatch.Frequency);
        SortScene();
        AttachFrame();
    }

    /// <summary>
    /// Composition coordinates: DIPs, y down, origin top-left; the cards rotate around their centre
    /// point (shifted by the pose's pivot), which the pose places at screen centre + (X, -Y, Z).
    /// </summary>
    private void Animate(Node n, Pose to, bool initial, double seconds)
    {
        var v = n.Visual;
        var centre = new Vector3((float)(n.W / 2 + to.Pivot * n.W), (float)(n.H / 2), 0);
        v.CenterPoint = centre;
        Vector3 Offset(Pose p) => new((float)(_width / 2 + p.X - centre.X), (float)(_height / 2 - p.Y - centre.Y), (float)p.Z);
        float s = (float)to.Scale;

        if (initial)
        {
            // Opening: from slightly smaller and transparent, as in the WPF version.
            v.Offset = Offset(to);
            v.RotationAngleInDegrees = (float)to.Angle;
            v.Scale = new Vector3(s * 0.85f, s * 0.85f, 1);
            v.Opacity = 0;
        }
        var duration = TimeSpan.FromSeconds(seconds);
        Run(v, "Offset", Offset(to), duration);
        Run(v, "Scale", new Vector3(s, s, 1), duration);
        Run(v, "RotationAngleInDegrees", (float)to.Angle, duration);
        Run(v, "Opacity", (float)Math.Clamp(to.Opacity, 0, 1), duration);
    }

    private const int EaseSteps = 24;

    /// <summary>
    /// Animates from wherever the property is now (so a Tab press mid-animation continues from the
    /// current pose) to <paramref name="end"/>, following the chosen easing curve sampled at
    /// <see cref="EaseSteps"/> points; the compositor runs it.
    /// </summary>
    // One template of each kind, rebuilt only when the easing changes: StartAnimation copies the
    // template with its current End and Duration, so every card can reuse it (building 4 animations
    // of 24 keyframes per card on each Tab press took ~1.3 ms per card).
    private Vector3KeyFrameAnimation? _vecAnim;
    private ScalarKeyFrameAnimation? _scalarAnim;
    private Easing _animEasing;

    private void Run(Visual v, string property, Vector3 end, TimeSpan duration)
    {
        EnsureTemplates();
        _vecAnim!.SetVector3Parameter("End", end);
        _vecAnim.Duration = duration;
        v.StartAnimation(property, _vecAnim);
    }

    private void Run(Visual v, string property, float end, TimeSpan duration)
    {
        EnsureTemplates();
        _scalarAnim!.SetScalarParameter("End", end);
        _scalarAnim.Duration = duration;
        v.StartAnimation(property, _scalarAnim);
    }

    private void EnsureTemplates()
    {
        if (_vecAnim is not null && _animEasing == S.Easing) return;
        _vecAnim?.Dispose(); _scalarAnim?.Dispose();
        _vecAnim = _comp.CreateVector3KeyFrameAnimation();
        _vecAnim.SetVector3Parameter("End", Vector3.Zero);
        AddKeys(_vecAnim);
        _scalarAnim = _comp.CreateScalarKeyFrameAnimation();
        _scalarAnim.SetScalarParameter("End", 0);
        AddKeys(_scalarAnim);
        _animEasing = S.Easing;
    }

    private void AddKeys(KeyFrameAnimation a)
    {
        for (int i = 1; i <= EaseSteps; i++)
        {
            float p = i / (float)EaseSteps;
            float e = (float)Ease(S.Easing, p);
            a.InsertExpressionKeyFrame(p, i == EaseSteps ? "End" : $"Lerp(this.StartingValue, End, {e.ToString(System.Globalization.CultureInfo.InvariantCulture)})", _linear);
        }
    }

    /// <summary>The compositor draws children in order: furthest from the selection first.</summary>
    private void SortScene()
    {
        _scene.Children.RemoveAll();
        foreach (var n in _nodes.Select((n, i) => (n, d: Depth(i))).OrderByDescending(t => t.d).Select(t => t.n))
            _scene.Children.InsertAtTop(n.Visual);
    }

    private int Depth(int i)
    {
        int count = _nodes.Count;
        if (S.Style == CoverflowStyle.Timeline) return (i - _selected + count) % count;
        int k = i - _selected;
        if (S.LoopingMethod == LoopingMethod.Carousel)
        {
            if (k > count / 2) k -= count;
            if (k < -(count - 1) / 2) k += count;
        }
        return Math.Abs(k);
    }

    // Accent-coloured border around the selected window, with a gap: a child of that window's
    // visual, so it moves (and fades) with it; sized from its final scale so the line and the gap
    // come out at a fixed on-screen width.
    private const double FrameThickness = 3, FrameGap = 7;

    private const double HoverThickness = 2;

    private void AttachFrame() => AttachFrame(_frame, _frameGeometry, _frameShape, _selected, FrameThickness);

    private void AttachFrame(ShapeVisual frame, CompositionRoundedRectangleGeometry geometry, CompositionSpriteShape shape, int index, double thickness)
    {
        frame.Parent?.Children.Remove(frame);
        if (index < 0 || index >= _nodes.Count) return;
        var n = _nodes[index];
        double s = Math.Max(0.01, n.To.Scale);
        double t = thickness / s, g = (FrameGap + thickness) / s;
        double fw = n.W + 2 * g, fh = n.H + 2 * g;
        double corner = Math.Max(8, Math.Min(n.W, n.H) * 0.02) + FrameGap / s;
        frame.Size = new Vector2((float)fw, (float)fh);
        frame.Offset = new Vector3((float)-g, (float)-g, 0);
        geometry.Offset = new Vector2((float)(t / 2), (float)(t / 2));
        geometry.Size = new Vector2((float)(fw - t), (float)(fh - t));
        geometry.CornerRadius = new Vector2((float)corner, (float)corner);
        shape.StrokeThickness = (float)t;
        n.Visual.Children.InsertAtTop(frame);
    }

    /// <summary>Puts the hover border on card <paramref name="index"/> (-1, or the selected card: none).</summary>
    private void SetHover(int index)
    {
        if (index == _selected) index = -1;
        if (index == _hover) return;
        _hover = index;
        AttachFrame(_hoverFrame, _hoverGeometry, _hoverShape, index, HoverThickness);
        if (Perf.Enabled) Perf.Log($"composition coverflow: hover {index} (selected {_selected})");
    }

    private void ResetMouse()
    {
        Native.GetCursorPos(out var p);
        _mouseAnchor = new Native.POINT { X = p.X - _monLeft, Y = p.Y - _monTop };
        _mouseMoved = false;
        SetHover(-1);
    }

    // The two layouts: the same maths as CoverflowWindow (camera distance _camZ, sizes in DIPs).

    private Pose CoverflowPose(int i, int count, double yc)
    {
        int k = i - _selected;
        if (S.LoopingMethod == LoopingMethod.Carousel)
        {
            if (k > count / 2) k -= count;
            if (k < -(count - 1) / 2) k += count;
        }
        var n = _nodes[i];
        double fitSel = Fit(_nodes[_selected]);
        double s = Fit(n) * Math.Pow(Math.Clamp(S.CoverflowScalingFactor, 0.05, 1), Math.Abs(k));
        if (k == 0) return new Pose { X = 0, Y = yc, Z = 0, Angle = 0, Pivot = 0, Scale = s, Opacity = 1 };

        int d = Math.Abs(k);
        double camZ = _camZ;
        double a = Math.Clamp(S.CoverflowWindowAngle, 0, 89) * Math.PI / 180;
        double cos = Math.Cos(a), sin = Math.Sin(a);
        double halfSel = _nodes[_selected].W * fitSel / 2;
        double limit = _width / 2 - _width * 0.02;
        int sideCount = S.LoopingMethod == LoopingMethod.Carousel
            ? (k < 0 ? (count - 1) / 2 : count / 2)
            : (k < 0 ? _selected : count - 1 - _selected);

        double f = Math.Clamp(S.CoverflowScalingFactor, 0.05, 1);
        double sideH = _nodes[_selected].H * fitSel * f;
        double sDesired = sideH / n.H;
        double hw = n.W * sDesired / 2;
        double maxHalf = Math.Max(40, (limit - halfSel) / (cos + sin * limit / camZ) / 2);
        if (hw > maxHalf) { sDesired *= maxHalf / hw; hw = maxHalf; }
        s = sDesired;

        var first = _nodes[(_selected + (k < 0 ? -1 : 1) + count) % count];
        double hw1 = Math.Min(first.W * (sideH / first.H) / 2, maxHalf);
        double inner1 = (halfSel + 12) * (camZ + hw1 * sin) / camZ;
        double innerMax = limit * (camZ - hw1 * sin) / camZ - 2 * hw1 * cos;
        double sideBySide = 2 * hw1 * cos + 8;
        double spacing = sideCount > 1
            ? Math.Min(sideBySide, Math.Max(Math.Max(1, S.CoverflowOffsetWidth), (innerMax - inner1) / (sideCount - 1)))
            : 0;
        double x = inner1 + (d - 1) * spacing + hw * cos;
        return new Pose
        {
            X = k < 0 ? -x : x, Y = yc, Z = 0,
            Angle = k < 0 ? S.CoverflowWindowAngle : -S.CoverflowWindowAngle, Pivot = 0, Scale = s,
            Opacity = d > 12 ? 0 : 1,
        };
    }

    private Pose TimelinePose(int i, int count, double yc)
    {
        int k = (i - _selected + count) % count;
        var n = _nodes[i];
        double f = Math.Clamp(S.TimelineScalingFactor, 0.05, 1);
        double step = S.TimelineScaleWithDistance ? Math.Sqrt(k) : k;
        double s = Fit(n) * (S.TimelineScaleWithDistance ? Math.Pow(f, k) : 1);
        double ang = S.TimelineAngle * Math.PI / 180;
        double d = S.TimelineDistance;
        double r = Math.Clamp(S.PreviewToMonitorRatio, 0.05, 1);
        double baseLeft = -r * _width / 2 + _width * 0.04;
        double baseTop = yc + r * _height / 2 - _height * 0.02;
        double left = baseLeft - d * Math.Cos(ang) * step;
        double top = baseTop + d * Math.Sin(ang) * step;
        return new Pose
        {
            X = left, Y = top - n.H * s / 2, Z = -k * 12,
            Angle = S.TimelineTiltAngle, Pivot = -0.5, Scale = s,
            Opacity = k > 10 ? 0 : 1,
        };
    }

    internal static double Ease(Easing e, double t)
    {
        const double c1 = 1.70158, c3 = c1 + 1;
        return e switch
        {
            Easing.Linear => t,
            Easing.EaseOutQuad => 1 - (1 - t) * (1 - t),
            Easing.EaseOutCubic => 1 - Math.Pow(1 - t, 3),
            Easing.EaseInOutCubic => t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2,
            Easing.EaseOutQuint => 1 - Math.Pow(1 - t, 5),
            Easing.EaseInOutQuint => t < 0.5 ? 16 * Math.Pow(t, 5) : 1 - Math.Pow(-2 * t + 2, 5) / 2,
            Easing.EaseOutExpo => t >= 1 ? 1 : 1 - Math.Pow(2, -10 * t),
            Easing.EaseOutBack => 1 + c3 * Math.Pow(t - 1, 3) + c1 * Math.Pow(t - 1, 2),
            Easing.EaseOutElastic => t is 0 or 1 ? t : Math.Pow(2, -10 * t) * Math.Sin((t * 10 - 0.75) * (2 * Math.PI / 3)) + 1,
            Easing.EaseOutBounce => Bounce(t),
            _ => t,
        };

        static double Bounce(double x)
        {
            const double n1 = 7.5625, d1 = 2.75;
            if (x < 1 / d1) return n1 * x * x;
            if (x < 2 / d1) return n1 * (x -= 1.5 / d1) * x + 0.75;
            if (x < 2.5 / d1) return n1 * (x -= 2.25 / d1) * x + 0.9375;
            return n1 * (x -= 2.625 / d1) * x + 0.984375;
        }
    }

    // ---------------------------------------------------------------- title and icon

    private void UpdateCaption()
    {
        string text = _selected >= 0 && _selected < _nodes.Count ? _nodes[_selected].Item.Title : "No windows on this monitor";
        // Drawn at the monitor's pixel density, shown at its DIP size: sharp at any scaling.
        double sc = _scale;
        BitmapSource? icon = null;
        if (_selected >= 0 && _selected < _nodes.Count && S.IconStyle != IconStyle.None)
        {
            var item = _nodes[_selected].Item;
            int want = (int)Math.Round((S.IconStyle == IconStyle.Overlay ? S.OverlayIconSize : 40) * sc);
            icon = WindowEnumerator.LargeIcon(item.Hwnd, item.Icon, want);
            if (Perf.Enabled) Perf.Log($"composition coverflow: icon {icon?.PixelWidth ?? 0} px for {want} px ({(item.Icon as BitmapSource)?.PixelWidth ?? 0} px from the window)");
        }
        bool classic = S.IconStyle == IconStyle.Classic && icon is not null;
        using var font = new Font("Segoe UI Variable Display Semibold", (float)(20 * sc), FontStyle.Regular, GraphicsUnit.Pixel);
        using var fallback = font.Name == "Segoe UI Variable Display Semibold" ? null : new Font("Segoe UI Semibold", (float)(20 * sc), FontStyle.Regular, GraphicsUnit.Pixel);
        var f = fallback ?? font;
        int iconPx = classic ? (int)Math.Round(40 * sc) : 0, gap = classic ? (int)Math.Round(14 * sc) : 0;
        int pad = (int)Math.Round(16 * sc);   // room for the shadow
        int maxText = (int)Math.Max(50, (_width - 200) * sc - iconPx - gap);
        Size measured;
        using (var g0 = Graphics.FromHwnd(IntPtr.Zero)) measured = Size.Ceiling(g0.MeasureString(text, f, maxText, StringFormat.GenericTypographic));
        int textW = Math.Min(maxText, measured.Width + 2), textH = Math.Max(measured.Height, 1);
        int w = pad * 2 + iconPx + gap + textW, h = pad * 2 + Math.Max(iconPx, textH);

        using var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            if (classic) using (var ib = ToGdi(icon!)) g.DrawImage(ib, pad, pad + (h - 2 * pad - iconPx) / 2, iconPx, iconPx);
            using var fmt = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            g.DrawString(text, f, Brushes.White, new RectangleF(pad + iconPx + gap, pad + (h - 2 * pad - textH) / 2f, textW, textH), fmt);
        }
        _titleSurface?.Dispose();
        _titleSurface = Upload(bmp);
        if (_titleSurface is not null)
        {
            var brush = _comp.CreateSurfaceBrush(_titleSurface);
            _title.Brush = brush;
            _title.Size = new Vector2((float)(w / sc), (float)(h / sc));
            double edge = _height * 0.08;
            double y = S.TitlePosition == TitlePosition.Top ? edge + S.VerticalOffset : _height - Math.Max(0, edge - S.VerticalOffset) - h / sc;
            _title.Offset = new Vector3((float)((_width - w / sc) / 2), (float)(y + pad / sc * (S.TitlePosition == TitlePosition.Top ? -1 : 1)), 0);
            _title.Shadow = _light ? null : _titleShadow;
        }

        _iconSurface?.Dispose();
        _iconSurface = null;
        _overlayIcon.Brush = null;
        if (S.IconStyle == IconStyle.Overlay && icon is not null && (_iconSurface = Upload(icon)) is not null)
        {
            var brush = _comp.CreateSurfaceBrush(_iconSurface);
            brush.Stretch = CompositionStretch.Uniform;
            _overlayIcon.Brush = brush;
            float size = (float)S.OverlayIconSize;
            _overlayIcon.Size = new Vector2(size, size);
            _overlayIcon.Offset = new Vector3((float)(_width / 2 - size / 2), (float)(_height / 2 - size / 2 + S.VerticalOffset), 0);
            _overlayIcon.Opacity = (float)S.OverlayIconOpacity;
        }
    }

    private static Bitmap ToGdi(BitmapSource src)
    {
        var s = src.Format == WpfPixelFormats.Pbgra32 ? src : new FormatConvertedBitmap(src, WpfPixelFormats.Pbgra32, null, 0);
        var b = new Bitmap(s.PixelWidth, s.PixelHeight, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        var data = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), System.Drawing.Imaging.ImageLockMode.WriteOnly, b.PixelFormat);
        try { s.CopyPixels(System.Windows.Int32Rect.Empty, data.Scan0, data.Stride * data.Height, data.Stride); }
        finally { b.UnlockBits(data); }
        return b;
    }

    // ---------------------------------------------------------------- input

    /// <summary>Which card is under a point (DIPs): the cards' final poses, projected like the scene.</summary>
    private int HitTest(double px, double py)
    {
        double cx = _width / 2, cy = _height / 2;
        foreach (var (n, i) in _nodes.Select((n, i) => (n, i)).OrderBy(t => Depth(t.i)))
        {
            var p = n.To;
            if (p.Opacity < 0.01) continue;
            double a = p.Angle * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a);
            double cpx = n.W / 2 + p.Pivot * n.W, cpy = n.H / 2;
            var quad = new (double x, double y)[4];
            int q = 0;
            foreach (var (u, v) in new[] { (0.0, 0.0), (n.W, 0.0), (n.W, n.H), (0.0, n.H) })
            {
                double lx = (u - cpx) * p.Scale, ly = (v - cpy) * p.Scale;
                double wx = cx + p.X + lx * cos, wy = cy - p.Y + ly, wz = p.Z - lx * sin;
                double k = _camZ / (_camZ - wz);
                quad[q++] = (cx + (wx - cx) * k, cy + (wy - cy) * k);
            }
            if (Inside(quad, px, py)) return i;
        }
        return -1;

        static bool Inside((double x, double y)[] poly, double x, double y)
        {
            bool inside = false;
            for (int i = 0, j = poly.Length - 1; i < poly.Length; j = i++)
                if ((poly[i].y > y) != (poly[j].y > y) && x < (poly[j].x - poly[i].x) * (y - poly[i].y) / (poly[j].y - poly[i].y) + poly[i].x)
                    inside = !inside;
            return inside;
        }
    }

    /// <summary>Client pixels; ignored until the cursor has actually left where it was when the view
    /// opened or the selection changed (Windows also sends a move when a window appears under it).</summary>
    private void OnMouseMove(int x, int y)
    {
        if (!_shown) return;
        if (!_mouseMoved)
        {
            if (Math.Abs(x - _mouseAnchor.X) + Math.Abs(y - _mouseAnchor.Y) <= 2)
            {
                if (Perf.Enabled) Perf.Log($"composition coverflow: still cursor at {x},{y} ignored");
                return;
            }
            _mouseMoved = true;
        }
        if (!_trackingLeave) _trackingLeave = _host.TrackLeave();
        SetHover(HitTest(x / _scale, y / _scale));
    }

    private void OnMouseLeave()
    {
        _trackingLeave = false;
        SetHover(-1);
    }

    /// <summary>Where card <paramref name="i"/>'s centre ends up on screen (DIPs).</summary>
    private (double x, double y) ProjectedCentre(int i)
    {
        var n = _nodes[i];
        var p = n.To;
        double cx = _width / 2, cy = _height / 2;
        double a = p.Angle * Math.PI / 180;
        double lx = (n.W / 2 - (n.W / 2 + p.Pivot * n.W)) * p.Scale;
        double wx = cx + p.X + lx * Math.Cos(a), wy = cy - p.Y, wz = p.Z - lx * Math.Sin(a);
        double k = _camZ / (_camZ - wz);
        return (cx + (wx - cx) * k, cy + (wy - cy) * k);
    }

    /// <summary>
    /// With a "demo-hover" file next to the settings: no real mouse input, the move handler is called
    /// directly. A move at the cursor's own spot (ignored), then onto the next card, then the
    /// background, then the next card again (the demo's Tab presses then take the border away).
    /// </summary>
    private void DemoHover()
    {
        int session = _session;
        Perf.Log("composition coverflow: hover demo");
        int step = 0;
        var t = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
        t.Tick += (_, _) =>
        {
            if (session != _session || _nodes.Count < 2) { t.Stop(); return; }
            int next = (_selected + 1) % _nodes.Count;
            var (cx, cy) = ProjectedCentre(next);
            switch (step++)
            {
                case 0: OnMouseMove(_mouseAnchor.X, _mouseAnchor.Y); break;
                case 1: OnMouseMove((int)(cx * _scale), (int)(cy * _scale)); break;
                case 2: OnMouseMove(2, 2); break;
                case 3: OnMouseMove((int)(cx * _scale), (int)(cy * _scale)); break;
                case 4: { var (sx, sy) = ProjectedCentre(_selected); OnMouseMove((int)(sx * _scale), (int)(sy * _scale)); break; }
                case 5: OnMouseMove((int)(cx * _scale), (int)(cy * _scale)); break;
                default: t.Stop(); break;
            }
            Perf.Log($"composition coverflow: hover demo step {step}: hover {_hover}, selected {_selected}");
        };
        t.Start();
    }

    private void OnClick(int x, int y)
    {
        int i = HitTest(x / _scale, y / _scale);
        if (i >= 0) ItemClicked?.Invoke(i);
        else CancelRequested?.Invoke();
    }

    /// <summary>The bare window the compositor draws into: no WPF, no redirection surface.</summary>
    private sealed class Host : Forms.NativeWindow
    {
        private readonly CompositionCoverflow _owner;
        private static readonly IntPtr Arrow = LoadCursor(IntPtr.Zero, (IntPtr)32512);

        public Host(CompositionCoverflow owner)
        {
            _owner = owner;
            CreateHandle(new Forms.CreateParams
            {
                Caption = "aestoys coverflow",
                Style = unchecked((int)0x80000000),   // WS_POPUP
                ExStyle = 0x00200000 /* NOREDIRECTIONBITMAP */ | 0x80 /* TOOLWINDOW */ | 0x08000000 /* NOACTIVATE */ | 0x8 /* TOPMOST */,
                X = -32000, Y = -32000, Width = 1, Height = 1,
            });
            int off = 1;
            Native.DwmSetWindowAttribute(Handle, Native.DWMWA_TRANSITIONS_FORCEDISABLED, ref off, 4);
        }

        protected override void WndProc(ref Forms.Message m)
        {
            switch (m.Msg)
            {
                case 0x21: m.Result = (IntPtr)3; return;                                   // WM_MOUSEACTIVATE: MA_NOACTIVATE
                case 0x20: SetCursor(Arrow); m.Result = (IntPtr)1; return;                 // WM_SETCURSOR
                case 0x202:                                                                // WM_LBUTTONUP
                    long lp = m.LParam.ToInt64();
                    _owner.OnClick((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF));
                    return;
                case 0x200:                                                                // WM_MOUSEMOVE
                    long mp = m.LParam.ToInt64();
                    _owner.OnMouseMove((short)(mp & 0xFFFF), (short)((mp >> 16) & 0xFFFF));
                    return;
                case 0x2A3: _owner.OnMouseLeave(); return;                                 // WM_MOUSELEAVE
                case 0x20A:                                                                // WM_MOUSEWHEEL
                    _owner.Scrolled?.Invoke((short)((m.WParam.ToInt64() >> 16) & 0xFFFF) > 0 ? -1 : 1);
                    return;
            }
            base.WndProc(ref m);
        }

        /// <summary>Asks for one WM_MOUSELEAVE when the cursor leaves the window (e.g. to another monitor).</summary>
        public bool TrackLeave()
        {
            var tme = new TRACKMOUSEEVENT { cbSize = Marshal.SizeOf<TRACKMOUSEEVENT>(), dwFlags = 2 /* TME_LEAVE */, hwndTrack = Handle };
            return TrackMouseEvent(ref tme);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TRACKMOUSEEVENT { public int cbSize; public uint dwFlags; public IntPtr hwndTrack; public uint dwHoverTime; }

        [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT tme);
        [DllImport("user32.dll")] private static extern IntPtr LoadCursor(IntPtr hInstance, IntPtr name);
        [DllImport("user32.dll")] private static extern IntPtr SetCursor(IntPtr cursor);
    }

    // ---------------------------------------------------------------- interop

    private void EnsureDispatcherQueue()
    {
        if (Windows.System.DispatcherQueue.GetForCurrentThread() is not null) return;
        var options = new DispatcherQueueOptions { Size = Marshal.SizeOf<DispatcherQueueOptions>(), ThreadType = 2 /* current */, ApartmentType = 2 /* STA */ };
        Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(options, out IntPtr controller));
        _queueController = Windows.System.DispatcherQueueController.FromAbi(controller);
        Marshal.Release(controller);
    }

    private static unsafe DesktopWindowTarget CreateTarget(Compositor comp, IntPtr hwnd)
    {
        IntPtr unk = ((IWinRTObject)comp).NativeObject.ThisPtr;
        var iid = new Guid("29E691FA-4567-4DCA-B319-D0F207EB6807");   // ICompositorDesktopInterop
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unk, in iid, out IntPtr interop));
        try
        {
            IntPtr result;
            var create = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr*, int>)(*(IntPtr**)interop)[3];
            Marshal.ThrowExceptionForHR(create(interop, hwnd, 1, &result));
            var target = DesktopWindowTarget.FromAbi(result);
            Marshal.Release(result);
            return target;
        }
        finally { Marshal.Release(interop); }
    }

    /// <summary>D3D11 device and the composition graphics device on it, made on first use.</summary>
    private unsafe void EnsureDevice()
    {
        if (_gfx is not null) return;
        long t0 = Perf.Now;
        int* levels = stackalloc int[] { 0xb000, 0xa100, 0xa000, 0x9300, 0x9200, 0x9100 };
        Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero, 1 /* HARDWARE */, IntPtr.Zero, 0x20 /* BGRA_SUPPORT */, levels, 6, 7, out _d3d, out _, out _d3dContext));
        // The compositor uses the device from its own thread too.
        var iidMt = new Guid("9B7E4E00-342C-4106-A19F-4F2704F689F0");   // ID3D10Multithread
        if (Marshal.QueryInterface(_d3d, in iidMt, out IntPtr mt) == 0)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)(*(IntPtr**)mt)[5])(mt, 1);   // SetMultithreadProtected(TRUE)
            Marshal.Release(mt);
        }
        IntPtr unk = ((IWinRTObject)_comp).NativeObject.ThisPtr;
        var iid = new Guid("25297D5C-3AD4-4C9C-B5CF-E36A38512330");   // ICompositorInterop
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unk, in iid, out IntPtr interop));
        try
        {
            IntPtr result;
            var create = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)(*(IntPtr**)interop)[5];   // CreateGraphicsDevice
            Marshal.ThrowExceptionForHR(create(interop, _d3d, &result));
            _gfx = CompositionGraphicsDevice.FromAbi(result);
            Marshal.Release(result);
        }
        finally { Marshal.Release(interop); }
        Perf.Log($"composition coverflow: D3D11 device in {Perf.Ms(t0):0.0} ms");
    }

    private CompositionDrawingSurface? Upload(BitmapSource src)
    {
        var s = src.Format == WpfPixelFormats.Pbgra32 ? src : new FormatConvertedBitmap(src, WpfPixelFormats.Pbgra32, null, 0);
        int w = s.PixelWidth, h = s.PixelHeight;
        var pixels = new byte[w * h * 4];
        s.CopyPixels(pixels, w * 4, 0);
        return Upload(pixels, w, h, w * 4);
    }

    private CompositionDrawingSurface? Upload(Bitmap bmp)
    {
        var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        try
        {
            var pixels = new byte[data.Stride * data.Height];
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            return Upload(pixels, bmp.Width, bmp.Height, data.Stride);
        }
        finally { bmp.UnlockBits(data); }
    }

    /// <summary>Copies premultiplied BGRA pixels into a new composition surface (straight into its texture).</summary>
    private unsafe CompositionDrawingSurface? Upload(byte[] pixels, int w, int h, int stride)
    {
        if (_gfx is null || w <= 0 || h <= 0) return null;
        var surface = _gfx.CreateDrawingSurface(new Windows.Foundation.Size(w, h), DirectXPixelFormat.B8G8R8A8UIntNormalized, DirectXAlphaMode.Premultiplied);
        IntPtr unk = ((IWinRTObject)surface).NativeObject.ThisPtr;
        var iid = new Guid("FD04E6E3-FE0C-4C3C-AB19-A07601A576EE");   // ICompositionDrawingSurfaceInterop
        if (Marshal.QueryInterface(unk, in iid, out IntPtr interop) != 0) { surface.Dispose(); return null; }
        try
        {
            var vt = *(IntPtr**)interop;
            var begin = (delegate* unmanaged[Stdcall]<IntPtr, Native.RECT*, Guid*, IntPtr*, Native.POINT*, int>)vt[3];
            var end = (delegate* unmanaged[Stdcall]<IntPtr, int>)vt[4];
            var texIid = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");   // ID3D11Texture2D
            IntPtr tex; Native.POINT off;
            int hr = begin(interop, null, &texIid, &tex, &off);
            if (hr != 0) { Perf.Log($"composition coverflow: BeginDraw failed {hr:X}"); surface.Dispose(); return null; }
            try
            {
                var box = stackalloc uint[6] { (uint)off.X, (uint)off.Y, 0, (uint)(off.X + w), (uint)(off.Y + h), 1 };
                var update = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint*, byte*, uint, uint, void>)(*(IntPtr**)_d3dContext)[48];   // UpdateSubresource
                fixed (byte* p = pixels) update(_d3dContext, tex, 0, box, p, (uint)stride, 0);
            }
            finally { Marshal.Release(tex); end(interop); }
        }
        finally { Marshal.Release(interop); }
        return surface;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions { public int Size, ThreadType, ApartmentType; }

    [DllImport("CoreMessaging.dll")] private static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out IntPtr controller);
    [DllImport("d3d11.dll")] private static extern unsafe int D3D11CreateDevice(IntPtr adapter, int type, IntPtr software, uint flags, int* levels, uint count, uint sdk, out IntPtr device, out int level, out IntPtr context);
}
