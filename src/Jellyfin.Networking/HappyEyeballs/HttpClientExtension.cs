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
        var endPoint = context.DnsEndPoint;

        // Without IPv6 resolve IPv4 addresses only. Parallel reports the error of whichever family fails last,
        // so only race the families when both may be used and the host is not a literal address.
        var algorithm = ConnectAlgorithm.Default;
        if (!UseIPv6)
        {
            endPoint = new DnsEndPoint(endPoint.Host, endPoint.Port, AddressFamily.InterNetwork);
        }
        else if (!IPAddress.TryParse(endPoint.Host, out _))
        {
            algorithm = ConnectAlgorithm.Parallel;
        }

        // Reject restricted destinations before opening a connection. Fail closed if any resolved address is restricted.
        await EnsureAllowedAsync(endPoint, cancellationToken).ConfigureAwait(false);

        var socket = await ConnectAsync(endPoint, algorithm, cancellationToken).ConfigureAwait(false);
        try
        {
            // The runtime resolves the host again while connecting, so check the address actually connected to as well,
            // to keep the guard above from being bypassed via DNS rebinding.
            if (socket.RemoteEndPoint is IPEndPoint remote && IsRestrictedAddress(remote.Address))
            {
                throw new HttpRequestException($"Blocked attempt to connect to a restricted address '{remote.Address}' for host '{endPoint.Host}'.");
            }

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

    private static async Task EnsureAllowedAsync(DnsEndPoint endPoint, CancellationToken cancellationToken)
    {
        IPAddress[] addresses = IPAddress.TryParse(endPoint.Host, out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(endPoint.Host, endPoint.AddressFamily, cancellationToken).ConfigureAwait(false);

        foreach (var address in addresses)
        {
            if (IsRestrictedAddress(address))
            {
                throw new HttpRequestException($"Blocked attempt to connect to a restricted address '{address}' for host '{endPoint.Host}'.");
            }
        }
    }

    private static async Task<Socket> ConnectAsync(DnsEndPoint endPoint, ConnectAlgorithm algorithm, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var args = new ConnectEventArgs { RemoteEndPoint = endPoint };
        await using (cancellationToken.UnsafeRegister(static state => Socket.CancelConnectAsync((SocketAsyncEventArgs)state!), args).ConfigureAwait(false))
        {
            if (!Socket.ConnectAsync(SocketType.Stream, ProtocolType.Tcp, args, algorithm))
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

    /// <summary>
    /// Returns whether the address must not be connected to.
    /// Loopback, unique local addresses (fc00::/7) and RFC1918 ranges are deliberately allowed so
    /// tuners, guide sources and metadata services on this machine or the LAN keep working. Link-local
    /// destinations, which include the cloud metadata endpoints, and addresses that are no valid
    /// unicast destination are rejected.
    /// </summary>
    /// <param name="address">The resolved destination address.</param>
    /// <returns><c>true</c> if the address must not be connected to; otherwise <c>false</c>.</returns>
    internal static bool IsRestrictedAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            return bytes[0] switch
            {
                // "This network" (0.0.0.0/8), not a valid destination.
                0 => true,
                // Link-local (169.254.0.0/16), which contains the 169.254.169.254 cloud metadata endpoint.
                169 when bytes[1] == 254 => true,
                // Multicast (224.0.0.0/4) plus reserved and limited broadcast (240.0.0.0/4).
                >= 224 => true,
                _ => false
            };
        }

        return address.IsIPv6LinkLocal
            || address.IsIPv6SiteLocal
            || address.IsIPv6Multicast
            || IsRestrictedEmbeddedIPv4(address);
    }

    private static bool IsRestrictedEmbeddedIPv4(IPAddress address)
    {
        var bytes = address.GetAddressBytes();

        // 6to4 (2002::/16) carries the IPv4 address in the next four bytes.
        if (bytes[0] == 0x20 && bytes[1] == 0x02)
        {
            return IsRestrictedAddress(new IPAddress(bytes.AsSpan(2, 4)));
        }

        // NAT64 well-known prefix (64:ff9b::/96).
        if (bytes[0] == 0x00 && bytes[1] == 0x64 && bytes[2] == 0xFF && bytes[3] == 0x9B
            && !bytes.AsSpan(4, 8).ContainsAnyExcept((byte)0))
        {
            return IsRestrictedAddress(new IPAddress(bytes.AsSpan(12, 4)));
        }

        // Deprecated IPv4-compatible form (::a.b.c.d). Also catches the unspecified address (::).
        if (!bytes.AsSpan(0, 12).ContainsAnyExcept((byte)0))
        {
            return IsRestrictedAddress(new IPAddress(bytes.AsSpan(12, 4)));
        }

        return false;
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
