using System.Text.Json;
using AkmlSql.Core;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Sessions;

namespace AkmlSql.Engine.Execution;

/// <summary>Execution metadata only: never copy a connection string or a grid's cell values.</summary>
internal sealed class ExecutionAudit(TeamServices team)
{
    internal AuditEvent? Event(string sessionId, string connectionString, string? database, string name, string outcome, string? sql = null)
    {
        if (!team.WebMode || !team.Mode.IsActivated || TeamPrincipal.Current is not { } principal) return null;
        var session = team.Context?.Sessions.GetSession(sessionId);
        (var connection, var server, database) = PlaceOf(team, session, connectionString, database);
        return new() { Event = name, Outcome = outcome, UserId = principal.UserId, ConnectionName = connection,
            Server = server, Database = database, StatementText = sql, StatementKind = session?.Kind };
    }

    /// <summary>Where a statement ran or was refused, as the log names it: the shared connection's name (the server of a personal
    /// connection), the server and the database.</summary>
    internal static (string? Connection, string? Server, string? Database) PlaceOf(
        TeamServices team, AkmlSql.Engine.Server.SessionState? session, string? connectionString, string? database)
    {
        string? server = null;
        try
        {
            if (session?.Kind == DatabaseKind.PostgreSql)
            {
                var builder = new Npgsql.NpgsqlConnectionStringBuilder(connectionString);
                server = builder.Host; database ??= builder.Database;
            }
            else
            {
                var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString);
                server = builder.DataSource; database ??= builder.InitialCatalog;
            }
        }
        catch (ArgumentException) { /* Invalid connection syntax is reported by the execution handler. */ }
        var connection = session?.SharedConnectionId is { } id ? team.Connections.Shared.Get(id)?.Name ?? session.SharedConnectionName : server;
        return (connection, server, database);
    }
    internal long Begin(ExecuteQueryRequest request, string connection, string? database) =>
        Event(request.SessionId, connection, database, AuditEvents.StatementRun, AuditOutcomes.Started, request.Sql) is { } entry ? team.Audit.Write(entry) : 0;
    internal void Complete(long id, ExecuteQueryResult result, long duration) =>
        team.Audit.Complete(id, Outcome(result.Status), result.TotalRowsAffected, duration, null);

    /// <summary>
    /// Review of PR #262 (GA1): the grid's entry, written as <c>started</c> before its edits run — the table and the number of
    /// edits, never a cell value. A log that cannot be written throws here, and nothing is applied (as for <see cref="Begin"/>).
    /// </summary>
    internal long BeginApply(ApplyChangesRequest request, string connection, string? database) =>
        Event(request.SessionId, connection, string.IsNullOrEmpty(request.BaseCatalog) ? database : request.BaseCatalog,
            AuditEvents.GridApplied, AuditOutcomes.Started) is { } entry
            ? team.Audit.Write(entry with
            {
                Target = request.BaseSchema + "." + request.BaseTable,
                Details = JsonSerializer.Serialize(new { table = request.BaseTable, schema = request.BaseSchema, edits = request.Edits.Length }),
            })
            : 0;

    /// <summary>UI test 2026-12-29, GR-6: edits whose connection dropped during the commit (<c>Disconnected</c>) may have been saved,
    /// so their entry does not say that they failed.</summary>
    internal void CompleteApply(long id, ApplyChangesResult result, long duration) =>
        team.Audit.Complete(id, result.Status == ExecuteStatus.Disconnected ? AuditOutcomes.Unknown : Outcome(result.Status), result.Results.Sum(r => (long)r.RowsAffected), duration, null);

    /// <summary>
    /// Review of PR #262 (R33): completing an entry after the run. The statements have run and the reply is built; an audit
    /// log that cannot be written now (locked, disk full) must not turn that reply into an error the user answers by running
    /// the script again. The entry stays <c>started</c> and reads as <c>unknown</c> after a restart; the engine log says why.
    /// </summary>
    internal static void AfterTheRun(string what, long auditId, Action complete)
    {
        try { complete(); }
        catch (Exception ex)
        {
            Serilog.Log.Warning("{What}: audit entry {AuditId} could not be completed ({Type}: {Message}); the reply is returned as it is",
                what, auditId, ex.GetType().Name, ex.Message);
        }
    }
    private static string Outcome(int status) => status switch { ExecuteStatus.Ok => AuditOutcomes.Succeeded, ExecuteStatus.Cancelled => AuditOutcomes.Cancelled,
        ExecuteStatus.TimedOut => AuditOutcomes.TimedOut, _ => AuditOutcomes.Failed };
}
