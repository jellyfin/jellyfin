namespace MediaBrowser.Controller.Library;

/// <summary>
/// The outcome of checking a profile PIN.
/// </summary>
public enum ProfilePinResult
{
    /// <summary>
    /// The PIN matched.
    /// </summary>
    Success,

    /// <summary>
    /// The PIN did not match.
    /// </summary>
    Mismatch,

    /// <summary>
    /// Too many wrong PINs were entered, so checks are refused for a while.
    /// </summary>
    LockedOut,

    /// <summary>
    /// The user has no PIN.
    /// </summary>
    NotSet
}
