using Serilog;

namespace AkmlSql.Engine.Team;

/// <summary>
/// Spec 048 (T057, research R4): a step that runs once, the first time Team mode is turned on — moving the owner's
/// single-user data into the Team store, for example. Each step is idempotent, and its completion is recorded in the store's
/// <c>metadata</c> (<c>activation:{Name}</c>), so turning Team mode off and on again does not repeat it.
/// </summary>
public interface ITeamActivationStep
{
    /// <summary>A stable name, recorded once the step has run.</summary>
    string Name { get; }

    void Run(TeamServices team);

    /// <summary>What <see cref="TeamActivation"/> calls: <see cref="Run"/> unless a step works asynchronously (US3's history copy).</summary>
    Task RunAsync(TeamServices team)
    {
        Run(team);
        return Task.CompletedTask;
    }
}

/// <summary>Runs the activation steps that have not run yet, in order.</summary>
public static class TeamActivation
{
    /// <summary>Runs each step not yet recorded and returns the names of those that ran now.</summary>
    public static async Task<IReadOnlyList<string>> RunPendingAsync(TeamServices team, IEnumerable<ITeamActivationStep> steps)
    {
        ArgumentNullException.ThrowIfNull(team);
        var ran = new List<string>();
        foreach (var step in steps)
        {
            var key = "activation:" + step.Name;
            if (ReadMetadata(team.Store, key) != null) continue;
            await step.RunAsync(team).ConfigureAwait(false);
            using (var conn = team.Store.Open())
                TeamStore.Exec(conn, "INSERT OR REPLACE INTO metadata (key, value) VALUES ($k, $v)", null,
                    ("$k", key), ("$v", TeamStore.Iso(team.Store.Now())));
            Log.Information("TeamActivation: ran {Step}", step.Name);
            ran.Add(step.Name);
        }
        return ran;
    }

    private static string? ReadMetadata(TeamStore store, string key)
    {
        using var conn = store.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM metadata WHERE key = $k";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
    }
}
