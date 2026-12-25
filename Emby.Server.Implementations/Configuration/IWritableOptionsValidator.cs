namespace Emby.Server.Implementations.Configuration;

/// <summary>
/// Checks changed settings before they are saved.
/// </summary>
/// <typeparam name="T">The options type.</typeparam>
public interface IWritableOptionsValidator<in T>
    where T : class
{
    /// <summary>
    /// Throws an exception if the changed settings must not be saved.
    /// </summary>
    /// <param name="current">The settings that are in use.</param>
    /// <param name="updated">The settings to save.</param>
    void Validate(T current, T updated);
}
