namespace AkmlSql.Engine.Team.Access;

/// <summary>
/// Spec 048 (data-model §1.5): a sign-in session read from the store. It is valid when <c>ended_utc</c> is null, both expiries
/// are in the future, it belongs to <paramref name="userId"/>, and that user is active. A lockout refuses new sign-ins only
/// (research R7: no denial-of-service lever), so it does not end a session already signed in. <c>TeamSessions</c>
/// (US1) takes over as the engine's check, keeping activity in memory; this one serves until then and in tools.
/// </summary>
public sealed class StoreSessionCheck : ISignInSessionCheck
{
    private readonly TeamStore _store;

    public StoreSessionCheck(TeamStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public SignInSessionCheck Check(string sessionId, string userId)
    {
        using var conn = _store.OpenIfExists();
        if (conn == null) return SignInSessionCheck.Ended("restored");

        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT s.user_id, s.ended_utc, s.end_reason, s.idle_expires_utc, s.absolute_expires_utc, u.status " +
            "FROM sessions s JOIN users u ON u.id = s.user_id WHERE s.id = $id";
        cmd.Parameters.AddWithValue("$id", sessionId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return SignInSessionCheck.Ended(TeamStore.MissingSessionReason(conn));

        if (!string.Equals(reader.GetString(0), userId, StringComparison.Ordinal)) return SignInSessionCheck.Ended("unknown");
        if (!reader.IsDBNull(1)) return SignInSessionCheck.Ended(reader.IsDBNull(2) ? "signed_out" : reader.GetString(2));

        var now = _store.Now();
        if (TeamStore.ParseIso(reader.GetValue(4)) is { } absolute && absolute <= now) return SignInSessionCheck.Ended("max_age");
        if (TeamStore.ParseIso(reader.GetValue(3)) is { } idle && idle <= now) return SignInSessionCheck.Ended("idle");

        var status = reader.GetString(5);
        if (status != "active") return SignInSessionCheck.Ended(status == "deleted" ? "deleted" : "disabled");

        return SignInSessionCheck.ValidSession;
    }
}
