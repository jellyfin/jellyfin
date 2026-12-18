namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// The kind of a <see cref="PersistenceOperation"/>.
/// </summary>
public enum PersistenceOperationKind
{
    /// <summary>
    /// Insert a new item.
    /// </summary>
    Insert = 0,

    /// <summary>
    /// Update an existing item.
    /// </summary>
    Update = 1,

    /// <summary>
    /// Delete an existing item.
    /// </summary>
    Delete = 2,

    /// <summary>
    /// Change the path (and parent) of an existing item while keeping its ID and user data.
    /// </summary>
    Move = 3
}
