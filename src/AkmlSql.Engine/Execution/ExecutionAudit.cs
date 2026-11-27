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
        return new() { Event = name, Outcome = outcome, UserId = principal.UserId, ConnectionName = connection,
            Server = server, Database = database, StatementText = sql };
    }
    internal long Begin(ExecuteQueryRequest request, string connection, string? database) =>
        Event(request.SessionId, connection, database, AuditEvents.StatementRun, AuditOutcomes.Started, request.Sql) is { } entry ? team.Audit.Write(entry) : 0;
    internal void Complete(long id, ExecuteQueryResult result, long duration) =>
        team.Audit.Complete(id, Outcome(result.Status), result.TotalRowsAffected, duration, null);
    internal void Applied(AuditEvent entry, ApplyChangesRequest request, ApplyChangesResult result, long duration) =>
        team.Audit.Write(entry with { Outcome = Outcome(result.Status), DurationMs = duration, RowsAffected = result.Results.Sum(r => (long)r.RowsAffected),
            Target = request.BaseSchema + "." + request.BaseTable,
            Details = JsonSerializer.Serialize(new { table = request.BaseTable, schema = request.BaseSchema, edits = request.Edits.Length }) });
    private static string Outcome(int status) => status switch { ExecuteStatus.Ok => AuditOutcomes.Succeeded, ExecuteStatus.Cancelled => AuditOutcomes.Cancelled,
        ExecuteStatus.TimedOut => AuditOutcomes.TimedOut, _ => AuditOutcomes.Failed };
}
