using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Queue;

/// <summary>
/// Somebody who waits for the result of a request.
/// </summary>
/// <param name="Request">What they asked for. The scan that runs can cover more.</param>
internal sealed record ScanWaiter(ScanRequest Request)
{
    private readonly TaskCompletionSource<ScanResult> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Gets the task that completes with the result.
    /// </summary>
    public Task<ScanResult> Task => _completion.Task;

    /// <summary>
    /// Hands over the result.
    /// </summary>
    /// <param name="result">The result of the scan that covered the request.</param>
    public void Complete(ScanResult result)
        => _completion.TrySetResult(result.Request.CorrelationId.Equals(Request.CorrelationId)
            ? result
            : result with { Request = Request, Status = result.Status == ScanStatus.Completed ? ScanStatus.Coalesced : result.Status });
}
