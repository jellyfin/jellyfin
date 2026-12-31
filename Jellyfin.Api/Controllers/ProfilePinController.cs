using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Jellyfin.Api.Constants;
using Jellyfin.Api.Extensions;
using Jellyfin.Api.Models.UserDtos;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// Profile PIN controller.
/// </summary>
/// <remarks>
/// A profile PIN never signs anyone in. A client that already holds the user's token,
/// such as a TV shared by a family, uses it to check who is there before opening the profile.
/// </remarks>
[Route("Users/Pin")]
[Authorize]
public class ProfilePinController : BaseJellyfinApiController
{
    private readonly IUserManager _userManager;
    private readonly IProfilePinManager _profilePinManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProfilePinController"/> class.
    /// </summary>
    /// <param name="userManager">Instance of the <see cref="IUserManager"/> interface.</param>
    /// <param name="profilePinManager">Instance of the <see cref="IProfilePinManager"/> interface.</param>
    public ProfilePinController(IUserManager userManager, IProfilePinManager profilePinManager)
    {
        _userManager = userManager;
        _profilePinManager = profilePinManager;
    }

    /// <summary>
    /// Gets whether a user has a profile PIN.
    /// </summary>
    /// <param name="userId">The user id. Only administrators can ask about another user.</param>
    /// <response code="200">PIN status returned.</response>
    /// <response code="400">No user was given.</response>
    /// <response code="403">User is not allowed to see this user's PIN status.</response>
    /// <response code="404">User not found.</response>
    /// <returns>A <see cref="UserPinStatusDto"/>.</returns>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<UserPinStatusDto> GetPinStatus([FromQuery] Guid? userId)
    {
        var (user, error) = ResolveUser(userId);
        if (user is null)
        {
            return error!;
        }

        return new UserPinStatusDto { HasPin = _profilePinManager.HasPin(user) };
    }

    /// <summary>
    /// Sets or removes a user's profile PIN.
    /// </summary>
    /// <param name="userId">The user id. Only administrators can change another user's PIN.</param>
    /// <param name="request">The <see cref="UpdateUserPin"/> request.</param>
    /// <response code="204">PIN set or removed.</response>
    /// <response code="400">The PIN is not 4 to 6 digits, or the user has no password.</response>
    /// <response code="403">User is not allowed to change the PIN, or the password was wrong.</response>
    /// <response code="404">User not found.</response>
    /// <returns>A <see cref="NoContentResult"/> on success.</returns>
    [HttpPost]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> UpdatePin(
        [FromQuery] Guid? userId,
        [FromBody, Required] UpdateUserPin request)
    {
        var (user, error) = ResolveUser(userId);
        if (user is null)
        {
            return error!;
        }

        if (!string.IsNullOrEmpty(request.NewPin))
        {
            if (!_profilePinManager.IsValidPin(request.NewPin))
            {
                return BadRequest("A PIN must be 4 to 6 digits.");
            }

            if (!_profilePinManager.CanHavePin(user))
            {
                return BadRequest("Give the user a password before setting a PIN.");
            }
        }

        if (!User.IsInRole(UserRoles.Administrator) || user.Id.Equals(User.GetUserId()))
        {
            var authenticated = await _userManager.AuthenticateUser(
                user.Username,
                request.CurrentPw ?? string.Empty,
                HttpContext.GetNormalizedRemoteIP().ToString(),
                false).ConfigureAwait(false);

            if (authenticated is null)
            {
                return StatusCode(StatusCodes.Status403Forbidden, "Invalid user or password entered.");
            }

            // Signing in changed the user, so don't write back the copy loaded before it
            user = _userManager.GetUserById(user.Id);
            if (user is null)
            {
                return NotFound();
            }
        }

        await _profilePinManager.SetPinAsync(user, request.NewPin).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>
    /// Checks a PIN against the signed-in user's profile PIN.
    /// </summary>
    /// <param name="request">The <see cref="VerifyUserPin"/> request.</param>
    /// <response code="204">The PIN is right.</response>
    /// <response code="400">The token doesn't belong to a user.</response>
    /// <response code="403">The PIN is wrong.</response>
    /// <response code="404">The user has no PIN.</response>
    /// <response code="429">Too many wrong PINs. Try again later, or sign in with the password.</response>
    /// <returns>A <see cref="NoContentResult"/> if the PIN is right.</returns>
    [HttpPost("Verify")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public ActionResult VerifyPin([FromBody, Required] VerifyUserPin request)
    {
        var (user, error) = ResolveUser(null);
        if (user is null)
        {
            return error!;
        }

        return _profilePinManager.VerifyPin(user, request.Pin ?? string.Empty) switch
        {
            ProfilePinResult.Success => NoContent(),
            ProfilePinResult.Mismatch => StatusCode(StatusCodes.Status403Forbidden, "Wrong PIN."),
            ProfilePinResult.LockedOut => StatusCode(StatusCodes.Status429TooManyRequests, "Too many wrong PINs."),
            _ => NotFound()
        };
    }

    private (User? User, ActionResult? Error) ResolveUser(Guid? userId)
    {
        var self = User.GetUserId();
        var id = userId is null || userId.Value.IsEmpty() ? self : userId.Value;

        if (id.IsEmpty())
        {
            return (null, BadRequest("A user is required."));
        }

        if (!id.Equals(self) && !User.IsInRole(UserRoles.Administrator))
        {
            return (null, StatusCode(StatusCodes.Status403Forbidden, "User is not allowed to see or change this user's PIN."));
        }

        var user = _userManager.GetUserById(id);
        return user is null ? (null, NotFound()) : (user, null);
    }
}
