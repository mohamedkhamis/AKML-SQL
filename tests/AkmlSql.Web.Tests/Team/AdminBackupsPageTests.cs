using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages.Admin;
using AkmlSql.Web.Services;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

public sealed class AdminBackupsPageTests : AdminPageTestBase
{
    private readonly BackupStatusDto _status = new() { Folder = @"C:\Backups", HasPassphrase = true, LastSuccessUtc = DateTimeOffset.UtcNow, NextDueUtc = DateTimeOffset.UtcNow.AddDays(1) };
    public AdminBackupsPageTests()
    {
        Ctx.Services.AddSingleton<INotificationService>(new FakeNotificationService());
        Ctx.Services.AddSingleton<ILibraryService>(new Library.FakeLibrary());
        Team.As("owner", TeamPermissions.All.ToArray());
        Admin.BackupAnswer = _ => new() { Ok = true, Status = _status, Backups = new[] { new BackupFileDto { Name = "test.akmlbackup", SizeBytes = 5 } } };
    }
    private IRenderedComponent<DynamicComponent> Render()
    {
        var type = typeof(AdminUsers).Assembly.GetType("AkmlSql.Web.Pages.Admin.AdminBackups"); Assert.NotNull(type);
        return Ctx.Render<DynamicComponent>(p => p.Add(x => x.Type, type!));
    }
    [Fact]
    public void Typing_a_passphrase_enables_save_without_needing_to_leave_the_field()
    {
        var cut = Render();
        Assert.Equal("true", cut.Find("[data-testid=admin-backup-passphrase-save]").GetAttribute("aria-disabled"));
        cut.Find("[data-testid=admin-backup-passphrase]").Input("a new safe backup phrase");
        Assert.False(cut.Find("[data-testid=admin-backup-passphrase-save]").HasAttribute("aria-disabled"));
    }
    [Fact]
    public void Status_phrase_note_folder_and_manual_backup_use_the_admin_contract_and_clear_the_phrase()
    {
        var cut = Render();
        Assert.Contains("Last success", cut.Find("[data-testid=admin-backup-status]").TextContent);
        Assert.Contains("Without the passphrase, a backup can't be read. Keep it somewhere safe.", cut.Find("[data-testid=admin-backup-passphrase-note]").TextContent);
        SetPassphrase(cut, "a new safe backup phrase", "a new safe backup phrase");
        Assert.Equal("a new safe backup phrase", Assert.Single(Admin.BackupRequests, r => r.Action == BackupActions.SetPassphrase).Passphrase);
        Assert.Equal("", cut.Find("[data-testid=admin-backup-passphrase]").GetAttribute("value"));
        Assert.Equal("", cut.Find("[data-testid=admin-backup-passphrase-confirm]").GetAttribute("value"));
        cut.Find("[data-testid=admin-backup-folder]").Input(@"D:\Team backups");
        cut.Find("[data-testid=admin-backup-folder-save]").Click();
        Assert.Equal(@"D:\Team backups", Assert.Single(Admin.BackupRequests, r => r.Action == BackupActions.SetFolder).Folder);
        cut.Find("[data-testid=admin-backup-now]").Click(); Assert.Single(Admin.BackupRequests, r => r.Action == BackupActions.BackupNow);
        Assert.Contains("team restore --file", cut.Markup);
    }
    [Fact]
    public void Changing_folder_replaces_the_previous_download_list()
    {
        Admin.BackupAnswer = request => new() { Ok = true, Status = _status, Backups = new[] {
            new BackupFileDto { Name = request.Action == BackupActions.SetFolder ? "new.akmlbackup" : "old.akmlbackup" } } };
        var page = Render();
        Assert.Contains("old.akmlbackup", page.Markup);
        page.Find("[data-testid=admin-backup-folder]").Input(@"D:\Team backups");
        page.Find("[data-testid=admin-backup-folder-save]").Click();
        page.WaitForAssertion(() => Assert.Contains("new.akmlbackup", page.Markup));
        Assert.DoesNotContain("old.akmlbackup", page.Markup);
    }

    [Fact]
    public void Download_collects_every_chunk_in_order_before_invoking_the_blob_helper()
    {
        var module = Ctx.JSInterop.SetupModule("./js/akml-download.js"); module.SetupVoid("downloadBytes", _ => true).SetVoidResult();
        Admin.BackupAnswer = r => r.Action == BackupActions.Download
            ? new() { Ok = true, Chunk = r.Offset == 0 ? new byte[] { 1, 2, 3 } : new byte[] { 4, 5 }, TotalLength = 5 }
            : new() { Ok = true, Status = _status, Backups = new[] { new BackupFileDto { Name = "test.akmlbackup", SizeBytes = 5 } } };
        var cut = Render(); cut.Find("[data-testid='admin-backup-download-test.akmlbackup']").Click();
        cut.WaitForAssertion(() => Assert.Single(module.Invocations["downloadBytes"]));
        Assert.Equal(new long[] { 0, 3 }, Admin.BackupRequests.Where(r => r.Action == BackupActions.Download).Select(r => r.Offset));
        var call = module.Invocations["downloadBytes"].Single(); Assert.Equal("test.akmlbackup", call.Arguments[0]);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, Assert.IsType<byte[][]>(call.Arguments[1]).SelectMany(x => x));
    }
    [Fact]
    public void A_short_or_changed_download_shows_an_error_without_saving_a_partial_file()
    {
        Admin.BackupAnswer = r => r.Action == BackupActions.Download ? new() { Ok = true, Chunk = Array.Empty<byte>(), TotalLength = 5 }
            : new() { Ok = true, Status = _status, Backups = new[] { new BackupFileDto { Name = "test.akmlbackup", SizeBytes = 5 } } };
        var cut = Render(); cut.Find("[data-testid='admin-backup-download-test.akmlbackup']").Click();
        cut.WaitForAssertion(() => Assert.Contains("could not be downloaded", cut.Find("[data-testid=admin-backup-message]").TextContent));
        Assert.Empty(Ctx.JSInterop.Invocations["downloadBytes"]);
    }
    [Theory]
    [InlineData(typeof(AdminUsers))]
    [InlineData(typeof(AdminRoles))]
    [InlineData(typeof(AdminConnections))]
    [InlineData(typeof(AdminFolders))]
    [InlineData(typeof(AdminActivity))]
    [InlineData(typeof(AdminSecurity))]
    [InlineData(typeof(AdminTeamMode))]
    public void A_failed_backup_is_visible_on_every_admin_page(Type page)
    {
        _status.LastFailureUtc = DateTimeOffset.UtcNow; _status.LastError = "Backup folder is full.";
        var cut = Ctx.Render<DynamicComponent>(p => p.Add(x => x.Type, page));
        cut.WaitForAssertion(() => Assert.Contains("Backup folder is full.", cut.Find("[data-testid=admin-backup-failed]").TextContent));
    }
    [Fact]
    public void Other_administrators_do_not_request_backup_status_and_non_administrators_cannot_open_backups()
    {
        Team.As("hr", TeamPermissions.UsersManage); Ctx.Render<AdminUsers>(); Assert.Empty(Admin.BackupRequests);
        var cut = Render(); Assert.NotEmpty(cut.FindAll("[data-testid=admin-not-available]")); Assert.Empty(Admin.BackupRequests);
    }
    // UI review 2026-12-03, TA11/R53: a refusal was one plain line under the whole table, and the field went back to the
    // stored folder, throwing away what was typed.
    [Fact]
    public void A_refused_folder_keeps_what_was_typed_and_says_why_beside_the_field()
    {
        const string refusal = @"Type the full path of the folder with its drive, for example D:\AKML backups.";
        Admin.BackupAnswer = r => r.Action == BackupActions.SetFolder
            ? new() { Ok = false, Message = refusal, Status = _status }
            : new() { Ok = true, Status = _status, Backups = new[] { new BackupFileDto { Name = "test.akmlbackup", SizeBytes = 5 } } };
        var cut = Render();

        cut.Find("[data-testid=admin-backup-folder]").Input(@"backups\rel");
        cut.Find("[data-testid=admin-backup-folder-save]").Click();

        Assert.Equal(@"backups\rel", cut.Find("[data-testid=admin-backup-folder]").GetAttribute("value"));
        Assert.Equal("true", cut.Find("[data-testid=admin-backup-folder]").GetAttribute("aria-invalid"));
        var message = cut.Find("[data-testid=admin-backup-folder-message]");
        Assert.NotNull(message.Closest("form")!.QuerySelector("[data-testid=admin-backup-folder]"));
        Assert.Equal(refusal, message.TextContent.Trim());
        Assert.Contains("akml-field-error", message.ClassList);
        Assert.Equal("alert", message.GetAttribute("role"));
        Assert.Empty(cut.FindAll("[data-testid=admin-backup-message]"));
    }

    [Fact]
    public void Each_success_is_shown_beside_its_control_as_a_status()
    {
        var cut = Render();

        cut.Find("[data-testid=admin-backup-folder]").Input(@"D:\Team backups");
        cut.Find("[data-testid=admin-backup-folder-save]").Click();
        var saved = cut.Find("[data-testid=admin-backup-folder-message]");
        Assert.NotNull(saved.Closest("form")!.QuerySelector("[data-testid=admin-backup-folder]"));
        Assert.Equal("Backup folder saved.", saved.TextContent.Trim());
        Assert.Equal("status", saved.GetAttribute("role"));

        cut.Find("[data-testid=admin-backup-now]").Click();
        var made = cut.Find("[data-testid=admin-backup-message]");
        Assert.NotNull(made.ParentElement!.QuerySelector(":scope > .akml-page-actions [data-testid=admin-backup-now]"));
        Assert.Equal("Backup made.", made.TextContent.Trim());
        Assert.Empty(cut.FindAll("[data-testid=admin-backup-folder-message]"));
    }

    [Fact]
    public void The_passphrase_says_how_long_it_must_be()
    {
        var cut = Render();
        Assert.Contains("12 characters", cut.Find("[data-testid=admin-backup-passphrase-length]").TextContent);
        Assert.Contains("admin-backup-passphrase-length", cut.Find("[data-testid=admin-backup-passphrase]").GetAttribute("aria-describedby"));
    }

    // UI review 2026-12-03, TA13 and TV15 item 6: local month-first times, raw byte counts and lower-case kind codes.
    [Fact]
    public void Times_are_utc_and_sizes_and_kinds_read_as_words()
    {
        _status.LastSuccessUtc = new DateTimeOffset(2026, 12, 3, 10, 8, 0, TimeSpan.Zero);
        Admin.BackupAnswer = _ => new() { Ok = true, Status = _status, Backups = new[] { new BackupFileDto { Name = "a.akmlbackup", SizeBytes = 34997, Kind = "manual", CreatedUtc = new DateTimeOffset(2026, 12, 3, 10, 8, 0, TimeSpan.Zero) } } };
        var cut = Render();

        Assert.Contains("2026-12-03 10:08 UTC", cut.Find("[data-testid=admin-backup-status]").TextContent);
        var list = cut.Find("[data-testid=admin-backup-list]");
        Assert.Contains("Created (UTC)", list.TextContent);
        Assert.Contains("2026-12-03 10:08", list.TextContent);
        Assert.Contains("34.2 KB", list.TextContent);
        Assert.Contains("Manual", list.TextContent);
    }

    // UI test 2026-12-29, CC-9: a cut-off file of one byte read "1 bytes".
    [Theory]
    [InlineData(0, "0 bytes")]
    [InlineData(1, "1 byte")]
    [InlineData(5, "5 bytes")]
    public void A_size_agrees_with_its_number(long bytes, string expected) => Assert.Equal(expected, AdminBackups.Size(bytes));

    // --- UI test 2026-12-29 ------------------------------------------------------------------------------

    private static void SetPassphrase(IRenderedComponent<DynamicComponent> cut, string phrase, string confirm)
    {
        cut.Find("[data-testid=admin-backup-passphrase]").Input(phrase);
        cut.Find("[data-testid=admin-backup-passphrase-confirm]").Input(confirm);
        cut.Find("[data-testid=admin-backup-passphrase-save]").Click();
    }

    /// <summary>An engine with a folder setting: SetFolder stores it, every other action answers with the stored one.</summary>
    private void AnswerLikeAnEngine(params string[] foldersWithBackups) => Admin.BackupAnswer = r =>
    {
        if (r.Action == BackupActions.SetFolder) _status.Folder = r.Folder!.TrimEnd('\\');
        var status = new BackupStatusDto { Folder = _status.Folder, HasPassphrase = _status.HasPassphrase };
        return new() { Ok = true, Status = status, Backups = foldersWithBackups.Contains(_status.Folder) ? new[] { new BackupFileDto { Name = "AKML-Team-1.akmlbackup", SizeBytes = 5 } } : Array.Empty<BackupFileDto>() };
    };

    /// <summary>AD-3: one masked entry was taken as typed, and a slip was found out only when a restore was needed.</summary>
    [Fact]
    public void Two_passphrases_that_differ_are_not_sent_and_both_stay_to_be_corrected()
    {
        var cut = Render();
        SetPassphrase(cut, "a new safe backup phrase", "a new safe backup prhase");

        Assert.DoesNotContain(Admin.BackupRequests, r => r.Action == BackupActions.SetPassphrase);
        var message = cut.Find("[data-testid=admin-backup-passphrase-message]");
        Assert.Equal(("The passphrases don't match.", "alert"), (message.TextContent, message.GetAttribute("role")));
        var confirm = cut.Find("[data-testid=admin-backup-passphrase-confirm]");
        Assert.Equal("true", confirm.GetAttribute("aria-invalid"));
        Assert.Contains(message.Id!, confirm.GetAttribute("aria-describedby"));
        Assert.Equal("a new safe backup phrase", cut.Find("[data-testid=admin-backup-passphrase]").GetAttribute("value"));
        Assert.Equal("a new safe backup prhase", confirm.GetAttribute("value"));

        confirm.Input("a new safe backup phrase");
        cut.Find("[data-testid=admin-backup-passphrase-save]").Click();
        Assert.Single(Admin.BackupRequests, r => r.Action == BackupActions.SetPassphrase);
    }

    [Fact]
    public void A_passphrase_that_is_too_short_is_refused_on_the_page_at_its_field()
    {
        var cut = Render();
        SetPassphrase(cut, "short", "short");
        Assert.DoesNotContain(Admin.BackupRequests, r => r.Action == BackupActions.SetPassphrase);
        Assert.Equal("Use a passphrase of at least 12 characters.", cut.Find("[data-testid=admin-backup-passphrase-message]").TextContent);
        Assert.Equal("true", cut.Find("[data-testid=admin-backup-passphrase]").GetAttribute("aria-invalid"));
    }

    [Theory]
    [InlineData(true, "Backup passphrase changed. It applies to backups made from now on.")]
    [InlineData(false, "Backup passphrase set.")]
    public void A_changed_passphrase_says_that_earlier_backups_still_need_the_previous_one(bool had, string done)
    {
        _status.HasPassphrase = had;
        var cut = Render();
        Assert.Equal(had ? 1 : 0, cut.FindAll("[data-testid=admin-backup-passphrase-earlier]").Count);
        if (had) Assert.Contains("still need the previous passphrase", cut.Find("[data-testid=admin-backup-passphrase-earlier]").TextContent);

        SetPassphrase(cut, "a new safe backup phrase", "a new safe backup phrase");
        Assert.Equal(done, cut.Find("[data-testid=admin-backup-passphrase-message]").TextContent);

        // Enter again on the emptied form: nothing to set, and the answer stays.
        cut.Find("[data-testid=admin-backup-passphrase-save]").Click();
        Assert.Single(Admin.BackupRequests, r => r.Action == BackupActions.SetPassphrase);
        Assert.Equal(done, cut.Find("[data-testid=admin-backup-passphrase-message]").TextContent);
    }

    /// <summary>AD-3: the connection broke after the engine had stored the new passphrase, and the page showed two empty boxes and
    /// "Can't reach the AKML server.", as if nothing had changed.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_passphrase_whose_answer_was_lost_may_have_been_changed_and_stays_typed(bool sent)
    {
        var bridge = new Bridge.FakeEngineBridge { RequestAnswer = (_, _) => throw new InvalidOperationException("Bridge disconnected.") };
        bridge.SetState(sent ? BridgeState.Open : BridgeState.Reconnecting);
        var lost = await new TeamAdminClient(bridge).BackupsAsync(new() { Action = BackupActions.SetPassphrase });
        Admin.BackupAnswer = r => r.Action == BackupActions.SetPassphrase ? lost : new() { Ok = true, Status = _status };
        var cut = Render();
        SetPassphrase(cut, "a new safe backup phrase", "a new safe backup phrase");

        var message = cut.Find("[data-testid=admin-backup-passphrase-message]");
        Assert.Equal((sent ? "The connection was lost before the AKML server answered. The passphrase may have been changed: set it again to be sure."
            : "Can't reach the AKML server.", "alert"), (message.TextContent, message.GetAttribute("role")));
        Assert.Equal("a new safe backup phrase", cut.Find("[data-testid=admin-backup-passphrase]").GetAttribute("value"));
        Assert.Equal("a new safe backup phrase", cut.Find("[data-testid=admin-backup-passphrase-confirm]").GetAttribute("value"));

        Admin.BackupAnswer = _ => new() { Ok = true, Status = _status };
        cut.Find("[data-testid=admin-backup-passphrase-save]").Click();
        Assert.Equal(2, Admin.BackupRequests.Count(r => r is { Action: BackupActions.SetPassphrase, Passphrase: "a new safe backup phrase" }));
        Assert.Equal("", cut.Find("[data-testid=admin-backup-passphrase]").GetAttribute("value"));
    }

    [Theory]
    [InlineData("admin-backup-now", "admin-backup-message", "Refresh to see whether the backup was made.")]
    [InlineData("admin-backup-folder-save", "admin-backup-folder-message", "Refresh to see which folder is used.")]
    [InlineData("admin-backup-refresh", "admin-backup-message", "")]
    public void An_action_whose_answer_was_lost_says_how_to_find_out(string button, string where, string next)
    {
        var cut = Render();
        cut.Find("[data-testid=admin-backup-folder]").Input(@"D:\New");
        Admin.Unreachable = BackupResponses.AnswerLost;
        cut.Find($"[data-testid={button}]").Click();
        Assert.Equal((BackupResponses.AnswerLost + " " + next).Trim(), cut.Find($"[data-testid={where}]").TextContent);
        var folder = cut.Find("[data-testid=admin-backup-folder]");
        Assert.Equal(@"D:\New", folder.GetAttribute("value"));
        Assert.False(folder.HasAttribute("aria-invalid"));   // nothing is wrong with what was typed
    }

    [Fact]
    public async Task A_passphrase_typed_while_the_first_one_is_being_set_is_kept()
    {
        AnswerLikeAnEngine();
        var cut = Render();
        cut.Find("[data-testid=admin-backup-passphrase]").Input("a new safe backup phrase");
        cut.Find("[data-testid=admin-backup-passphrase-confirm]").Input("a new safe backup phrase");
        Admin.Gate = new TaskCompletionSource();
        var save = cut.Find("[data-testid=admin-backup-passphrase-save]").ClickAsync(new());
        cut.Find("[data-testid=admin-backup-passphrase]").Input("another phrase, typed later");
        Admin.Gate.SetResult(); await save;
        Assert.Equal("another phrase, typed later", cut.Find("[data-testid=admin-backup-passphrase]").GetAttribute("value"));
    }

    /// <summary>AD-52: Refresh, Back up now or Set passphrase put the stored folder back over the typed one without a word.</summary>
    [Theory]
    [InlineData("admin-backup-refresh")]
    [InlineData("admin-backup-now")]
    [InlineData("admin-backup-passphrase-save")]
    public void A_typed_folder_stays_until_it_is_saved(string button)
    {
        AnswerLikeAnEngine();
        var cut = Render();
        cut.Find("[data-testid=admin-backup-folder]").Input(@"D:\Typed");
        cut.Find("[data-testid=admin-backup-passphrase]").Input("a new safe backup phrase");
        cut.Find("[data-testid=admin-backup-passphrase-confirm]").Input("a new safe backup phrase");
        cut.Find($"[data-testid={button}]").Click();

        Assert.Equal(@"D:\Typed", cut.Find("[data-testid=admin-backup-folder]").GetAttribute("value"));
        cut.Find("[data-testid=admin-backup-folder-save]").Click();
        Assert.Equal(@"D:\Typed", Assert.Single(Admin.BackupRequests, r => r.Action == BackupActions.SetFolder).Folder);
    }

    [Fact]
    public void An_untouched_folder_box_follows_the_server()
    {
        AnswerLikeAnEngine();
        var cut = Render();
        _status.Folder = @"E:\Set by another administrator";
        cut.Find("[data-testid=admin-backup-refresh]").Click();
        Assert.Equal(_status.Folder, cut.Find("[data-testid=admin-backup-folder]").GetAttribute("value"));
    }

    [Fact]
    public async Task What_is_typed_while_the_folder_is_being_saved_is_kept()
    {
        AnswerLikeAnEngine();
        var cut = Render();
        cut.Find("[data-testid=admin-backup-folder]").Input(@"D:\First\");
        Admin.Gate = new TaskCompletionSource();
        var save = cut.Find("[data-testid=admin-backup-folder-save]").ClickAsync(new());
        cut.Find("[data-testid=admin-backup-folder]").Input(@"D:\Second");
        Admin.Gate.SetResult(); await save;
        Assert.Equal(@"D:\Second", cut.Find("[data-testid=admin-backup-folder]").GetAttribute("value"));
        Assert.False(cut.Find("[data-testid=admin-backup-folder-save]").HasAttribute("aria-disabled"));
    }

    /// <summary>AD-45: the list went empty as if all backups were gone.</summary>
    [Fact]
    public void After_a_move_the_page_says_where_the_earlier_backups_are()
    {
        AnswerLikeAnEngine(@"C:\Backups");
        var cut = Render();
        Assert.Empty(cut.FindAll("[data-testid=admin-backup-empty]"));

        cut.Find("[data-testid=admin-backup-folder]").Input(@"D:\New\");
        cut.Find("[data-testid=admin-backup-folder-save]").Click();

        Assert.Equal(@"D:\New", cut.Find("[data-testid=admin-backup-folder]").GetAttribute("value"));
        Assert.Contains("No backups in this folder yet.", cut.Find("[data-testid=admin-backup-empty]").TextContent);
        Assert.Contains(@"still in C:\Backups", cut.Find("[data-testid=admin-backup-earlier]").TextContent);

        // A second click has nothing to save and takes nothing away; the note outlives other actions.
        cut.Find("[data-testid=admin-backup-folder-save]").Click();
        cut.Find("[data-testid=admin-backup-refresh]").Click();
        Assert.Single(Admin.BackupRequests, r => r.Action == BackupActions.SetFolder);
        Assert.Contains(@"C:\Backups", cut.Find("[data-testid=admin-backup-earlier]").TextContent);

        // Back in the first folder they are listed again.
        cut.Find("[data-testid=admin-backup-folder]").Input(@"C:\Backups");
        cut.Find("[data-testid=admin-backup-folder-save]").Click();
        Assert.Empty(cut.FindAll("[data-testid=admin-backup-earlier]"));
        Assert.Empty(cut.FindAll("[data-testid=admin-backup-empty]"));
    }

    /// <summary>AD-26: a disabled button drops the keyboard focus, so a busy one is aria-disabled and does nothing.</summary>
    [Theory]
    [InlineData("admin-backup-passphrase-save")]
    [InlineData("admin-backup-folder-save")]
    [InlineData("admin-backup-now")]
    [InlineData("admin-backup-refresh")]
    [InlineData("admin-backup-download-AKML-Team-1.akmlbackup")]
    public async Task A_busy_button_keeps_the_focus_and_a_second_press_does_nothing(string id)
    {
        AnswerLikeAnEngine(@"C:\Backups");
        var cut = Render();
        cut.Find("[data-testid=admin-backup-folder]").Input(@"D:\New");
        cut.Find("[data-testid=admin-backup-passphrase]").Input("a new safe backup phrase");
        cut.Find("[data-testid=admin-backup-passphrase-confirm]").Input("a new safe backup phrase");
        var before = Admin.BackupRequests.Count;
        Admin.Gate = new TaskCompletionSource();

        var first = cut.Find($"[data-testid='{id}']").ClickAsync(new());
        var button = cut.Find($"[data-testid='{id}']");
        Assert.False(button.HasAttribute("disabled"));
        Assert.Equal("true", button.GetAttribute("aria-disabled"));
        await button.ClickAsync(new());
        Assert.Equal(before + 1, Admin.BackupRequests.Count);

        Admin.Gate.SetResult(); await first;
        Assert.False(cut.Find("[data-testid=admin-backup-now]").HasAttribute("aria-disabled"));
    }

    /// <summary>The button keeps the focus now, so a held Enter would make backup after backup and push the older ones out of the fourteen.</summary>
    [Theory]
    [InlineData("admin-backup-now", BackupActions.BackupNow)]
    [InlineData("admin-backup-download-AKML-Team-1.akmlbackup", BackupActions.Download)]
    public void A_held_key_or_a_double_click_is_one_action(string id, string action)
    {
        AnswerLikeAnEngine(@"C:\Backups");
        var cut = Render();
        AngleSharp.Dom.IElement Button() => cut.Find($"[data-testid='{id}']");
        int Sent() => Admin.BackupRequests.Count(r => r.Action == action);

        Button().KeyDown(new KeyboardEventArgs { Key = "Enter" }); Button().Click(new MouseEventArgs { Detail = 0 });
        Assert.Equal(1, Sent());
        for (var i = 0; i < 3; i++) { Button().KeyDown(new KeyboardEventArgs { Key = "Enter", Repeat = true }); Button().Click(new MouseEventArgs { Detail = 0 }); }
        Assert.Equal(1, Sent());
        Button().KeyUp(new KeyboardEventArgs { Key = "Enter" });

        Button().Click(new MouseEventArgs { Detail = 1 }); Button().Click(new MouseEventArgs { Detail = 2 });
        Assert.Equal(2, Sent());
        Button().KeyDown(new KeyboardEventArgs { Key = "Enter" }); Button().Click(new MouseEventArgs { Detail = 0 });
        Assert.Equal(3, Sent());
    }

    /// <summary>A screen reader presses a button without a key and without a click count. A held Tab, or a held Enter whose
    /// key-up went to another control, must not make the page take that for a repeat.</summary>
    [Fact]
    public void A_key_held_while_the_focus_moves_does_not_swallow_a_later_press()
    {
        AnswerLikeAnEngine(@"C:\Backups");
        var cut = Render();
        AngleSharp.Dom.IElement Button() => cut.Find("[data-testid='admin-backup-now']");
        int Sent() => Admin.BackupRequests.Count(r => r.Action == BackupActions.BackupNow);

        Button().KeyDown(new KeyboardEventArgs { Key = "Tab", Repeat = true });
        Button().Click(new MouseEventArgs { Detail = 0 });
        Assert.Equal(1, Sent());

        Button().KeyDown(new KeyboardEventArgs { Key = "Enter", Repeat = true }); Button().Blur();
        Button().Click(new MouseEventArgs { Detail = 0 });
        Assert.Equal(2, Sent());
    }

    /// <summary>AD-23: the command was shown with a bare name in place of the path the tool needs.</summary>
    [Fact]
    public void The_restore_command_has_the_full_path_of_the_newest_backup()
    {
        AnswerLikeAnEngine(@"C:\Backups");
        var cut = Render();
        string Command() => cut.Find("[data-testid=admin-backup-restore-command]").TextContent;
        Assert.Equal(@"AkmlSql.Engine.exe team restore --file ""C:\Backups\AKML-Team-1.akmlbackup""", Command());

        // The typed folder is not where the backups are yet.
        cut.Find("[data-testid=admin-backup-folder]").Input(@"D:\");
        Assert.Contains(@"""C:\Backups\AKML", Command());
        AnswerLikeAnEngine();
        Admin.BackupAnswer = _ => new() { Ok = true, Status = new() { Folder = @"D:\", HasPassphrase = true } };
        cut.Find("[data-testid=admin-backup-folder-save]").Click();
        Assert.Equal(@"AkmlSql.Engine.exe team restore --file ""D:\<backup file>""", Command());
    }

    [Fact]
    public void A_successful_manual_backup_clears_the_banner_on_the_current_page()
    {
        _status.LastFailureUtc = DateTimeOffset.UtcNow; _status.LastError = "Backup folder is full.";
        var cut = Render(); Assert.NotEmpty(cut.FindAll("[data-testid=admin-backup-failed]"));
        _status.LastFailureUtc = null; _status.LastError = null;
        cut.Find("[data-testid=admin-backup-now]").Click(); cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=admin-backup-failed]")));
    }
}
