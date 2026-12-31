using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;

namespace AkmlSql.Web.Tests;

/// <summary>A run as the editor page shows one: it starts, and its reply ends it.</summary>
internal static class WorkspaceStatusRuns
{
    public static void Begin(this IWorkspaceStatus status) => status.Show(RunSnapshot.Running(status.Now));

    public static void Complete(this IWorkspaceStatus status, ExecuteQueryResult result) => status.Show(RunSnapshot.Of(result, status.StartedAt));
}
