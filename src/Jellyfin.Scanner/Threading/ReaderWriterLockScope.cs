#pragma warning disable MT1013 // Releasing lock without guarantee of execution. The using block guarantees it.

using System.Threading;

namespace Jellyfin.Scanner.Threading;

/// <summary>
/// Releases a <see cref="ReaderWriterLockSlim"/> at the end of a <c>using</c> block. The lock belongs to a thread, and as a ref
/// struct this cannot be held while something is awaited.
/// </summary>
internal readonly ref struct ReaderWriterLockScope
{
    private readonly ReaderWriterLockSlim _lock;
    private readonly bool _isWriter;

    /// <summary>
    /// Initializes a new instance of the <see cref="ReaderWriterLockScope"/> struct.
    /// </summary>
    /// <param name="readerWriterLock">The lock, which is already held.</param>
    /// <param name="isWriter">Whether it is held for writing.</param>
    public ReaderWriterLockScope(ReaderWriterLockSlim readerWriterLock, bool isWriter)
    {
        _lock = readerWriterLock;
        _isWriter = isWriter;
    }

    /// <summary>
    /// Releases the lock.
    /// </summary>
    public void Dispose()
    {
        if (_isWriter)
        {
            _lock.ExitWriteLock();
        }
        else
        {
            _lock.ExitReadLock();
        }
    }
}
