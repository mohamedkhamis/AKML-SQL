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
    [InlineData(TeamPermissions.RunData)]
    [InlineData(TeamPermissions.GridEdit)]
    public void A_role_missing_either_permission_reads_the_result_read_only_and_says_why(string onlyOne)
    {
        _team.As("ana", TeamPermissions.RunRead, onlyOne);

        var grid = _host.Render(Set());

        Assert.Equal("Read-only: your role does not include editing data in the results grid.",
            grid.Find("[data-testid=results-readonly-reason]").TextContent.Trim());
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
    }

    [Fact]
    public void Without_team_mode_an_editable_result_stays_editable()
    {
        var grid = _host.Render(Set());

        Assert.Empty(grid.FindAll("[data-testid=results-readonly-reason]"));
        Assert.NotNull(grid.Find("[data-testid=results-legend]"));
    }
}
