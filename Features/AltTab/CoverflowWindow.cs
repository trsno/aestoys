using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using System.Windows.Threading;
using Aestoys.Interop;
using Aestoys.Services;

namespace Aestoys.Features.AltTab;

/// <summary>
/// Full-monitor 3D switcher with two layouts, modeled on the GNOME CoverflowAltTab extension:
/// Coverflow (selected window flat in the middle, the rest tilted to the sides) and
/// Timeline (windows stacked diagonally into the distance).
/// </summary>
internal sealed class CoverflowWindow : Window, ISwitcherView
{
    public event Action<int>? ItemClicked;
    public event Action? CancelRequested;
    public event Action<int>? Scrolled;

    private struct Pose
    {
        public double X, Y, Z, Angle, Pivot, Scale, Opacity;
        public static Pose Lerp(Pose a, Pose b, double t) => new()
        {
            X = a.X + (b.X - a.X) * t, Y = a.Y + (b.Y - a.Y) * t, Z = a.Z + (b.Z - a.Z) * t,
            Angle = a.Angle + (b.Angle - a.Angle) * t, Pivot = a.Pivot + (b.Pivot - a.Pivot) * t,
            Scale = a.Scale + (b.Scale - a.Scale) * t, Opacity = a.Opacity + (b.Opacity - a.Opacity) * t,
        };
    }

    private sealed class Node
    {
        public required SwitchItem Item;
        public required ModelVisual3D Visual;
        public required ImageBrush Brush;
        public required TranslateTransform3D PivotShift, Position;
        public required ScaleTransform3D ScaleT;
        public required AxisAngleRotation3D Rotation;
        public required GeometryModel3D Model;
        public double W, H;
        public Pose From, To, Cur;
        public double Duration;
        public bool InScene;
    }

    private readonly Grid _root = new();
    private readonly Rectangle _dim = new() { Fill = Brushes.Black };
    private readonly Viewport3D _viewport = new() { ClipToBounds = false };
    private readonly ModelVisual3D _scene = new();
    private readonly PerspectiveCamera _camera = new() { FieldOfView = 50, NearPlaneDistance = 1 };
    private readonly StackPanel _titlePanel = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Image _titleIcon = new() { Width = 40, Height = 40, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _title = new()
    {
        Foreground = Brushes.White, FontSize = 20, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
    };
    private readonly DropShadowEffect _titleShadow = new() { BlurRadius = 12, ShadowDepth = 0, Opacity = 0.9 };
    private readonly Image _overlayIcon = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };

    private readonly List<Node> _nodes = new();

    // Accent-coloured border around the selected window, with a gap between it and the window.
    private const double FrameThickness = 3, FrameGap = 7;   // on screen, in DIPs
    private readonly ModelVisual3D _frame = new();
    private Node? _frameOwner;
    private Color _accent = Color.FromRgb(0x4C, 0xC2, 0xFF);
    private readonly Random _rng = new();
    private IntPtr _hwnd;
    private int _selected;
    private long _animStart;
    private bool _animating;
    private volatile int _session;
    private double _scale = 1;

    private static CoverflowSettings S => App.Settings.Coverflow;
    public bool IsShown => IsVisible;

    public CoverflowWindow()
    {
        Title = "aestoys coverflow";
        // Icons are drawn smaller than their 256 px source: smooth downscaling (WPF's default is bilinear).
        RenderOptions.SetBitmapScalingMode(_titleIcon, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(_overlayIcon, BitmapScalingMode.HighQuality);
        WindowStyle = WindowStyle.None;
        // Not a layered window (AllowsTransparency): a full-monitor layered window is copied back
        // from the GPU on every frame, which is what made the animation stutter on big screens.
        // Instead DWM composes the window's own alpha (see SourceInitialized).
        AllowsTransparency = false;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = false;
        Focusable = false;

        _viewport.Camera = _camera;
        _viewport.Children.Add(new ModelVisual3D { Content = new AmbientLight(Colors.White) });
        _viewport.Children.Add(_scene);

        _titlePanel.Children.Add(_titleIcon);
        _titlePanel.Children.Add(_title);
        _titlePanel.IsHitTestVisible = false;

        _root.Children.Add(_dim);
        _root.Children.Add(_viewport);
        _root.Children.Add(_overlayIcon);
        _root.Children.Add(_titlePanel);
        _root.Background = Brushes.Transparent; // so background clicks are caught
        Content = _root;

        _root.MouseLeftButtonUp += OnClick;
        _root.MouseWheel += (_, e) => Scrolled?.Invoke(e.Delta > 0 ? -1 : 1);

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW));
            if (HwndSource.FromHwnd(_hwnd) is { CompositionTarget: { } target }) target.BackgroundColor = Colors.Transparent;
            var margins = new Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            Native.DwmExtendFrameIntoClientArea(_hwnd, ref margins);
            int off = 1;
            Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_TRANSITIONS_FORCEDISABLED, ref off, 4);
            Cloak(true);   // stays hidden from DWM until a frame for the current session is drawn
        };
    }

    // ---------------------------------------------------------------- show / hide

    // ---------------------------------------------------------------- effects vs. CPU load
    //
    // Measured on this laptop's integrated GPU with every core busy: the background blur, the 3D
    // view's edge smoothing (multisampling) and the title's shadow together turned ~5.5 dropped
    // frames per open into ~1. At idle they cost next to nothing. So "Automatic" keeps them unless
    // the PC is busy, decided once per open (never mid-animation):
    //  - busy: all cores more than 60 % in use since Alt+Tab was pressed (stays light until < 45 %),
    //  - or the last full-quality open stuttered anyway (a game, the GPU busy): light for 30 s.

    /// <summary>Demo A/B: force a mode on this run (null: the setting).</summary>
    internal static CoverflowPerformance? DemoForce;

    private const double BusyOn = 0.60, BusyOff = 0.45;
    private const int StutterFrames = 3;          // slow frames in one full-quality open
    private const long StutterHoldMs = 30_000;
    private static bool _wasBusy;
    private static long _lightUntil;
    private bool _light;                          // this open runs without the costly effects
    private int _stutters;

    private bool ChooseLight()
    {
        var mode = DemoForce ?? S.Performance;
        if (mode != CoverflowPerformance.Auto)
        {
            Perf.Log($"  effects: {(mode == CoverflowPerformance.Speed ? "light" : "full")} ({mode})");
            return mode == CoverflowPerformance.Speed;
        }
        double? cpu = CpuLoad.SinceMark();
        if (cpu is { } c) _wasBusy = c > (_wasBusy ? BusyOff : BusyOn);
        bool hold = Environment.TickCount64 < _lightUntil;
        bool light = _wasBusy || hold;
        Perf.Log($"  effects: {(light ? "light" : "full")}, cpu {(cpu is { } x ? $"{x:P0}" : "n/a")}{(hold ? ", holding after a stutter" : "")}");
        return light;
    }

    /// <summary>Background blur, edge smoothing and the title's shadow: on, or off while busy.</summary>
    private void ApplyEffects()
    {
        Native.SetBlurBehind(_hwnd, S.BlurBackground && !_light);
        RenderOptions.SetEdgeMode(_viewport, _light ? EdgeMode.Aliased : EdgeMode.Unspecified);
        _title.Effect = _light ? null : _titleShadow;
    }

    public void ShowOn(IntPtr monitor, IReadOnlyList<SwitchItem> items, int index)
    {
        _session++;
        StopAnimation();
        _textures.Clear();
        ClearScene();

        var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        Native.GetMonitorInfo(monitor, ref mi);
        var mon = mi.rcMonitor;
        _scale = Native.GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 ? dpi / 96.0 : 1.0;

        long t0 = Perf.Now;
        _showStart = t0;
        _frameIndex = 0;
        _note = "open";
        Perf.Log($"show: target {mon.Left},{mon.Top} {mon.Width}x{mon.Height} scale {_scale}");
        LogState("before");
        _debugFrames = 10;

        // Everything up to the first new frame happens cloaked: moving to another monitor changes
        // the DPI (WPF re-lays out and re-renders, 50-150 ms), and the window would otherwise show
        // the last session's picture at the old place and size before jumping.
        bool reopen = IsVisible;
        if (_hwnd == IntPtr.Zero) _hwnd = new WindowInteropHelper(this).EnsureHandle();
        if (!reopen) Cloak(true);
        Native.SetWindowPos(_hwnd, IntPtr.Zero, mon.Left, mon.Top, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        if (!reopen) Show();
        LogState("after Show");
        if (!reopen) { _light = ChooseLight(); _stutters = 0; }
        _paceHz = FrameStats.RefreshRate(monitor);
        bool pace = !System.IO.File.Exists(System.IO.Path.Combine(AppSettings.Dir, "no-pacing"));
        if (pace) _pacer.Start(monitor, _paceHz); else _pacer.Stop();
        _pacedCount = 0; _paceOn = _paceMissed = _paceLate = 0;
        // Above 100 Hz the integrated GPU can't draw the full-screen 3D scene every refresh, so it
        // alternated between full and half rate; every second refresh is steady instead.
        _paceDiv = _paceHz > 100 ? 2 : 1;
        if (!reopen && FrameStats.Wanted)
        {
            int hz = _paceHz;
            int clockHz = FrameStats.RefreshRate(Native.MonitorFromPoint(default, 1 /* MONITOR_DEFAULTTOPRIMARY */));
            (_stats ??= new FrameStats(Dispatcher)).Start($"{mon.Width}x{mon.Height} @ {hz} Hz{(_light ? " light" : "")}", 1000.0 / Math.Max(1, clockHz));
        }
        ApplyEffects();
        Native.SetWindowPos(_hwnd, IntPtr.Zero, mon.Left, mon.Top, mon.Width, mon.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (Math.Abs(dip - _scale) > 0.001) Perf.Log($"  dpi mismatch: wpf {dip} monitor {_scale}");
        _scale = dip;
        Width = mon.Width / _scale;
        Height = mon.Height / _scale;
        UpdateLayout();
        LogState($"placed {Perf.Ms(t0):0.0} ms");

        _dim.Opacity = Math.Clamp(S.DimFactor, 0, 1) * 0.85;
        if (_light && S.BlurBackground) _dim.Opacity = Math.Min(0.9, _dim.Opacity + 0.15);   // stands in for the blur
        double w = Width, h = Height;
        _camera.Position = new Point3D(0, 0, w / 2 / Math.Tan(25 * Math.PI / 180));
        _camera.LookDirection = new Vector3D(0, 0, -1);
        _camera.UpDirection = new Vector3D(0, 1, 0);
        _camera.FarPlaneDistance = _camera.Position.Z * 30;

        _titlePanel.VerticalAlignment = S.TitlePosition == TitlePosition.Top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        double edge = h * 0.08;
        _titlePanel.Margin = S.TitlePosition == TitlePosition.Top
            ? new Thickness(0, edge + S.VerticalOffset, 0, 0)
            : new Thickness(0, 0, 0, Math.Max(0, edge - S.VerticalOffset));
        _title.MaxWidth = w - 200;
        _titleIcon.Visibility = S.IconStyle == IconStyle.Classic ? Visibility.Visible : Visibility.Collapsed;
        _overlayIcon.Visibility = S.IconStyle == IconStyle.Overlay ? Visibility.Visible : Visibility.Collapsed;
        _overlayIcon.Width = _overlayIcon.Height = S.OverlayIconSize;
        _overlayIcon.Opacity = S.OverlayIconOpacity;
        _overlayIcon.Margin = new Thickness(0, 2 * S.VerticalOffset, 0, 0);

        long b0 = Perf.Now;
        WindowCapture.Prune();
        _accent = Accent();
        double tPrune = Perf.Ms(b0);
        foreach (var item in items)
        {
            long n0 = Perf.Now;
            _nodes.Add(CreateNode(item));
            if (Perf.Ms(n0) > 15) Perf.Log($"  slow node {Perf.Ms(n0):0.0} ms: {item.Title}");
        }
        double tNodes = Perf.Ms(b0) - tPrune;

        _selected = index < 0 ? 0 : index;
        long l0 = Perf.Now;
        Layout(initial: true);
        if (Perf.Enabled) Perf.Log($"  build: prune+accent {tPrune:0.0}, nodes {tNodes:0.0}, layout {Perf.Ms(l0):0.0} ms");
        UpdateCaption();
        if (!reopen) _uncloakIn = 3;   // once two real frames have been drawn
        StartAnimation();
        LogState($"built {Perf.Ms(t0):0.0} ms");

        StartCaptures(mon);
    }

    /// <summary>
    /// Refreshes the snapshots on two worker threads, nearest to the selection first, so the UI
    /// thread (animation and the keyboard hook) never waits on PrintWindow.
    /// </summary>
    private void StartCaptures(Native.RECT mon)
    {
        int session = _session;
        // Textures bigger than the selected window is drawn at only cost time.
        double r = Math.Clamp(S.PreviewToMonitorRatio, 0.05, 1);
        int maxSide = (int)Math.Clamp(Math.Max(mon.Width, mon.Height) * r * 1.15, 480, 1600);
        var queue = new System.Collections.Concurrent.ConcurrentQueue<(Node node, IntPtr hwnd)>(
            _nodes.Select((n, i) => (n, i))
                  .Where(t => t.n.To.Opacity > 0)
                  .OrderBy(t => Math.Min(Math.Abs(t.i - _selected), _nodes.Count - Math.Abs(t.i - _selected)))
                  .Select(t => (t.n, t.n.Item.Hwnd)));
        long start = Perf.Now;
        int pending = queue.Count;
        for (int w = 0; w < 2; w++)
        {
            System.Threading.Tasks.Task.Run(() =>
            {
                while (session == _session && queue.TryDequeue(out var job))
                {
                    long c0 = Perf.Now;
                    var bmp = WindowCapture.Capture(job.hwnd, maxSide);
                    Perf.Log($"capture {Perf.Ms(c0):0.0} ms (worker) {(bmp is null ? "none" : $"{bmp.PixelWidth}x{bmp.PixelHeight}")}");
                    if (bmp is not null)
                        Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
                        {
                            if (session != _session) return;
                            _textures.Enqueue((job.node, bmp));
                            StartAnimation();   // the frame loop uploads them one per frame
                        });
                    if (System.Threading.Interlocked.Decrement(ref pending) == 0) Perf.Log($"all captures done after {Perf.Ms(start):0.0} ms");
                }
            });
        }
    }

    public void Select(int index)
    {
        if (_nodes.Count == 0) return;
        _note += " select";
        _selected = index;
        Layout(initial: false);
        UpdateCaption();
    }

    public void HideView()
    {
        if (_stutters >= StutterFrames && S.Performance == CoverflowPerformance.Auto)
        {
            _lightUntil = Environment.TickCount64 + StutterHoldMs;
            Perf.Log($"  {_stutters} stutters at full quality: light effects for the next {StutterHoldMs / 1000} s");
        }
        _stutters = 0;
        string gaps = "";
        if (_missGaps.Count > 0)
        {
            _missGaps.Sort();
            double period = 1000.0 * _paceDiv / Math.Max(1, _paceHz);
            gaps = $"; before a miss WPF's previous call was {_missGaps[_missGaps.Count / 2]:0.0} ms earlier (median, max {_missGaps[^1]:0.0}), " +
                   $"{_missGaps.Count(g => g > period * 1.5)} of {_missGaps.Count} longer than 1.5 refreshes";
            _missGaps.Clear();
        }
        _stats?.Stop(_pacer.Active ? $", paced to {_paceHz / _paceDiv} Hz: {_paceOn} on time, {_paceMissed} refreshes missed, {_paceLate} late{gaps}" : ", not paced");
        _pacer.Stop();
        _session++;
        StopAnimation();
        FlushFrameStats();
        LogState("hide");
        // Cloak first: hiding is then instant, and the stale scene is never shown again.
        Cloak(true);
        _uncloakIn = 0;
        _textures.Clear();
        Hide();
        ClearScene();
    }

    /// <summary>
    /// WPF frees the graphics memory of a closed window only when it next draws something; with no
    /// other aestoys window on screen that never happens. So this draws a few frames of a 1x1
    /// window that DWM keeps invisible (cloaked), then closes it.
    /// </summary>
    internal static void PumpRender()
    {
        var content = new Border { Background = Brushes.Black };
        var w = new Window
        {
            Width = 1, Height = 1, Left = -32000, Top = -32000, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, ShowActivated = false, Content = content,
        };
        w.SourceInitialized += (_, _) =>
        {
            var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            int cloak = 1;
            Native.DwmSetWindowAttribute(h, Native.DWMWA_CLOAK, ref cloak, 4);
            long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
        };
        int frames = 0;
        EventHandler? tick = null;
        tick = (_, _) =>
        {
            content.Background = frames % 2 == 0 ? Brushes.Black : Brushes.Gray;   // something to draw
            if (++frames < 6) return;
            CompositionTarget.Rendering -= tick;
            w.Close();
        };
        w.Show();
        CompositionTarget.Rendering += tick;
    }

    public void CloseView()
    {
        HideView();
        Close();
    }

    private void Cloak(bool on)
    {
        if (_hwnd == IntPtr.Zero) return;
        int v = on ? 1 : 0;
        Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_CLOAK, ref v, 4);
    }

    private void ClearScene()
    {
        DetachFrame();
        _scene.Children.Clear();
        _nodes.Clear();
        _title.Text = string.Empty;
    }

    private void UpdateCaption()
    {
        if (_selected < 0 || _selected >= _nodes.Count) { _title.Text = "No windows on this monitor"; _titleIcon.Source = null; _overlayIcon.Source = null; return; }
        var item = _nodes[_selected].Item;
        _title.Text = item.Title;
        // The window's own icon is 32-48 px; at 40-200+ px it looked blurry. The app's 256 px icon
        // (WindowEnumerator.LargeIcon) is used when the window's is smaller than drawn.
        int want = (int)Math.Round((S.IconStyle == IconStyle.Overlay ? S.OverlayIconSize : 40) * _scale);
        ImageSource? icon = S.IconStyle == IconStyle.None ? item.Icon : WindowEnumerator.LargeIcon(item.Hwnd, item.Icon, want) ?? item.Icon;
        _titleIcon.Source = icon;
        _overlayIcon.Source = icon;
    }

    // ---------------------------------------------------------------- scene

    private Node CreateNode(SwitchItem item)
    {
        // Natural size in DIPs, from the visible frame (or restore position when minimized).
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

        var mesh = new MeshGeometry3D
        {
            Positions = new Point3DCollection { new(-w / 2, -h / 2, 0), new(w / 2, -h / 2, 0), new(w / 2, h / 2, 0), new(-w / 2, h / 2, 0) },
            TextureCoordinates = new PointCollection { new(0, 1), new(1, 1), new(1, 0), new(0, 0) },
            TriangleIndices = new Int32Collection { 0, 1, 2, 0, 2, 3 },
        };
        mesh.Freeze();
        var brush = new ImageBrush(WindowCapture.Cached(item.Hwnd, w / h) ?? WindowCapture.Placeholder(item, w / h)) { Stretch = Stretch.Fill };
        var material = new DiffuseMaterial(brush);
        var pivot = new TranslateTransform3D();
        var scale = new ScaleTransform3D();
        var rot = new AxisAngleRotation3D(new Vector3D(0, 1, 0), 0);
        var pos = new TranslateTransform3D();
        var group = new Transform3DGroup();
        group.Children.Add(pivot);
        group.Children.Add(scale);
        group.Children.Add(new RotateTransform3D(rot));
        group.Children.Add(pos);
        var model = new GeometryModel3D(mesh, material) { BackMaterial = material };
        return new Node
        {
            Item = item, Visual = new ModelVisual3D { Content = model, Transform = group }, Brush = brush, Model = model,
            PivotShift = pivot, ScaleT = scale, Rotation = rot, Position = pos, W = w, H = h,
        };
    }

    private double Fit(Node n)
    {
        double r = Math.Clamp(S.PreviewToMonitorRatio, 0.05, 1);
        return Math.Min(Math.Min(r * Width / n.W, r * Height / n.H), 1.5);
    }

    private void Layout(bool initial)
    {
        int count = _nodes.Count;
        if (count == 0) return;
        double yc = -S.VerticalOffset;

        for (int i = 0; i < count; i++)
        {
            var n = _nodes[i];
            var to = S.Style == CoverflowStyle.Timeline ? TimelinePose(i, count, yc) : CoverflowPose(i, count, yc);

            n.From = initial ? to with { Scale = to.Scale * 0.85, Opacity = 0 } : n.Cur;
            if (initial) n.Cur = n.From;
            n.To = to;
            n.Duration = Math.Max(0.01, S.AnimationTime) * (S.RandomizeAnimationTimes ? 0.5 + _rng.NextDouble() * 0.5 : 1);
        }
        _settled = false;
        _animStart = 0;   // the clock starts on the next frame, so a slow layout can't eat into the animation
        StartAnimation();
        AttachFrame();
        Apply(0);
        SortScene();
    }

    private static Color Accent()
    {
        if (Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", null) is int abgr)
            return Color.FromRgb((byte)(abgr & 0xFF), (byte)((abgr >> 8) & 0xFF), (byte)((abgr >> 16) & 0xFF));
        return Color.FromRgb(0x4C, 0xC2, 0xFF);
    }

    private void DetachFrame()
    {
        _frameOwner?.Visual.Children.Remove(_frame);
        _frameOwner = null;
    }

    /// <summary>
    /// Puts the border on the selected window. It is a child of that window's visual, so it moves
    /// with it; its size is worked out from the scale the window ends up at, so the line and the
    /// gap come out at a fixed on-screen width.
    /// </summary>
    private void AttachFrame()
    {
        DetachFrame();
        if (_selected < 0 || _selected >= _nodes.Count) return;
        var n = _nodes[_selected];
        double s = Math.Max(0.01, n.To.Scale);
        double t = FrameThickness / s, g = (FrameGap + FrameThickness) / s;
        double fw = n.W + 2 * g, fh = n.H + 2 * g;
        double corner = Math.Max(8, Math.Min(n.W, n.H) * 0.02) + FrameGap / s;

        var mesh = new MeshGeometry3D
        {
            Positions = new Point3DCollection { new(-fw / 2, -fh / 2, -1), new(fw / 2, -fh / 2, -1), new(fw / 2, fh / 2, -1), new(-fw / 2, fh / 2, -1) },
            TextureCoordinates = new PointCollection { new(0, 1), new(1, 1), new(1, 0), new(0, 0) },
            TriangleIndices = new Int32Collection { 0, 1, 2, 0, 2, 3 },
        };
        mesh.Freeze();
        var pen = new Pen(new SolidColorBrush(_accent), t);
        pen.Freeze();
        var drawing = new GeometryDrawing(null, pen, new RectangleGeometry(new Rect(t / 2, t / 2, fw - t, fh - t), corner, corner));
        var brush = new DrawingBrush(drawing) { Viewbox = new Rect(0, 0, fw, fh), ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
        var material = new DiffuseMaterial(brush);
        _frame.Content = new GeometryModel3D(mesh, material) { BackMaterial = material };
        _frameBrush = brush;
        n.Visual.Children.Add(_frame);
        _frameOwner = n;
    }

    private DrawingBrush? _frameBrush;

    /// <summary>
    /// WPF draws 3D models in the order they were added and doesn't sort transparent ones, so the
    /// rounded (transparent) corners would cut holes into windows drawn after them. Draw back to
    /// front: the windows furthest from the selection first, the selected one last.
    /// </summary>
    private void SortScene()
    {
        var order = _nodes.Select((n, i) => (n, depth: Depth(i))).Where(t => t.n.InScene)
                          .OrderByDescending(t => t.depth).Select(t => t.n).ToList();
        for (int pos = 0; pos < order.Count; pos++)
        {
            int at = _scene.Children.IndexOf(order[pos].Visual);
            if (at != pos) { _scene.Children.RemoveAt(at); _scene.Children.Insert(pos, order[pos].Visual); }
        }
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

        // Classic coverflow: every side window has the same size and the same tilt (outer edge
        // toward the viewer, inner edge away). The first one sits right next to the selected
        // window; the rest follow side by side while there is room and only start to overlap
        // ("stack spacing") when a side holds more windows than fit on screen.
        int d = Math.Abs(k);
        double camZ = _camera.Position.Z;
        double a = Math.Clamp(S.CoverflowWindowAngle, 0, 89) * Math.PI / 180;
        double cos = Math.Cos(a), sin = Math.Sin(a);
        double halfSel = _nodes[_selected].W * fitSel / 2;
        double limit = Width / 2 - Width * 0.02;   // outer edges stay on screen
        int sideCount = S.LoopingMethod == LoopingMethod.Carousel
            ? (k < 0 ? (count - 1) / 2 : count / 2)
            : (k < 0 ? _selected : count - 1 - _selected);

        // Same scale for all side windows: the selected window's fit times the scaling factor,
        // capped so a tilted window's outer edge can't run off the screen.
        double f = Math.Clamp(S.CoverflowScalingFactor, 0.05, 1);
        double sideH = _nodes[_selected].H * fitSel * f;              // common height
        double sDesired = sideH / n.H;
        double hw = n.W * sDesired / 2;                               // half width of this window
        double maxHalf = Math.Max(40, (limit - halfSel) / (cos + sin * limit / camZ) / 2);
        if (hw > maxHalf) { sDesired *= maxHalf / hw; hw = maxHalf; }
        s = sDesired;

        // Windows are lined up by their inner edges so a wider window further back can't poke
        // out in front of a narrower one. The inner edge sits back at z = -hw·sin, so perspective
        // pulls it toward the centre; correct for that so it lands just outside the selected window.
        var first = _nodes[(_selected + (k < 0 ? -1 : 1) + count) % count];
        double hw1 = Math.Min(first.W * (sideH / first.H) / 2, maxHalf);
        double inner1 = (halfSel + 12) * (camZ + hw1 * sin) / camZ;
        // Furthest inner edge that still keeps a window's outer edge on screen.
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

        // Windows are anchored by their top-left corner (like the GNOME extension), so the
        // ones behind peek out up and to the left of the selected window.
        // The anchor is a fixed box (monitor size × ratio) centred on screen, independent of
        // which window is selected, so the stack stays put while windows move through it.
        double r = Math.Clamp(S.PreviewToMonitorRatio, 0.05, 1);
        double baseLeft = -r * Width / 2 + Width * 0.04;
        double baseTop = yc + r * Height / 2 - Height * 0.02;
        double left = baseLeft - d * Math.Cos(ang) * step;
        double top = baseTop + d * Math.Sin(ang) * step;
        return new Pose
        {
            // Pivot on the left edge and tilt the right edge away, so no window pokes
            // forward through the ones in front of it.
            X = left,
            Y = top - n.H * s / 2,
            Z = -k * 12,
            Angle = S.TimelineTiltAngle, Pivot = -0.5, Scale = s,
            Opacity = k > 10 ? 0 : 1,
        };
    }

    // ---------------------------------------------------------------- animation

    private void StartAnimation()
    {
        if (_animating) return;
        _animating = true;
        CompositionTarget.Rendering += OnFrame;
    }

    private void StopAnimation()
    {
        if (!_animating) return;
        _animating = false;
        _lastFrame = 0;
        _stats?.Pause();
        _pacedCount = 0;   // refreshes while nothing moves aren't missed ones
        _lastPaceCall = 0;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        // Rendering can fire several times for one frame (e.g. right after a layout); only real
        // frames count, or the window is uncloaked before its first picture is on screen.
        // When paced, WPF's frame time stops advancing while nothing changes, so those repeated
        // calls still have to look for a new refresh of the monitor (once the window is on screen).
        bool fresh = true;
        if (e is RenderingEventArgs r)
        {
            if (r.RenderingTime == _lastRenderingTime) fresh = false;
            else { _lastRenderingTime = r.RenderingTime; _stats?.Frame(r.RenderingTime); }
        }
        if (!fresh && !(_pacer.Active && _uncloakIn == 0)) return;
        long now = Perf.Now;
        if (fresh) FrameBookkeeping(now);
        ActOnFrame(now);
    }

    private void FrameBookkeeping(long now)
    {
        if (_lastFrame != 0)
        {
            double dt = (now - _lastFrame) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            // Two or more missed refreshes, not caused by a texture upload or the first frames: a stutter.
            if (dt > 34 && !_uploaded && _frameIndex > 2 && !_light) _stutters++;
            if (Perf.Enabled)
            {
                _frames++; _maxFrame = Math.Max(_maxFrame, dt);
                if (dt > 20) { _slowFrames++; Perf.Log($"  slow frame {dt:0.0} ms, frame #{_frameIndex}, after:{_note}"); }
            }
        }
        _lastFrame = now;
        _frameIndex++;
        _uploaded = false;
        if (Perf.Enabled) _note = "";
        if (_debugFrames > 0) _debugFrames--;
        if (_uncloakIn > 0 && --_uncloakIn == 0)
        {
            Cloak(false);
            _note += " uncloak";
            Perf.Log($"  on screen {Perf.Ms(_showStart):0.0} ms after ShowOn, " +
                     (_pacer.Active ? $"paced since {(_pacer.FirstAt - _showStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0.0} ms" : "not paced yet"));
        }
    }

    private void ActOnFrame(long now)
    {
        // Pacing: move only once the monitor the switcher is on has started a new refresh, to where
        // things should be when that frame is shown (see VBlankPacer). Between those, nothing changes
        // and WPF draws nothing.
        long animNow = now;
        if (_pacer.Active)
        {
            var (vblanks, at) = _pacer.Latest;
            long sinceCall = _lastPaceCall == 0 ? 0 : now - _lastPaceCall;
            _lastPaceCall = now;
            int count = vblanks / _paceDiv;
            if (count == _pacedCount) return;
            if (_pacedCount != 0)
            {
                int d = count - _pacedCount;
                if (d == 1) _paceOn++;
                else
                {
                    _paceMissed += d - 1;
                    // Diagnosis: was WPF late to call (gap > a refresh), or did it call in time?
                    if (_stats is not null) _missGaps.Add(sinceCall * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                }
                if (now - at > _pacer.Period / 2) _paceLate++;
            }
            _pacedCount = count;
            animNow = at + _pacer.Period;
        }

        // New snapshots wait until the windows stop moving (an upload of a few MB can stall a frame
        // by 50-80 ms on integrated graphics, which shows as a hitch mid-animation), then go in
        // one per frame. The last snapshot from the cache covers the wait.
        if (_textures.Count > 0 && _settled)
        {
            var (node, bmp) = _textures.Dequeue();
            node.Brush.ImageSource = bmp;
            _uploaded = true;
            if (Perf.Enabled) _note += $" upload {bmp.PixelWidth}x{bmp.PixelHeight}";
        }

        // The opening animation starts once the window is actually on screen.
        if (_animStart == 0 && _uncloakIn == 0) _animStart = animNow;
        bool done = Apply(_animStart == 0 ? 0 : Math.Max(0, animNow - _animStart) / (double)System.Diagnostics.Stopwatch.Frequency);
        _settled = done && _uncloakIn == 0;
        if (done && _uncloakIn == 0 && _textures.Count == 0) StopAnimation();
    }

    private readonly Queue<(Node node, BitmapSource bmp)> _textures = new();
    private int _uncloakIn;
    private FrameStats? _stats;
    private readonly VBlankPacer _pacer = new();
    private long _lastPaceCall;
    private readonly List<double> _missGaps = new();
    private int _paceHz, _paceDiv = 1, _pacedCount, _paceOn, _paceMissed, _paceLate;
    private bool _settled;
    private TimeSpan _lastRenderingTime;

    private long _lastFrame, _showStart;
    private bool _uploaded;
    private int _frameIndex;
    private string _note = "";
    private int _debugFrames;

    private void LogState(string tag)
    {
        if (!Perf.Enabled || _hwnd == IntPtr.Zero) return;
        Native.GetWindowRect(_hwnd, out var r);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        Native.DwmGetWindowAttribute(_hwnd, Native.DWMWA_CLOAKED, out int cloaked, 4);
        Perf.Log($"  {tag}: cloaked {cloaked} rect {r.Left},{r.Top} {r.Width}x{r.Height} wpfDpi {dpi} size {Width:0}x{Height:0} actual {ActualWidth:0}x{ActualHeight:0} vis {IsVisible} op {Opacity}");
    }
    private int _frames, _slowFrames;
    private double _maxFrame;

    private void FlushFrameStats()
    {
        if (_frames > 0) Perf.Log($"frames {_frames}, max {_maxFrame:0.0} ms, >20ms {_slowFrames}");
        if (Perf.Enabled)
        {
            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            Perf.Log($"  tier {RenderCapability.Tier >> 16}, managed {GC.GetTotalMemory(false) / 1048576} MB, private {proc.PrivateMemorySize64 / 1048576} MB, cache {WindowCapture.CacheBytes / 1048576} MB in {WindowCapture.CacheCount}");
        }
        _frames = _slowFrames = 0; _maxFrame = 0; _lastFrame = 0;
    }

    /// <summary>Advances all nodes; returns true when every animation has finished.</summary>
    private bool Apply(double elapsed)
    {
        bool done = true, resort = false;
        foreach (var n in _nodes)
        {
            double t = Math.Min(1, elapsed / n.Duration);
            if (t < 1) done = false;
            n.Cur = Pose.Lerp(n.From, n.To, Ease(S.Easing, t));
            var p = n.Cur;

            n.PivotShift.OffsetX = -p.Pivot * n.W;
            n.ScaleT.ScaleX = n.ScaleT.ScaleY = n.ScaleT.ScaleZ = p.Scale;
            n.Rotation.Angle = p.Angle;
            n.Position.OffsetX = p.X; n.Position.OffsetY = p.Y; n.Position.OffsetZ = p.Z;
            n.Brush.Opacity = Math.Clamp(p.Opacity, 0, 1);

            bool visible = p.Opacity > 0.01;
            if (visible && !n.InScene) { _scene.Children.Add(n.Visual); n.InScene = true; resort = true; }
            else if (!visible && n.InScene) { _scene.Children.Remove(n.Visual); n.InScene = false; }
        }
        if (resort) SortScene();
        if (_frameOwner is not null && _frameBrush is not null) _frameBrush.Opacity = _frameOwner.Brush.Opacity;
        return done;
    }

    private static double Ease(Easing e, double t)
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

    // ---------------------------------------------------------------- input

    private void OnClick(object sender, MouseButtonEventArgs e)
    {
        var hit = VisualTreeHelper.HitTest(_viewport, e.GetPosition(_viewport)) as RayMeshGeometry3DHitTestResult;
        if (hit is not null)
        {
            int idx = hit.VisualHit == _frame ? _selected : _nodes.FindIndex(n => n.Visual == hit.VisualHit);
            if (idx >= 0) { ItemClicked?.Invoke(idx); return; }
        }
        CancelRequested?.Invoke();
    }
}
