using System;
using System.Diagnostics;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Tether.App.Media.Reverse;

/// <summary>Where the sound of the tablet microphone goes on this PC.</summary>
public enum TabletMicOutput
{
    /// <summary>Nothing is played here; the level is still measured.</summary>
    Off,

    /// <summary>Into the virtual cable, so every program can use it as a microphone.</summary>
    VirtualCable,

    /// <summary>Onto the normal speakers, to hear what the tablet hears.</summary>
    Speakers,
}

/// <summary>
/// Receives 48 kHz mono 16-bit sound from the tablet microphone, measures its
/// level and plays it into the chosen Windows device.
/// </summary>
/// <remarks>
/// <para>A normal program cannot invent a recording device, so the system wide
/// route needs a virtual cable installed once. The cable appears twice in
/// Windows: a playback device called "CABLE Input" and a recording device
/// called "CABLE Output". Tether writes into the first; every other program
/// picks the second as its microphone.</para>
/// <para>The buffer holds 200 ms and drops the oldest sound when it overflows,
/// so a slow Wi-Fi moment costs a little sound and never a growing delay.</para>
/// </remarks>
public sealed class TabletMicReceiver : IDisposable
{
    /// <summary>The rate the tablet records at.</summary>
    public const int SampleRate = 48000;

    /// <summary>The size of one sample: mono, 16 bit.</summary>
    public const int BytesPerSample = 2;

    /// <summary>How long the tablet may stay quiet before the sound counts as stopped.</summary>
    private static readonly TimeSpan QuietAfter = TimeSpan.FromSeconds(3);

    /// <summary>Minimum delay between automatic output recovery attempts after a device drop.</summary>
    private static readonly TimeSpan ReopenCooldown = TimeSpan.FromSeconds(3);

    private readonly object _gate = new();
    private readonly MonoRingProvider _buffer;

    private WasapiPlayer? _output;
    private MMDevice? _device;
    private TabletMicOutput _route = TabletMicOutput.Off;
    private TabletMicOutput _desiredRoute = TabletMicOutput.Off;
    private string? _deviceName;
    private string? _problem;
    private long _lastTicks;
    private long _blocks;
    private long _bytes;
    private double _peak;
    private double _rms;
    private int _needsReopen;
    private int _recovering;
    private long _lastReopenTicks;
    private bool _closingOutput;
    private bool _disposed;

    /// <summary>Creates a receiver that measures the level but plays nothing.</summary>
    public TabletMicReceiver()
    {
        // 200 ms of 48 kHz mono 16 bit, kept on whole samples.
        _buffer = new MonoRingProvider(
            new WaveFormat(SampleRate, 16, 1),
            SampleRate * BytesPerSample * 200 / 1000);
    }

    /// <summary>Raised for every block of sound, after the level was measured.</summary>
    public event Action<byte[], int>? SoundArrived;

    /// <summary>True while sound is still arriving from the tablet.</summary>
    public bool IsReceiving
    {
        get
        {
            long last = Interlocked.Read(ref _lastTicks);
            return last != 0 && Stopwatch.GetElapsedTime(last) < QuietAfter;
        }
    }

    /// <summary>Where the sound is played right now.</summary>
    public TabletMicOutput Route => _route;

    /// <summary>The Windows device the sound is played into, when one is open.</summary>
    public string? DeviceName => _deviceName;

    /// <summary>Why the chosen route is not playing, or null when it plays.</summary>
    public string? Problem => _problem;

    /// <summary>True when a virtual cable is installed and free to use.</summary>
    public static bool HasVirtualCable => CableName() is not null;

    /// <summary>The friendly name of the virtual cable playback device, or null.</summary>
    public static string? VirtualCableName => CableName();

    private static string? CableName()
    {
        MMDevice? device = FindCable();
        if (device is null) return null;

        try
        {
            return device.FriendlyName;
        }
        finally
        {
            device.Dispose();
        }
    }

    /// <summary>How many blocks arrived since the app started.</summary>
    public long TotalBlocks => Interlocked.Read(ref _blocks);

    /// <summary>The highest sample of the last block, 0..1.</summary>
    public double Peak => Volatile.Read(ref _peak);

    /// <summary>The average level of the last block, 0..1.</summary>
    public double Level => Volatile.Read(ref _rms);

    /// <summary>How many bytes per second arrive now.</summary>
    public double BytesPerSecond
    {
        get
        {
            long now = Stopwatch.GetTimestamp();
            long since = Interlocked.Read(ref _rateTicks);
            double seconds = (now - since) / (double)Stopwatch.Frequency;
            if (seconds < 0.75) return _rate;
            if (Interlocked.CompareExchange(ref _rateTicks, now, since) != since) return _rate;

            long bytes = Interlocked.Exchange(ref _rateBytes, 0);
            _rate = bytes / Math.Max(0.1, seconds);
            return _rate;
        }
    }

    private long _rateTicks = Stopwatch.GetTimestamp();
    private long _rateBytes;
    private double _rate;

    /// <summary>Takes one block of sound from the tablet.</summary>
    /// <param name="data">The chunk buffer; it belongs to the caller.</param>
    /// <param name="length">How many bytes of the buffer are sound.</param>
    public void Push(byte[] data, int length)
    {
        if (_disposed || length < BytesPerSample) return;
        length -= length % BytesPerSample;

        Measure(data, length);
        Interlocked.Exchange(ref _lastTicks, Stopwatch.GetTimestamp());
        Interlocked.Increment(ref _blocks);
        Interlocked.Add(ref _bytes, length);
        Interlocked.Add(ref _rateBytes, length);

        _buffer.Push(data, 0, length);
        MaybeRecoverOutput();

        try
        {
            SoundArrived?.Invoke(data, length);
        }
        catch (Exception)
        {
            // A consumer that closes must not stop the receiver.
        }
    }

    /// <summary>Reopens the chosen playback route after Windows wakes or switches audio devices.</summary>
    public void RefreshRoute()
    {
        if (_disposed || _desiredRoute == TabletMicOutput.Off) return;
        Interlocked.Exchange(ref _needsReopen, 1);
        TriggerRecoverOutput(force: true);
    }

    private void MaybeRecoverOutput()
    {
        if (_disposed || _desiredRoute == TabletMicOutput.Off) return;

        bool stalled = Volatile.Read(ref _needsReopen) != 0;
        if (!stalled)
        {
            WasapiPlayer? current = _output;
            if (current is null || current.PlaybackState != PlaybackState.Playing)
            {
                stalled = true;
            }
        }

        if (stalled) TriggerRecoverOutput(force: false);
    }

    private void TriggerRecoverOutput(bool force)
    {
        long now = Stopwatch.GetTimestamp();
        if (!force)
        {
            long prev = Interlocked.Read(ref _lastReopenTicks);
            if (prev != 0 && Stopwatch.GetElapsedTime(prev) < ReopenCooldown) return;
        }

        if (Interlocked.Exchange(ref _recovering, 1) != 0) return;
        Interlocked.Exchange(ref _lastReopenTicks, now);

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                TabletMicOutput wanted;
                lock (_gate)
                {
                    if (_disposed || _desiredRoute == TabletMicOutput.Off) return;
                    wanted = _desiredRoute;
                    Interlocked.Exchange(ref _needsReopen, 0);
                    OpenOutputLocked(wanted);
                }
            }
            catch (Exception)
            {
                // Keep _desiredRoute intact so the next recovery window retries cleanly.
            }
            finally
            {
                Interlocked.Exchange(ref _recovering, 0);
            }
        });
    }

    private void OnOutputPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (_disposed || _closingOutput || _desiredRoute == TabletMicOutput.Off) return;
        Interlocked.Exchange(ref _needsReopen, 1);
    }

    /// <summary>Chooses where the sound goes and opens that device.</summary>
    /// <param name="route">The destination.</param>
    /// <returns>True when the route is playing; false leaves the reason in <see cref="Problem"/>.</returns>
    public bool SetRoute(TabletMicOutput route)
    {
        if (_disposed) return false;

        lock (_gate)
        {
            _desiredRoute = route;
            Interlocked.Exchange(ref _needsReopen, 0);
            return OpenOutputLocked(route);
        }
    }

    private bool OpenOutputLocked(TabletMicOutput route)
    {
        CloseOutput();
        _route = route;
        _problem = null;
        _deviceName = null;

        if (route == TabletMicOutput.Off) return true;

        var device = route == TabletMicOutput.VirtualCable
            ? FindCable()
            : FindDefaultSpeaker();

        if (device is null)
        {
            _problem = route == TabletMicOutput.VirtualCable
                ? "No virtual microphone cable is installed. Install VB-CABLE once, then choose the cable again."
                : "No speaker is available for the tablet microphone.";
            _route = TabletMicOutput.Off;
            return false;
        }

        WasapiPlayer? output = null;
        try
        {
            output = new WasapiPlayerBuilder()
                .WithDevice(device)
                .WithSharedMode()
                .WithLatency(40)
                .Build();

            output.PlaybackStopped += OnOutputPlaybackStopped;
            output.Init(_buffer);
            output.Play();

            _output = output;
            _device = device;
            _deviceName = device.FriendlyName;
            return true;
        }
        catch (Exception ex)
        {
            _problem = "The tablet microphone could not open " + device.FriendlyName + ": " + ex.Message;
            if (output is not null) output.PlaybackStopped -= OnOutputPlaybackStopped;
            try { output?.Stop(); } catch (Exception) { }
            try { output?.Dispose(); } catch (Exception) { }
            SafeDispose(ref device);
            _route = TabletMicOutput.Off;
            return false;
        }
    }

    /// <summary>Names of every active playback device, for the setup line of the app.</summary>
    public static string[] PlaybackDevices()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var list = new System.Collections.Generic.List<string>();
            foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                try
                {
                    list.Add(device.FriendlyName);
                }
                finally
                {
                    device.Dispose();
                }
            }

            return list.ToArray();
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }

    private void Measure(byte[] data, int length)
    {
        int samples = length / BytesPerSample;
        double peak = 0;
        double sum = 0;
        for (var i = 0; i < samples; i++)
        {
            short value = (short)(data[i * 2] | (data[i * 2 + 1] << 8));
            double sample = value / 32768.0;
            double level = sample < 0 ? -sample : sample;
            if (level > peak) peak = level;
            sum += sample * sample;
        }

        double rms = samples > 0 ? Math.Sqrt(sum / samples) : 0;
        Volatile.Write(ref _peak, Math.Min(1, peak));
        Volatile.Write(ref _rms, Math.Min(1, rms * 3.2));
    }

    private static MMDevice? FindCable()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            MMDevice? matched = null;
            foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                if (matched is null && IsCable(device.FriendlyName ?? string.Empty))
                {
                    matched = device;
                    continue;
                }

                device.Dispose();
            }

            return matched;
        }
        catch (Exception)
        {
            // No audio stack: behave as if no cable exists.
        }

        return null;
    }

    private static bool IsCable(string name) =>
        name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase)
        || name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase)
        || name.Contains("VoiceMeeter Input", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Virtual Cable", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Virtual Audio", StringComparison.OrdinalIgnoreCase);

    private static MMDevice? FindDefaultSpeaker()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            if (enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out MMDevice? device))
            {
                return device;
            }
        }
        catch (Exception)
        {
            // No audio stack.
        }

        return null;
    }

    /// <summary>
    /// The 200 ms buffer between the network and Windows. It drops the oldest
    /// sound on overflow, but only whole 16 bit samples: dropping a single
    /// byte would shift every sample that follows and turn the rest into loud
    /// static.
    /// </summary>
    private sealed class MonoRingProvider : IWaveProvider
    {
        private readonly object _gate = new();
        private readonly byte[] _buffer;
        private int _head;
        private int _count;

        public MonoRingProvider(WaveFormat format, int capacity)
        {
            WaveFormat = format;
            capacity = Math.Max(4096, capacity);
            capacity -= capacity % BytesPerSample;
            _buffer = new byte[capacity];
        }

        public WaveFormat WaveFormat { get; }

        /// <summary>How many whole samples wait to be played.</summary>
        public int BufferedBytes
        {
            get { lock (_gate) return _count; }
        }

        /// <summary>Adds sound, dropping the oldest whole samples when full.</summary>
        public void Push(byte[] data, int offset, int count)
        {
            if (count <= 0) return;

            lock (_gate)
            {
                if (count >= _buffer.Length)
                {
                    offset += count - _buffer.Length;
                    count = _buffer.Length;
                    _head = 0;
                    _count = 0;
                }

                while (_count + count > _buffer.Length)
                {
                    int drop = _count + count - _buffer.Length;
                    drop -= drop % BytesPerSample;
                    if (drop <= 0) drop = BytesPerSample;
                    drop = Math.Min(drop, _count);
                    _head = (_head + drop) % _buffer.Length;
                    _count -= drop;
                }

                int tail = (_head + _count) % _buffer.Length;
                int first = Math.Min(count, _buffer.Length - tail);
                Buffer.BlockCopy(data, offset, _buffer, tail, first);
                if (first < count) Buffer.BlockCopy(data, offset + first, _buffer, 0, count - first);
                _count += count;
            }
        }

        /// <summary>Hands the device its block; silence keeps the clock running.</summary>
        public int Read(byte[] buffer, int offset, int count)
        {
            return Read(buffer.AsSpan(offset, count));
        }

        /// <summary>Hands the device its block; silence keeps the clock running.</summary>
        public int Read(Span<byte> buffer)
        {
            int count = buffer.Length - (buffer.Length % BytesPerSample);
            if (count <= 0) return 0;

            int take;
            lock (_gate)
            {
                take = Math.Min(count, _count);
                if (take > 0)
                {
                    int first = Math.Min(take, _buffer.Length - _head);
                    _buffer.AsSpan(_head, first).CopyTo(buffer);
                    if (first < take) _buffer.AsSpan(0, take - first).CopyTo(buffer.Slice(first));
                    _head = (_head + take) % _buffer.Length;
                    _count -= take;
                }
            }

            if (take < count) buffer.Slice(take, count - take).Clear();
            return count;
        }

        /// <summary>Drops every waiting sample, for a route change.</summary>
        public void Clear()
        {
            lock (_gate)
            {
                _head = 0;
                _count = 0;
            }
        }
    }

    private void CloseOutput()
    {
        _closingOutput = true;
        try
        {
            if (_output is not null) _output.PlaybackStopped -= OnOutputPlaybackStopped;
            try { _output?.Stop(); } catch (Exception) { }
            _output?.Dispose();
            _output = null;

            SafeDispose(ref _device);
            _deviceName = null;
            _buffer.Clear();
        }
        finally
        {
            _closingOutput = false;
        }
    }

    private static void SafeDispose(ref MMDevice? device)
    {
        try { device?.Dispose(); } catch (Exception) { }
        device = null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _desiredRoute = TabletMicOutput.Off;
            CloseOutput();
            _route = TabletMicOutput.Off;
        }
    }
}
