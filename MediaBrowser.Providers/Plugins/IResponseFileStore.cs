using System.IO;

namespace MediaBrowser.Providers.Plugins;

/// <summary>
/// Implemented by a file system that keeps the content of files itself, such as the one tests use. <see cref="Model.IO.IFileSystem"/>
/// has no methods for content.
/// </summary>
internal interface IResponseFileStore
{
    /// <summary>
    /// Opens a file.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>The content.</returns>
    Stream OpenRead(string path);

    /// <summary>
    /// Creates or replaces a file.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>The stream to write to.</returns>
    Stream Create(string path);
}
