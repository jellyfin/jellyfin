namespace MediaBrowser.Controller.LiveTv;

/// <summary>
/// Indicates that a tuner host has reached its simultaneous stream limit.
/// </summary>
public sealed class TunerCapacityReachedException()
    : LiveTvConflictException("Tuner stream limit has been reached.");
