namespace Jellyfin.Api.Models.UserDtos;

/// <summary>
/// The update user PIN request body.
/// </summary>
public class UpdateUserPin
{
    /// <summary>
    /// Gets or sets the user's current plain text password.
    /// </summary>
    public string? CurrentPw { get; set; }

    /// <summary>
    /// Gets or sets the new PIN of 4 to 6 digits. Leave it empty to remove the PIN.
    /// </summary>
    public string? NewPin { get; set; }
}
