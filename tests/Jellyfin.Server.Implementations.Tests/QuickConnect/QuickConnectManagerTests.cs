using System;
using System.Linq;
using System.Threading.Tasks;
using AutoFixture;
using AutoFixture.AutoMoq;
using Emby.Server.Implementations.QuickConnect;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Authentication;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Configuration;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.QuickConnect
{
    public class QuickConnectManagerTests
    {
        private static readonly AuthorizationInfo _quickConnectAuthInfo = new AuthorizationInfo
        {
            Device = "Device",
            DeviceId = "DeviceId",
            Client = "Client",
            Version = "1.0.0"
        };

        private readonly Fixture _fixture;
        private readonly ServerConfiguration _config;
        private readonly QuickConnectManager _quickConnectManager;

        public QuickConnectManagerTests()
        {
            _config = new ServerConfiguration();
            var configManager = new Mock<IServerConfigurationManager>();
            configManager.Setup(x => x.Configuration).Returns(_config);

            _fixture = new Fixture();
            _fixture.Customize(new AutoMoqCustomization
            {
                ConfigureMembers = true
            }).Inject(configManager.Object);

            // User object contains circular references.
            _fixture.Behaviors.OfType<ThrowingRecursionBehavior>().ToList()
                .ForEach(b => _fixture.Behaviors.Remove(b));
            _fixture.Behaviors.Add(new OmitOnRecursionBehavior());

            _quickConnectManager = _fixture.Create<QuickConnectManager>();
        }

        [Fact]
        public void IsEnabled_QuickConnectUnavailable_False()
        {
            _config.QuickConnectAvailable = false;
            Assert.False(_quickConnectManager.IsEnabled);
        }

        [Theory]
        [InlineData("", "DeviceId", "Client", "1.0.0")]
        [InlineData("Device", "", "Client", "1.0.0")]
        [InlineData("Device", "DeviceId", "", "1.0.0")]
        [InlineData("Device", "DeviceId", "Client", "")]
        public void TryConnect_InvalidAuthorizationInfo_ThrowsArgumentException(string device, string deviceId, string client, string version)
            => Assert.Throws<ArgumentException>(() => _quickConnectManager.TryConnect(
                new AuthorizationInfo
                {
                    Device = device,
                    DeviceId = deviceId,
                    Client = client,
                    Version = version
                }));

        [Fact]
        public void TryConnect_QuickConnectUnavailable_ThrowsAuthenticationException()
        {
            _config.QuickConnectAvailable = false;
            Assert.Throws<AuthenticationException>(() => _quickConnectManager.TryConnect(_quickConnectAuthInfo));
        }

        [Fact]
        public void CheckRequestStatus_QuickConnectUnavailable_ThrowsAuthenticationException()
        {
            _config.QuickConnectAvailable = false;
            Assert.Throws<AuthenticationException>(() => _quickConnectManager.CheckRequestStatus(string.Empty));
        }

        [Fact]
        public async Task AuthorizeRequest_QuickConnectUnavailable_ThrowsAuthenticationException()
        {
            _config.QuickConnectAvailable = false;
            await Assert.ThrowsAsync<AuthenticationException>(() => _quickConnectManager.AuthorizeRequest(Guid.Empty, string.Empty));
        }

        [Fact]
        public void GetAuthorizedRequest_QuickConnectUnavailable_ThrowsAuthenticationException()
        {
            _config.QuickConnectAvailable = false;
            Assert.Throws<AuthenticationException>(() => _quickConnectManager.GetAuthorizedRequest(string.Empty));
        }

        [Fact]
        public void IsEnabled_QuickConnectAvailable_True()
        {
            _config.QuickConnectAvailable = true;
            Assert.True(_quickConnectManager.IsEnabled);
        }

        [Fact]
        public void CheckRequestStatus_QuickConnectAvailable_Success()
        {
            _config.QuickConnectAvailable = true;
            var res1 = _quickConnectManager.TryConnect(_quickConnectAuthInfo);
            var res2 = _quickConnectManager.CheckRequestStatus(res1.Secret);
            Assert.Equal(res1, res2);
        }

        [Fact]
        public void CheckRequestStatus_UnknownSecret_ThrowsResourceNotFoundException()
        {
            _config.QuickConnectAvailable = true;
            Assert.Throws<ResourceNotFoundException>(() => _quickConnectManager.CheckRequestStatus("Unknown secret"));
        }

        [Fact]
        public void GetAuthorizedRequest_UnknownSecret_ThrowsResourceNotFoundException()
        {
            _config.QuickConnectAvailable = true;
            Assert.Throws<ResourceNotFoundException>(() => _quickConnectManager.GetAuthorizedRequest("Unknown secret"));
        }

        [Fact]
        public async Task AuthorizeRequest_QuickConnectAvailable_Success()
        {
            _config.QuickConnectAvailable = true;
            var res = _quickConnectManager.TryConnect(_quickConnectAuthInfo);
            Assert.True(await _quickConnectManager.AuthorizeRequest(Guid.Empty, res.Code));
        }

        [Fact]
        public void GetPendingRequests_QuickConnectUnavailable_ThrowsAuthenticationException()
        {
            _config.QuickConnectAvailable = false;
            Assert.Throws<AuthenticationException>(() => _quickConnectManager.GetPendingRequests());
        }

        [Fact]
        public async Task GetPendingRequests_ReturnsUnauthenticatedRequestsNewestFirst()
        {
            _config.QuickConnectAvailable = true;
            var older = _quickConnectManager.TryConnect(new AuthorizationInfo
            {
                Device = "Living Room TV",
                DeviceId = "tv-1",
                Client = "Swiftfin",
                Version = "1.3.0"
            });
            older.DateAdded = DateTime.UtcNow.AddSeconds(-30);

            var authorized = _quickConnectManager.TryConnect(new AuthorizationInfo
            {
                Device = "Tablet",
                DeviceId = "tab-1",
                Client = "Jellyfin",
                Version = "2.0.0"
            });
            await _quickConnectManager.AuthorizeRequest(Guid.Empty, authorized.Code);

            var newer = _quickConnectManager.TryConnect(new AuthorizationInfo
            {
                Device = "Bedroom TV",
                DeviceId = "tv-2",
                Client = "Swiftfin",
                Version = "1.3.0"
            });
            newer.DateAdded = DateTime.UtcNow.AddSeconds(-5);

            var pending = _quickConnectManager.GetPendingRequests();

            Assert.Equal(2, pending.Count);
            Assert.Equal(newer.Code, pending[0].Code);
            Assert.Equal("Bedroom TV", pending[0].DeviceName);
            Assert.Equal("Swiftfin", pending[0].AppName);
            Assert.Equal("1.3.0", pending[0].AppVersion);
            Assert.Equal(older.Code, pending[1].Code);
            Assert.DoesNotContain(pending, x => x.Code == authorized.Code);
        }

        [Fact]
        public void CancelRequest_QuickConnectUnavailable_ThrowsAuthenticationException()
        {
            _config.QuickConnectAvailable = false;
            Assert.Throws<AuthenticationException>(() => _quickConnectManager.CancelRequest("123456"));
        }

        [Fact]
        public async Task CancelRequest_HandlesPendingUnknownAndAuthorizedRequests()
        {
            _config.QuickConnectAvailable = true;
            var pending = _quickConnectManager.TryConnect(_quickConnectAuthInfo);
            var authorized = _quickConnectManager.TryConnect(new AuthorizationInfo
            {
                Device = "Other Device",
                DeviceId = "other-id",
                Client = "Client",
                Version = "1.0.0"
            });
            await _quickConnectManager.AuthorizeRequest(Guid.Empty, authorized.Code);

            Assert.True(_quickConnectManager.CancelRequest($" {pending.Code} "));
            Assert.False(_quickConnectManager.CancelRequest(pending.Code));
            Assert.False(_quickConnectManager.CancelRequest("999999"));
            Assert.False(_quickConnectManager.CancelRequest(string.Empty));
            Assert.False(_quickConnectManager.CancelRequest(authorized.Code));
            Assert.Empty(_quickConnectManager.GetPendingRequests());
        }
    }
}
