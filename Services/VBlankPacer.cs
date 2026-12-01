using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Aestoys.Services;

/// <summary>
/// Tracks the vertical blanks of one monitor. WPF paces every window to the primary display, so on
/// a monitor with another refresh rate (here a 144 Hz primary and 60 Hz side monitors) a time-based
/// animation sampled at WPF's pace shows uneven steps: some refreshes get 2 of its frames, some 3.
/// An animation that only moves when this monitor has started a new refresh, to where it should be
/// when that frame is shown, moves in even steps, and WPF draws nothing on the frames in between.
/// A background thread waits for each vblank (DXGI WaitForVBlank) and only publishes when it was.
/// </summary>
internal sealed class VBlankPacer
{
    // ---------------------------------------------------------------- DXGI (just what's needed)

    [ComImport, Guid("7b7166ec-21c7-44ae-b21a-c9ae321ae369"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIFactory
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        [PreserveSig] int EnumAdapters(uint index, out IDXGIAdapter adapter);
    }

    [ComImport, Guid("2411e7e1-12ac-4ccf-bd14-9798e8534dc0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIAdapter
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        [PreserveSig] int EnumOutputs(uint index, out IDXGIOutput output);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_OUTPUT_DESC
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public int Left, Top, Right, Bottom;
        public int AttachedToDesktop, Rotation;
        public IntPtr Monitor;
    }

    [ComImport, Guid("ae02eedb-c735-4690-8d52-5a8dc20213aa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIOutput
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        [PreserveSig] int GetDesc(out DXGI_OUTPUT_DESC desc);
        void GetDisplayModeList(); void FindClosestMatchingMode();
        [PreserveSig] int WaitForVBlank();
    }

    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory(ref Guid riid, out IDXGIFactory factory);

    // ---------------------------------------------------------------- pacer

    /// <summary>The latest vblank, published as one object so its number and time always belong together.</summary>
    private sealed record Sample(int Count, long At);
    private Sample _latest = new(0, 0);
    private volatile bool _run;
    private volatile int _generation;
    private Thread? _thread;

    /// <summary>Length of one refresh of the paced monitor, in Stopwatch ticks.</summary>
    public long Period { get; private set; }
    /// <summary>True while vblanks are arriving; false before the first and after a failure.</summary>
    public bool Active => _run && Volatile.Read(ref _latest).Count > 0;
    /// <summary>Stopwatch time of the first vblank after Start (0 before it).</summary>
    public long FirstAt { get; private set; }

    /// <summary>The latest vblank: its number and when it happened.</summary>
    public (int count, long at) Latest { get { var l = Volatile.Read(ref _latest); return (l.Count, l.At); } }

    public void Start(IntPtr monitor, int refreshHz)
    {
        Stop();
        Period = Stopwatch.Frequency / Math.Max(1, refreshHz);
        Volatile.Write(ref _latest, new Sample(0, 0));
        FirstAt = 0;
        _run = true;
        int gen = ++_generation;
        _thread = new Thread(() => Loop(monitor, gen)) { IsBackground = true, Name = "aestoys vblank", Priority = ThreadPriority.Highest };
        _thread.Start();
    }

    public void Stop()
    {
        _run = false;
        _generation++;
    }

    private void Loop(IntPtr monitor, int gen)
    {
        IDXGIOutput? output = null;
        try
        {
            var iid = typeof(IDXGIFactory).GUID;
            if (CreateDXGIFactory(ref iid, out var factory) < 0) return;
            try
            {
                for (uint a = 0; output is null && factory.EnumAdapters(a, out var adapter) >= 0; a++)
                {
                    for (uint o = 0; adapter.EnumOutputs(o, out var candidate) >= 0; o++)
                    {
                        if (candidate.GetDesc(out var desc) >= 0 && desc.Monitor == monitor) { output = candidate; break; }
                        Marshal.ReleaseComObject(candidate);
                    }
                    Marshal.ReleaseComObject(adapter);   // the output keeps what it needs
                }
            }
            finally { Marshal.ReleaseComObject(factory); }
            if (output is null) return;

            int quick = 0;
            while (_run && gen == _generation)
            {
                long before = Stopwatch.GetTimestamp();
                if (output.WaitForVBlank() < 0) return;
                long at = Stopwatch.GetTimestamp();
                // Returning at once again and again: no real vblanks (display off, remote session).
                if (at - before < Period / 8) { if (++quick > 5) return; } else quick = 0;
                if (gen != _generation) return;
                var last = _latest;
                if (last.Count == 0) FirstAt = at;
                Volatile.Write(ref _latest, new Sample(last.Count + 1, at));
            }
        }
        catch { }
        finally
        {
            if (gen == _generation) _run = false;
            if (output is not null) Marshal.ReleaseComObject(output);
        }
    }
}
