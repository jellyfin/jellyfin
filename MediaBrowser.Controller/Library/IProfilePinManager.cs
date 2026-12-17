using System;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;

namespace MediaBrowser.Controller.Library;

/// <summary>
/// Manages the optional PIN a user can put on their profile.
/// </summary>
/// <remarks>
/// A profile PIN never signs anyone in. It lets a client that already holds the user's
/// access token, such as a shared TV, check who is in front of it before opening the profile.
/// </remarks>
public interface IProfilePinManager
{
    /// <summary>
    /// Gets a value indicating whether the user has a profile PIN.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <returns><c>true</c> if the user has a PIN.</returns>
    bool HasPin(User user);

    /// <summary>
    /// Checks whether a string is an acceptable PIN.
    /// </summary>
    /// <param name="pin">The PIN.</param>
    /// <returns><c>true</c> if the PIN is 4 to 6 digits.</returns>
    bool IsValidPin(string? pin);

    /// <summary>
    /// Checks whether a user can be given a PIN. A user who signs in without a password can't.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <returns><c>true</c> if the user can have a PIN.</returns>
    bool CanHavePin(User user);

    /// <summary>
    /// Sets or removes the user's profile PIN.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="pin">The new PIN, or <c>null</c> to remove it.</param>
    /// <returns>A task representing the update.</returns>
    Task SetPinAsync(User user, string? pin);

    /// <summary>
    /// Checks a PIN against the user's profile PIN.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="pin">The PIN that was entered.</param>
    /// <returns>The outcome.</returns>
    ProfilePinResult VerifyPin(User user, string pin);

    /// <summary>
    /// Forgets the user's wrong PINs and ends any lockout, for example after they sign in with their password.
    /// </summary>
    /// <param name="userId">The user id.</param>
    void ClearFailedAttempts(Guid userId);
}
