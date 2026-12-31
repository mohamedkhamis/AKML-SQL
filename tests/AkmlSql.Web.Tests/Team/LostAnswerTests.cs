using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// UI test 2026-12-29, CC-2: a change that was sent and got no answer may have been made. "Can't reach the AKML server." said that
/// nothing had happened, also when a password had just stopped working.
/// </summary>
public sealed class LostAnswerTests
{
    private const string Lost = "The connection was lost before the AKML server answered.";
    private const string NotSent = "Can't reach the AKML server.";

    private static async Task<string> SaidAsync(string request, ITeamAdminClient admin, ILibraryService library)
    {
        var (kind, action) = (request.Split(':')[0], request.Split(':')[1]);
        return kind switch
        {
            "user" => (await admin.UsersAsync(new() { Action = action })) is var u && u.Message == u.Problems.Single() ? u.Message! : "the two differ",
            "role" => (await (action == "list" ? admin.RolesAsync() : admin.RoleActionAsync(new() { Action = action }))).Message!,
            "connection" => (await admin.ConnectionsAsync(new() { Action = action })) is var c && c.Message == c.Problems.Single() ? c.Message! : "the two differ",
            "policy" => (await (action == "get" ? admin.GetPolicyAsync() : admin.SetPolicyAsync(new()))).Problems.Single(),
            "sessions" => action == "list" ? (await admin.ListSessionsAsync()).Message! : (await admin.EndSessionsAsync(new[] { "s1" })).Message!,
            "team" => action == "off" ? (await admin.DisableTeamAsync(TeamDisableRequest.ConfirmText)).Message! : (await admin.EnableTeamAsync(new())).Message!,
            "content" => (await admin.ContentAsync(new() { Action = action })).Message!,
            "folder" => (await library.GrantsAsync(new() { Action = action })).Message!,
            "library" => (await library.ActAsync(new() { Action = action })).Message!,
            _ => throw new ArgumentException(request),
        };
    }

    /// <summary>Every request of the Administration pages that changes something, and what is true of it when nobody knows whether it ran.</summary>
    [Theory]
    [InlineData("user:" + UserAdminActions.Create, "The user may have been added. If they are in the list, use Reset password there to get a temporary password for them.")]
    [InlineData("user:" + UserAdminActions.Update, "The changes may have been saved. Save again to be sure.")]
    [InlineData("user:" + UserAdminActions.Enable, "The account may have been enabled: see its status in the list.")]
    [InlineData("user:" + UserAdminActions.Disable, "The account may have been disabled: see its status in the list.")]
    [InlineData("user:" + UserAdminActions.Unlock, "The account may have been unlocked: see its status in the list.")]
    [InlineData("user:" + UserAdminActions.ResetPassword, "The password may have been reset, and the old one may no longer work. Reset it again to get a temporary password.")]
    [InlineData("user:" + UserAdminActions.RequirePasswordChange, "The password change may have been required: see the status in the list.")]
    [InlineData("user:" + UserAdminActions.SignOutEverywhere, "The account may have been signed out: see its sessions in the list.")]
    [InlineData("user:" + UserAdminActions.Delete, "The account may have been deleted: see whether it is still in the list.")]
    [InlineData("role:" + RoleAdminActions.Create, "The role may have been added: see whether it is in the list before you add it again.")]
    [InlineData("role:" + RoleAdminActions.Update, "The changes may have been saved. Save again to be sure.")]
    [InlineData("role:" + RoleAdminActions.Copy, "The copy may have been made: see whether it is in the list before you copy again.")]
    [InlineData("role:" + RoleAdminActions.Delete, "The role may have been deleted: see whether it is still in the list.")]
    [InlineData("connection:" + SharedConnectionAdminActions.Create, "The connection may have been added: see whether it is in the list before you add it again.")]
    [InlineData("connection:" + SharedConnectionAdminActions.Update, "The changes may have been saved. Save again to be sure.")]
    [InlineData("connection:" + SharedConnectionAdminActions.Delete, "The connection may have been deleted: see whether it is still in the list.")]
    [InlineData("connection:" + SharedConnectionAdminActions.SetGrants, "The list may have been saved. Save again to be sure.")]
    [InlineData("policy:set", "The policy may have been saved. Save again to be sure.")]
    [InlineData("sessions:end", "The sessions may have ended: the list shows which are left.")]
    [InlineData("team:off", "Team mode may be off already. If this page is still here once the connection is back, turn it off again.")]
    [InlineData("team:on", "Team mode may be on already. Reload the page to see.")]
    [InlineData("content:" + TeamContentActions.PublishStyle, "It may have been published. Publish it again to be sure.")]
    [InlineData("content:" + TeamContentActions.PublishSnippet, "It may have been published. Publish it again to be sure.")]
    [InlineData("content:" + TeamContentActions.UnpublishStyle, "It may have been removed from the team. Open this page again to see whether it is still there.")]
    [InlineData("content:" + TeamContentActions.UnpublishSnippet, "It may have been removed from the team. Open this page again to see whether it is still there.")]
    [InlineData("folder:set", "The list may have been saved. Save again to be sure.")]
    [InlineData("library:" + LibraryActions.SaveAs, "The query may have been saved. Save again to be sure; there will not be two.")]
    [InlineData("library:" + LibraryActions.Save, "The changes may have been saved. Save again to be sure.")]
    [InlineData("library:" + LibraryActions.Rename, "The new name may have been saved: the list shows it.")]
    [InlineData("library:" + LibraryActions.Move, "It may have been moved: the list shows where it is.")]
    [InlineData("library:" + LibraryActions.Duplicate, "The copy may have been made: see whether it is in the list before you copy again.")]
    [InlineData("library:" + LibraryActions.Delete, "It may have been deleted: see whether it is still in the list.")]
    [InlineData("library:" + LibraryActions.Restore, "It may have been restored: see whether it is still in Recently deleted.")]
    [InlineData("library:" + LibraryActions.Purge, "It may have been deleted permanently: see whether it is still in Recently deleted.")]
    [InlineData("library:" + LibraryActions.CreateFolder, "The folder may have been made: see whether it is in the list before you make it again.")]
    [InlineData("library:" + LibraryActions.DeleteFolder, "It may have been deleted: see whether it is still in the list.")]
    [InlineData("library:" + LibraryActions.RestoreVersion, "The version may have been restored: the list shows the newest version.")]
    public async Task A_change_without_an_answer_may_have_been_made(string request, string next)
    {
        Assert.Equal($"{Lost} {next}", await Asked(request, BridgeState.Open, new InvalidOperationException("Bridge disconnected.")));
        Assert.Equal($"{Lost} {next}", await Asked(request, BridgeState.Open, null));   // an empty answer says nothing either

        // It never left the page: nothing happened, and it can be pressed again.
        Assert.Equal(NotSent, await Asked(request, BridgeState.Reconnecting, new InvalidOperationException("Bridge is not open.")));
        Assert.Equal(NotSent, await Asked(request, BridgeState.Open, new RequestNotSentException(new InvalidOperationException("closing"))));
        Assert.Equal(NotSent, await Asked(request, BridgeState.Open, new EngineLinkLostException("Bridge is not open.")));

        Assert.Equal("No.", await Asked(request, BridgeState.Open, new EngineRefusedException("No.")));
    }

    [Theory]
    [InlineData("user:" + UserAdminActions.List)]
    [InlineData("role:" + RoleAdminActions.List)]
    [InlineData("connection:" + SharedConnectionAdminActions.List)]
    [InlineData("connection:" + SharedConnectionAdminActions.Get)]
    [InlineData("connection:" + SharedConnectionAdminActions.Test)]
    [InlineData("connection:" + SharedConnectionAdminActions.GetGrants)]
    [InlineData("policy:get")]
    [InlineData("sessions:list")]
    [InlineData("content:" + TeamContentActions.List)]
    [InlineData("folder:list")]
    public async Task A_read_without_an_answer_changed_nothing(string request) =>
        Assert.Equal(NotSent, await Asked(request, BridgeState.Open, new InvalidOperationException("Bridge disconnected.")));

    private static async Task<string> Asked(string request, BridgeState state, Exception? thrown)
    {
        var bridge = new FakeEngineBridge { RequestAnswer = (_, _) => thrown == null ? null : throw thrown };
        bridge.SetState(state);
        return await SaidAsync(request, new TeamAdminClient(bridge), new LibraryService(bridge));
    }
}
