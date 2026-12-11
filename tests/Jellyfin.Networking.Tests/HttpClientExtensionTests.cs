using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using Jellyfin.Networking.HappyEyeballs;
using Xunit;

namespace Jellyfin.Networking.Tests;

// NetworkManager tests set the static UseIPv6, so this class must not run alongside them.
[CollectionDefinition(nameof(HttpClientExtensionTests), DisableParallelization = true)]
[Collection(nameof(HttpClientExtensionTests))]
public sealed class HttpClientExtensionTests
{
    [Fact]
    public async Task OnConnect_ClosedPortOnIPv4Literal_ReportsConnectionRefused()
    {
        var port = GetClosedPort(IPAddress.Loopback);

        var error = await GetSocketErrorAsync($"http://127.0.0.1:{port}/");

        Assert.Equal(SocketError.ConnectionRefused, error);
    }

    [Fact]
    public async Task OnConnect_IPv6Disabled_DoesNotConnectOverIPv6()
    {
        Assert.SkipUnless(Socket.OSSupportsIPv6, "Requires IPv6 loopback.");
        using var listener = new TcpListener(IPAddress.IPv6Loopback, 0);
        listener.Server.DualMode = false;
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Assert.SkipUnless(IsClosed(IPAddress.Loopback, port), "Port is taken on IPv4 loopback.");

        var previous = HttpClientExtension.UseIPv6;
        HttpClientExtension.UseIPv6 = false;
        try
        {
            var error = await GetSocketErrorAsync($"http://localhost:{port}/");

            Assert.Equal(SocketError.ConnectionRefused, error);
        }
        finally
        {
            HttpClientExtension.UseIPv6 = previous;
        }
    }

    private static async Task<SocketError?> GetSocketErrorAsync(string url)
    {
        using var handler = new SocketsHttpHandler { ConnectCallback = HttpClientExtension.OnConnect };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(url, TestContext.Current.CancellationToken));
        return (ex.InnerException as SocketException)?.SocketErrorCode;
    }

    private static int GetClosedPort(IPAddress address)
    {
        using var listener = new TcpListener(address, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static bool IsClosed(IPAddress address, int port)
    {
        try
        {
            using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            socket.Connect(address, port);
            return false;
        }
        catch (SocketException)
        {
            return true;
        }
    }
}
