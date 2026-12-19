using System.IO;
using MediaBrowser.Model.IO;

namespace MediaBrowser.Providers.Plugins;

/// <summary>
/// The files that online providers keep their responses in.
/// </summary>
internal static class ResponseFiles
{
    /// <summary>
    /// Opens a file.
    /// </summary>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="path">The path.</param>
    /// <returns>The content.</returns>
    public static Stream OpenRead(IFileSystem fileSystem, string path)
        => fileSystem is IResponseFileStore store ? store.OpenRead(path) : AsyncFile.OpenRead(path);

    /// <summary>
    /// Creates or replaces a file, and its folder if necessary.
    /// </summary>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="path">The path.</param>
    /// <returns>The stream to write to.</returns>
    public static Stream Create(IFileSystem fileSystem, string path)
    {
        if (fileSystem is IResponseFileStore store)
        {
            return store.Create(path);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var options = AsyncFile.WriteOptions;
        options.Mode = FileMode.Create;
        return new FileStream(path, options);
    }
}
