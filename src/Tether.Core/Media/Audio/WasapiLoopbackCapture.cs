namespace Tether.Core.Media.Audio;

using System;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

// NAudio's WASAPI backend is Windows-only. This type is written so that it
// degrades to a stopped, error-reporting state instead of throwing, so it is
// safe to use from a platform neutral project.
#pragma warning disable CA1416

/// <summary>
/// Captures the system mix of the default Windows render endpoint and
/// publishes the samples as interleaved 32-bit floats.
/// </summary>
/// <remarks>
/// <para>
/// The capture talks to WASAPI directly: the render endpoint is opened in
/// shared mode with the loopback flag, so Windows hands over exactly what it
/// plays, at the rate and in the layout of the device. There is no second
/// device enumeration, no format conversion on the way in and no audio driver
/// of ours: the mix format of the endpoint is the format that arrives.
/// </para>
/// <para>
/// The worker polls the capture buffer a few times per millisecond. A quiet
/// desktop still produces packets full of silence, so the stream keeps its
/// timing even when nothing is playing; the samples are simply zero.
/// </para>
/// <para>
/// <see cref="SampleRate"/> and <see cref="Channels"/> report what the endpoint
/// really runs at. A device at 44.1 kHz is reported as 44100; resampling to
/// 48 kHz stereo is the consumer's job.
/// </para>
/// <para>
/// Nothing here throws. A machine with no render endpoint, a device that cannot
/// be opened, or a driver that rejects the request all end up in
/// <see cref="LastError"/> with the capture left stopped, so the application
/// still runs on a machine without audio hardware.
/// </para>
/// </remarks>
public sealed class WasapiLoopbackCapture : IDisposable
{
    /// <summary>How long <see cref="Stop"/> waits for the worker to end.</summary>
    private static readonly TimeSpan StopSettleTimeout = TimeSpan.FromSeconds(1);

    /// <summary>The buffer WASAPI is asked to keep, in 100 ns units: 30 ms.</summary>
    private const long BufferDuration = 300_000;

    /// <summary>How long the worker waits before it asks for data again.</summary>
    private const int IdleWaitMilliseconds = 4;

    /// <summary>The media sub-type of a 32 bit float stream.</summary>
    private static readonly Guid FloatSubFormat = new("00000003-0000-0010-8000-00AA00389B71");

    /// <summary>The sample layouts the capture knows how to turn into floats.</summary>
    private enum SampleEncoding
    {
        /// <summary>Nothing usable was negotiated.</summary>
        None,

        /// <summary>32-bit IEEE float, copied straight into the float buffer.</summary>
        IeeeFloat32,

        /// <summary>16-bit PCM, scaled by 1/32768 into the float buffer.</summary>
        Pcm16,
    }

    private readonly object _gate = new();
    private MMDeviceEnumerator? _watcherEnumerator;
    private MMDeviceNotificationClient? _watcher;
    private MMDevice? _device;
    private string? _deviceId;
    private AudioClient? _client;
    private AudioCaptureClient? _capture;
    private Thread? _worker;
    private CancellationTokenSource? _work;
    private WaveFormat? _format;
    private volatile int _rate;
    private volatile int _channels;
    private int _deviceChanged;

    /// <summary>
    /// The buffer the samples are converted into. It is reused for every
    /// packet, so the worker thread does not allocate.
    /// </summary>
    private float[] _buffer = new float[4096];

    /// <summary>The byte buffer used when the endpoint delivers 16 bit PCM.</summary>
    private byte[] _bytes = new byte[8192];

    /// <summary>The negotiated sample layout, read on the worker thread.</summary>
    private volatile SampleEncoding _encoding;

    private bool _disposed;

    /// <summary>
    /// Initialises a new capture of the default render endpoint.
    /// </summary>
    /// <remarks>
    /// The constructor never throws. When no render endpoint is available, or
    /// the device cannot be opened, <see cref="LastError"/> explains why and the
    /// capture stays stopped.
    /// </remarks>
    public WasapiLoopbackCapture()
    {
        lock (_gate)
        {
            OpenDefaultDeviceLocked();
        }
    }

    /// <summary>
    /// Resolves and opens the metadata for the current default render endpoint.
    /// Disposes any previous device handle and never leaks the probing
    /// <see cref="AudioClient"/>. Called with <see cref="_gate"/> held.
    /// </summary>
    private bool OpenDefaultDeviceLocked()
    {
        SafeDispose(_device);
        _device = null;
        _deviceId = null;
        _format = null;

        MMDevice? device = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            if (!enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out device)
                && !enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Console, out device))
            {
                device = null;
            }

            if (device == null)
            {
                LastError = "No Windows render endpoint is available for loopback capture.";
                return false;
            }

            // The device is owned from here on, so the catch block can release it.
            _device = device;
            _deviceId = device.ID;
            DeviceName = device.FriendlyName;

            using var probe = device.CreateAudioClient();
            var mixFormat = probe.MixFormat;
            _rate = mixFormat.SampleRate;
            _channels = mixFormat.Channels;
            _encoding = DescribeFormat(mixFormat);
            _format = _encoding == SampleEncoding.None
                ? new WaveFormat(_rate, 16, _channels)
                : mixFormat;
            if (_encoding == SampleEncoding.None) _encoding = SampleEncoding.Pcm16;
            LastError = null;
            return true;
        }
        catch (Exception ex)
        {
            LastError = "Could not open the default render endpoint for loopback capture: " + ex.Message;
            SafeDispose(_device);
            _device = null;
            _deviceId = null;
            _format = null;
            return false;
        }
    }

    /// <summary>
    /// The last problem the capture ran into, or <c>null</c> when it is healthy.
    /// </summary>
    /// <remarks>
    /// This is how a missing or unusable audio device is reported: the
    /// constructor and <see cref="Start"/> never throw, they leave the capture
    /// stopped and describe the failure here.
    /// </remarks>
    public string? LastError { get; private set; }

    /// <summary>The name of the endpoint the sound is taken from.</summary>
    public string DeviceName { get; private set; } = string.Empty;

    /// <summary>
    /// Raised for every block of captured audio.
    /// </summary>
    /// <remarks>
    /// The first argument holds the interleaved float samples, the second one
    /// the number of samples in that buffer. The buffer belongs to the
    /// capture and is reused for the next block, so a consumer has to copy
    /// what it needs before it returns; in exchange the capture thread never
    /// allocates.
    /// </remarks>
    public event Action<float[], int>? SamplesAvailable;

    /// <summary>
    /// The sample rate the endpoint runs at, in Hz. Zero when no endpoint was found.
    /// </summary>
    public float SampleRate => _rate;

    /// <summary>True while the worker runs and the endpoint delivers bytes.</summary>
    public bool IsRunning => Volatile.Read(ref _worker) is not null;

    /// <summary>
    /// The number of interleaved channels the endpoint runs at. Zero when no
    /// endpoint was found.
    /// </summary>
    public int Channels => _channels;

    /// <summary>
    /// Starts capturing. Calling it while already capturing does nothing.
    /// </summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                LastError = "The capture has been disposed.";
                return;
            }

            if (_worker is not null) return;

            if (_device is null || _format is null)
            {
                if (!OpenDefaultDeviceLocked()) return;
            }

            if (!StartClientLocked()) return;

            Interlocked.Exchange(ref _deviceChanged, 0);
            StartEndpointWatcherLocked();

            _work = new CancellationTokenSource();
            CancellationToken token = _work.Token;
            _worker = new Thread(() => Loop(token))
            {
                IsBackground = true,
                Name = "Tether audio capture",
                Priority = ThreadPriority.AboveNormal,
            };
            _worker.Start();
            LastError = null;
        }
    }

    private bool StartClientLocked()
    {
        var device = _device;
        var format = _format;
        if (device is null || format is null)
        {
            LastError ??= "No render endpoint is available for loopback capture.";
            return false;
        }

        AudioClient? client = null;
        AudioCaptureClient? capture = null;
        try
        {
            client = device.CreateAudioClient();
            client.Initialize(
                AudioClientShareMode.Shared,
                AudioClientStreamFlags.Loopback,
                BufferDuration,
                0,
                format,
                Guid.Empty);

            capture = client.AudioCaptureClient;
            client.Start();

            _client = client;
            _capture = capture;
            LastError = null;
            return true;
        }
        catch (Exception ex)
        {
            LastError = "Could not start the loopback capture: " + ex.Message;
            try { client?.Stop(); } catch (Exception) { }
            SafeDispose(capture);
            SafeDispose(client);
            ReleaseClient();
            return false;
        }
    }

    /// <summary>
    /// Stops capturing. Calling it while already stopped does nothing.
    /// </summary>
    public void Stop()
    {
        Thread? worker;
        CancellationTokenSource? work;

        lock (_gate)
        {
            worker = _worker;
            work = _work;
        }

        if (worker is null)
        {
            work?.Dispose();
            return;
        }

        try { work?.Cancel(); } catch (Exception) { /* already gone */ }
        if (worker != Thread.CurrentThread)
        {
            try { worker.Join(StopSettleTimeout); } catch (Exception) { /* the worker owns its own end */ }
        }

        lock (_gate)
        {
            // Only the worker that was stopped releases its own client. A
            // Start that raced in did not create a second one, so the new
            // session can never lose the device it just opened.
            if (ReferenceEquals(_worker, worker))
            {
                _worker = null;
                _work = null;
                ReleaseClient();
                StopEndpointWatcherLocked();
            }
        }

        work?.Dispose();
    }

    /// <summary>Stops the capture and releases the device.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        Stop();

        lock (_gate)
        {
            StopEndpointWatcherLocked();
            SafeDispose(_device);
            _device = null;
            _deviceId = null;
            _buffer = Array.Empty<float>();
            _bytes = Array.Empty<byte>();
        }
    }

    /// <summary>
    /// Polls the capture buffer and publishes every packet that is ready.
    /// Automatically follows default audio device changes (headphones plugged
    /// in, Bluetooth speaker switched, HDMI reconnected) instead of going
    /// permanently silent.
    /// </summary>
    private void Loop(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (Interlocked.Exchange(ref _deviceChanged, 0) != 0)
                {
                    if (!ReopenDevice(token)) continue;
                }

                try
                {
                    AudioCaptureClient? capture = _capture;
                    if (capture is null)
                    {
                        if (!ReopenDevice(token)) continue;
                        capture = _capture;
                        if (capture is null) continue;
                    }

                    int next = capture.GetNextPacketSize();
                    if (next == 0)
                    {
                        if (token.WaitHandle.WaitOne(IdleWaitMilliseconds)) return;
                        continue;
                    }

                    while (next != 0 && !token.IsCancellationRequested)
                    {
                        IntPtr data = capture.GetBuffer(out int frames, out AudioClientBufferFlags flags);
                        try
                        {
                            if (frames > 0) Publish(data, frames, flags);
                        }
                        finally
                        {
                            // A faulting listener must never leak the packet and
                            // kill the sound for the rest of the session.
                            capture.ReleaseBuffer(frames);
                        }

                        next = capture.GetNextPacketSize();
                    }
                }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested) return;
                    LastError = "The loopback capture lost its audio device; reconnecting (" + ex.Message + ")";
                    if (!ReopenDevice(token)) continue;
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_worker, Thread.CurrentThread))
                {
                    _worker = null;
                    ReleaseClient();
                    StopEndpointWatcherLocked();
                }
            }
        }
    }

    private bool ReopenDevice(CancellationToken token)
    {
        lock (_gate)
        {
            ReleaseClient();
        }

        // Brief settle window so Windows finishes switching the audio endpoint.
        if (token.WaitHandle.WaitOne(250)) return false;

        lock (_gate)
        {
            if (_disposed || token.IsCancellationRequested) return false;
            if (OpenDefaultDeviceLocked() && StartClientLocked())
            {
                Interlocked.Exchange(ref _deviceChanged, 0);
                return true;
            }
        }

        // No device ready yet (for example headphones unplugged with no speakers):
        // wait calmly until a device arrives or Stop() cancels the worker.
        token.WaitHandle.WaitOne(750);
        return false;
    }

    private void StartEndpointWatcherLocked()
    {
        if (_watcher is not null) return;
        try
        {
            var enumerator = new MMDeviceEnumerator();
            var watcher = enumerator.CreateNotificationClient(useSynchronizationContext: false);
            watcher.DefaultDeviceChanged += OnDefaultDeviceChanged;
            watcher.DeviceRemoved += OnDeviceRemoved;
            watcher.DeviceStateChanged += OnDeviceStateChanged;
            _watcherEnumerator = enumerator;
            _watcher = watcher;
        }
        catch (Exception)
        {
            // Device notifications are best-effort; exception recovery still catches invalidation.
        }
    }

    private void StopEndpointWatcherLocked()
    {
        MMDeviceEnumerator? enumerator = _watcherEnumerator;
        MMDeviceNotificationClient? watcher = _watcher;
        _watcherEnumerator = null;
        _watcher = null;

        if (watcher is not null)
        {
            watcher.DefaultDeviceChanged -= OnDefaultDeviceChanged;
            watcher.DeviceRemoved -= OnDeviceRemoved;
            watcher.DeviceStateChanged -= OnDeviceStateChanged;
            SafeDispose(watcher);
        }
        SafeDispose(enumerator);
    }

    private void OnDefaultDeviceChanged(object? sender, DefaultDeviceChangedEventArgs e)
    {
        if (e.Flow == DataFlow.Render && (e.Role == Role.Multimedia || e.Role == Role.Console))
        {
            NotifyDeviceChanged(e.DeviceId, isDefaultChange: true);
        }
    }

    private void OnDeviceRemoved(object? sender, DeviceNotificationEventArgs e) =>
        NotifyDeviceChanged(e.DeviceId, isDefaultChange: false);

    private void OnDeviceStateChanged(object? sender, DeviceStateChangedEventArgs e)
    {
        if (e.NewState != DeviceState.Active)
        {
            NotifyDeviceChanged(e.DeviceId, isDefaultChange: false);
        }
    }

    private void NotifyDeviceChanged(string? deviceId, bool isDefaultChange)
    {
        if (isDefaultChange || string.Equals(deviceId, _deviceId, StringComparison.OrdinalIgnoreCase))
        {
            Interlocked.Exchange(ref _deviceChanged, 1);
        }
    }

    /// <summary>
    /// Turns one packet into floats and hands it to the listeners.
    /// </summary>
    private void Publish(IntPtr data, int frames, AudioClientBufferFlags flags)
    {
        Action<float[], int>? handler = SamplesAvailable;
        if (handler is null) return;

        int samples = frames * _channels;
        if (samples <= 0) return;

        float[] target = EnsureCapacity(samples);
        if ((flags & AudioClientBufferFlags.Silent) != 0 || data == IntPtr.Zero)
        {
            Array.Clear(target, 0, samples);
        }
        else if (_encoding == SampleEncoding.IeeeFloat32)
        {
            Marshal.Copy(data, target, 0, samples);
        }
        else
        {
            int bytes = samples * 2;
            EnsureByteCapacity(bytes);
            Marshal.Copy(data, _bytes, 0, bytes);
            for (int i = 0; i < samples; i++)
            {
                short raw = (short)(_bytes[i * 2] | (_bytes[i * 2 + 1] << 8));
                target[i] = raw / 32768f;
            }
        }

        handler(target, samples);
    }

    /// <summary>
    /// Makes sure the float buffer can hold the given number of samples.
    /// </summary>
    private float[] EnsureCapacity(int samples)
    {
        float[] buffer = _buffer;
        if (buffer.Length >= samples) return buffer;

        var grown = new float[Math.Max(Math.Max(samples, buffer.Length * 2), 4096)];
        _buffer = grown;
        return grown;
    }

    /// <summary>Makes sure the byte buffer can hold the given number of bytes.</summary>
    private void EnsureByteCapacity(int bytes)
    {
        if (_bytes.Length >= bytes) return;
        _bytes = new byte[Math.Max(Math.Max(bytes, _bytes.Length * 2), 8192)];
    }

    /// <summary>
    /// Closes the client and the capture handle. Called with the gate held.
    /// </summary>
    private void ReleaseClient()
    {
        AudioClient? client = _client;
        AudioCaptureClient? capture = _capture;
        _client = null;
        _capture = null;

        try { client?.Stop(); } catch (Exception) { /* the device may be gone */ }
        SafeDispose(capture);
        SafeDispose(client);
    }

    /// <summary>Maps a wave format onto the sample layout the handlers understand.</summary>
    private static SampleEncoding DescribeFormat(WaveFormat format)
    {
        if (format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32)
        {
            return SampleEncoding.IeeeFloat32;
        }

        if (format.Encoding == WaveFormatEncoding.Extensible && format.BitsPerSample == 32)
        {
            // WAVE_FORMAT_EXTENSIBLE with a float sub-format.
            if (format is not WaveFormatExtensible extensible || extensible.SubFormat == FloatSubFormat)
            {
                return SampleEncoding.IeeeFloat32;
            }
        }

        if (format.BitsPerSample == 16 &&
            (format.Encoding == WaveFormatEncoding.Pcm || format.Encoding == WaveFormatEncoding.Extensible))
        {
            return SampleEncoding.Pcm16;
        }

        return SampleEncoding.None;
    }

    /// <summary>Releases an object and ignores a failure of the driver.</summary>
    private static void SafeDispose(IDisposable? value)
    {
        try { value?.Dispose(); } catch (Exception) { /* the device is going away anyway */ }
    }
}
