using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AkmlSql.Web.Shared;

namespace AkmlSql.Web.Services;

/// <summary>
/// UI test 2026-12-29, SI-1, CN-11, AD-35: a command that ends in a reload (signing out, Team mode on or off) asks first, in one
/// question, about all that goes with the page. The pages' own questions and the browser's came when the session was already over,
/// and "Keep editing" or "Stay" had nothing left to keep.
/// </summary>
internal static class LeaveQuestion
{
    /// <summary>One thing that is lost: as a sentence of its own, and as an entry of a list.</summary>
    public sealed record Loss(string Sentence, string Entry);

    /// <summary>What goes with the page; empty when nothing does.</summary>
    public static IReadOnlyList<Loss> Losses(IServiceProvider services)
    {
        var losses = new List<Loss>();
        if (services.GetService(typeof(IUnappliedEdits)) is IUnappliedEdits edits)
        {
            if (edits.Count is > 0 and var n)
                losses.Add(edits.MayBeSaved
                    ? new Loss(ResultSetGrid.MayBeSavedMessage, $"{Edits(n)} in the {Grids(edits.Tabs)}, which may already be saved")
                    : new Loss($"The changes in the {Grids(edits.Tabs)} have not been applied.", $"{Edits(n)} in the {Grids(edits.Tabs)}"));
            losses.AddRange(edits.Unsaved.Distinct().Select(what => new Loss($"Your changes to {what} are not saved.", $"your changes to {what}")));
            losses.AddRange(edits.Lost.Select(l => new Loss(l.Sentence, l.Entry)));
        }
        if (LosesSql(services))
            losses.Add(new Loss("This browser can't keep your SQL for the next visit, so every query that is not saved is lost. Cancel to save your queries first.",
                "every query that is not saved, because this browser can't keep your SQL for the next visit"));
        return losses;
    }

    /// <summary>The question before signing out, or null when nothing is lost.</summary>
    public static DialogRequest? BeforeSignOut(IServiceProvider services)
    {
        var losses = Losses(services);
        if (losses.Count == 1 && services.GetService(typeof(IUnappliedEdits)) is IUnappliedEdits { Count: > 0 } edits)
            return new DialogRequest
            {
                Title = $"Discard {Edits(edits.Count)}?",
                Message = edits.MayBeSaved ? losses[0].Sentence : losses[0].Sentence + " Signing out discards them.",
                ConfirmLabel = "Discard and sign out",
                CancelLabel = "Keep editing",
                Destructive = true,
            };
        return Ask(losses, "Sign out without saving?", "Sign out");
    }

    /// <summary>For the question that names the SQL already: what is not applied or saved, a line each; null when there is nothing.</summary>
    public static IReadOnlyList<string>? Discarded(IServiceProvider services)
    {
        if (services.GetService(typeof(IUnappliedEdits)) is not IUnappliedEdits edits) return null;
        var lines = edits.Unsaved.Distinct().Select(what => $"Your changes to {what} are discarded.").Concat(edits.Lost.Select(l => l.Sentence)).ToList();
        if (edits.Count is > 0 and var n)
            lines.Insert(0, $"{Edits(n)} in the {Grids(edits.Tabs)} {(n == 1 ? "is" : "are")} discarded{(edits.MayBeSaved ? ", but may already be saved" : "")}.");
        return lines.Count == 0 ? null : lines;
    }

    /// <summary>True when nothing is lost, or the user goes on anyway.</summary>
    public static async Task<bool> MayLeaveAsync(IServiceProvider services, string title, string confirmLabel) =>
        Ask(Losses(services), title, confirmLabel) is not { } question
        || services.GetService(typeof(IDialogService)) is not IDialogService dialogs
        || await dialogs.ConfirmAsync(question);

    private static DialogRequest? Ask(IReadOnlyList<Loss> losses, string title, string confirmLabel) => losses.Count == 0 ? null : new DialogRequest
    {
        Title = title,
        Message = losses.Count == 1 ? losses[0].Sentence : "This is lost:",
        Details = losses.Count == 1 ? null : losses.Select(l => l.Entry).ToList(),
        ConfirmLabel = confirmLabel,
        Destructive = true,
        DialogId = "leave-loses",
    };

    /// <summary>XC-5: "results grid", with the query tabs it belongs to when they are not the one on screen.</summary>
    internal static string Grids(IReadOnlyList<string> tabs) => tabs.Count == 0 ? "results grid" : $"results grid{(tabs.Count == 1 ? "" : "s")} of {Names(tabs)}";

    internal static string Names(IReadOnlyList<string> tabs) => tabs.Count < 2 ? string.Concat(tabs) : $"{string.Join(", ", tabs.SkipLast(1))} and {tabs[^1]}";

    private static string Edits(int n) => $"{n} pending edit{(n == 1 ? "" : "s")}";

    /// <summary>The query tabs are not kept for the next visit, and one of them has something that is not saved elsewhere.</summary>
    private static bool LosesSql(IServiceProvider services) =>
        services.GetService(typeof(IEditorSessionStore)) is IEditorSessionStore store && store.Failure != EditorStoreFailure.None
        && (services.GetService(typeof(IQueryTabs)) is not IQueryTabs tabs || tabs.Tabs.Any(t => t.IsModified));
}
