using AkmlSql.Core;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Tests.Bridge;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ListAnswer = System.Threading.Tasks.TaskCompletionSource<(bool Ok, System.Collections.Generic.IReadOnlyList<string> Databases, string? Error)>;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// UI test of 2026-12-29 - the Connect to database dialog in Team mode: a late answer never reaches the connection picked since
/// (CN-4), the access shown is what the role allows of the grant (CN-7), a connection changed in another window is said and
/// handled (CN-13), where the dialog opens (CN-14), the list row (CN-15), the words for a kept password (CN-16), and what happens
/// to an open dialog when the session or the access goes.
/// </summary>
public sealed class ConnectDialogLateAnswerTests : BunitContext
{
    private readonly FakeSaveConnectionService _sql = new();
    private readonly FakeTeamAccount _account = new();
    private readonly FakeTeamConnections _team = new() { CanAddPersonal = true, ChecksVersions = true };
    private readonly ConnectionManagerController _controller = new();
    private readonly FakeNotificationService _notes = new();
    private readonly FakeEngineBridge _bridge = new();
    private readonly SqlSessionState _tab = new("tab-1");

    public ConnectDialogLateAnswerTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _team.SharedList.Add(Shared("s1", "Reports", "slow01", "Sales"));
        _team.SharedList.Add(Shared("s2", "Sandbox", "fast02", "Lab"));
        _team.PersonalList.Add(new PersonalConnectionDto
        {
            Id = "p1", Name = "My box", Kind = ConnectionKinds.SqlServer, Server = "devbox", Database = "Scratch", Login = "me",
            HasRememberedPassword = true, RowVersion = 1,
        });
        _sql.ActiveSession = _tab;
        _sql.SqlRemembered = true;
        _sql.Refusal = _team.RefuseToOpen;
        _account.As("dev", TeamPermissions.Work.ToArray());
        Services.AddSingleton<ISqlConnectionService>(_sql);
        Services.AddSingleton<ITeamAccount>(_account);
        Services.AddSingleton<ITeamConnections>(_team);
        Services.AddSingleton<IEngineBridge>(_bridge);
        Services.AddSingleton<ISavedSqlConnectionStore>(new TeamSavedSqlConnectionStore(new SavedSqlConnectionStore(new InMemoryIndexedDbAdapter()), _account, _team));
        Services.AddSingleton<IConnectionManagerController>(_controller);
        Services.AddSingleton<IDialogService>(new FakeDialogService());
        Services.AddSingleton<INotificationService>(_notes);
    }

    private static SharedConnectionSummaryDto Shared(string id, string name, string server, string database, string level = GrantLevels.Full) => new()
    {
        Id = id, Name = name, Kind = ConnectionKinds.SqlServer, Server = server, DefaultDatabase = database, Level = level,
    };

    private async Task<IRenderedComponent<ConnectionManagerModal>> OpenAsync()
    {
        var cut = Render<ConnectionManagerModal>();
        await cut.InvokeAsync(() => _controller.Open());
        cut.WaitForElement("[data-testid=connection-manager]");
        return cut;
    }

    private static string? Message(IRenderedComponent<IComponent> cut) => cut.FindAll("[data-testid=conn-message]").FirstOrDefault()?.TextContent.Trim();

    private static string Selected(IRenderedComponent<IComponent> cut) => cut.Find(".akml-connmgr-row.selected .akml-connmgr-row-name").TextContent;

    // ── CN-4 ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_late_database_list_or_error_does_not_reach_the_connection_picked_since(bool answered)
    {
        var slow = new ListAnswer();
        _sql.ListAnswer = t => t.SharedConnectionId == "s1" ? slow.Task : Task.FromResult<(bool, IReadOnlyList<string>, string?)>((true, new[] { "Lab", "Sales" }, null));
        var cut = await OpenAsync();
        cut.Find("[data-testid=conn-shared-s1]").Click();
        cut.Find("[data-testid=conn-shared-s2]").Click();

        await cut.InvokeAsync(() => slow.SetResult(answered ? (true, new[] { "Sales" }, null) : (false, Array.Empty<string>(), "The server was not found.")));

        Assert.Equal("Sandbox", Selected(cut));
        Assert.Null(Message(cut));
        Assert.Equal("Lab", cut.Find("[data-testid=conn-shared-database]").GetAttribute("value"));
        Assert.Equal(2, cut.FindAll("[data-testid=conn-shared-database] option").Count);
    }

    [Fact]
    public async Task A_late_list_does_not_fill_the_form_of_a_connection_of_ones_own()
    {
        var slow = new ListAnswer();
        _sql.SqlRemembered = false;
        _sql.ListAnswer = t => slow.Task;
        var cut = await OpenAsync();   // on the first shared connection
        cut.Find("[data-testid=conn-new-btn]").Click();

        await cut.InvokeAsync(() => slow.SetResult((false, Array.Empty<string>(), "The server was not found.")));

        Assert.Null(Message(cut));
        Assert.NotEmpty(cut.FindAll("[data-testid=conn-server-input]"));
    }

    [Fact]
    public async Task A_late_list_of_the_server_typed_before_is_not_offered_for_the_one_typed_now()
    {
        var slow = new ListAnswer();
        var cut = await OpenAsync();
        cut.Find("[data-testid=conn-personal-p1]").Click();
        cut.Find("[data-testid=conn-password-input]").Input("typed");
        _sql.ListAnswer = _ => slow.Task;
        cut.Find("[data-testid=conn-database-refresh]").Click();
        Assert.Equal("true", cut.Find("[data-testid=conn-database-refresh]").GetAttribute("aria-disabled"));
        Assert.False(cut.Find("[data-testid=conn-database-refresh]").HasAttribute("disabled"));   // it keeps the focus
        int asked = _sql.Listed.Count;
        cut.Find("[data-testid=conn-database-refresh]").Click();
        Assert.Equal(asked, _sql.Listed.Count);

        _sql.SqlRemembered = false;
        cut.Find("[data-testid=conn-server-input]").Input("otherbox");
        cut.Find("[data-testid=conn-server-input]").Change("otherbox");
        await cut.InvokeAsync(() => slow.SetResult((true, new[] { "OldServerDb" }, null)));

        Assert.DoesNotContain("OldServerDb", cut.Find("[data-testid=conn-database-select]").TextContent);
        Assert.Null(cut.Find("[data-testid=conn-database-refresh]").GetAttribute("aria-disabled"));
    }

    [Fact]
    public async Task A_late_test_result_is_not_shown_on_another_connection_which_can_be_tested_at_once()
    {
        _sql.TestGate = new TaskCompletionSource();
        var cut = await OpenAsync();
        cut.Find("[data-testid=conn-test-btn]").Click();
        cut.Find("[data-testid=conn-shared-s2]").Click();
        Assert.Null(cut.Find("[data-testid=conn-test-btn]").GetAttribute("aria-disabled"));
        Assert.Null(Message(cut));

        await cut.InvokeAsync(() => _sql.TestGate.SetResult());

        Assert.Null(Message(cut));
    }

    /// <summary>A test is about the server and sign-in it was started for: another one typed meanwhile gives it up.</summary>
    [Theory]
    [InlineData("server")]
    [InlineData("signin")]
    [InlineData("login")]
    [InlineData("password")]
    [InlineData("database")]
    [InlineData("certificate")]
    [InlineData("pg-host")]
    [InlineData("pg-port")]
    [InlineData("pg-user")]
    [InlineData("pg-password")]
    [InlineData("pg-database")]
    [InlineData("pg-tls")]
    public async Task A_test_is_given_up_when_what_it_tests_is_changed(string what)
    {
        _sql.EngineSupportsPostgres = true;
        var cut = await OpenAsync();
        cut.Find("[data-testid=conn-new-btn]").Click();
        if (what.StartsWith("pg-", StringComparison.Ordinal)) cut.Find("[data-testid=conn-kind-postgresql]").Click();
        else
        {
            cut.Find("[data-testid=conn-server-input]").Input("farbox");
            cut.Find("[data-testid=conn-server-input]").Change("farbox");
            cut.Find("[data-testid=conn-auth-sql]").Change(true);
            cut.Find("[data-testid=conn-login-input]").Input("me");
            cut.Find("[data-testid=conn-password-input]").Input("typed");
        }
        var slow = new TaskCompletionSource();
        _sql.TestGate = slow;
        _sql.Refusal = _ => "The server was not found.";
        cut.Find("[data-testid=conn-test-btn]").Click();
        Assert.Equal("Testing the connection…", Message(cut));

        switch (what)
        {
            case "server": cut.Find("[data-testid=conn-server-input]").Input("localhost"); break;
            case "signin": cut.Find("[data-testid=conn-auth-windows]").Change(true); break;
            case "login": cut.Find("[data-testid=conn-login-input]").Input("you"); break;
            case "password": cut.Find("[data-testid=conn-password-input]").Input("other"); break;
            case "database": cut.Find("[data-testid=conn-database-select]").Change("Northwind"); break;
            case "certificate": cut.Find("[data-testid=conn-trust-cert]").Change(true); break;
            case "pg-host": cut.Find("[data-testid=conn-pg-host]").Input("db2"); break;
            case "pg-port": cut.Find("[data-testid=conn-pg-port]").Input("5433"); break;
            case "pg-user": cut.Find("[data-testid=conn-pg-user]").Input("you"); break;
            case "pg-password": cut.Find("[data-testid=conn-pg-password]").Input("other"); break;
            case "pg-database": cut.Find("[data-testid=conn-pg-database]").Input("dw"); break;
            case "pg-tls": cut.Find("[data-testid=conn-pg-sslmode]").Change("require"); break;
        }
        Assert.Null(Message(cut));
        Assert.Null(cut.Find("[data-testid=conn-test-btn]").GetAttribute("aria-disabled"));

        await cut.InvokeAsync(slow.SetResult);
        Assert.Null(Message(cut));

        _sql.TestGate = null;
        cut.Find("[data-testid=conn-test-btn]").Click();   // what is typed now is tested at once
        cut.WaitForAssertion(() => Assert.Equal("The server was not found.", Message(cut)));
        Assert.Equal(2, _sql.Tested.Count);
    }

    [Fact]
    public async Task A_new_name_does_not_stop_the_test()
    {
        var cut = await OpenAsync();
        cut.Find("[data-testid=conn-personal-p1]").Click();
        _sql.TestGate = new TaskCompletionSource();
        cut.Find("[data-testid=conn-test-btn]").Click();
        cut.Find("[data-testid=conn-name-input]").Input("Mine");

        await cut.InvokeAsync(() => _sql.TestGate.SetResult());

        Assert.Equal("Connection test succeeded.", Message(cut));
    }

    /// <summary>The administrator changed the databases of the connection the dialog is on.</summary>
    [Theory]
    [InlineData("narrowed", "Sales")]
    [InlineData("widened", "Archive,Lab,Sales")]
    [InlineData("server", "Lab,Sales")]
    public async Task The_databases_offered_follow_the_connection_as_it_is_now(string change, string offered)
    {
        _team.SharedList[0].AllowedDatabases = new[] { "Sales", "Lab" };
        _sql.ListAnswer = t => Task.FromResult<(bool, IReadOnlyList<string>, string?)>((true, _team.SharedList[0].AllowedDatabases, null));
        var cut = await OpenAsync();
        Assert.Equal(2, cut.FindAll("[data-testid=conn-shared-database] option").Count);
        var asked = _sql.Listed.Count;

        if (change == "narrowed") _team.SharedList[0].AllowedDatabases = new[] { "Sales" };
        if (change == "widened") _team.SharedList[0].AllowedDatabases = new[] { "Sales", "Lab", "Archive" };
        if (change == "server") _team.SharedList[0].Server = "newbox";
        await cut.InvokeAsync(_team.RaiseChanged);

        cut.WaitForAssertion(() => Assert.Equal(offered,
            string.Join(",", cut.FindAll("[data-testid=conn-shared-database] option").Select(o => o.TextContent).Order())));
        Assert.Equal("Sales", cut.Find("[data-testid=conn-shared-database]").GetAttribute("value"));
        Assert.Equal(asked + 1, _sql.Listed.Count);
        Assert.Null(Message(cut));

        _team.SharedList[0].Name = "Renamed";   // nothing about its databases: the server is not asked again
        await cut.InvokeAsync(_team.RaiseChanged);
        Assert.Equal(asked + 1, _sql.Listed.Count);
    }

    [Theory]
    [InlineData("another")]
    [InlineData("close")]
    public async Task Moving_on_while_connecting_gives_the_connect_up(string how)
    {
        _sql.ConnectGate = new TaskCompletionSource<ConnectResult>();
        var closed = new List<bool>();
        _controller.Closed += closed.Add;
        var cut = await OpenAsync();
        cut.Find("[data-testid=conn-connect-btn]").Click();
        Assert.Equal("Connecting…", Message(cut));

        if (how == "another") cut.Find("[data-testid=conn-shared-s2]").Click();
        else cut.Find("[data-testid=conn-close-btn]").Click();
        await cut.InvokeAsync(() => _sql.ConnectGate.SetResult(ConnectResult.Failed(SqlConnectionService.SupersededText)));

        Assert.Same(_tab, Assert.Single(_sql.Abandoned));
        if (how == "another")
        {
            Assert.Equal("Sandbox", Selected(cut));
            Assert.Null(Message(cut));
            Assert.Empty(closed);
        }
        else Assert.Equal(new[] { false }, closed);
    }

    [Fact]
    public async Task A_connect_that_worked_is_not_given_up()
    {
        var cut = await OpenAsync();
        cut.Find("[data-testid=conn-connect-btn]").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=connection-manager]")));
        Assert.Empty(_sql.Abandoned);
    }

    // ── CN-7, CN-15 ──────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(GrantLevels.Read, "run.read", "Read only")]
    [InlineData(GrantLevels.ReadWrite, "run.read,run.data,run.procedures", "Read and change data")]
    [InlineData(GrantLevels.ReadWrite, "run.read", "Read only (your role)")]
    [InlineData(GrantLevels.ReadWrite, "run.read,run.data", "Read and change data (your role)")]
    [InlineData(GrantLevels.ReadWrite, "run.read,run.procedures", "Read and run procedures (your role)")]
    [InlineData(GrantLevels.ReadWrite, "run.data", "Change data only (your role)")]
    [InlineData(GrantLevels.Full, "run.read,run.data,run.schema,run.procedures,run.admin", "Full access")]
    [InlineData(GrantLevels.Full, "run.read,run.data,run.procedures", "Read and change data (your role)")]
    [InlineData(GrantLevels.Full, "run.read,run.data,run.schema", "Read, change data and change tables and other objects (your role)")]
    [InlineData(GrantLevels.Full, "ai.use", "No queries (your role)")]
    [InlineData("later", "run.read", "")]
    public void The_access_is_what_the_role_allows_of_the_grant(string level, string permissions, string expected) =>
        Assert.Equal(expected, SharedAccess.Describe(level, permissions.Split(',').Contains));

    [Fact]
    public async Task The_row_and_the_form_name_the_real_access_and_follow_a_change()
    {
        _account.As("ana", TeamPermissions.RunRead);
        _team.CanAddPersonal = false;
        _team.SharedList[0].Level = GrantLevels.ReadWrite;
        var cut = await OpenAsync();
        Assert.Equal("Read only (your role)", cut.Find("[data-testid=conn-shared-level]").TextContent);
        Assert.Equal("Read only (your role) · slow01", cut.Find("[data-testid=conn-shared-s1] .akml-connmgr-row-sub").TextContent);

        _account.As("ana", TeamPermissions.RunRead, TeamPermissions.RunData, TeamPermissions.RunProcedures);
        await cut.InvokeAsync(_account.RaiseChanged);
        Assert.Equal("Read and change data", cut.Find("[data-testid=conn-shared-level]").TextContent);

        _team.SharedList[0].Level = GrantLevels.Read;
        await cut.InvokeAsync(_team.RaiseChanged);
        Assert.Equal("Read only", cut.Find("[data-testid=conn-shared-level]").TextContent);
    }

    [Fact]
    public async Task A_connection_taken_away_leaves_the_open_dialog_with_the_reason()
    {
        var cut = await OpenAsync();
        Assert.Equal("Reports", Selected(cut));

        _team.SharedList.RemoveAt(0);
        await cut.InvokeAsync(_team.RaiseChanged);

        Assert.Empty(cut.FindAll("[data-testid=conn-shared-s1]"));
        Assert.Equal("Reports is no longer shared with you. Pick another connection.", Message(cut));
        // CN-14: nor does another server take its place behind Connect.
        Assert.True(cut.Find("[data-testid=conn-connect-btn]").HasAttribute("disabled"));
        Assert.Empty(cut.FindAll("[data-testid=conn-server-input], .akml-connmgr-row.selected"));
    }

    // ── CN-13 ────────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<IRenderedComponent<ConnectionManagerModal>> OnMyBoxAsync()
    {
        var cut = await OpenAsync();
        cut.Find("[data-testid=conn-personal-p1]").Click();
        cut.WaitForElement("[data-testid=conn-sql-forget]");
        return cut;
    }

    [Theory]
    [InlineData("renamed", "This connection was changed in another window. The remembered password was forgotten.", "Renamed")]
    [InlineData("moved", "This connection was changed in another window. Check it, then try again.", "My box")]
    [InlineData("forgotten", "This connection was changed in another window. No password is remembered for it now.", "My box")]
    [InlineData("removed", "This connection was removed in another window. Save keeps what is in the form as a new one.", "My box")]
    [InlineData("refused", "The disk is full. The password is still remembered.", "My box")]
    [InlineData("unanswered", "The AKML server did not confirm that it forgot the password; it may still be remembered on the AKML server.", "My box")]
    public async Task Forget_it_says_what_happened_to_a_connection_changed_elsewhere(string change, string message, string name)
    {
        var cut = await OnMyBoxAsync();
        var row = _team.PersonalList.Single();
        if (change is "renamed" or "moved" or "forgotten") row.RowVersion = 2;
        if (change == "renamed") row.Name = "Renamed";
        if (change == "moved") row.Server = "newbox";
        if (change == "forgotten") row.HasRememberedPassword = false;
        if (change == "removed") _team.PersonalList.Clear();
        if (change is "refused" or "unanswered") _team.Refusal = (_, _) => "The disk is full.";
        _team.RefreshFails = change == "unanswered";

        cut.Find("[data-testid=conn-sql-forget]").Click();

        cut.WaitForAssertion(() => Assert.Equal(message, Message(cut)));
        Assert.Equal(name, cut.Find("[data-testid=conn-name-input]").GetAttribute("value"));
        Assert.Equal(change == "moved" ? "newbox" : "devbox", cut.Find("[data-testid=conn-server-input]").GetAttribute("value"));
        if (change == "renamed") Assert.Contains("Renamed", cut.Find("[data-testid=conn-personal-p1]").TextContent);

        if (change != "moved") return;
        cut.WaitForElement("[data-testid=conn-sql-forget]").Click();   // the next press works
        cut.WaitForAssertion(() => Assert.Equal("The remembered password was forgotten.", Message(cut)));
    }

    [Fact]
    public async Task Forget_it_keeps_a_name_the_user_is_typing()
    {
        var cut = await OnMyBoxAsync();
        cut.Find("[data-testid=conn-name-input]").Input("Typed");
        _team.PersonalList[0].Name = "Renamed";
        _team.PersonalList[0].RowVersion = 2;

        cut.Find("[data-testid=conn-sql-forget]").Click();

        cut.WaitForAssertion(() => Assert.Contains("forgotten", Message(cut)));
        Assert.Equal("Typed", cut.Find("[data-testid=conn-name-input]").GetAttribute("value"));
    }

    [Theory]
    [InlineData(false, "This connection was changed in another window. Save again to replace it with what is in the form, or pick it in the list to see it as it is now.")]
    [InlineData(true, "This connection was removed in another window. Save keeps what is in the form as a new one.")]
    public async Task Save_on_a_connection_changed_elsewhere_says_so_and_the_next_save_works(bool removed, string message)
    {
        var cut = await OnMyBoxAsync();
        cut.Find("[data-testid=conn-name-input]").Input("Mine");
        if (removed) _team.PersonalList.Clear();
        else _team.PersonalList[0] = new PersonalConnectionDto { Id = "p1", Name = "Theirs", Kind = ConnectionKinds.SqlServer, Server = "devbox", Database = "Scratch", Login = "me", RowVersion = 5 };

        cut.Find("[data-testid=conn-save-btn]").Click();
        cut.WaitForAssertion(() => Assert.Equal(message, Message(cut)));
        cut.Find("[data-testid=conn-save-btn]").Click();

        cut.WaitForAssertion(() => Assert.StartsWith("Saved", Message(cut)));
        Assert.Equal("Mine", Assert.Single(_team.PersonalList).Name);
    }

    /// <summary>The connection the form is on was changed in another window; then <paramref name="press"/>.</summary>
    [Theory]
    [InlineData(false, "conn-connect-btn")]
    [InlineData(false, "conn-test-btn")]
    [InlineData(false, "conn-database-refresh")]
    [InlineData(true, "conn-connect-btn")]
    [InlineData(true, "conn-test-btn")]
    [InlineData(true, "conn-pg-database-refresh")]
    public async Task A_renamed_connection_is_used_as_it_is_saved_now(bool postgres, string press)
    {
        var cut = await ChangedElsewhereAsync(postgres, row => row.Name = "Renamed");

        cut.Find($"[data-testid={press}]").Click();

        if (press == "conn-connect-btn")
        {
            cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=connection-manager]")));
            Assert.Equal(new long?[] { 1, 2 }, _sql.Connected.Select(t => t.PersonalRowVersion));
            Assert.Equal("typed", _sql.Connected[1].Password);
            return;
        }
        if (press == "conn-test-btn") cut.WaitForAssertion(() => Assert.DoesNotContain("Someone else", Message(cut)));
        else Assert.Null(Message(cut));
        Assert.DoesNotContain("Someone else", cut.Find(".akml-connmgr-form-pane").TextContent);
        Assert.Contains("Renamed", cut.Find("[data-testid=conn-personal-p1]").TextContent);
        Assert.Equal("Renamed", cut.Find("[data-testid=conn-name-input]").GetAttribute("value"));
        Assert.Equal("typed", cut.Find(postgres ? "[data-testid=conn-pg-password]" : "[data-testid=conn-password-input]").GetAttribute("value"));
    }

    [Theory]
    [InlineData(false, "conn-connect-btn")]
    [InlineData(false, "conn-test-btn")]
    [InlineData(false, "conn-database-refresh")]
    [InlineData(true, "conn-connect-btn")]
    [InlineData(true, "conn-test-btn")]
    [InlineData(true, "conn-pg-database-refresh")]
    public async Task A_connection_that_leads_elsewhere_now_is_shown_and_not_used(bool postgres, string press)
    {
        var cut = await ChangedElsewhereAsync(postgres, row => row.Server = "newbox");

        cut.Find($"[data-testid={press}]").Click();

        cut.WaitForAssertion(() => Assert.Equal("This connection was changed in another window. Check it, then try again.", Message(cut)));
        Assert.Equal("newbox", cut.Find(postgres ? "[data-testid=conn-pg-host]" : "[data-testid=conn-server-input]").GetAttribute("value"));
        Assert.Contains("newbox", cut.Find("[data-testid=conn-personal-p1]").TextContent);
        Assert.Equal("My box", Selected(cut));
        Assert.True(string.IsNullOrEmpty(cut.Find(postgres ? "[data-testid=conn-pg-password]" : "[data-testid=conn-password-input]").GetAttribute("value")));
        Assert.Single(_sql.Connected.Concat(_sql.Tested).Concat(press.Contains("database") ? _sql.Listed : new()));
    }

    [Theory]
    [InlineData(false, "conn-connect-btn")]
    [InlineData(false, "conn-test-btn")]
    [InlineData(false, "conn-database-refresh")]
    [InlineData(true, "conn-connect-btn")]
    public async Task A_removed_connection_leaves_the_list_and_the_form_keeps_what_is_in_it(bool postgres, string press)
    {
        var cut = await ChangedElsewhereAsync(postgres, null);

        cut.Find($"[data-testid={press}]").Click();

        cut.WaitForAssertion(() => Assert.Equal("This connection was removed in another window. Save keeps what is in the form as a new one.", Message(cut)));
        Assert.Empty(cut.FindAll("[data-testid=conn-personal-p1]"));
        Assert.Equal("devbox", cut.Find(postgres ? "[data-testid=conn-pg-host]" : "[data-testid=conn-server-input]").GetAttribute("value"));
        Assert.DoesNotContain("not found", cut.Find(".akml-connmgr-form-pane").TextContent);
        cut.Find("[data-testid=conn-connect-btn]").Click();   // the next press works, as a connection that is not saved
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=connection-manager]")));
        Assert.Null(_sql.Connected[^1].PersonalConnectionId);
    }

    [Fact]
    public async Task Another_reason_for_a_failed_connect_is_said_as_it_is()
    {
        _sql.Refusal = _ => "The server was not found.";
        var cut = await OnMyBoxAsync();
        cut.Find("[data-testid=conn-connect-btn]").Click();
        cut.WaitForAssertion(() => Assert.Equal("The server was not found.", Message(cut)));
        Assert.Single(_sql.Connected);
    }

    private async Task<IRenderedComponent<ConnectionManagerModal>> ChangedElsewhereAsync(bool postgres, Action<PersonalConnectionDto>? change)
    {
        _sql.EngineSupportsPostgres = true;
        var row = _team.PersonalList.Single();
        row.HasRememberedPassword = false;
        if (postgres) (row.Kind, row.Port) = (ConnectionKinds.PostgreSql, 5432);
        var cut = await OpenAsync();
        cut.Find("[data-testid=conn-personal-p1]").Click();
        cut.Find(postgres ? "[data-testid=conn-pg-password]" : "[data-testid=conn-password-input]").Input("typed");
        _sql.Listed.Clear();
        if (change == null) _team.PersonalList.Clear();
        else { change(row); row.RowVersion++; }
        return cut;
    }

    // ── CN-14 ────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null, "Reports")]
    [InlineData(DatabaseKind.SqlServer, "Reports")]
    [InlineData(DatabaseKind.PostgreSql, null)]   // asked for a kind nobody shares: a new connection of that kind
    public async Task The_dialog_opens_on_the_first_shared_connection(DatabaseKind? asked, string? expected)
    {
        _sql.EngineSupportsPostgres = true;
        var cut = Render<ConnectionManagerModal>();
        await cut.InvokeAsync(() => _controller.Open(asked));
        cut.WaitForElement("[data-testid=connection-manager]");

        if (expected != null) Assert.Equal(expected, Selected(cut));
        else Assert.NotEmpty(cut.FindAll("[data-testid=conn-pg-host]"));
        // LN-3: the dialog is there before the list, on the text that says to wait; the focus moves on when that text goes.
        Assert.Equal("#conn-name, #conn-shared-database", (string)JSInterop.Invocations.Last(i => i.Identifier is "focusFirst" or "focusIfLost").Arguments[1]!);
    }

    [Fact]
    public async Task The_connection_used_last_is_still_where_the_dialog_opens()
    {
        await Services.GetRequiredService<ISavedSqlConnectionStore>().SetActiveIdAsync("p1");
        var cut = await OpenAsync();
        Assert.Equal("My box", Selected(cut));
    }

    [Fact]
    public async Task Without_a_shared_connection_the_form_is_empty_as_before()
    {
        _team.SharedList.Clear();
        var cut = await OpenAsync();
        Assert.NotEmpty(cut.FindAll("[data-testid=conn-server-input]"));
        Assert.Empty(cut.FindAll(".akml-connmgr-row.selected"));
    }

    // ── CN-16 ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_words_for_a_kept_password_are_the_accounts_not_the_paired_browsers()
    {
        _sql.EngineSupportsPostgres = true;
        var cut = await OnMyBoxAsync();
        Assert.Contains("for your account only", cut.Find("[data-testid=conn-sql-remember-help]").TextContent);
        cut.Find("[data-testid=conn-kind-postgresql]").Click();
        Assert.Contains("for your account only", cut.Find("[data-testid=conn-pg-remember-help]").TextContent);
        cut.Find("[data-testid=conn-pg-remember]").Change(true);
        foreach (var kind in new[] { "conn-kind-postgresql", "conn-kind-sqlserver" })
        {
            cut.Find($"[data-testid={kind}]").Click();
            if (kind == "conn-kind-sqlserver") cut.Find("[data-testid=conn-auth-sql]").Change(true);
            var text = cut.Find(".akml-connmgr-form-pane").TextContent;
            Assert.DoesNotContain("engine", text);
            Assert.DoesNotContain("paired", text);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_password_is_kept_only_with_a_saved_connection_and_the_user_is_told(bool postgres)
    {
        _sql.EngineSupportsPostgres = true;
        var cut = await OpenAsync();
        cut.Find("[data-testid=conn-new-btn]").Click();
        if (postgres)
        {
            cut.Find("[data-testid=conn-kind-postgresql]").Click();
            cut.Find("[data-testid=conn-pg-user]").Input("me");
            cut.Find("[data-testid=conn-pg-password]").Input("typed");
            cut.Find("[data-testid=conn-pg-remember]").Change(true);
        }
        else
        {
            cut.Find("[data-testid=conn-auth-sql]").Change(true);
            cut.Find("[data-testid=conn-login-input]").Input("me");
            cut.Find("[data-testid=conn-password-input]").Input("typed");
            cut.Find("[data-testid=conn-sql-remember]").Change(true);
        }

        cut.Find("[data-testid=conn-connect-btn]").Click();

        cut.WaitForAssertion(() => Assert.False(Assert.Single(_sql.Connected).RememberPassword));
        Assert.Contains(_notes.Sent, n => n.Text.StartsWith("Connected. The password was not kept", StringComparison.Ordinal));
    }

    /// <summary>Another connection to the same server and login keeps a password; the engine's answer by login speaks of that one.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_remembered_password_belongs_to_the_connection_it_was_kept_with(bool postgres)
    {
        _sql.EngineSupportsPostgres = true;
        _sql.PgRemembered = true;
        var first = _team.PersonalList.Single();
        if (postgres) (first.Kind, first.Port) = (ConnectionKinds.PostgreSql, 5432);
        _team.PersonalList.Add(new PersonalConnectionDto
        {
            Id = "p2", Name = "Second", Kind = first.Kind, Server = "devbox", Port = first.Port, Database = "Scratch", Login = "me", RowVersion = 1,
        });
        var (box, forget, remember) = postgres
            ? ("[data-testid=conn-pg-password]", "[data-testid=conn-pg-forget]", "[data-testid=conn-pg-remember]")
            : ("[data-testid=conn-password-input]", "[data-testid=conn-sql-forget]", "[data-testid=conn-sql-remember]");
        var cut = await OpenAsync();

        cut.Find("[data-testid=conn-personal-p1]").Click();
        Assert.Equal("Kept on the AKML server", cut.Find(box).GetAttribute("placeholder"));
        Assert.NotEmpty(cut.FindAll(forget));

        cut.Find("[data-testid=conn-personal-p2]").Click();
        AssertNone();

        cut.Find("[data-testid=conn-new-btn]").Click();
        if (postgres)
        {
            cut.Find("[data-testid=conn-kind-postgresql]").Click();
            cut.Find("[data-testid=conn-pg-host]").Input("devbox");
            cut.Find("[data-testid=conn-pg-user]").Input("me");
            cut.Find("[data-testid=conn-pg-user]").Change("me");
        }
        else
        {
            cut.Find("[data-testid=conn-server-input]").Input("devbox");
            cut.Find("[data-testid=conn-auth-sql]").Change(true);
            cut.Find("[data-testid=conn-login-input]").Input("me");
            cut.Find("[data-testid=conn-login-input]").Change("me");
        }
        AssertNone();

        // The first one's Forget is still its own.
        cut.Find("[data-testid=conn-personal-p1]").Click();
        cut.Find(forget).Click();
        cut.WaitForAssertion(() => Assert.Equal("The remembered password was forgotten.", Message(cut)));
        AssertNone();
        Assert.False(first.HasRememberedPassword);
        Assert.Empty(_sql.SqlForgets);
        Assert.Empty(_sql.PgForgets);

        void AssertNone()
        {
            Assert.True(string.IsNullOrEmpty(cut.Find(box).GetAttribute("placeholder")));
            Assert.Empty(cut.FindAll(forget));
            Assert.False(cut.Find(remember).HasAttribute("checked"));
        }
    }

    [Fact]
    public async Task The_line_under_the_password_says_what_becomes_of_it()
    {
        _sql.EngineSupportsPostgres = true;
        var cut = await OpenAsync();
        cut.Find("[data-testid=conn-new-btn]").Click();
        cut.Find("[data-testid=conn-kind-postgresql]").Click();
        cut.Find("[data-testid=conn-pg-user]").Input("me");
        Assert.Equal("Not saved in the browser. Re-entered each time you connect.", Line());

        cut.Find("[data-testid=conn-pg-remember]").Change(true);
        Assert.Equal("Not saved in the browser. Save this connection to keep the password with it.", Line());

        cut.Find("[data-testid=conn-save-btn]").Click();
        cut.WaitForAssertion(() => Assert.Equal("Not saved in the browser. The AKML server keeps it when you connect.", Line()));

        _team.PersonalList[^1].HasRememberedPassword = true;   // connected with Remember on; its version is the same
        await cut.InvokeAsync(_team.RaiseChanged);
        Assert.Equal("Not saved in the browser. The AKML server keeps it until you forget it.", Line());

        string Line() => cut.Find("[data-testid=conn-pg-password-note]").TextContent.Trim();
    }

    // ── the session ends under the open dialog ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_dialog_closes_when_the_session_ends()
    {
        var closed = new List<bool>();
        _controller.Closed += closed.Add;
        var cut = await OpenAsync();

        await cut.InvokeAsync(() => _bridge.SetState(BridgeState.SignInRequired));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=connection-manager]")));
        Assert.Equal(new[] { false }, closed);
        Assert.DoesNotContain(JSInterop.Invocations, i => i.Identifier == "restoreFocus");
    }
}
