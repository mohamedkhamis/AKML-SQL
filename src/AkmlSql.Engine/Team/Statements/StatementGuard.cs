using System.Text.Json;
using AkmlSql.Core;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Server;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Connections;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.PostgreSql.Language;

namespace AkmlSql.Engine.Team.Statements;

/// <summary>One statement the guard refused: where it is, the words to show, and what it lacked.</summary>
/// <param name="BatchIndex">The GO batch (0 for PostgreSQL and for an unreadable script).</param>
/// <param name="BatchLine">The line within the batch (what a T-SQL Messages line carries).</param>
/// <param name="Line">The line in the script (what a PostgreSQL Messages line carries, and the text says).</param>
/// <param name="Column">The column of a parse error (1-based); 0 when there is none.</param>
public sealed record StatementRefusal(int BatchIndex, int BatchLine, int Line, string Text, string? MissingClass, string Verb, int Column = 0);

/// <summary>Spec 048 (T105–T107): the check Execute and Apply make before anything runs.</summary>
public interface IStatementGate
{
    /// <summary>Null or empty: the script may run. Otherwise nothing runs and each refusal becomes an Error line.</summary>
    /// <param name="runsOn">The connection string the script will run on, as the caller read it: the check is refused when the
    /// session's connection is no longer that one (it was made for another connection's grant level).</param>
    IReadOnlyList<StatementRefusal>? Check(string sessionId, string sql, DatabaseKind kind, string? runsOn = null);

    /// <summary>Null: the grid's edits may be applied; otherwise why not (ipc-team.md §5).</summary>
    /// <param name="runsOn">As for <see cref="Check"/>.</param>
    string? CheckApply(string sessionId, string? runsOn = null);
}

/// <summary>
/// Spec 048 (T105, FR-022–FR-024, contracts/statement-classes.md): what a signed-in user may run. The classes a session may
/// run are the user's permitted classes (<see cref="TeamPermissionCache"/>), narrowed by the grant level of the shared
/// connection it is on (<see cref="SessionState.GrantLevel"/>). Every statement of the script is classified (T-SQL with
/// ScriptDom, PostgreSQL with its own grammar); when any statement needs a class the session may not run, nothing runs and
/// every refused statement is named, with its line. A script that cannot be read runs only for a role with administration.
/// A refusal is audited as <c>statement.refused</c>. With Team mode off, or a request with no signed-in user (the named
/// pipe, the owner), nothing is checked.
/// </summary>
public sealed class StatementGuard : IStatementGate
{
    private readonly TeamServices _team;
    private readonly Func<string, SessionState?> _session;
    private readonly TsqlStatementClassifier _tsql;

    public StatementGuard(TeamServices team, Func<string, SessionState?> session, TsqlStatementClassifier? tsql = null)
    {
        _team = team ?? throw new ArgumentNullException(nameof(team));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _tsql = tsql ?? new TsqlStatementClassifier();
    }

    /// <summary>The name a refusal gives the session's shared connection (US5 names it from the store).</summary>
    public Func<SessionState, string> ConnectionName { get; set; } = s => s.SharedConnectionId ?? "this connection";

    /// <summary>US5's hook: the databases a session's shared connection is limited to; null when it is not limited.</summary>
    public Func<SessionState, IReadOnlyCollection<string>?> AllowedDatabases { get; set; } = _ => null;

    /// <summary>The signed-in user a request is checked for; null when nothing is checked.</summary>
    private string? CheckedUser() =>
        _team.Mode.IsOn && TeamPrincipal.Current is { SessionId: not null } principal ? principal.UserId : null;

    /// <summary>The classes a session may run: the role's, narrowed by the shared connection's grant level.</summary>
    internal (IReadOnlyCollection<string> Role, IReadOnlyCollection<string> Effective, string? Level) ClassesFor(string userId, SessionState? session)
    {
        var permissions = _team.Permissions.Get(userId)?.Permissions ?? (IReadOnlySet<string>)new HashSet<string>();
        var role = StatementClasses.AllowedBy(permissions);
        var level = session?.GrantLevel;
        var effective = level == null ? role : role.Intersect(GrantLevels.ClassesOf(level), StringComparer.Ordinal).ToArray();
        return (role, effective, level);
    }

    /// <summary>
    /// Code review of PR #262: the session's connection as one consistent view (<see cref="SessionState.ConnectionSnapshot"/>),
    /// and whether it is still the connection the caller will run on. A run that read the new shared login a moment before its
    /// grant level was noted was checked with the role's full classes.
    /// </summary>
    private SessionState? Snapshot(string sessionId, string? runsOn, out bool moved)
    {
        var session = _session(sessionId)?.ConnectionSnapshot();
        moved = session != null && runsOn != null && !string.Equals(session.ConnectionString, runsOn, StringComparison.Ordinal);
        return session;
    }

    public IReadOnlyList<StatementRefusal>? Check(string sessionId, string sql, DatabaseKind kind, string? runsOn = null)
    {
        if (CheckedUser() is not { } userId) return null;
        var session = Snapshot(sessionId, runsOn, out var moved);
        if (moved) return new[] { new StatementRefusal(0, 1, 1, StatementRefusalTexts.ConnectionChanged, null, string.Empty) };
        var (role, effective, level) = ClassesFor(userId, session);
        var allowedDatabases = session == null ? null : AllowedDatabases(session);
        if (CurrentDatabaseRefusal(session, allowedDatabases) is { } reason)
        {
            var denied = new[] { new StatementRefusal(0, 1, 1, $"{reason} {StatementRefusalTexts.NothingRunSuffix}", null, string.Empty) };
            Audit(userId, session, sql, kind, denied);
            return denied;
        }
        var classification = kind == DatabaseKind.PostgreSql ? PgStatementClassifier.Classify(sql) : _tsql.Classify(sql);

        var refusals = new List<StatementRefusal>();
        if (!classification.Parseable)
        {
            if (effective.Contains(StatementClasses.Admin, StringComparer.Ordinal)) return null;
            // Live QA cycle 2 (M2): say what the parser could not read and where, so a typo reads as a typo.
            if (classification.SyntaxErrors.Count == 0)
                refusals.Add(new StatementRefusal(0, 0, 0, StatementRefusalTexts.Unclassifiable, StatementClasses.Admin, string.Empty));
            foreach (var error in classification.SyntaxErrors.Take(MaxSyntaxErrors))
                refusals.Add(new StatementRefusal(0, error.Line, error.Line,
                    StatementRefusalTexts.SyntaxError(error.Line, error.Column, error.Message), StatementClasses.Admin, string.Empty, error.Column));
        }
        else
        {
            foreach (var statement in classification.Statements)
            {
                var classes = new List<string>(statement.Classes);
                string? databaseRefusal = null;
                string? reached = null;
                if (allowedDatabases != null)
                {
                    foreach (var database in statement.Databases)
                    {
                        if (allowedDatabases.Contains(database, StringComparer.OrdinalIgnoreCase)) continue;
                        // USE of an unlisted database is refused by name; a three-part name reaching one is administration (§5).
                        if (statement.Verb == "USE")
                            databaseRefusal = StatementRefusalTexts.DatabaseNotAllowed(statement.Line, database, ConnectionName(session!), allowedDatabases);
                        else if (!classes.Contains(StatementClasses.Admin))
                        {
                            classes.Add(StatementClasses.Admin);
                            reached ??= database;
                        }
                    }
                }
                if (databaseRefusal != null)
                {
                    refusals.Add(new StatementRefusal(statement.BatchIndex, statement.BatchLine, statement.Line, databaseRefusal, null, statement.Verb));
                    continue;
                }
                var missing = StatementClassification.Order(classes).Where(c => !effective.Contains(c, StringComparer.Ordinal)).ToList();
                if (missing.Count == 0) continue;
                refusals.Add(new StatementRefusal(statement.BatchIndex, statement.BatchLine, statement.Line,
                    TextFor(statement, missing, reached), missing[0], statement.Verb));
            }
        }

        if (refusals.Count > 0) Audit(userId, session, sql, kind, refusals);
        return refusals;

        // UI test 2026-12-29, ER-1: everything that is missing at once. With one of several named, the next run was refused for another.
        string TextFor(ClassifiedStatement statement, List<string> missing, string? reached)
        {
            // Live QA cycle 2 (M3): when only a reach outside the database list made it administration, say so by name.
            var outside = reached != null && missing.Contains(StatementClasses.Admin);
            var permissions = outside ? missing.Where(c => c != StatementClasses.Admin).ToList() : missing;
            if (permissions.Count == 0)
                return StatementRefusalTexts.DatabaseReached(statement.Line, statement.Verb, reached!, ConnectionName(session!), allowedDatabases!);

            var verb = StatementRefusalTexts.WritingVerb(statement.Verb, statement.Classes);
            // …and name what made it administration or a schema change when the verb alone doesn't (dynamic SQL, sp_rename).
            if (statement.Reason != null && permissions.Any(c => c is StatementClasses.Admin or StatementClasses.Schema)) verb += $" ({statement.Reason})";
            var also = outside ? StatementRefusalTexts.AlsoReaches(reached!, ConnectionName(session!), allowedDatabases!)
                : missing.Count == 1 && missing[0] == StatementClasses.Data ? statement.Hint : null;

            var lacking = permissions.Where(c => !role.Contains(c, StringComparer.Ordinal)).ToList();
            if (lacking.Count == 0) return StatementRefusalTexts.NotOnConnection(statement.Line, verb, ConnectionName(session!), level!, also);
            // Its level too, whatever the role lacks: with only the permissions granted the next run was refused for the level.
            if (level != null && permissions.Any(c => !GrantLevels.ClassesOf(level).Contains(c, StringComparer.Ordinal)))
                also = StatementRefusalTexts.AlsoNotOnConnection(ConnectionName(session!), level) + (also == null ? null : " " + also);
            return StatementRefusalTexts.MissingPermissions(statement.Line, verb, lacking, also);
        }
    }

    public string? CheckApply(string sessionId, string? runsOn = null)
    {
        if (CheckedUser() is not { } userId) return null;
        var session = Snapshot(sessionId, runsOn, out var moved);
        if (moved) return StatementRefusalTexts.ApplyConnectionChanged;
        if (session != null && CurrentDatabaseRefusal(session, AllowedDatabases(session)) is { } reason) return reason;
        var permissions = _team.Permissions.Get(userId)?.Permissions;
        var (_, effective, _) = ClassesFor(userId, session);
        var allowed = permissions != null && permissions.Contains(TeamPermissions.GridEdit)
            && effective.Contains(StatementClasses.Data, StringComparer.Ordinal);
        return allowed ? null : StatementRefusalTexts.ApplyNotPermitted;
    }

    private string? CurrentDatabaseRefusal(SessionState? session, IReadOnlyCollection<string>? allowed)
    {
        if (session == null || string.IsNullOrEmpty(session.DatabaseName) || allowed is not { Count: > 0 }) return null;
        var comparer = session.Kind == DatabaseKind.PostgreSql ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        return allowed.Contains(session.DatabaseName, comparer) ? null
            : ConnectionTexts.DatabaseNotAllowed(ConnectionName(session), session.DatabaseName, allowed);
    }

    private const int MaxAuditedText = 64 * 1024;

    /// <summary>How many parse errors a refusal lists (the first is the one to fix; later ones often follow from it).</summary>
    private const int MaxSyntaxErrors = 3;

    private void Audit(string userId, SessionState? session, string sql, DatabaseKind kind, IReadOnlyList<StatementRefusal> refusals)
    {
        var text = sql ?? string.Empty;
        var shortened = text.Length > MaxAuditedText;
        // UI test 2026-12-29, AD-19: named as a run on this connection is, so a filter by the name finds the refusal too.
        var (connection, server, database) = AkmlSql.Engine.Execution.ExecutionAudit.PlaceOf(_team, session, session?.ConnectionString, session?.DatabaseName);
        _team.Audit.Write(new AuditEvent
        {
            Event = AuditEvents.StatementRefused,
            Outcome = AuditOutcomes.Refused,
            UserId = userId,
            ConnectionName = connection,
            Server = server,
            Database = database,
            StatementText = shortened ? text[..MaxAuditedText] : text,
            // The sanitizer reads the text with this server's quoting rules (review R09/R28).
            StatementKind = kind,
            Details = JsonSerializer.Serialize(new
            {
                refusals = refusals.Select(r => new
                {
                    line = r.Line,
                    @class = r.MissingClass,
                    permission = r.MissingClass == null ? null : StatementClasses.PermissionFor(r.MissingClass),
                }),
                shortened,
            }),
        });
    }
}
