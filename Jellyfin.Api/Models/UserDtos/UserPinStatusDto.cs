namespace Jellyfin.Api.Models.UserDtos;

/// <summary>
/// Whether a user has a profile PIN.
/// </summary>
public class UserPinStatusDto
{
    /// <summary>
    /// Gets or sets a value indicating whether the user has a profile PIN.
    /// </summary>
    public bool HasPin { get; set; }
}
