using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Grid;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Spec 048 (T101, T111, web-ui.md §7): in Team mode a role without grid.edit or run.data reads every result read-only — no
/// edit affordance, and <c>results-readonly-reason</c> says why. A permissions change makes it editable without a reload.
/// Without Team mode the grid is as before.
/// </summary>
public sealed class GridReadOnlyTests : IDisposable
{
    private readonly GridTestHost _host = new();
    private readonly FakeTeamAccount _team = new();

    public GridReadOnlyTests() => _host.Context.Services.AddSingleton<ITeamAccount>(_ => _team);

    public void Dispose() => _host.Dispose();

    private static AkmlSql.Core.Ipc.Messages.ExecuteResultSet Set() => GridTestHost.EditableSet(new[] { "1", "Ana" }, new[] { "2", "Ben" });

    [Theory]
    [InlineData(TeamPermissions.RunData, "your role does not include editing data in the results grid.")]
    [InlineData(TeamPermissions.GridEdit, "your role does not include \"Run data-change statements\", which editing a result needs.")]   // RT-11
    public void A_role_missing_either_permission_reads_the_result_read_only_and_says_why(string onlyOne, string why)
    {
        _team.As("ana", TeamPermissions.RunRead, onlyOne);

        var grid = _host.Render(Set());

        Assert.Equal("Read-only: " + why, grid.Find("[data-testid=results-readonly-reason]").TextContent.Trim());
        Assert.Empty(grid.FindAll("[data-testid=results-legend]"));
        Assert.Equal("true", grid.Find("[role=grid]").GetAttribute("aria-readonly"));
    }

    [Fact]
    public void A_permissions_change_makes_it_editable_without_a_reload()
    {
        _team.As("ana", TeamPermissions.RunRead);
        var grid = _host.Render(Set());
        Assert.NotNull(grid.Find("[data-testid=results-readonly-reason]"));

        _team.Account!.Permissions = new[] { TeamPermissions.RunRead, TeamPermissions.RunData, TeamPermissions.GridEdit };
        _team.RaiseChanged();

        grid.WaitForAssertion(() => Assert.Empty(grid.FindAll("[data-testid=results-readonly-reason]")));
        Assert.NotNull(grid.Find("[data-testid=results-legend]"));
    }

    [Theory]
    [InlineData(GrantLevels.Read, true)]
    [InlineData(GrantLevels.ReadWrite, false)]
    [InlineData(GrantLevels.Full, false)]
    public void On_a_shared_connection_a_read_only_grant_reads_the_result_read_only(string level, bool readOnly)
    {
        _team.As("dev", TeamPermissions.RunRead, TeamPermissions.RunData, TeamPermissions.GridEdit);
        var session = new SqlSessionState("tab-1") { SharedConnectionId = "s1", GrantLevel = level };

        var grid = _host.Context.Render<AkmlSql.Web.Shared.ResultSetGrid>(p => p
            .Add(x => x.Set, Set()).Add(x => x.SetIndex, 0).Add(x => x.Session, session));

        if (readOnly)
            Assert.Equal("Read-only: your access to this shared connection is read only.",
                grid.Find("[data-testid=results-readonly-reason]").TextContent.Trim());
        else
            Assert.Empty(grid.FindAll("[data-testid=results-readonly-reason]"));
    }

    /// <summary>UI test 2026-12-29, RT-2: a read-only connection was chosen for an Apply that had lost its own. The cell stayed marked,
    /// without Apply or Discard.</summary>
    [Fact]
    public void A_read_only_connection_chosen_for_a_waiting_Apply_drops_the_change_and_says_so()
    {
        _team.As("dev", TeamPermissions.RunRead, TeamPermissions.RunData, TeamPermissions.GridEdit);
        _host.Exec.FirstReplies.Enqueue(new() { Status = AkmlSql.Core.Ipc.Messages.ExecuteStatus.NoConnection, ErrorMessage = "There was no connection to the database." });
        var session = new SqlSessionState("tab-1") { SharedConnectionId = "s1", GrantLevel = GrantLevels.ReadWrite };
        IRenderedComponent<AkmlSql.Web.Shared.ResultSetGrid> grid = null!;
        grid = _host.Context.Render<AkmlSql.Web.Shared.ResultSetGrid>(p => p
            .Add(x => x.Set, Set()).Add(x => x.SetIndex, 0).Add(x => x.Session, session).Add(x => x.OnReconnect, () =>
            {
                session.GrantLevel = GrantLevels.Read;
                _team.RaiseChanged();
                grid.Render(p => p.Add(x => x.FrozenReason, "These results came from an earlier connection."));
                return Task.FromResult(false);
            }));
        grid.Find("[data-testid=results-cell-0-1]").DoubleClick();
        grid.Find("[data-testid=results-cell-input]").Change("Anabel");

        grid.Find("[data-testid=results-apply]").Click();

        grid.WaitForAssertion(() => Assert.False(grid.Instance.HasPendingEdits));
        Assert.Equal("Ana", grid.Find("[data-testid=results-cell-0-1]").TextContent.Trim());
        Assert.Equal("1 unapplied change was discarded.", grid.Find("[data-testid=results-discarded]").TextContent.Trim());
        Assert.Single(_host.Notes.Staying);
    }

    [Fact]
    public void A_downgrade_with_an_unapplied_edit_drops_it_and_says_so()
    {
        // Live QA cycle 2 (M1): the typed value stayed on screen with no Apply or Discard after the grant became read only.
        _team.As("dev", TeamPermissions.RunRead, TeamPermissions.RunData, TeamPermissions.GridEdit);
        var session = new SqlSessionState("tab-1") { SharedConnectionId = "s1", GrantLevel = GrantLevels.ReadWrite };
        var grid = _host.Context.Render<AkmlSql.Web.Shared.ResultSetGrid>(p => p
            .Add(x => x.Set, Set()).Add(x => x.SetIndex, 0).Add(x => x.Session, session));
        grid.Find("[data-testid=results-cell-0-1]").DoubleClick();
        grid.Find("[data-testid=results-cell-input]").Change("Anabel");
        Assert.True(grid.Instance.HasPendingEdits);

        session.GrantLevel = GrantLevels.Read;
        _team.RaiseChanged();

        grid.WaitForAssertion(() => Assert.False(grid.Instance.HasPendingEdits));
        Assert.Equal("Ana", grid.Find("[data-testid=results-cell-0-1]").TextContent.Trim());
        Assert.Empty(grid.FindAll("[data-testid=results-applybar]"));
        var note = Assert.Single(_host.Notes.Sent);
        Assert.Equal("This result is now read-only (your access to this shared connection is read only). 1 unapplied change was discarded.", note.Text);
        Assert.Equal(NotificationKind.Warning, note.Kind);
        // UI test 2026-12-29, CN-5: the message stays until it is dismissed, and the grid says it too until the next result.
        Assert.Single(_host.Notes.Staying);
        Assert.Equal("1 unapplied change was discarded.", grid.Find("[data-testid=results-discarded]").TextContent.Trim());

        session.GrantLevel = GrantLevels.ReadWrite;
        _team.RaiseChanged();
        grid.WaitForAssertion(() => Assert.Empty(grid.FindAll("[data-testid=results-readonly-reason]")));
        Assert.Equal("1 unapplied change was discarded.", grid.Find("[data-testid=results-discarded]").TextContent.Trim());

        Assert.Single(_host.Notes.Staying);

        grid.Render(p => p.Add(x => x.Set, Set()));
        Assert.Empty(grid.FindAll("[data-testid=results-discarded]"));
        Assert.Empty(_host.Notes.Staying);
    }

    /// <summary>UI test 2026-12-29, CN-5: each result's grid sent the same words and the second message took the first one's place.</summary>
    [Fact]
    public void Edits_dropped_in_two_results_are_counted_together()
    {
        _team.As("dev", TeamPermissions.RunRead, TeamPermissions.RunData, TeamPermissions.GridEdit);
        var session = new SqlSessionState("tab-1") { SharedConnectionId = "s1", GrantLevel = GrantLevels.ReadWrite, IsConnected = true };
        AkmlSql.Core.Ipc.Messages.ExecuteQueryResult Result() => new() { Status = AkmlSql.Core.Ipc.Messages.ExecuteStatus.Ok, ResultSets = new[] { Set(), Set() } };
        var pane = _host.Context.Render<AkmlSql.Web.Shared.ResultsPaneComponent>(p => p.Add(x => x.Result, Result()).Add(x => x.Session, session));
        Edit(0, 0);
        Edit(0, 1);
        Edit(1, 0);

        Lower();

        const string first = "These results are now read-only (your access to this shared connection is read only). 3 unapplied changes were discarded.";
        pane.WaitForAssertion(() => Assert.Equal(first, Assert.Single(_host.Notes.Staying).Text));
        Assert.Equal(new[] { "2 unapplied changes were discarded.", "1 unapplied change was discarded." },
            pane.FindAll("[data-testid=results-discarded]").Select(e => e.TextContent.Trim()));

        // The access comes back, one result is changed and lowered again: the message says what the grids say.
        session.GrantLevel = GrantLevels.ReadWrite;
        _team.RaiseChanged();
        Edit(0, 0);
        Lower();
        pane.WaitForAssertion(() => Assert.Contains("2 unapplied changes", Assert.Single(_host.Notes.Staying).Text));

        pane.Render(p => p.Add(x => x.Result, Result()));
        Assert.Empty(_host.Notes.Staying);

        void Lower()
        {
            session.GrantLevel = GrantLevels.Read;
            _team.RaiseChanged();
        }

        void Edit(int set, int row)
        {
            pane.WaitForElement($"[data-testid=results-set-{set}] [data-testid=results-cell-{row}-1]").DoubleClick();
            pane.Find($"[data-testid=results-set-{set}] [data-testid=results-cell-input]").Change("Changed");
        }
    }

    [Fact]
    public void Without_team_mode_an_editable_result_stays_editable()
    {
        var grid = _host.Render(Set());

        Assert.Empty(grid.FindAll("[data-testid=results-readonly-reason]"));
        Assert.NotNull(grid.Find("[data-testid=results-legend]"));
    }
}
