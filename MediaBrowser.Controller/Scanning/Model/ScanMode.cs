namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// The kind of work a <see cref="ScanRequest"/> asks the scanner to do.
/// </summary>
public enum ScanMode
{
    /// <summary>
    /// Walk every root of the requested libraries and treat every file as changed.
    /// </summary>
    Full = 0,

    /// <summary>
    /// Walk every root of the requested libraries, but only identify, enrich and persist files the delta reports as new, changed or removed.
    /// </summary>
    Incremental = 1,

    /// <summary>
    /// Walk only the paths in <see cref="ScanRequest.RootPaths"/>. Used by the library monitor and the API.
    /// </summary>
    Path = 2,

    /// <summary>
    /// Skip file scan and identification. Load the items in <see cref="ScanRequest.ItemIds"/> from the database and enrich and persist them again.
    /// </summary>
    MetadataOnly = 3,

    /// <summary>
    /// Like <see cref="MetadataOnly"/>, but refresh only images.
    /// </summary>
    ImagesOnly = 4
}
