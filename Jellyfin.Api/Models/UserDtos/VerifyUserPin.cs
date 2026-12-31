namespace Jellyfin.Api.Models.UserDtos;

/// <summary>
/// The verify user PIN request body.
/// </summary>
public class VerifyUserPin
{
    /// <summary>
    /// Gets or sets the PIN that was entered.
    /// </summary>
    public string? Pin { get; set; }
}
