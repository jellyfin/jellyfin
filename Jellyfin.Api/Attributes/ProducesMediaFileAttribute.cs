namespace Jellyfin.Api.Attributes;

/// <summary>
/// Produces a file attribute for streamable media of any supported type.
/// </summary>
public sealed class ProducesMediaFileAttribute : ProducesFileAttribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ProducesMediaFileAttribute"/> class.
    /// </summary>
    public ProducesMediaFileAttribute() : base("audio/*", "video/*", "application/*")
    {
    }
}
