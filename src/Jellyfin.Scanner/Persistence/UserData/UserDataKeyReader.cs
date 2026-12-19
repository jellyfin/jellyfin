using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Persistence.UserData;

/// <summary>
/// Adds to the items of a plan the keys that the data of users about them is stored under.
/// </summary>
/// <remarks>
/// Data about an item survives it. If a later item has one of its keys, for example because it has the same IDs at a
/// provider, it gets the data.
/// </remarks>
internal sealed class UserDataKeyReader
{
    private readonly ILibraryManager _libraryManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="UserDataKeyReader"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    public UserDataKeyReader(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    /// <summary>
    /// Adds the keys.
    /// </summary>
    /// <param name="plan">The plan.</param>
    /// <returns>The plan with the keys.</returns>
    public PersistencePlan AddKeys(PersistencePlan plan)
    {
        // The keys of an episode contain those of its series, which the episode asks the library manager for.
        foreach (var folder in plan.Operations.Where(IsFolderSave).Select(o => o.Item!))
        {
            _libraryManager.RegisterItem(folder);
        }

        return plan with
        {
            Operations = plan.Operations
                .Select(o => o.Kind == PersistenceOperationKind.Delete ? o : o with { UserDataKeys = o.Item!.GetUserDataKeys() })
                .ToList()
        };
    }

    /// <summary>
    /// Takes back what <see cref="AddKeys"/> told the library manager, if the plan could not be applied. The library manager
    /// then reads the items from the database again.
    /// </summary>
    /// <param name="plan">The plan.</param>
    public void Revert(PersistencePlan plan)
    {
        foreach (var operation in plan.Operations.Where(IsFolderSave))
        {
            _libraryManager.UnregisterItem(operation.ItemId);
        }
    }

    private static bool IsFolderSave(PersistenceOperation operation) => operation.Kind != PersistenceOperationKind.Delete && operation.Item is Folder;
}
