using System;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tether.Core.Media.Http;

namespace Tether.App.Media.Reverse;

/// <summary>
/// The reverse half of the Tether link: the tablet sends its own screen and its
/// microphone to the PC over the same HTTP server and the same port the
/// picture and the sound already use.
/// </summary>
/// <remarks>
/// <para>Both directions run at the same time. The tablet keeps one request
/// open for its screen and one for its microphone; every chunk of a request is
/// one complete frame or one block of sound, so there is no length prefix, no
/// second port and no extra connection per picture.</para>
/// <para>A tablet that goes away simply ends its request. The receiver keeps
/// the last picture and reports the stream as stopped, so the window never
/// shows an old frame as if it were live.</para>
/// </remarks>
public sealed class TabletReverseServer : IDisposable
{
    private static readonly TimeSpan ScreenChunkTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MicChunkTimeout = TimeSpan.FromSeconds(8);

    private readonly TabletScreenReceiver _screen = new();
    private readonly TabletMicReceiver _mic = new();

    private bool _disposed;

    /// <summary>The pictures the tablet sends.</summary>
    public TabletScreenReceiver Screen => _screen;

    /// <summary>The sound of the tablet microphone.</summary>
    public TabletMicReceiver Mic => _mic;

    /// <summary>True while the tablet may send. Turning it off keeps the routes but refuses new streams.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Answers a reverse route. Returns false when the path is not one of them.</summary>
    public async Task<bool> HandleAsync(
        MediaHttpRequest request, MediaHttpResponse response, CancellationToken token)
    {
        if (_disposed) return false;
        if (!request.Path.StartsWith("/tablet/", StringComparison.OrdinalIgnoreCase)) return false;

        string path = request.Path.TrimEnd('/');
        if (path.Length == 0) path = "/";

        if (path.Equals("/tablet/screen", StringComparison.OrdinalIgnoreCase))
        {
            if (!request.Method.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                await WriteTextAsync(response, 405, "text/plain; charset=utf-8", "POST only", token).ConfigureAwait(false);
                return true;
            }

            await ReceiveScreenAsync(request, response, token).ConfigureAwait(false);
            return true;
        }

        if (path.Equals("/tablet/mic", StringComparison.OrdinalIgnoreCase))
        {
            if (!request.Method.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                await WriteTextAsync(response, 405, "text/plain; charset=utf-8", "POST only", token).ConfigureAwait(false);
                return true;
            }

            await ReceiveMicAsync(request, response, token).ConfigureAwait(false);
            return true;
        }

        if (path.Equals("/tablet/frame", StringComparison.OrdinalIgnoreCase))
        {
            byte[]? frame = _screen.LastFrame;
            if (frame is null)
            {
                response.StatusCode = 204;
                await response.WriteBodyAsync(ReadOnlyMemory<byte>.Empty, token).ConfigureAwait(false);
            }
            else
            {
                response.StatusCode = 200;
                response.ContentType = "image/jpeg";
                await response.WriteBodyAsync(frame, token).ConfigureAwait(false);
            }

            return true;
        }

        if (path.Equals("/tablet/status", StringComparison.OrdinalIgnoreCase))
        {
            await WriteStatusAsync(response, token).ConfigureAwait(false);
            return true;
        }

        return false;
    }

    private async Task ReceiveScreenAsync(
        MediaHttpRequest request, MediaHttpResponse response, CancellationToken token)
    {
        response.KeepAlive = false;
        if (!Enabled || request.Body is null)
        {
            await WriteTextAsync(response, 503, "text/plain; charset=utf-8", "the PC is not taking the tablet screen", token).ConfigureAwait(false);
            return;
        }

        try
        {
            while (!token.IsCancellationRequested)
            {
                using var readLimit = CancellationTokenSource.CreateLinkedTokenSource(token);
                readLimit.CancelAfter(ScreenChunkTimeout);
                MediaHttpChunk? chunk = await request.Body.ReadChunkAsync(readLimit.Token).ConfigureAwait(false);
                if (chunk is null) break;

                MediaHttpChunk piece = chunk.Value;
                try
                {
                    _screen.Push(piece.Buffer, piece.Length);
                }
                finally
                {
                    piece.Return();
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            // The tablet stopped sending frames (sleep or Wi-Fi drop): free the socket promptly.
            response.Abort();
            return;
        }
        catch (Exception)
        {
            // The tablet stopped sharing or left the network.
        }

        await WriteTextAsync(response, 200, "text/plain; charset=utf-8", "stopped", token).ConfigureAwait(false);
    }

    private async Task ReceiveMicAsync(
        MediaHttpRequest request, MediaHttpResponse response, CancellationToken token)
    {
        response.KeepAlive = false;
        if (!Enabled || request.Body is null)
        {
            await WriteTextAsync(response, 503, "text/plain; charset=utf-8", "the PC is not taking the tablet microphone", token).ConfigureAwait(false);
            return;
        }

        try
        {
            while (!token.IsCancellationRequested)
            {
                using var readLimit = CancellationTokenSource.CreateLinkedTokenSource(token);
                readLimit.CancelAfter(MicChunkTimeout);
                MediaHttpChunk? chunk = await request.Body.ReadChunkAsync(readLimit.Token).ConfigureAwait(false);
                if (chunk is null) break;

                MediaHttpChunk piece = chunk.Value;
                try
                {
                    _mic.Push(piece.Buffer, piece.Length);
                }
                finally
                {
                    piece.Return();
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            // The tablet stopped sending microphone blocks: release the half-open upload socket.
            response.Abort();
            return;
        }
        catch (Exception)
        {
            // The tablet stopped the microphone or left the network.
        }

        await WriteTextAsync(response, 200, "text/plain; charset=utf-8", "stopped", token).ConfigureAwait(false);
    }

    private async Task WriteStatusAsync(MediaHttpResponse response, CancellationToken token)
    {
        string route = _mic.Route switch
        {
            TabletMicOutput.VirtualCable => "cable",
            TabletMicOutput.Speakers => "speakers",
            _ => "off",
        };

        string json = JsonSerializer.Serialize(new
        {
            enabled = Enabled,
            screen = _screen.IsReceiving,
            frames = _screen.TotalFrames,
            fps = Math.Round(_screen.FramesPerSecond, 1),
            kbPerSecond = Math.Round(_screen.BytesPerSecond / 1024, 0),
            mic = _mic.IsReceiving,
            blocks = _mic.TotalBlocks,
            micLevel = Math.Round(_mic.Level, 3),
            micRoute = route,
            micDevice = _mic.DeviceName,
            micProblem = _mic.Problem,
        });

        await WriteTextAsync(response, 200, "application/json; charset=utf-8", json, token).ConfigureAwait(false);
    }

    private static async Task WriteTextAsync(
        MediaHttpResponse response, int status, string contentType, string text, CancellationToken token)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        response.StatusCode = status;
        response.ContentType = contentType;
        await response.WriteBodyAsync(bytes, token).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _screen.Dispose();
        _mic.Dispose();
    }
}
