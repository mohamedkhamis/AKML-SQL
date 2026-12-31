using AkmlSql.Engine.Server;

namespace AkmlSql.Engine.Team.Access;

/// <summary>
/// Spec 048 (T032, contracts/authorization.md §5): the one check every path that names an engine session goes through. The
/// router applies it to typed <c>ISessionScoped</c> requests; raw handlers that reach a session other than through
/// <see cref="SessionManager.GetSession"/> (which already hides another user's session) call it themselves.
/// </summary>
public static class SessionAccess
{
    /// <summary>The refusal a typed request gets for another user's session — the same words whether it exists or not.</summary>
    public const string NotAvailableText = "The session is not available.";

    /// <summary>
    /// True when the current request may use <paramref name="sessionId"/>: no principal (the named pipe), no such session, or
    /// the principal's own session.
    /// </summary>
    public static bool Allows(SessionManager sessions, string? sessionId) =>
        sessions == null || sessions.IsAccessible(sessionId);
}
