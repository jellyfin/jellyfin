#pragma warning disable MT1012 // Acquiring lock without guarantee of releasing. The scope releases it.

using System.Threading;

namespace Jellyfin.Scanner.Threading;

/// <summary>
/// Holds a <see cref="ReaderWriterLockSlim"/> for a <c>using</c> block.
/// </summary>
internal static class ReaderWriterLockExtensions
{
    /// <summary>
    /// Waits until nobody writes. Others can read at the same time.
    /// </summary>
    /// <param name="readerWriterLock">The lock.</param>
    /// <returns>The scope that releases the lock.</returns>
    public static ReaderWriterLockScope Read(this ReaderWriterLockSlim readerWriterLock)
    {
        readerWriterLock.EnterReadLock();
        return new ReaderWriterLockScope(readerWriterLock, isWriter: false);
    }

    /// <summary>
    /// Waits until nobody else reads or writes.
    /// </summary>
    /// <param name="readerWriterLock">The lock.</param>
    /// <returns>The scope that releases the lock.</returns>
    public static ReaderWriterLockScope Write(this ReaderWriterLockSlim readerWriterLock)
    {
        readerWriterLock.EnterWriteLock();
        return new ReaderWriterLockScope(readerWriterLock, isWriter: true);
    }
}
