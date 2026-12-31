using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyfin.Scanner.PostProcessing.Handlers.Audio;

/// <summary>
/// Measures how loud audio files are.
/// </summary>
internal interface ILoudnessMeter
{
    /// <summary>
    /// Measures files as if they were a single one.
    /// </summary>
    /// <param name="paths">The paths of the files.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The loudness in LUFS, or <c>null</c> if it cannot be measured.</returns>
    Task<float?> MeasureAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken);
}
