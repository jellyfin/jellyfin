using System;
using System.IO;

namespace Emby.Server.Implementations.IO
{
    /// <summary>
    /// Writes files atomically: the content goes to a temporary file in the
    /// same directory first and is then moved over the target, so a failed
    /// write (for example a full disk) cannot truncate the existing file.
    /// </summary>
    internal static class AtomicFileWriter
    {
        /// <summary>
        /// Writes a file atomically.
        /// </summary>
        /// <param name="path">The target file path.</param>
        /// <param name="write">Writes the file content to the given stream.</param>
        public static void Write(string path, Action<Stream> write)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            ArgumentNullException.ThrowIfNull(write);

            // Follow symlinks so the link itself is preserved and the
            // resolved target is replaced, like an in-place write would do.
            var targetPath = File.Exists(path)
                ? File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path
                : path;

            if (File.Exists(targetPath) && (File.GetAttributes(targetPath) & FileAttributes.ReadOnly) != 0)
            {
                throw new UnauthorizedAccessException($"The file '{targetPath}' is read-only.");
            }

            // Remember the permissions of the file being replaced so the
            // new file does not fall back to the process umask.
            UnixFileMode? targetMode = !OperatingSystem.IsWindows() && File.Exists(targetPath)
                ? File.GetUnixFileMode(targetPath)
                : null;

            var tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var tempCreated = false;
            try
            {
                using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    tempCreated = true;
                    write(stream);
                    stream.Flush(flushToDisk: true);
                }

                if (targetMode.HasValue)
                {
                    File.SetUnixFileMode(tempPath, targetMode.Value);
                }

                File.Move(tempPath, targetPath, overwrite: true);
            }
            catch
            {
                if (tempCreated)
                {
                    try
                    {
                        File.Delete(tempPath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Best effort cleanup.
                    }
                }

                throw;
            }
        }
    }
}
