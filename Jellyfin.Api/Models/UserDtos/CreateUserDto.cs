using System.ComponentModel.DataAnnotations;
using MediaBrowser.Model.Users;

namespace Jellyfin.Api.Models.UserDtos;

/// <summary>
/// The user registration request body.
/// </summary>
public class CreateUserDto
{
    /// <summary>
    /// Gets or sets the username.
    /// </summary>
    [MinLength(1)]
    [MaxLength(255)]
    [RegularExpression(@"^[\w'._@+-]+$", ErrorMessage = "Username must contain only letters, numbers, and certain special characters.")]
    public required string Username { get; set; }

    /// <summary>
    /// Gets or sets the password. Required for administrator accounts.
    /// </summary>
    [MinLength(1)]
    [MaxLength(255)]
    public string? Password { get; set; }

    /// <summary>
    /// Gets or sets the user policy.
    /// </summary>
    public UserPolicy? Policy { get; set; }
}
