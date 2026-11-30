using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Aestoys.Features.Tools;

/// <summary>
/// Short, quiet interface sounds made in code (no sound files): a shutter click when an area is
/// captured, a rising two-note chime when text was copied, a falling one when nothing was found.
/// </summary>
internal static class UiSounds
{
    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")] private static extern bool PlaySound(IntPtr sound, IntPtr mod, uint flags);
    private const uint SND_ASYNC = 0x1, SND_NODEFAULT = 0x2, SND_MEMORY = 0x4;
    private const int Rate = 44100;

    // PlaySound keeps reading the sound after it returns (SND_ASYNC), so each one sits in fixed,
    // unmanaged memory for the whole run (a managed array could be moved by the GC mid-sound).
    private static readonly IntPtr ShutterWav = Fixed(Wav(ShutterSamples()));
    private static readonly IntPtr DoneWav = Fixed(Wav(Chime(784, 1175)));     // G5 then D6
    private static readonly IntPtr NothingWav = Fixed(Wav(Chime(523, 392)));   // C5 then G4

    private static IntPtr Fixed(byte[] wav)
    {
        IntPtr p = Marshal.AllocHGlobal(wav.Length);
        Marshal.Copy(wav, 0, p, wav.Length);
        return p;
    }

    public static bool Capture() => Play(ShutterWav);
    public static bool Done() => Play(DoneWav);
    public static bool Nothing() => Play(NothingWav);

    private static bool Play(IntPtr wav)
    {
        try { return PlaySound(wav, IntPtr.Zero, SND_ASYNC | SND_MEMORY | SND_NODEFAULT); } catch { return false; }
    }

    /// <summary>Two quick clicks of filtered noise, like a camera shutter.</summary>
    private static float[] ShutterSamples()
    {
        var s = new float[(int)(Rate * 0.12)];
        var rng = new Random(7);
        float lp = 0;
        foreach (double at in new[] { 0.0, 0.055 })
        {
            int start = (int)(at * Rate);
            for (int i = 0; i < Rate * 0.045 && start + i < s.Length; i++)
            {
                double t = i / (double)Rate;
                float noise = (float)(rng.NextDouble() * 2 - 1);
                lp += 0.35f * (noise - lp);                       // soften the hiss
                double env = Math.Exp(-t * 140) * (at == 0 ? 1 : 0.7);
                s[start + i] += (float)(lp * env * 0.55 + Math.Sin(2 * Math.PI * 180 * t) * env * 0.25);
            }
        }
        return s;
    }

    /// <summary>Two soft bell-like notes.</summary>
    private static float[] Chime(double f1, double f2)
    {
        var s = new float[(int)(Rate * 0.34)];
        void Note(double freq, double at, double gain)
        {
            int start = (int)(at * Rate);
            for (int i = 0; start + i < s.Length; i++)
            {
                double t = i / (double)Rate;
                double attack = Math.Min(1, t / 0.004);
                double env = attack * Math.Exp(-t * 14);
                s[start + i] += (float)(gain * env * (Math.Sin(2 * Math.PI * freq * t) + 0.25 * Math.Sin(2 * Math.PI * freq * 2 * t)));
            }
        }
        Note(f1, 0, 0.16);
        Note(f2, 0.085, 0.16);
        return s;
    }

    private static byte[] Wav(float[] samples)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        int bytes = samples.Length * 2;
        w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(bytes);
        foreach (var v in samples) w.Write((short)(Math.Clamp(v, -1f, 1f) * 32000));
        w.Flush();
        return ms.ToArray();
    }
}
