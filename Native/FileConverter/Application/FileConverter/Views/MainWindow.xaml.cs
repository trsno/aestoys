// <copyright file="MainWindow.xaml.cs" company="AAllard">License: http://www.gnu.org/licenses/gpl.html GPL version 3.</copyright>

namespace FileConverter.Views
{
    using System;
    using System.ComponentModel;
    using System.Diagnostics;
    using System.Runtime.InteropServices;
    using System.Windows;
    using System.Windows.Controls;
    using System.Windows.Input;
    using System.Windows.Media;
    using System.Windows.Interop;
    using System.Windows.Threading;

    using FileConverter.ConversionJobs;
    using FileConverter.ViewModels;

    using Wpf.Ui.Controls;

    /// <summary>
    /// Compact conversion window, docked in the bottom right corner of the work area of the monitor where the
    /// conversion was started (the monitor under the mouse, where Explorer's menu was).
    /// Its height follows the number of jobs, up to half of that work area; the list scrolls beyond that.
    /// The window keeps its bottom right corner when it grows or shrinks; if the user drags it somewhere else,
    /// that new bottom right corner becomes the anchor.
    /// </summary>
    public partial class MainWindow : FluentWindow
    {
        private const double MarginDip = 12;
        private const int WmExitSizeMove = 0x0232;

        private IntPtr monitor;
        private bool hasAnchor;
        private int anchorRight;
        private int anchorBottom;
        private bool isPositioning;

        private ScrollViewer jobScroller;
        private bool followActiveJob = true;
        private bool isAutoScrolling;

        public MainWindow()
        {
            this.InitializeComponent();

            this.SourceInitialized += this.MainWindow_SourceInitialized;

            // SizeChanged is raised before the native window has its new size: re-anchor once layout is done.
            this.SizeChanged += (sender, args) => this.QueueDock();
            this.DpiChanged += (sender, args) => this.QueueDock();
            this.StateChanged += (sender, args) => this.QueueDock();

            this.Loaded += this.MainWindow_Loaded;

            // The window gets its final size and DPI (when it moves to another monitor) only after it is shown:
            // keep it cloaked (invisible, but laid out) until it is docked, so it never flashes elsewhere first.
            this.ContentRendered += (sender, args) => this.Dispatcher.BeginInvoke(
                new Action(() =>
                {
                    this.DockToCorner();
                    this.SetCloaked(false);
                }),
                DispatcherPriority.Loaded);
            this.JobList.Loaded += (sender, args) =>
            {
                this.jobScroller = this.JobList.Template.FindName("JobScroller", this.JobList) as ScrollViewer;
                if (this.jobScroller != null)
                {
                    this.jobScroller.ScrollChanged += this.JobScroller_ScrollChanged;
                }
            };
        }

        private void QueueDock() => this.Dispatcher.BeginInvoke(new Action(this.DockToCorner), DispatcherPriority.Loaded);

        private void MainWindow_SourceInitialized(object sender, EventArgs e)
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle)?.AddHook(this.WindowProc);
            this.SetCloaked(true);

            this.monitor = FindTargetMonitor();
            var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
            if (this.monitor != IntPtr.Zero && GetMonitorInfo(this.monitor, ref info))
            {
                int margin = (int)Math.Round(MarginDip * GetScale(this.monitor));
                this.anchorRight = info.Work.Right - margin;
                this.anchorBottom = this.FindFreeBottom(handle, info.Work, margin);
                this.hasAnchor = true;
            }

            this.DockToCorner();
        }

        private void SetCloaked(bool cloaked)
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            if (handle != IntPtr.Zero)
            {
                int value = cloaked ? 1 : 0;
                DwmSetWindowAttribute(handle, DwmwaCloak, ref value, sizeof(int));
            }
        }

        private IntPtr WindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // End of a move/resize loop started by the user (title bar drag): keep the window where it was dropped.
            if (message == WmExitSizeMove && this.WindowState == WindowState.Normal && GetWindowRect(hwnd, out RECT rect))
            {
                this.monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
                this.anchorRight = rect.Right;
                this.anchorBottom = rect.Bottom;
                this.hasAnchor = true;
                this.QueueDock();
            }

            return IntPtr.Zero;
        }

        /// <summary>
        /// Another conversion is already showing its window in this corner: stack above it instead of covering it.
        /// </summary>
        private int FindFreeBottom(IntPtr self, RECT work, int margin)
        {
            int bottom = work.Bottom - margin;
            int minimumHeight = (int)Math.Round(150 * GetScale(this.monitor));
            try
            {
                int currentProcessId = Environment.ProcessId;
                bool moved = true;
                while (moved)
                {
                    moved = false;
                    foreach (Process process in Process.GetProcessesByName(Process.GetCurrentProcess().ProcessName))
                    {
                        using (process)
                        {
                            IntPtr other = process.Id == currentProcessId ? IntPtr.Zero : process.MainWindowHandle;
                            if (other == IntPtr.Zero || other == self || !IsWindowVisible(other) || IsIconic(other) ||
                                MonitorFromWindow(other, MonitorDefaultToNearest) != this.monitor || !GetWindowRect(other, out RECT rect))
                            {
                                continue;
                            }

                            // Same column (right side) and overlapping the bottom edge we would use.
                            bool sameColumn = rect.Right > work.Right - (int)Math.Round(500 * GetScale(this.monitor));
                            if (sameColumn && rect.Bottom > bottom - minimumHeight && rect.Top < bottom)
                            {
                                bottom = rect.Top - margin;
                                moved = true;
                            }
                        }
                    }
                }
            }
            catch (Exception exception)
            {
                Diagnostics.Debug.Log($"Can't look for other conversion windows: {exception.Message}");
            }

            // No room left above the other windows: use the corner.
            return bottom - minimumHeight < work.Top ? work.Bottom - margin : bottom;
        }

        private void DockToCorner()
        {
            if (this.isPositioning || !this.hasAnchor || this.WindowState != WindowState.Normal)
            {
                return;
            }

            IntPtr handle = new WindowInteropHelper(this).Handle;
            var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
            if (handle == IntPtr.Zero || !GetMonitorInfo(this.monitor, ref info) || !GetWindowRect(handle, out RECT window))
            {
                return;
            }

            double scale = GetScale(this.monitor);
            RECT work = info.Work;

            this.isPositioning = true;
            try
            {
                // Half of the work area, in the window's DIPs (the window is on that monitor, so it uses its DPI).
                // Capped on the content, not the window: a window MaxHeight lets the list overflow below the window frame.
                double maxHeight = Math.Floor((work.Bottom - work.Top) / 2.0 / scale);
                if (Math.Abs(this.RootGrid.MaxHeight - maxHeight) > 0.5)
                {
                    this.RootGrid.MaxHeight = maxHeight;
                }

                int width = window.Right - window.Left;
                int height = window.Bottom - window.Top;
                int left = Math.Max(work.Left, this.anchorRight - width);
                int top = Math.Max(work.Top, this.anchorBottom - height);
                if (left != window.Left || top != window.Top)
                {
                    SetWindowPos(handle, IntPtr.Zero, left, top, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
                }
            }
            finally
            {
                this.isPositioning = false;
            }
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (this.DataContext is MainViewModel viewModel)
            {
                foreach (ConversionJob job in viewModel.ConversionJobs)
                {
                    job.PropertyChanged += this.ConversionJob_PropertyChanged;
                }
            }
        }

        /// <summary>
        /// Keep the job being converted visible in long lists, unless the user scrolled away from it.
        /// </summary>
        private void ConversionJob_PropertyChanged(object sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName != nameof(ConversionJob.State) || !(sender is ConversionJob job) || job.State != ConversionState.InProgress)
            {
                return;
            }

            this.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!this.followActiveJob || this.jobScroller == null || this.jobScroller.ScrollableHeight <= 0)
                {
                    return;
                }

                // With virtualization the card may not exist yet: realize it first.
                if (this.JobList.ItemContainerGenerator.ContainerFromItem(job) == null && FindDescendant<VirtualizingStackPanel>(this.JobList) is VirtualizingStackPanel panel)
                {
                    int index = this.JobList.Items.IndexOf(job);
                    if (index >= 0)
                    {
                        this.isAutoScrolling = true;
                        panel.BringIndexIntoViewPublic(index);
                        this.JobList.UpdateLayout();
                    }
                }

                if (this.JobList.ItemContainerGenerator.ContainerFromItem(job) is FrameworkElement container)
                {
                    this.isAutoScrolling = true;
                    container.BringIntoView();
                    this.Dispatcher.BeginInvoke(new Action(() => this.isAutoScrolling = false), DispatcherPriority.ContextIdle);
                }
            }), DispatcherPriority.Background); // After layout: the card grows when its progress bar appears.
        }

        private static T FindDescendant<T>(DependencyObject parent)
            where T : DependencyObject
        {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, index);
                if (child is T match)
                {
                    return match;
                }

                T descendant = FindDescendant<T>(child);
                if (descendant != null)
                {
                    return descendant;
                }
            }

            return null;
        }

        private void JobScroller_ScrollChanged(object sender, ScrollChangedEventArgs args)
        {
            // Overall progress bar only when some cards are out of view.
            Visibility overall = this.jobScroller.ScrollableHeight > 0.5 ? Visibility.Visible : Visibility.Collapsed;
            if (this.OverallProgress.Visibility != overall)
            {
                this.OverallProgress.Visibility = overall;
            }

            if (this.isAutoScrolling || args.VerticalChange == 0 || args.ExtentHeightChange != 0 || args.ViewportHeightChange != 0)
            {
                return;
            }

            // The user scrolled: stop following, until they scroll back to the end of the list.
            this.followActiveJob = this.jobScroller.VerticalOffset >= this.jobScroller.ScrollableHeight - 1;
        }

        /// <summary>
        /// The monitor under the mouse cursor. FILECONVERTER_WINDOW_POINT="x,y" (physical pixels) overrides it, for tests.
        /// </summary>
        private static IntPtr FindTargetMonitor()
        {
            POINT point;
            string overridePoint = Environment.GetEnvironmentVariable("FILECONVERTER_WINDOW_POINT");
            string[] parts = overridePoint?.Split(',');
            if (parts?.Length == 2 && int.TryParse(parts[0], out int x) && int.TryParse(parts[1], out int y))
            {
                point = new POINT { X = x, Y = y };
            }
            else if (!GetCursorPos(out point))
            {
                point = default;
            }

            return MonitorFromPoint(point, MonitorDefaultToNearest);
        }

        private static double GetScale(IntPtr monitor)
        {
            if (GetDpiForMonitor(monitor, 0, out uint dpiX, out uint dpiY) != 0 || dpiY == 0)
            {
                dpiY = 96;
            }

            return dpiY / 96.0;
        }

        private const int DwmwaCloak = 13;
        private const uint MonitorDefaultToNearest = 2;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int Size;
            public RECT Monitor;
            public RECT Work;
            public uint Flags;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT point);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT point, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out RECT rect);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);
    }
}
