namespace Tether.Core.Network;

using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Safe socket connection helper methods that guarantee all pending background
/// connect tasks are observed even when cancelled or timed out.
/// Eliminates TaskScheduler.UnobservedTaskException (SocketException 995: WSA_OPERATION_ABORTED).
/// </summary>
/// <remarks>
/// Every overload passes the address through <see cref="LocalOnly"/> first, so
/// no connection of this program can leave the local network and no name is
/// ever resolved by a name server.
/// </remarks>
public static class TcpClientExtensions
{
    /// <summary>
    /// Connects to a host name or IP string, ensuring any late-arriving cancellation
    /// or abortion exception is observed synchronously without escaping to the finalizer thread.
    /// Only <c>localhost</c> and a literal address on the local network are taken.
    /// </summary>
    public static async Task SafeConnectAsync(this TcpClient client, string host, int port, CancellationToken token = default)
    {
        if (!LocalOnly.TryGetLocalAddress(host, out IPAddress address))
        {
            throw new SocketException((int)SocketError.HostUnreachable)
            {
                HelpLink = LocalOnly.Refusal(host),
            };
        }

        var task = client.ConnectAsync(address, port, token).AsTask();
        _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        await task.ConfigureAwait(false);
    }

    /// <summary>
    /// Connects to an IPAddress, ensuring any late-arriving cancellation
    /// or abortion exception is observed synchronously without escaping to the finalizer thread.
    /// </summary>
    public static async Task SafeConnectAsync(this TcpClient client, IPAddress address, int port, CancellationToken token = default)
    {
        if (!LocalOnly.IsLocal(address))
        {
            throw new SocketException((int)SocketError.HostUnreachable)
            {
                HelpLink = LocalOnly.Refusal(address?.ToString()),
            };
        }

        var task = client.ConnectAsync(address, port, token).AsTask();
        _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        await task.ConfigureAwait(false);
    }

    /// <summary>
    /// Connects to an IPEndPoint, ensuring any late-arriving cancellation
    /// or abortion exception is observed synchronously without escaping to the finalizer thread.
    /// </summary>
    public static async Task SafeConnectAsync(this TcpClient client, IPEndPoint remoteEP, CancellationToken token = default)
    {
        if (remoteEP is null || !LocalOnly.IsLocal(remoteEP.Address))
        {
            throw new SocketException((int)SocketError.HostUnreachable)
            {
                HelpLink = LocalOnly.Refusal(remoteEP?.Address?.ToString()),
            };
        }

        var task = client.ConnectAsync(remoteEP, token).AsTask();
        _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        await task.ConfigureAwait(false);
    }
}
