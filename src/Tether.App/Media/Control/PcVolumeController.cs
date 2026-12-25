using System;
using NAudio.CoreAudioApi;

namespace Tether.App.Media.Control;

/// <summary>Snapshot of the Windows PC's default audio output master volume and mute state.</summary>
public readonly record struct PcVolumeSnapshot(int Volume, bool Muted, bool Available);

/// <summary>
/// Thread-safe, zero-external-process WASAPI master volume controller for Windows.
/// Reads and adjusts the default playback endpoint volume (0..100) and mute state
/// cleanly with short caching so status polls stay virtually free.
/// </summary>
public sealed class PcVolumeController
{
    private readonly object _gate = new();
    private long _lastReadTick;
    private PcVolumeSnapshot _cached = new(-1, false, false);

    public PcVolumeSnapshot Read(bool forceRefresh = false)
    {
        lock (_gate)
        {
            long now = Environment.TickCount64;
            if (!forceRefresh && _lastReadTick != 0 && now - _lastReadTick < 250)
            {
                return _cached;
            }

            _cached = ReadDirect();
            _lastReadTick = now;
            return _cached;
        }
    }

    public PcVolumeSnapshot Set(int? volumePercent, bool? muted)
    {
        lock (_gate)
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using MMDevice? device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                if (device is null)
                {
                    _cached = new PcVolumeSnapshot(-1, false, false);
                    _lastReadTick = Environment.TickCount64;
                    return _cached;
                }

                AudioEndpointVolume ep = device.AudioEndpointVolume;
                if (volumePercent.HasValue)
                {
                    int clamped = Math.Clamp(volumePercent.Value, 0, 100);
                    ep.MasterVolumeLevelScalar = clamped / 100f;
                    if (clamped > 0 && ep.Mute && !muted.HasValue)
                    {
                        ep.Mute = false;
                    }
                }

                if (muted.HasValue)
                {
                    ep.Mute = muted.Value;
                }

                int actual = (int)Math.Round(ep.MasterVolumeLevelScalar * 100f);
                _cached = new PcVolumeSnapshot(Math.Clamp(actual, 0, 100), ep.Mute, true);
                _lastReadTick = Environment.TickCount64;
                return _cached;
            }
            catch (Exception)
            {
                _cached = new PcVolumeSnapshot(-1, false, false);
                _lastReadTick = Environment.TickCount64;
                return _cached;
            }
        }
    }

    private static PcVolumeSnapshot ReadDirect()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using MMDevice? device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            if (device is null) return new PcVolumeSnapshot(-1, false, false);

            AudioEndpointVolume ep = device.AudioEndpointVolume;
            int pct = (int)Math.Round(ep.MasterVolumeLevelScalar * 100f);
            return new PcVolumeSnapshot(Math.Clamp(pct, 0, 100), ep.Mute, true);
        }
        catch (Exception)
        {
            return new PcVolumeSnapshot(-1, false, false);
        }
    }
}
