using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Interception;

/// <summary>
/// Calls the interceptors of one stage, one after the other. One that fails is logged and has no effect.
/// </summary>
/// <typeparam name="TInterceptor">The interceptor interface of the stage.</typeparam>
internal sealed class InterceptorChain<TInterceptor>
    where TInterceptor : class, IScanInterceptor
{
    private readonly IReadOnlyList<TInterceptor> _interceptors;
    private readonly ILogger<InterceptorChain<TInterceptor>> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="InterceptorChain{TInterceptor}"/> class.
    /// </summary>
    /// <param name="interceptors">The interceptors.</param>
    /// <param name="logger">The logger.</param>
    public InterceptorChain(IEnumerable<TInterceptor> interceptors, ILogger<InterceptorChain<TInterceptor>> logger)
    {
        _interceptors = interceptors.OrderBy(i => i.Order).ToList();
        _logger = logger;
    }

    /// <summary>
    /// Lets each interceptor change a value.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="change">Calls an interceptor with the value that the one before it returned.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <returns>The changed value, or <c>null</c> as soon as an interceptor returns that.</returns>
    public ValueTask<T?> ChangeAsync<T>(T value, Func<TInterceptor, T, ValueTask<T?>> change, CancellationToken cancellationToken)
        where T : class
        => _interceptors.Count == 0 ? ValueTask.FromResult<T?>(value) : ChangeAllAsync(value, change, cancellationToken);

    /// <summary>
    /// Tells each interceptor about something that has already happened. Never fails.
    /// </summary>
    /// <param name="notify">Calls an interceptor.</param>
    /// <returns>A task.</returns>
    public async ValueTask NotifyAsync(Func<TInterceptor, ValueTask> notify)
    {
        foreach (var interceptor in _interceptors)
        {
            try
            {
                await notify(interceptor).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // What has happened must still be reported, whatever a plugin does.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogError(ex, interceptor);
            }
        }
    }

    private async ValueTask<T?> ChangeAllAsync<T>(T value, Func<TInterceptor, T, ValueTask<T?>> change, CancellationToken cancellationToken)
        where T : class
    {
        foreach (var interceptor in _interceptors)
        {
            try
            {
                if (await change(interceptor, value).ConfigureAwait(false) is not { } changed)
                {
                    return null;
                }

                value = changed;
            }
#pragma warning disable CA1031 // A plugin must not stop the scan. This includes timeouts, which look like a cancellation.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                cancellationToken.ThrowIfCancellationRequested();
                LogError(ex, interceptor);
            }
        }

        return value;
    }

    private void LogError(Exception exception, TInterceptor interceptor)
        => _logger.LogError(exception, "Error in {Interceptor} as {Interface}, going on without it", interceptor.Name, typeof(TInterceptor).Name);
}
