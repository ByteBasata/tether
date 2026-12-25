using System;
using System.IO;
using System.Media;
using System.Threading;

namespace Tether.App.Media.Control;

/// <summary>Distinct signature sound effects synthesized purely in memory (zero external audio files).</summary>
public enum TetherCue
{
    Click,
    ToggleOn,
    ToggleOff,
    TabSwitch,
    Success,
    Shutter,
    Warning,
}

/// <summary>
/// Studio-grade procedural WAV UI sound synthesizer for Tether Desktop.
/// Pre-renders warm harmonic micro-chimes once in memory (under 40 KB total) and plays them
/// off the UI thread so every switch, tab, screenshot, and notification feels tactile and instant.
/// </summary>
public static class TetherSoundFx
{
    private const int SampleRate = 44100;
    private static volatile bool _enabled = true;

    private static readonly Lazy<byte[]> ClickWav = new(() => SynthPluck(680, 920, 22, 0.16));
    private static readonly Lazy<byte[]> ToggleOnWav = new(() => SynthDualTone(540, 810, 48, 0.18));
    private static readonly Lazy<byte[]> ToggleOffWav = new(() => SynthDualTone(660, 430, 48, 0.16));
    private static readonly Lazy<byte[]> TabSwitchWav = new(() => SynthPluck(520, 740, 28, 0.14));
    private static readonly Lazy<byte[]> SuccessWav = new(() => SynthChord(587.33, 880.0, 1174.66, 130, 0.17));
    private static readonly Lazy<byte[]> ShutterWav = new(() => SynthShutter(46, 0.22));
    private static readonly Lazy<byte[]> WarningWav = new(() => SynthDualTone(320, 230, 85, 0.16));

    public static bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    public static ReadOnlyMemory<byte> GetCueWav(TetherCue cue) => cue switch
    {
        TetherCue.ToggleOn => ToggleOnWav.Value,
        TetherCue.ToggleOff => ToggleOffWav.Value,
        TetherCue.TabSwitch => TabSwitchWav.Value,
        TetherCue.Success => SuccessWav.Value,
        TetherCue.Shutter => ShutterWav.Value,
        TetherCue.Warning => WarningWav.Value,
        _ => ClickWav.Value,
    };

    public static void Play(TetherCue cue)
    {
        if (!_enabled) return;

        byte[] wav = GetCueWav(cue).ToArray();

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                using var ms = new MemoryStream(wav, writable: false);
                using var player = new SoundPlayer(ms);
                player.PlaySync();
            }
            catch (Exception)
            {
                // Best-effort UI feedback when an audio output device is absent.
            }
        });
    }

    private static byte[] SynthPluck(double startHz, double endHz, int ms, double volume)
    {
        int samples = SampleRate * ms / 1000;
        short[] pcm = new short[samples];
        double phase = 0;
        for (int i = 0; i < samples; i++)
        {
            double t = (double)i / samples;
            double freq = startHz + (endHz - startHz) * Math.Pow(t, 0.55);
            phase += 2.0 * Math.PI * freq / SampleRate;
            double env = Math.Sin(Math.PI * Math.Min(1.0, t * 6.0)) * Math.Pow(1.0 - t, 2.1);
            double wave = Math.Sin(phase) * 0.78 + Math.Sin(phase * 2.0) * 0.22;
            pcm[i] = ToShort(wave * env * volume);
        }
        return EncodeMonoWav(pcm);
    }

    private static byte[] SynthDualTone(double firstHz, double secondHz, int ms, double volume)
    {
        int samples = SampleRate * ms / 1000;
        short[] pcm = new short[samples];
        double phase = 0;
        for (int i = 0; i < samples; i++)
        {
            double t = (double)i / samples;
            double freq = t < 0.44 ? firstHz : secondHz;
            phase += 2.0 * Math.PI * freq / SampleRate;
            double attack = Math.Min(1.0, i / (SampleRate * 0.004));
            double decay = Math.Pow(1.0 - t, 1.55);
            double wave = Math.Sin(phase) * 0.82 + Math.Sin(phase * 2.0) * 0.18;
            pcm[i] = ToShort(wave * attack * decay * volume);
        }
        return EncodeMonoWav(pcm);
    }

    private static byte[] SynthChord(double hz1, double hz2, double hz3, int ms, double volume)
    {
        int samples = SampleRate * ms / 1000;
        short[] pcm = new short[samples];
        for (int i = 0; i < samples; i++)
        {
            double sec = (double)i / SampleRate;
            double t = (double)i / samples;
            double attack = Math.Min(1.0, i / (SampleRate * 0.006));
            double decay = Math.Pow(1.0 - t, 1.75);
            double w1 = Math.Sin(2.0 * Math.PI * hz1 * sec);
            double w2 = t > 0.14 ? Math.Sin(2.0 * Math.PI * hz2 * sec) : 0;
            double w3 = t > 0.28 ? Math.Sin(2.0 * Math.PI * hz3 * sec) : 0;
            pcm[i] = ToShort((w1 * 0.45 + w2 * 0.35 + w3 * 0.25) * attack * decay * volume);
        }
        return EncodeMonoWav(pcm);
    }

    private static byte[] SynthShutter(int ms, double volume)
    {
        int samples = SampleRate * ms / 1000;
        short[] pcm = new short[samples];
        uint rng = 0x51A7BEEF;
        for (int i = 0; i < samples; i++)
        {
            double t = (double)i / samples;
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            double noise = ((rng & 0xFFFF) / 32768.0) - 1.0;
            double click1 = Math.Exp(-t * 28.0) * (noise * 0.65 + Math.Sin(2.0 * Math.PI * 1400.0 * i / SampleRate) * 0.35);
            double click2 = t > 0.42 ? Math.Exp(-(t - 0.42) * 32.0) * (noise * 0.45 + Math.Sin(2.0 * Math.PI * 980.0 * i / SampleRate) * 0.35) : 0;
            pcm[i] = ToShort((click1 + click2) * volume);
        }
        return EncodeMonoWav(pcm);
    }

    private static short ToShort(double sample) =>
        (short)Math.Clamp((int)Math.Round(sample * 32767.0), short.MinValue, short.MaxValue);

    private static byte[] EncodeMonoWav(short[] pcm)
    {
        int dataBytes = pcm.Length * 2;
        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms);
        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)1); // Mono
        bw.Write(SampleRate);
        bw.Write(SampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(dataBytes);
        foreach (short s in pcm) bw.Write(s);
        return ms.ToArray();
    }
}
