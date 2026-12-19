using MediaBrowser.Controller.Providers;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// What the interceptors of all stages have in common. An interceptor sees what a stage has produced, and can change it, before
/// the next stage gets it.
/// </summary>
/// <remarks>
/// Implement the interface of a stage, not this one. An interceptor works on the results of a stage. To do the work of a stage
/// itself, such as finding files, implement the provider interface of that stage instead.
/// <para>
/// Interceptors run one after the other in <see cref="IHasOrder.Order"/> order, and each sees the changes of those before it.
/// If one fails, the error is logged and the scan goes on with what it was given.
/// </para>
/// <para>
/// There is one instance of each, which is called for many files and items at the same time, so it must be thread safe. The stage
/// waits for it, so slow work belongs in an <see cref="IPostProcessingJobHandler"/>. Only change the database through the plan
/// in <see cref="IPersistenceInterceptor"/>. The scanner creates its interceptors, so one that needs the
/// <see cref="ILibraryScanner"/> has to ask for a <c>Lazy&lt;ILibraryScanner&gt;</c>.
/// </para>
/// </remarks>
public interface IScanInterceptor : IHasOrder
{
    /// <summary>
    /// Gets the name of the interceptor, used in logs.
    /// </summary>
    string Name { get; }
}
