using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Stage 2: decides what a <see cref="ScannedFile"/> is.
/// </summary>
/// <remarks>
/// A classifier turns a path (plus cheap hints such as sidecar files and embedded tags) into one or more
/// <see cref="IdentificationCandidate"/>s, each with the <see cref="ContainerKey"/> chain the item belongs
/// to. It does not create <c>BaseItem</c>s, does not resolve containers (it only names them by key) and
/// does not call remote providers.
/// <para>
/// A classifier may read files and may use <see cref="ScanContext.Scope"/>. It must not access the
/// database, must not start its own parallel work, and must be thread safe: the orchestrator calls it for
/// many files at once. The runner asks classifiers in <see cref="IHasOrder.Order"/> order until one gives a
/// <see cref="IdentificationResult.IsConclusive"/> result. It keeps every candidate when more than one classifier
/// answers, but merges candidates of the same <see cref="MediaKind"/>: a value from a later classifier then replaces
/// that of an earlier one.
/// </para>
/// </remarks>
public interface IFileClassificationProvider : IHasOrder
{
    /// <summary>
    /// Gets the name of the classifier, used in logs and stored on <see cref="IdentificationCandidate.ProviderName"/>.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Checks cheaply whether this classifier wants to look at a file.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="context">The scan context.</param>
    /// <returns><c>true</c> if <see cref="ClassifyAsync"/> should be called.</returns>
    bool CanClassify(ScannedFile file, ScanContext context);

    /// <summary>
    /// Identifies a file.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="context">The scan context.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The identification, or <c>null</c> if this classifier does not recognise the file.</returns>
    ValueTask<IdentificationResult?> ClassifyAsync(ScannedFile file, ScanContext context, CancellationToken cancellationToken);
}
