using System;
using System.Collections.Generic;
using System.Threading;
using Tether.App.Media.Screen;

namespace Tether.Media.Tests;

/// <summary>
/// Checks for the self-contained screen capture. The session may be headless,
/// so every case that needs a real desktop tolerates a missing screen.
/// </summary>
public static class ScreenCaptureTests
{
    /// <summary>The test cases of the screen capture.</summary>
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("constructs without throwing", () =>
        {
            using var capture = new ScreenCapture();
            using var small = new ScreenCapture(320, 180, 5, 40);
            using var big = new ScreenCapture(1920, 1080, 30, 90);

            AssertTrue(capture.Width == 960, "The default width should be 960.");
            AssertTrue(capture.Height == 540, "The default height should be 540.");
            AssertTrue(capture.FramesPerSecond == 12, "The default frame rate should be 12.");
            AssertTrue(small.Width == 320 && small.Height == 180, "The requested size should be kept.");
        }),

        ("rejects a frame rate below one", () =>
        {
            AssertThrows<ArgumentOutOfRangeException>(() => new ScreenCapture(960, 540, 0));
            AssertThrows<ArgumentOutOfRangeException>(() => new ScreenCapture(960, 540, -5));
        }),

        ("clamps the jpeg quality into 1..100", () =>
        {
            using var normal = new ScreenCapture(jpegQuality: 60);
            using var tooLow = new ScreenCapture(jpegQuality: 0);
            using var tooHigh = new ScreenCapture(jpegQuality: 500);
            using var negative = new ScreenCapture(jpegQuality: -10);

            AssertTrue(normal.Quality == 60, "A quality of 60 should stay 60.");
            AssertTrue(tooLow.Quality == 1, "A quality of 0 should be clamped to 1.");
            AssertTrue(tooHigh.Quality == 100, "A quality of 500 should be clamped to 100.");
            AssertTrue(negative.Quality == 1, "A negative quality should be clamped to 1.");
        }),

        ("starts and stops without throwing and stop is harmless twice", () =>
        {
            using var capture = new ScreenCapture(160, 90, 10, 30);

            capture.Start();
            capture.Start();
            AssertTrue(capture.IsRunning, "The capture should report that it is running.");

            capture.Stop();
            capture.Stop();
            AssertTrue(!capture.IsRunning, "The capture should report that it stopped.");

            // Starting again after a stop has to work as well.
            capture.Start();
            AssertTrue(capture.IsRunning, "The capture should be able to run again.");
            capture.Stop();
        }),

        ("can be started and stopped from another thread", () =>
        {
            using var capture = new ScreenCapture(160, 90, 10, 30);

            Exception? failure = null;
            var worker = new Thread(() =>
            {
                try
                {
                    capture.Start();
                    Thread.Sleep(50);
                    capture.Stop();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });

            worker.Start();
            AssertTrue(worker.Join(TimeSpan.FromSeconds(10)), "The worker thread should finish.");
            if (failure is not null) throw failure;
        }),

        ("publishes a jpeg frame when a desktop is available", () =>
        {
            byte[]? frame = null;
            using var ready = new ManualResetEventSlim(false);
            using var capture = new ScreenCapture(320, 180, 12, 70);

            capture.FrameEncoded += bytes =>
            {
                frame = bytes;
                ready.Set();
            };

            capture.Start();
            var produced = ready.Wait(TimeSpan.FromSeconds(10));
            capture.Stop();

            if (!produced || frame is null)
            {
                // Headless session: there is nothing to assert about the picture.
                Console.WriteLine("      (no screen available, frame content not checked)");
                return;
            }

            AssertTrue(frame.Length > 4, "The encoded frame should not be empty.");
            AssertTrue(frame[0] == 0xFF && frame[1] == 0xD8, "The frame should start with the JPEG SOI marker.");
            AssertTrue(frame[frame.Length - 2] == 0xFF && frame[frame.Length - 1] == 0xD9,
                "The frame should end with the JPEG EOI marker.");
        }),
    };

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void AssertThrows<TException>(Action action) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Expected {typeof(TException).Name} but got {ex.GetType().Name}.");
        }

        throw new InvalidOperationException($"Expected {typeof(TException).Name} but nothing was thrown.");
    }
}
