using System;
using System.Reflection;
using System.Runtime.ExceptionServices;
using MediaBrowser.Model.IO;

namespace Jellyfin.Server.Integration.Tests.Scanner;

/// <summary>
/// Answers questions about media from memory, and leaves the folders of the server itself to the real file system.
/// </summary>
public class MediaFileSystemProxy : DispatchProxy
{
    private IFileSystem _server = null!;
    private IFileSystem _media = null!;
    private string _mediaPath = null!;

    public static IFileSystem Create(IFileSystem server, IFileSystem media, string mediaPath)
    {
        var fileSystem = Create<IFileSystem, MediaFileSystemProxy>();
        var proxy = (MediaFileSystemProxy)fileSystem;
        (proxy._server, proxy._media, proxy._mediaPath) = (server, media, mediaPath);
        return fileSystem;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        var path = args?.Length > 0 ? args[0] as string ?? (args[0] as FileSystemMetadata)?.FullName : null;
        try
        {
            return targetMethod!.Invoke(path?.StartsWith(_mediaPath, StringComparison.Ordinal) == true ? _media : _server, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Throw(ex.InnerException);
            throw;
        }
    }
}
