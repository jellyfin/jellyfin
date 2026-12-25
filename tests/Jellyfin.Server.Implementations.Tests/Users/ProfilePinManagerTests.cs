using System;
using System.Linq;
using System.Threading.Tasks;
using Emby.Server.Implementations.Cryptography;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Server.Implementations.Users;
using MediaBrowser.Controller.Library;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Users;

public class ProfilePinManagerTests
{
    private readonly Mock<IUserManager> _userManager = new();
    private readonly ManualTimeProvider _time = new();
    private readonly ProfilePinManager _subject;

    public ProfilePinManagerTests()
    {
        _subject = new ProfilePinManager(_userManager.Object, new CryptographyProvider(), _time);
    }

    [Theory]
    [InlineData("1234", true)]
    [InlineData("123456", true)]
    [InlineData("123", false)]
    [InlineData("1234567", false)]
    [InlineData("12a4", false)]
    [InlineData("１２３４", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValidPin_ChecksLengthAndDigits(string? pin, bool expected)
        => Assert.Equal(expected, _subject.IsValidPin(pin));

    [Fact]
    public async Task SetPinAsync_StoresHashNotPin()
    {
        var user = NewUser();

        await _subject.SetPinAsync(user, "2468");

        var stored = user.Preferences.Single(p => p.Kind == PreferenceKind.ProfilePin).Value;
        Assert.DoesNotContain("2468", stored, StringComparison.Ordinal);
        Assert.StartsWith("$PBKDF2", stored, StringComparison.Ordinal);
        Assert.True(_subject.HasPin(user));
        _userManager.Verify(m => m.UpdateUserAsync(user), Times.Once);
    }

    [Fact]
    public async Task SetPinAsync_Null_RemovesPin()
    {
        var user = NewUser();
        await _subject.SetPinAsync(user, "2468");

        await _subject.SetPinAsync(user, null);

        Assert.False(_subject.HasPin(user));
        Assert.Equal(ProfilePinResult.NotSet, _subject.VerifyPin(user, "2468"));
    }

    [Fact]
    public async Task SetPinAsync_Invalid_Throws()
        => await Assert.ThrowsAsync<ArgumentException>(() => _subject.SetPinAsync(NewUser(), "12"));

    [Fact]
    public async Task VerifyPin_RightAndWrong()
    {
        var user = NewUser();
        await _subject.SetPinAsync(user, "2468");

        Assert.Equal(ProfilePinResult.Mismatch, _subject.VerifyPin(user, "1357"));
        Assert.Equal(ProfilePinResult.Success, _subject.VerifyPin(user, "2468"));
    }

    [Fact]
    public async Task VerifyPin_LocksOutAfterTooManyWrongPins()
    {
        var user = NewUser();
        await _subject.SetPinAsync(user, "2468");

        for (var i = 1; i < ProfilePinManager.MaxAttempts; i++)
        {
            Assert.Equal(ProfilePinResult.Mismatch, _subject.VerifyPin(user, "0000"));
        }

        Assert.Equal(ProfilePinResult.LockedOut, _subject.VerifyPin(user, "0000"));

        Assert.Equal(ProfilePinResult.LockedOut, _subject.VerifyPin(user, "2468"));

        _time.Advance(ProfilePinManager.BaseLockout);
        Assert.Equal(ProfilePinResult.Success, _subject.VerifyPin(user, "2468"));
    }

    [Fact]
    public async Task VerifyPin_LockoutDoublesEachTime()
    {
        var user = NewUser();
        await _subject.SetPinAsync(user, "2468");

        FailUntilLockedOut(user);
        _time.Advance(ProfilePinManager.BaseLockout);
        FailUntilLockedOut(user);

        _time.Advance(ProfilePinManager.BaseLockout);
        Assert.Equal(ProfilePinResult.LockedOut, _subject.VerifyPin(user, "2468"));

        _time.Advance(ProfilePinManager.BaseLockout);
        Assert.Equal(ProfilePinResult.Success, _subject.VerifyPin(user, "2468"));
    }

    [Fact]
    public async Task VerifyPin_RightPinResetsCount()
    {
        var user = NewUser();
        await _subject.SetPinAsync(user, "2468");

        for (var round = 0; round < 3; round++)
        {
            for (var i = 1; i < ProfilePinManager.MaxAttempts; i++)
            {
                Assert.Equal(ProfilePinResult.Mismatch, _subject.VerifyPin(user, "0000"));
            }

            Assert.Equal(ProfilePinResult.Success, _subject.VerifyPin(user, "2468"));
        }
    }

    [Fact]
    public async Task SetPinAsync_ClearsLockout()
    {
        var user = NewUser();
        await _subject.SetPinAsync(user, "2468");
        FailUntilLockedOut(user);

        await _subject.SetPinAsync(user, "1357");

        Assert.Equal(ProfilePinResult.Success, _subject.VerifyPin(user, "1357"));
    }

    [Fact]
    public async Task ClearFailedAttempts_EndsLockout()
    {
        var user = NewUser();
        await _subject.SetPinAsync(user, "2468");
        FailUntilLockedOut(user);

        _subject.ClearFailedAttempts(user.Id);

        Assert.Equal(ProfilePinResult.Success, _subject.VerifyPin(user, "2468"));
    }

    [Fact]
    public void CanHavePin_NeedsPasswordWithDefaultProvider()
    {
        var provider = typeof(DefaultAuthenticationProvider).FullName!;
        Assert.False(_subject.CanHavePin(new User("kid", provider, "default")));
        Assert.True(_subject.CanHavePin(new User("adult", provider, "default") { Password = "$PBKDF2-SHA512$iterations=1$00$00" }));
        Assert.True(_subject.CanHavePin(new User("ldap", "LDAP-Auth", "default")));
    }

    private static User NewUser() => new("kid", "default", "default");

    private void FailUntilLockedOut(User user)
    {
        for (var i = 0; i < ProfilePinManager.MaxAttempts; i++)
        {
            _subject.VerifyPin(user, "0000");
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
