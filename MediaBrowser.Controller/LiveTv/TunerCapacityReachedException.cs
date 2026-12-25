namespace MediaBrowser.Controller.LiveTv;

/// <summary>
/// Indicates that a tuner host has reached its simultaneous stream limit.
/// </summary>
/// <param name="message">The stream limit reported by the tuner host.</param>
public sealed class TunerCapacityReachedException(string message = "Tuner stream limit has been reached.")
    : LiveTvConflictException(message);
