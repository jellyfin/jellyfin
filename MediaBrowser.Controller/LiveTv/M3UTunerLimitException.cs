using System.Collections.Generic;

namespace MediaBrowser.Controller.LiveTv;

/// <summary>
/// Indicates that opening a channel requires a free slot on one of its M3U tuners.
/// </summary>
public sealed class M3UTunerLimitException : LiveTvConflictException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="M3UTunerLimitException"/> class.
    /// </summary>
    /// <param name="tunerHostIds">The tuners on which releasing one stream would free a slot.</param>
    public M3UTunerLimitException(IReadOnlyList<string> tunerHostIds)
        : base("Unable to find host to play channel")
    {
        TunerHostIds = tunerHostIds;
    }

    /// <summary>
    /// Gets the IDs of the tuners with no free slots.
    /// </summary>
    public IReadOnlyList<string> TunerHostIds { get; }
}
