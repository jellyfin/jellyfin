using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Networking.HappyEyeballs;

/// <summary>
/// Connect callback for <see cref="SocketsHttpHandler"/> using the runtime's native Happy Eyeballs (<see cref="ConnectAlgorithm.Parallel"/>).
/// </summary>
public static class HttpClientExtension
{
    /// <summary>
    /// Gets or sets a value indicating whether the client should use IPv6.
    /// </summary>
    public static bool UseIPv6 { get; set; } = true;

    /// <summary>
    /// Implements the httpclient callback method.
    /// </summary>
    /// <param name="context">The <see cref="SocketsHttpConnectionContext"/> instance.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> instance.</param>
    /// <returns>The http steam.</returns>
    public static async ValueTask<Stream> OnConnect(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var socket = await ConnectAsync(context.DnsEndPoint, UseIPv6, cancellationToken).ConfigureAwait(false);
        try
        {
            // Turn off Nagle's algorithm since it degrades performance in most HttpClient scenarios.
            socket.NoDelay = true;

            // The stream takes ownership of the socket, closing it when it's disposed.
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task<Socket> ConnectAsync(DnsEndPoint endPoint, bool useIPv6, CancellationToken cancellationToken)
    {
        IPAddress[] addresses;
        if (IPAddress.TryParse(endPoint.Host, out var literal))
        {
            addresses = [literal];
        }
        else
        {
            var family = useIPv6 ? AddressFamily.Unspecified : AddressFamily.InterNetwork;
            addresses = await Dns.GetHostAddressesAsync(endPoint.Host, family, cancellationToken).ConfigureAwait(false);
            if (addresses.Length == 0)
            {
                throw new SocketException((int)SocketError.HostNotFound);
            }
        }

        // Parallel reports the error of whichever family fails last, so only race when both families exist.
        if (Array.TrueForAll(addresses, a => a.AddressFamily == addresses[0].AddressFamily))
        {
            return await ConnectSequentialAsync(addresses, endPoint.Port, cancellationToken).ConfigureAwait(false);
        }

        return await ConnectParallelAsync(endPoint, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<Socket> ConnectSequentialAsync(IPAddress[] addresses, int port, CancellationToken cancellationToken)
    {
        var socket = new Socket(addresses[0].AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(addresses, port, cancellationToken).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task<Socket> ConnectParallelAsync(DnsEndPoint endPoint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var args = new ConnectEventArgs { RemoteEndPoint = endPoint };
        await using (cancellationToken.UnsafeRegister(static state => Socket.CancelConnectAsync((SocketAsyncEventArgs)state!), args).ConfigureAwait(false))
        {
            if (!Socket.ConnectAsync(SocketType.Stream, ProtocolType.Tcp, args, ConnectAlgorithm.Parallel))
            {
                args.SetResult();
            }

            try
            {
                return await args.Task.ConfigureAwait(false);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.OperationAborted && cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(null, ex, cancellationToken);
            }
        }
    }

    private sealed class ConnectEventArgs : SocketAsyncEventArgs
    {
        private readonly TaskCompletionSource<Socket> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<Socket> Task => _tcs.Task;

        public void SetResult()
        {
            if (SocketError == SocketError.Success && ConnectSocket is not null)
            {
                _tcs.TrySetResult(ConnectSocket);
            }
            else
            {
                _tcs.TrySetException(ConnectByNameError ?? new SocketException((int)SocketError));
            }
        }

        protected override void OnCompleted(SocketAsyncEventArgs e) => SetResult();
    }
}
