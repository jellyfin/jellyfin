using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Server.Migrations.Stages;
using Jellyfin.Server.ServerSetupApp;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Server.Migrations.Routines;

/// <summary>
/// Removes leading and trailing whitespace from usernames, resolving any name collisions this causes.
/// </summary>
[JellyfinMigration("2026-12-10T12:00:00", nameof(TrimUsernameWhitespace), Stage = JellyfinMigrationStageTypes.CoreInitialisation)]
[JellyfinMigrationBackup(JellyfinDb = true)]
public partial class TrimUsernameWhitespace : IAsyncMigrationRoutine
{
    private const int MaxUsernameLength = 255;
    private const int MaxActivityNameLength = 512;

    private readonly IStartupLogger<TrimUsernameWhitespace> _logger;
    private readonly IDbContextFactory<JellyfinDbContext> _dbContextFactory;

    /// <summary>
    /// Initializes a new instance of the <see cref="TrimUsernameWhitespace"/> class.
    /// </summary>
    /// <param name="logger">The startup logger.</param>
    /// <param name="dbContextFactory">The database context factory.</param>
    public TrimUsernameWhitespace(
        IStartupLogger<TrimUsernameWhitespace> logger,
        IDbContextFactory<JellyfinDbContext> dbContextFactory)
    {
        _logger = logger;
        _dbContextFactory = dbContextFactory;
    }

    /// <inheritdoc/>
    public async Task PerformAsync(CancellationToken cancellationToken)
    {
        var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            // Trimmed client-side, since string.Trim() strips all Unicode whitespace while SQL TRIM() only strips spaces.
            var users = await context.Users
                .AsNoTracking()
                .Select(u => new UserRow(
                    u.Id,
                    u.InternalId,
                    u.Username,
                    u.NormalizedUsername,
                    u.Permissions.Any(p => p.Kind == PermissionKind.IsAdministrator && p.Value)))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var dirty = users.Where(u => !string.Equals(u.Username, u.Username.Trim(), StringComparison.Ordinal)).ToList();
            if (dirty.Count == 0)
            {
                _logger.LogInformation("No usernames with leading or trailing whitespace found.");
                return;
            }

            var taken = BuildTakenSet(users, dirty);
            var newNames = new Dictionary<Guid, string>();

            var losers = AssignTrimmedNames(dirty, taken, newNames);
            AssignSuffixedNames(losers, taken, newNames);
            AssignPlaceholderNames(dirty, taken, newNames);

            var oldNames = dirty.ToDictionary(u => u.Id, u => u.Username);
            var ids = newNames.Keys.ToList();
            var tracked = await context.Users
                .Where(u => ids.Contains(u.Id))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var renames = ApplyRenames(context, tracked, oldNames, newNames);

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            LogRenames(renames);

            _logger.LogInformation("Renamed {Count} users with leading or trailing whitespace in their username.", tracked.Count);
        }
    }

    private static HashSet<string> BuildTakenSet(List<UserRow> users, List<UserRow> dirty)
    {
        // Users that are already fine are never renamed, so every name they hold is unavailable.
        var taken = new HashSet<string>(StringComparer.Ordinal);
        foreach (var user in users.Except(dirty))
        {
            taken.Add(user.NormalizedUsername);
            taken.Add(user.Username.ToUpperInvariant());
        }

        // A dirty user can still carry a stale, whitespace-free normalized name. Keep it reserved, so no
        // other rename can take it and trip the unique index while the updates are applied.
        foreach (var user in dirty)
        {
            if (string.Equals(user.NormalizedUsername, user.NormalizedUsername.Trim(), StringComparison.Ordinal))
            {
                taken.Add(user.NormalizedUsername);
            }
        }

        return taken;
    }

    // Phase A: hand out the trimmed name itself, to the admin first, then the oldest account.
    // Returns the users that lost their name.
    private static List<UserRow> AssignTrimmedNames(List<UserRow> dirty, HashSet<string> taken, Dictionary<Guid, string> newNames)
    {
        var losers = new List<UserRow>();
        var groups = dirty
            .Select(u => (User: u, Trimmed: u.Username.Trim()))
            .Where(e => e.Trimmed.Length > 0)
            .GroupBy(e => e.Trimmed.ToUpperInvariant(), StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var ordered = group.OrderBy(e => e.User, UserOrder.Instance).ToList();
            var start = 0;
            if (!taken.Contains(group.Key))
            {
                newNames[ordered[0].User.Id] = ordered[0].Trimmed;
                taken.Add(group.Key);
                start = 1;
            }

            for (var i = start; i < ordered.Count; i++)
            {
                losers.Add(ordered[i].User);
            }
        }

        return losers;
    }

    // Phase B: everyone who lost their name gets a numeric suffix, starting at 2.
    private static void AssignSuffixedNames(List<UserRow> losers, HashSet<string> taken, Dictionary<Guid, string> newNames)
    {
        foreach (var user in losers.OrderBy(u => u, UserOrder.Instance))
        {
            var trimmed = user.Username.Trim();
            newNames[user.Id] = ReserveFirstFree(
                taken,
                2,
                n =>
                {
                    var suffix = n.ToString(CultureInfo.InvariantCulture);
                    return Truncate(trimmed, MaxUsernameLength - suffix.Length) + suffix;
                });
        }
    }

    // Phase C: whitespace-only names are replaced with User<n>.
    private static void AssignPlaceholderNames(List<UserRow> dirty, HashSet<string> taken, Dictionary<Guid, string> newNames)
    {
        foreach (var user in dirty.Where(u => u.Username.Trim().Length == 0).OrderBy(u => u, UserOrder.Instance))
        {
            newNames[user.Id] = ReserveFirstFree(
                taken,
                1,
                n => "User" + n.ToString(CultureInfo.InvariantCulture));
        }
    }

    // Reserves (in upper-case form) and returns the first candidate, counting up from start, that is not taken yet.
    private static string ReserveFirstFree(HashSet<string> taken, int start, Func<int, string> makeCandidate)
    {
        var n = start;
        var candidate = makeCandidate(n);
        while (!taken.Add(candidate.ToUpperInvariant()))
        {
            n++;
            candidate = makeCandidate(n);
        }

        return candidate;
    }

    private static List<(Guid Id, string OldName, string NewName)> ApplyRenames(
        JellyfinDbContext context,
        List<User> tracked,
        Dictionary<Guid, string> oldNames,
        Dictionary<Guid, string> newNames)
    {
        var renames = new List<(Guid Id, string OldName, string NewName)>();
        foreach (var user in tracked)
        {
            var oldName = oldNames[user.Id];
            var newName = newNames[user.Id];

            user.Username = newName;
            user.NormalizedUsername = newName.ToUpperInvariant();

            renames.Add((user.Id, oldName, newName));

            var activityName = string.Format(
                CultureInfo.InvariantCulture,
                "User '{0}' was renamed to '{1}' because usernames can no longer start or end with whitespace",
                oldName,
                newName);
            context.ActivityLogs.Add(new ActivityLog(Truncate(activityName, MaxActivityNameLength), "UserRenamed", user.Id)
            {
                LogSeverity = LogLevel.Warning
            });
        }

        return renames;
    }

    private void LogRenames(List<(Guid Id, string OldName, string NewName)> renames)
    {
        foreach (var (id, oldName, newName) in renames)
        {
            _logger.LogWarning("Renamed user {UserId} from {OldName} to {NewName}", id, oldName, newName);
            if (!IsValidUsername(newName))
            {
                _logger.LogWarning(
                    "The new username {NewName} of user {UserId} still contains characters that are not allowed, an administrator should rename this user.",
                    newName,
                    id);
            }
        }
    }

    // Frozen copy of the username rules, so this migration does not change when the rules do.
    [GeneratedRegex(@"^(?!\s)[\w\ \-'._@+]+(?<!\s)$")]
    private static partial Regex ValidUsernameRegex();

    private static bool IsValidUsername(string name)
        => ValidUsernameRegex().IsMatch(name)
            && !string.Equals(name, ".", StringComparison.Ordinal)
            && !string.Equals(name, "..", StringComparison.Ordinal);

    private static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        // Do not cut a surrogate pair in half.
        if (char.IsHighSurrogate(value[maxLength - 1]))
        {
            maxLength--;
        }

        return value[..maxLength];
    }

    private sealed record UserRow(Guid Id, long InternalId, string Username, string NormalizedUsername, bool IsAdmin);

    private sealed class UserOrder : IComparer<UserRow>
    {
        public static UserOrder Instance { get; } = new();

        public int Compare(UserRow? x, UserRow? y)
        {
            ArgumentNullException.ThrowIfNull(x);
            ArgumentNullException.ThrowIfNull(y);

            // Administrators first, then the oldest account.
            var result = y.IsAdmin.CompareTo(x.IsAdmin);
            if (result == 0)
            {
                result = x.InternalId.CompareTo(y.InternalId);
            }

            return result != 0 ? result : x.Id.CompareTo(y.Id);
        }
    }
}
