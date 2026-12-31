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
    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("0.1.2.3")]
    [InlineData("169.254.169.254")]
    [InlineData("169.254.0.1")]
    [InlineData("224.0.0.1")]
    [InlineData("239.255.255.250")]
    [InlineData("255.255.255.255")]
    [InlineData("::")]
    [InlineData("fe80::1")]
    [InlineData("fec0::1")]
    [InlineData("ff02::1")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("2002:a9fe:a9fe::")]
    [InlineData("64:ff9b::a9fe:a9fe")]
    public static void IsRestrictedAddress_RestrictedTarget_True(string address)
    {
        Assert.True(HttpClientExtension.IsRestrictedAddress(IPAddress.Parse(address)));
    }

    [Theory]
    // Public addresses.
    [InlineData("1.1.1.1")]
    [InlineData("93.184.216.34")]
    [InlineData("2606:4700:4700::1111")]
    // Loopback, for services running next to the server.
    [InlineData("127.0.0.1")]
    [InlineData("127.1.2.3")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    // RFC1918 and the IPv6 unique local range stay reachable for LAN tuners and local services.
    [InlineData("10.0.0.5")]
    [InlineData("172.16.0.5")]
    [InlineData("192.168.1.10")]
    [InlineData("fd00::1")]
    [InlineData("::ffff:192.168.1.10")]
    // 6to4 and NAT64 wrapping a routable address are not restricted.
    [InlineData("2002:0101:0101::")]
    [InlineData("64:ff9b::0101:0101")]
    public static void IsRestrictedAddress_AllowedTarget_False(string address)
    {
        Assert.False(HttpClientExtension.IsRestrictedAddress(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    public static async Task OnConnect_ServiceOnTheSameMachine_IsReachable(string host)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = Task.Run(
            async () =>
            {
                using var connection = await listener.AcceptTcpClientAsync(cancellationToken);
                var stream = connection.GetStream();
                _ = await stream.ReadAsync(new byte[4096], cancellationToken);
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"u8.ToArray(), cancellationToken);
            },
            cancellationToken);

        using var handler = new SocketsHttpHandler { ConnectCallback = HttpClientExtension.OnConnect, UseProxy = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        Assert.Equal("ok", await client.GetStringAsync(new Uri($"http://{host}:{port}/"), cancellationToken));
        await server;
    }

    [Theory]
    [InlineData("169.254.169.254")]
    [InlineData("[fe80::1]")]
    public static async Task OnConnect_RestrictedLiteral_IsBlocked(string host)
    {
        using var handler = new SocketsHttpHandler { ConnectCallback = HttpClientExtension.OnConnect, UseProxy = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(new Uri($"http://{host}/"), TestContext.Current.CancellationToken));

        Assert.Contains("restricted address", ex.Message + ex.InnerException?.Message, StringComparison.Ordinal);
    }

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
