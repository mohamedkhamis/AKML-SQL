using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Team.Accounts;

namespace AkmlSql.Engine.Team;

/// <summary>What an administrator chose for the deleted account's private library (data-model §1.3).</summary>
public sealed record UserDeletionChoice(string ActorUserId, string? TransferQueriesToUserId, bool DeletePrivateQueries);

/// <summary>
/// Spec 048 (T057, data-model §1.3 "Delete"): one part of deleting an account. This story ends the account's sessions and
/// removes its role assignments (with the tombstone, <see cref="AccountStore.Delete"/>); later stories add the library,
/// shared folders, personal connections, styles, snippets and preferences.
/// </summary>
public interface ITeamUserDeletionStep
{
    void Run(TeamServices team, UserRecord user, UserDeletionChoice choice);
}

/// <summary>Deletes an account: every step, then the tombstone.</summary>
public static class TeamUserDeletion
{
    /// <summary>The refusal when the account chosen to receive the private queries is missing, deleted or the account itself.</summary>
    public const string RecipientUnavailable =
        "The account chosen to receive the private queries is no longer available. Choose another account, or delete the queries.";

    /// <summary>The steps of this story, in order.</summary>
    public static IReadOnlyList<ITeamUserDeletionStep> DefaultSteps { get; } = new ITeamUserDeletionStep[] { new EndSessionsStep(), new PrivateLibraryStep(), new SharedFoldersStep(), new PersonalConnectionsStep(), new ContentStep() };

    // Review R36: one deletion at a time per store (keyed by its team.db path, so every TeamServices over it in this process
    // shares it). The recipient is checked before the tombstone and receives the library after it, in separate transactions;
    // a deletion of the recipient in between would leave the library under a root no account can open.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> Gates = new(StringComparer.OrdinalIgnoreCase);

    public static AccountResult Delete(TeamServices team, string userId, UserDeletionChoice choice, IEnumerable<ITeamUserDeletionStep>? steps = null)
    {
        ArgumentNullException.ThrowIfNull(team);
        var gate = Gates.GetOrAdd(Path.GetFullPath(team.Store.Location.TeamDbPath), _ => new object());
        lock (gate) return DeleteOneAtATime(team, userId, choice, steps);
    }

    private static AccountResult DeleteOneAtATime(TeamServices team, string userId, UserDeletionChoice choice, IEnumerable<ITeamUserDeletionStep>? steps)
    {
        var user = team.Accounts.Get(userId);
        if (user == null) return AccountResult.NotFound();

        // Review R36 (data-model §1.3 "Delete"): the private library goes to another account that exists and is not deleted.
        // The page offers only those, from a list it read earlier; an account deleted since (or a made-up id) would get a
        // root that nobody can open. Refused before the tombstone, so nothing has changed.
        if (TransferRecipient(choice) is { } recipientId)
        {
            var recipient = string.Equals(recipientId, userId, StringComparison.Ordinal) ? null : team.Accounts.Get(recipientId);
            if (recipient == null || recipient.Status == UserStatuses.Deleted) return AccountResult.Refused(RecipientUnavailable);
        }

        // The tombstone first: it is refused for the last administrator, and then nothing else may happen.
        var result = team.Accounts.Delete(userId, choice.ActorUserId);
        if (!result.Ok) return result;
        foreach (var step in steps ?? DefaultSteps) step.Run(team, user, choice);
        return result;
    }

    /// <summary>Who receives the private library; null when it is deleted ("delete them" wins over a recipient sent with it).</summary>
    private static string? TransferRecipient(UserDeletionChoice choice) =>
        choice.DeletePrivateQueries || string.IsNullOrEmpty(choice.TransferQueriesToUserId) ? null : choice.TransferQueriesToUserId;

    private sealed class EndSessionsStep : ITeamUserDeletionStep
    {
        public void Run(TeamServices team, UserRecord user, UserDeletionChoice choice) => team.Sessions.EndAllOf(user.Id, "deleted");
    }

    private sealed class ContentStep : ITeamUserDeletionStep
    {
        public void Run(TeamServices team, UserRecord user, UserDeletionChoice choice) => team.Content.Remove(user.Id);
    }

    /// <summary>Spec 048 (US2): the private library goes to the chosen user as "From {username}", or is deleted.</summary>
    private sealed class PrivateLibraryStep : ITeamUserDeletionStep
    {
        public void Run(TeamServices team, UserRecord user, UserDeletionChoice choice) =>
            team.Library.TransferOrDeletePrivate(user.Id, TransferRecipient(choice));
    }

    /// <summary>Spec 048 (T127): the account's personal connections and their remembered passwords go with it.</summary>
    private sealed class PersonalConnectionsStep : ITeamUserDeletionStep
    {
        public void Run(TeamServices team, UserRecord user, UserDeletionChoice choice) => team.Connections.Personal.RemoveAllOf(user.Id);
    }

    private sealed class SharedFoldersStep : ITeamUserDeletionStep
    {
        public void Run(TeamServices team, UserRecord user, UserDeletionChoice choice) =>
            team.Library.TransferSharedOwnership(user.Id, choice.ActorUserId);
    }
}
