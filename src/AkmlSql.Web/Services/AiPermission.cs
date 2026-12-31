using System;
using AkmlSql.Core.Team;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 048 (T110, FR-025, web-ui.md §7): AI assistance needs <c>ai.use</c> in Team mode. Without it the AI dock, the AI
/// commands and ghost text are hidden, Settings › AI assistance says why, and no provider call is made from this browser —
/// the AI client refuses one itself, whatever asks. Without Team mode nothing changes.
/// </summary>
public static class AiPermission
{
    public const string NotPermittedText = "Your role does not include AI assistance.";

    public static bool Allows(ITeamAccount? team) =>
        team is not { IsTeamOn: true } || team.HasPermission(TeamPermissions.AiUse);

    /// <summary>The AI client's refusal of a call for a user without <c>ai.use</c>.</summary>
    public static void Demand(ITeamAccount? team)
    {
        if (!Allows(team)) throw new AiNotPermittedException();
    }
}

/// <summary>An AI call was refused before it left the browser: the user's role does not include AI assistance.</summary>
public sealed class AiNotPermittedException() : InvalidOperationException(AiPermission.NotPermittedText);
