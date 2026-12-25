using System;
using System.IO;

namespace Emby.Server.Implementations.IO
{
    /// <summary>
    /// Writes to a temporary file and normally replaces the target atomically.
    /// On Linux, an EBUSY rename falls back to an in-place copy, which is not
    /// atomic: readers may see partial content and a failed copy may leave an
    /// incomplete file. This follows symbolic links and modifies the same inode
    /// visible through hard links. The server configuration directory must be trusted.
    /// Temporary file cleanup is best effort.
    /// </summary>
    internal static class AtomicFileWriter
    {
        /// <summary>
        /// Writes a file, using a non-atomic fallback for Linux EBUSY.
        /// </summary>
        /// <param name="path">The target file path.</param>
        /// <param name="write">Writes the file content to the given stream.</param>
        public static void Write(string path, Action<Stream> write)
            => Write(path, write, (src, dst) => File.Move(src, dst, overwrite: true), CopyInPlace);

        internal static void Write(string path, Action<Stream> write, Action<string, string> move)
            => Write(path, write, move, CopyInPlace);

        internal static void Write(string path, Action<Stream> write, Action<string, string> move, Action<string, string> copy)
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

                try
                {
                    move(tempPath, targetPath);
                }
                catch (IOException moveError) when (OperatingSystem.IsLinux() && moveError.HResult == 16)
                {
                    try
                    {
                        // Hard links share the same inode and will observe this in-place update.
                        copy(tempPath, path);
                    }
                    catch (Exception copyError)
                    {
                        throw new AggregateException("Rename and in-place fallback failed.", moveError, copyError);
                    }

                    try
                    {
                        File.Delete(tempPath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Best effort cleanup after a successful copy.
                    }
                }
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

        private static void CopyInPlace(string source, string destination)
        {
            using var input = File.OpenRead(source);
            using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
            output.Flush(flushToDisk: true);
        }
    }
}
