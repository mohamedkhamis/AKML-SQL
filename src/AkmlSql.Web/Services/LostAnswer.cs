using System;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Web.Services;

/// <summary>LN-1: a change that was sent and got no answer. The message is one of <see cref="LostAnswer"/> and stands alone: "Save failed" is not known.</summary>
internal sealed class UnansweredException(string message, Exception inner) : Exception(message, inner);

/// <summary>
/// UI test 2026-12-29, AD-3 and CC-2: a change that was sent and got no answer, because the connection broke. The engine may have
/// made it. "Can't reach the AKML server." is for a request that was never sent: nothing has happened then.
/// Each sentence says what may have happened and what a second press does or where the page shows it; the page reads its list again
/// when the connection is back (<c>ListState</c>).
/// </summary>
internal static class LostAnswer
{
    public const string Text = "The connection was lost before the AKML server answered.";

    private const string SaveAgain = "Save again to be sure.";
    private const string SaveAgainOnce = "Save again to be sure; there will not be two.";

    /// <summary>The refusal of a change is about a lost answer.</summary>
    public static bool Is(string? message) => message?.StartsWith(Text, StringComparison.Ordinal) == true;

    /// <summary>The request never left the page.</summary>
    public static bool NeverSent(Exception ex) => ex is RequestNotSentException or EngineLinkLostException { Sent: false };

    /// <summary>What to throw for a change that got no answer. A caller with a time limit of its own (the format styles) can run into that
    /// while the connection is fine: then it was not lost.</summary>
    public static UnansweredException Of(string sentence, Exception ex) =>
        new(ex is OperationCanceledException ? "The engine did not answer in time." + sentence[Text.Length..] : sentence, ex);

    private static string? With(string? next) => next == null ? null : $"{Text} {next}";

    /// <summary>The request may have reached the engine, and nobody heard what became of it: the link broke, or the answer did not come in time.</summary>
    public static bool Unanswered(Exception ex) => ex is OperationCanceledException or EngineLinkLostException { Sent: true };

    // Null for the requests that change nothing: what they did not answer can simply be asked again.

    public static string? OfUser(string? action) => With(action switch
    {
        UserAdminActions.Create => "The user may have been added. If they are in the list, use Reset password there to get a temporary password for them.",
        UserAdminActions.Update => "The changes may have been saved. " + SaveAgain,
        UserAdminActions.Enable => "The account may have been enabled: see its status in the list.",
        UserAdminActions.Disable => "The account may have been disabled: see its status in the list.",
        UserAdminActions.Unlock => "The account may have been unlocked: see its status in the list.",
        UserAdminActions.ResetPassword => "The password may have been reset, and the old one may no longer work. Reset it again to get a temporary password.",
        UserAdminActions.RequirePasswordChange => "The password change may have been required: see the status in the list.",
        UserAdminActions.SignOutEverywhere => "The account may have been signed out: see its sessions in the list.",
        UserAdminActions.Delete => "The account may have been deleted: see whether it is still in the list.",
        _ => null,
    });

    public static string? OfRole(string? action) => With(action switch
    {
        RoleAdminActions.Create => "The role may have been added: see whether it is in the list before you add it again.",
        RoleAdminActions.Update => "The changes may have been saved. " + SaveAgain,
        RoleAdminActions.Copy => "The copy may have been made: see whether it is in the list before you copy again.",
        RoleAdminActions.Delete => "The role may have been deleted: see whether it is still in the list.",
        _ => null,
    });

    public static string? OfConnection(string? action) => With(action switch
    {
        SharedConnectionAdminActions.Create => "The connection may have been added: see whether it is in the list before you add it again.",
        SharedConnectionAdminActions.Update => "The changes may have been saved. " + SaveAgain,
        SharedConnectionAdminActions.Delete => "The connection may have been deleted: see whether it is still in the list.",
        SharedConnectionAdminActions.SetGrants => "The list may have been saved. " + SaveAgain,
        _ => null,
    });

    // UI test 2026-12-29, LN-1: the same outside Administration. Where a second press goes on with the first one, the sentence says so.

    public static string? OfLibrary(string? action) => With(action switch
    {
        LibraryActions.SaveAs => "The query may have been saved. " + SaveAgainOnce,
        LibraryActions.Save => "The changes may have been saved. " + SaveAgain,
        LibraryActions.Rename or LibraryActions.RenameFolder => "The new name may have been saved: the list shows it.",
        LibraryActions.Move or LibraryActions.MoveFolder => "It may have been moved: the list shows where it is.",
        LibraryActions.Duplicate => "The copy may have been made: see whether it is in the list before you copy again.",
        LibraryActions.Delete or LibraryActions.DeleteFolder => "It may have been deleted: see whether it is still in the list.",
        LibraryActions.Restore => "It may have been restored: see whether it is still in Recently deleted.",
        LibraryActions.Purge => "It may have been deleted permanently: see whether it is still in Recently deleted.",
        LibraryActions.CreateFolder => "The folder may have been made: see whether it is in the list before you make it again.",
        LibraryActions.RestoreVersion => "The version may have been restored: the list shows the newest version.",
        _ => null,
    });

    /// <summary>Ctrl+S on a saved query. It names the query: another tab may be on screen by then.</summary>
    public static string OfSaveBack(string name) => With($"The changes to {name} may have been saved. {SaveAgain}")!;

    /// <summary>A connection of the person's own (<c>PersonalConnection</c>). Forgetting a password has words of its own where it is asked for.</summary>
    public static string OfOwnConnection(string? action) => With(action switch
    {
        PersonalConnectionActions.Add => "The connection may have been saved. " + SaveAgainOnce,
        PersonalConnectionActions.Update => "The changes may have been saved. " + SaveAgain,
        PersonalConnectionActions.Remove => "The connection may have been deleted: see whether it is still in the list.",
        _ => null,
    }) ?? Text;

    public static string OfSnippetSave { get; } = With("The snippet may have been saved. " + SaveAgainOnce)!;
    public static string OfSnippetImport { get; } = With("The snippet may have been added: see whether it is in the list before you import it again.")!;
    public static string OfSnippetDelete { get; } = With("The snippet may have been deleted: see whether it is still in the list.")!;
    public static string OfStyleNew { get; } = With("The style may have been saved: see whether it is in the list before you save it again.")!;
    public static string OfStyleSave { get; } = With("The style may have been saved. " + SaveAgain)!;
    public static string OfStyleRename { get; } = With("The new name may have been saved: the list shows it.")!;
    public static string OfStyleDelete { get; } = With("The style may have been deleted: see whether it is still in the list.")!;
    public static string OfStyleReset { get; } = With("The style may be back to the built-in one: open it again to see.")!;

    public static string? OfFolderGrants(string? action) => With(action == "set" ? "The list may have been saved. " + SaveAgain : null);

    public static string? OfContent(string? action) => With(action switch
    {
        TeamContentActions.PublishStyle or TeamContentActions.PublishSnippet => "It may have been published. Publish it again to be sure.",
        TeamContentActions.UnpublishStyle or TeamContentActions.UnpublishSnippet => "It may have been removed from the team. Open this page again to see whether it is still there.",
        _ => null,
    });

    public static string OfPolicy { get; } = With("The policy may have been saved. " + SaveAgain)!;
    public static string OfSessions { get; } = With("The sessions may have ended: the list shows which are left.")!;

    private const string OwnPassword = "Your password may have been changed: if the old one no longer works, sign in with the new one.";

    /// <summary>FS-2: the person's own password.</summary>
    public static string OfOwnPassword { get; } = With(OwnPassword)!;

    /// <summary>FS-2: beside the refusal of the old password after such a change, which is what a second press gets when the first was made.</summary>
    public const string OwnPasswordBefore = "The connection was lost during an earlier change, before the AKML server answered. " + OwnPassword;

    public static string OfTeamOn { get; } = With("Team mode may be on already. Reload the page to see.")!;
    public static string OfTeamOff { get; } = With("Team mode may be off already. If this page is still here once the connection is back, turn it off again.")!;
}
