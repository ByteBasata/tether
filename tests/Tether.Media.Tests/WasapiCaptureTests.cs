using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Tether.Core.Media.Audio;

namespace Tether.Media.Tests;

/// <summary>
/// Checks for the WASAPI loopback capture that feeds the audio engine.
/// </summary>
/// <remarks>
/// The test machine may have no render endpoint at all, may have an endpoint that
/// refuses to open, or may have one that stays idle because nothing is playing.
/// Every check therefore tolerates a missing device: the device dependent
/// assertions are skipped when <see cref="WasapiLoopbackCapture.LastError"/> is
/// set, and a capture that produced no samples is not treated as a failure.
/// </remarks>
public static class WasapiCaptureTests
{
    /// <summary>
    /// The checks this class contributes to the media test runner.
    /// </summary>
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("wasapi capture constructs without throwing", () =>
        {
            using var capture = new WasapiLoopbackCapture();
            // Nothing to assert: the constructor must simply not throw. A machine
            // without audio hardware reports the reason through LastError.
        }),

        ("wasapi capture reports the endpoint rate and channel count", () =>
        {
            using var capture = new WasapiLoopbackCapture();
            if (capture.LastError != null)
            {
                // No usable endpoint on this machine: nothing to check.
                return;
            }

            Assert(capture.SampleRate > 0, "SampleRate should be positive, was " + capture.SampleRate);
            Assert(capture.Channels > 0, "Channels should be positive, was " + capture.Channels);
            Assert(capture.SampleRate >= 8000, "SampleRate looks wrong: " + capture.SampleRate);
            Assert(capture.Channels <= 8, "Channels looks wrong: " + capture.Channels);
        }),

        ("wasapi capture starts and stops without throwing", () =>
        {
            using var capture = new WasapiLoopbackCapture();
            if (capture.LastError != null) return;

            capture.Start();
            Assert(capture.LastError == null, "Start reported: " + capture.LastError);

            capture.Stop();
            Assert(capture.LastError == null, "Stop reported: " + capture.LastError);

            // The capture is still usable after a start/stop round trip.
            capture.Start();
            capture.Stop();
            Assert(capture.SampleRate > 0, "SampleRate should survive a start/stop round trip");
        }),

        ("wasapi capture tolerates a double stop", () =>
        {
            using var capture = new WasapiLoopbackCapture();

            // Harmless before the capture was ever started.
            capture.Stop();
            capture.Stop();

            if (capture.LastError != null) return;

            capture.Start();
            capture.Stop();
            capture.Stop();
            Assert(capture.LastError == null, "A double stop reported: " + capture.LastError);
        }),

        ("wasapi capture tolerates a double dispose", () =>
        {
            var capture = new WasapiLoopbackCapture();
            capture.Dispose();
            capture.Dispose();

            // A disposed capture must not take the process down.
            capture.Stop();
        }),

        ("wasapi capture reports float samples when the endpoint is active", () =>
        {
            using var capture = new WasapiLoopbackCapture();
            if (capture.LastError != null) return;

            var received = 0;
            var outOfRange = 0;
            capture.SamplesAvailable += (samples, count) =>
            {
                Interlocked.Add(ref received, count);
                for (var i = 0; i < count; i++)
                {
                    var value = samples[i];
                    if (float.IsNaN(value) || float.IsInfinity(value) || value < -1.5f || value > 1.5f)
                    {
                        Interlocked.Increment(ref outOfRange);
                    }
                }
            };

            capture.Start();
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 750 && Volatile.Read(ref received) == 0)
            {
                Thread.Sleep(50);
            }
            capture.Stop();

            if (Volatile.Read(ref received) == 0)
            {
                // The endpoint is idle, which is normal on a machine that is not
                // playing anything. There is nothing to validate.
                return;
            }

            Assert(Volatile.Read(ref outOfRange) == 0,
                Volatile.Read(ref outOfRange) + " samples were not finite floats in [-1.5, 1.5]");
        }),
    };

    /// <summary>
    /// Fails the current check when the condition does not hold.
    /// </summary>
    /// <param name="condition">The condition that has to be true.</param>
    /// <param name="message">The message shown when the condition is false.</param>
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
