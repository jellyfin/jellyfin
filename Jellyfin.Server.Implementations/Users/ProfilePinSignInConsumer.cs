using System.Threading.Tasks;
using MediaBrowser.Controller.Events;
using MediaBrowser.Controller.Events.Authentication;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Server.Implementations.Users;

/// <summary>
/// Ends a profile PIN lockout once the user signs in another way, so the PIN works again.
/// </summary>
public class ProfilePinSignInConsumer : IEventConsumer<AuthenticationResultEventArgs>
{
    private readonly IProfilePinManager _profilePinManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProfilePinSignInConsumer"/> class.
    /// </summary>
    /// <param name="profilePinManager">The profile PIN manager.</param>
    public ProfilePinSignInConsumer(IProfilePinManager profilePinManager)
    {
        _profilePinManager = profilePinManager;
    }

    /// <inheritdoc />
    public Task OnEvent(AuthenticationResultEventArgs eventArgs)
    {
        _profilePinManager.ClearFailedAttempts(eventArgs.User.Id);
        return Task.CompletedTask;
    }
}
