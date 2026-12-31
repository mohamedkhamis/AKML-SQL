using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Accounts;

namespace AkmlSql.Engine.Handlers.Team;

/// <summary>Spec 048: the account and session shapes the handlers send, built in one place. Never a hash, token or secret.</summary>
public static class TeamDtos
{
    public static AccountDto Account(TeamServices team, UserRecord user, string? signInSessionId, bool isFirstSignIn = false) => new()
    {
        UserId = user.Id,
        Username = user.Username,
        DisplayName = user.DisplayName,
        RoleIds = user.RoleIds.ToArray(),
        Permissions = team.Permissions.Get(user.Id)?.Permissions.OrderBy(p => p, StringComparer.Ordinal).ToArray() ?? Array.Empty<string>(),
        MustChangePassword = user.MustChangePassword,
        IsOwner = user.IsOwner,
        SignInSessionId = signInSessionId ?? string.Empty,
        IsFirstSignIn = isFirstSignIn,
        PasswordMinLength = AkmlSql.Engine.Team.Accounts.PasswordPolicy.EffectiveMinLength(team.Policy.Get().PasswordMinLength),
    };

    public static UserDto User(TeamServices team, UserRecord user) => new()
    {
        Id = user.Id,
        Username = user.Username,
        DisplayName = user.DisplayName,
        Email = user.Email,
        RoleIds = user.RoleIds.ToArray(),
        Status = user.Status,
        MustChangePassword = user.MustChangePassword,
        CreatedUtc = user.CreatedUtc,
        LastSignInUtc = user.LastSignInUtc,
        IsOwner = user.IsOwner,
        RowVersion = (int)user.RowVersion,
        LockedUntilUtc = user.IsLocked(team.Store.Now()) ? user.LockedUntilUtc : null,
        ActiveSessions = team.Sessions.CountOf(user.Id),
    };

    /// <summary>The sign-in page's words for why a session ended (data-model §1.5 reasons).</summary>
    public static string EndedText(string? reason)
    {
        var why = reason switch
        {
            "idle" => "it was idle too long",
            "max_age" => "it reached its maximum length",
            "signed_out" => "you signed out in another tab or browser",
            "ended_by_admin" => "an administrator ended it",
            "password_changed" => "the password was changed",
            "password_reset" => "an administrator reset your password",
            "disabled" => "the account was disabled",
            "deleted" => "the account was deleted",
            "team_off" => "Team mode was turned off",
            "restored" => "the Team data was restored from a backup",
            _ => null,
        };
        if (why == null) return "Your session has ended. Sign in again.";
        var next = reason switch
        {
            // An account that was disabled or deleted cannot sign in again: say who can help (UI review 2026-12-03, TM12).
            "disabled" or "deleted" => "Ask an administrator.",
            // The usual password no longer works, and trying it counts towards the lock (UI test 2026-12-29, SI-13).
            "password_reset" => "Ask them for the temporary password and sign in with it.",
            "restored" => "Anything saved after that backup is gone, including a new password. Sign in again.",
            _ => "Sign in again.",
        };
        return $"Your session has ended because {why}. {next}";
    }

    public const string SignInToContinueText = "Sign in to continue.";
}
