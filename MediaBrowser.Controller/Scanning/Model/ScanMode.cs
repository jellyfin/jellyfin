namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// The kind of work a <see cref="ScanRequest"/> asks the scanner to do.
/// </summary>
public enum ScanMode
{
    /// <summary>
    /// An unknown mode. Only the default value in the API, not for requests.
    /// </summary>
    Unknown = 0,

    /// <summary>
    /// Walk every root of the requested libraries and treat every file as changed.
    /// </summary>
    ScanAll = 1,

    /// <summary>
    /// Walk every root of the requested libraries, but only identify, enrich and persist files the delta reports as new, changed or removed.
    /// </summary>
    ScanChanged = 2,

    /// <summary>
    /// Walk only the paths in <see cref="ScanRequest.RootPaths"/>. Used by the library monitor and the API.
    /// </summary>
    ScanPaths = 3,

    /// <summary>
    /// Skip file scan and identification. Load the items in <see cref="ScanRequest.ItemIds"/> from the database and enrich and persist them again.
    /// </summary>
    EnrichMetadata = 4,

    /// <summary>
    /// Like <see cref="EnrichMetadata"/>, but refresh only images.
    /// </summary>
    EnrichImages = 5
}
