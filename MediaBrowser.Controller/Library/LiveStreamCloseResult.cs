namespace MediaBrowser.Controller.Library;

/// <summary>
/// Result of closing a Live TV playback reservation.
/// </summary>
public enum LiveStreamCloseResult
{
    /// <summary>No playback reservations have been tracked for this open stream.</summary>
    Untracked,

    /// <summary>The stream has tracked reservations, but none belongs to this playback.</summary>
    NoMatchingPlayback,

    /// <summary>A pending reservation was released while the client still has active playback.</summary>
    ReleasedPendingPlayback,

    /// <summary>The reservation was released and the client can finish stopping playback.</summary>
    ReleasedPlayback
}
