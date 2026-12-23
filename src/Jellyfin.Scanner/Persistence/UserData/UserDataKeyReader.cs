using System.Linq;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Persistence.UserData;

/// <summary>
/// Adds to the items of a plan the keys that the data of users about them is stored under.
/// </summary>
/// <remarks>
/// Data about an item survives it. If a later item has one of its keys, for example because it has the same IDs at a
/// provider, it gets the data.
/// </remarks>
internal static class UserDataKeyReader
{
    /// <summary>
    /// Adds the keys. Those of an episode contain the ones of its series, so the cache of the scan has to be connected.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <returns>The plan with the keys.</returns>
    public static PersistencePlan AddKeys(PersistencePlan plan)
    {
        return plan with
        {
            Operations = plan.Operations
                .Select(o => o.Kind == PersistenceOperationKind.Delete ? o : o with { UserDataKeys = o.Item!.GetUserDataKeys() })
                .ToList()
        };
    }
}
