using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Cryptography;

namespace Jellyfin.Server.Implementations.Users;

/// <summary>
/// Stores a hashed profile PIN in the user's preferences and limits how often it can be guessed.
/// </summary>
public class ProfilePinManager : IProfilePinManager
{
    /// <summary>
    /// The number of wrong PINs allowed before checks are refused.
    /// </summary>
    internal const int MaxAttempts = 5;

    /// <summary>
    /// The length of the first lockout. Each lockout after it lasts twice as long, up to a day.
    /// </summary>
    internal static readonly TimeSpan BaseLockout = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan _maxLockout = TimeSpan.FromDays(1);

    private readonly IUserManager _userManager;
    private readonly ICryptoProvider _cryptoProvider;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<Guid, AttemptState> _attempts = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="ProfilePinManager"/> class.
    /// </summary>
    /// <param name="userManager">The user manager.</param>
    /// <param name="cryptoProvider">The crypto provider.</param>
    public ProfilePinManager(IUserManager userManager, ICryptoProvider cryptoProvider)
        : this(userManager, cryptoProvider, TimeProvider.System)
    {
    }

    internal ProfilePinManager(IUserManager userManager, ICryptoProvider cryptoProvider, TimeProvider timeProvider)
    {
        _userManager = userManager;
        _cryptoProvider = cryptoProvider;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public bool HasPin(User user)
        => GetStoredHash(user) is not null;

    /// <inheritdoc />
    public bool IsValidPin(string? pin)
        => pin is { Length: >= 4 and <= 6 } && pin.All(char.IsAsciiDigit);

    /// <inheritdoc />
    public bool CanHavePin(User user)
    {
        ArgumentNullException.ThrowIfNull(user);

        // Other authentication providers, such as LDAP, keep the password elsewhere
        return !string.Equals(user.AuthenticationProviderId, typeof(DefaultAuthenticationProvider).FullName, StringComparison.Ordinal)
            || !string.IsNullOrEmpty(user.Password);
    }

    /// <inheritdoc />
    public async Task SetPinAsync(User user, string? pin)
    {
        ArgumentNullException.ThrowIfNull(user);

        if (string.IsNullOrEmpty(pin))
        {
            var existing = user.Preferences.FirstOrDefault(p => p.Kind == PreferenceKind.ProfilePin);
            if (existing is not null)
            {
                user.Preferences.Remove(existing);
            }
        }
        else
        {
            if (!IsValidPin(pin))
            {
                throw new ArgumentException("A PIN must be 4 to 6 digits.", nameof(pin));
            }

            var hash = _cryptoProvider.CreatePasswordHash(pin).ToString();
            var existing = user.Preferences.FirstOrDefault(p => p.Kind == PreferenceKind.ProfilePin);
            if (existing is null)
            {
                user.Preferences.Add(new Preference(PreferenceKind.ProfilePin, hash));
            }
            else
            {
                existing.Value = hash;
            }
        }

        _attempts.TryRemove(user.Id, out _);
        await _userManager.UpdateUserAsync(user).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public ProfilePinResult VerifyPin(User user, string pin)
    {
        ArgumentNullException.ThrowIfNull(user);

        var storedHash = GetStoredHash(user);
        if (storedHash is null)
        {
            return ProfilePinResult.NotSet;
        }

        var state = _attempts.GetOrAdd(user.Id, _ => new AttemptState());
        lock (state)
        {
            var now = _timeProvider.GetUtcNow();
            if (now < state.LockedUntil)
            {
                return ProfilePinResult.LockedOut;
            }

            if (_cryptoProvider.Verify(PasswordHash.Parse(storedHash), pin ?? string.Empty))
            {
                _attempts.TryRemove(user.Id, out _);
                return ProfilePinResult.Success;
            }

            if (++state.Failures >= MaxAttempts)
            {
                var lockout = BaseLockout * Math.Pow(2, state.Lockouts);
                state.LockedUntil = now + (lockout > _maxLockout ? _maxLockout : lockout);
                state.Lockouts++;
                state.Failures = 0;
                return ProfilePinResult.LockedOut;
            }

            return ProfilePinResult.Mismatch;
        }
    }

    /// <inheritdoc />
    public void ClearFailedAttempts(Guid userId)
        => _attempts.TryRemove(userId, out _);

    private static string? GetStoredHash(User user)
    {
        var value = user.Preferences.FirstOrDefault(p => p.Kind == PreferenceKind.ProfilePin)?.Value;
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private sealed class AttemptState
    {
        public int Failures { get; set; }

        public int Lockouts { get; set; }

        public DateTimeOffset LockedUntil { get; set; }
    }
}
