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
    /// <summary>The steps of this story, in order.</summary>
    public static IReadOnlyList<ITeamUserDeletionStep> DefaultSteps { get; } = new ITeamUserDeletionStep[] { new EndSessionsStep(), new PrivateLibraryStep(), new SharedFoldersStep(), new PersonalConnectionsStep(), new ContentStep() };

    public static AccountResult Delete(TeamServices team, string userId, UserDeletionChoice choice, IEnumerable<ITeamUserDeletionStep>? steps = null)
    {
        ArgumentNullException.ThrowIfNull(team);
        var user = team.Accounts.Get(userId);
        if (user == null) return AccountResult.NotFound();

        // The tombstone first: it is refused for the last administrator, and then nothing else may happen.
        var result = team.Accounts.Delete(userId, choice.ActorUserId);
        if (!result.Ok) return result;
        foreach (var step in steps ?? DefaultSteps) step.Run(team, user, choice);
        return result;
    }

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
            team.Library.TransferOrDeletePrivate(user.Id,
                choice.DeletePrivateQueries || string.IsNullOrEmpty(choice.TransferQueriesToUserId) ? null : choice.TransferQueriesToUserId);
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
