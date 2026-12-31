using AkmlSql.Web.E2E.Tests.Harness;
using System.Diagnostics;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using MessagePack;
using Microsoft.Playwright;
using Xunit;
using Xunit.Abstractions;

namespace AkmlSql.Web.E2E.Tests;

/// <summary>
/// Reported 2026-10-22: Tab on a <c>SELECT *</c> should expand the wildcard to the table's columns, as SQL Prompt does in SSMS,
/// whether the caret is just after the '*' or just before it (before, Tab indented the line and opened the column list); Tab in
/// an open completion list commits the highlighted item; and the list reads like SQL Prompt's (a kind badge, the name, the type
/// right-aligned in a quieter colour).
/// </summary>
public sealed class WildcardExpansionTests(ITestOutputHelper output)
{
    private void TraceCompletions(IPage page) => page.WebSocket += (_, socket) =>
    {
        socket.FrameSent += (_, frame) =>
        {
            if (frame.Binary == null) return;
            var message = MessagePackSerializer.Deserialize<RpcMessage>(frame.Binary);
            if (message.MessageType == MessageTypes.RequestCompletion)
            {
                var request = MessagePackSerializer.Deserialize<CompletionRequest>(message.Payload);
                output.WriteLine($"Completion request {message.RequestId}: cursor {request.CursorOffset}, session {request.SessionId}.");
            }
            if (message.MessageType == MessageTypes.DocumentChanged)
            {
                var document = MessagePackSerializer.Deserialize<DocumentChange>(message.Payload);
                output.WriteLine($"Document: {document.FullText?.Length} characters, session {document.SessionId}.");
            }
        };
        socket.FrameReceived += (_, frame) =>
        {
            if (frame.Binary == null) return;
            var message = MessagePackSerializer.Deserialize<RpcMessage>(frame.Binary);
            if (message.MessageType == MessageTypes.CompletionResult)
                output.WriteLine($"Completion response {message.RequestId}: {MessagePackSerializer.Deserialize<CompletionResponse>(message.Payload).Items.Length} items.");
            if (message.MessageType == MessageTypes.SchemaPhaseBResponse)
            {
                var response = MessagePackSerializer.Deserialize<SchemaPhaseBResponse>(message.Payload);
                output.WriteLine($"Schema: {response.Checksum}, {response.PhaseB?.Length} bytes, connected {response.HasConnection}.");
            }
        };
    };
    private const string Script = "USE [Northwind]\n\n        SELECT    * FROM dbo.Customers;";
    private const string AfterStar = " FROM dbo.Customers;";   // ArrowLeft this many times from the end: the caret is just after '*'

    private static ILocator Content(IPage page) => page.Locator("[data-testid='sql-editor'] .cm-content");

    private static async Task<string> TextAsync(IPage page) =>
        (await Content(page).EvaluateAsync<string>("e => e.cmView ? e.cmView.view.state.doc.toString() : e.innerText")).Replace("\r", "");

    private static async Task CaretFromEndAsync(IPage page, int lefts)
    {
        await Content(page).ClickAsync();
        await page.Keyboard.PressAsync("Control+End");
        for (int i = 0; i < lefts; i++) await page.Keyboard.PressAsync("ArrowLeft");
    }

    private static async Task WaitForColumnsAsync(IPage page, string text)
    {
        var watch = Stopwatch.StartNew();
        while (!await page.EvaluateAsync<bool>("""
            async text => {
                const db = await import('/js/akml-indexeddb.js');
                if (!(await db.list('editorTabs')).some(row => row.key.startsWith('tab:') && JSON.parse(row.value).DocumentText === text)) return false;
                return (await db.list('schemaEntries')).some(row => {
                    const schema = JSON.parse(row.value);
                    return schema.DatabaseName === 'Northwind' && schema.PhaseB?.length > 0;
                });
            }
            """, text))
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(45), "The editor text and column metadata did not become ready.");
            await Task.Delay(100);
        }
    }

    [SkippableTheory]
    [InlineData(0, "just after the star")]
    [InlineData(1, "just before the star")]
    public async Task Tab_on_the_star_expands_it_to_the_columns(int extraLeft, string where)
    {
        await using var s = await WebAppFixture.WithSqlOrSkipAsync(output, database: "Northwind");
        var page = s.Page;
        await s.SetEditorTextAsync(Script);
        await WaitForColumnsAsync(page, Script);
        await CaretFromEndAsync(page, AfterStar.Length + extraLeft);

        await page.Keyboard.PressAsync("Tab");

        await Assertions.Expect(Content(page)).ToContainTextAsync("CustomerID,", new() { Timeout = 10_000 });
        var text = await page.Locator("[data-testid='sql-editor'] .cm-content").InnerTextAsync();
        output.WriteLine($"{where}: {text.Replace("\n", " / ")}");
        Assert.DoesNotContain("*", text);
        Assert.Contains("Fax FROM dbo.Customers;", text);
        Assert.Contains("        SELECT    CustomerID,", text);   // the line was not indented
        await Assertions.Expect(page.Locator(".cm-tooltip-autocomplete")).ToHaveCountAsync(0);
    }

    [SkippableFact]
    public async Task Tab_in_an_open_column_list_inserts_the_highlighted_column_and_the_list_reads_like_SQL_Prompts()
    {
        await using var s = await WebAppFixture.WithSqlOrSkipAsync(output, database: "Northwind", configurePage: TraceCompletions);
        var page = s.Page;
        await s.SetEditorTextAsync("SELECT c. FROM dbo.Customers AS c;");
        await WaitForColumnsAsync(page, "SELECT c. FROM dbo.Customers AS c;");
        await Content(page).ClickAsync();
        await page.Keyboard.PressAsync("Control+Home");
        for (int i = 0; i < "SELECT c.".Length; i++) await page.Keyboard.PressAsync("ArrowRight");
        await page.Keyboard.PressAsync("Control+Space");
        var list = page.Locator(".cm-tooltip-autocomplete");
        await Assertions.Expect(list).ToBeVisibleAsync(new() { Timeout = 10_000 });

        // A kind badge ("C" for a column) and the type right-aligned, upright, in the quieter colour.
        var look = await list.EvaluateAsync<string[]>(@"t => {
            const li = t.querySelector('li');
            const icon = li.querySelector('.cm-completionIcon'), detail = li.querySelector('.cm-completionDetail');
            const d = getComputedStyle(detail), liRect = li.getBoundingClientRect(), dRect = detail.getBoundingClientRect();
            return [getComputedStyle(icon, '::after').content, d.fontStyle, String(Math.round(liRect.right - dRect.right)), getComputedStyle(li).display];
        }");
        output.WriteLine(string.Join(" | ", look));
        Assert.Equal("\"C\"", look[0]);
        Assert.Equal("normal", look[1]);
        Assert.True(int.Parse(look[2]) <= 16, $"the detail ends {look[2]} px from the row's right edge");
        Assert.Equal("flex", look[3]);

        // The engine's reply can replace the first (local) list once: navigate the settled one.
        await page.WaitForTimeoutAsync(1_000);
        if (await list.CountAsync() == 0) await page.Keyboard.PressAsync("Control+Space");
        await Assertions.Expect(list.Locator("li[aria-selected]")).ToHaveCountAsync(1, new() { Timeout = 10_000 });
        await page.Keyboard.PressAsync("ArrowDown");
        var highlighted = (await list.Locator("li[aria-selected] .cm-completionLabel").InnerTextAsync(new() { Timeout = 10_000 })).Trim();
        await page.Keyboard.PressAsync("Tab");

        await Assertions.Expect(Content(page)).ToContainTextAsync($"SELECT c.{highlighted} FROM dbo.Customers AS c;");
    }

    /// <summary>
    /// Spec 043 follow-up (review): a view and a procedure have their own badges ('V', 'P') instead of the table's 'T' and the
    /// function's 'ƒ', and a variable's badge is one '@' (two would read as a system global and overflow the badge).
    /// </summary>
    [SkippableTheory]
    [InlineData("SELECT * FROM dbo.Invoi", "Invoices", "V")]
    [InlineData("SELECT * FROM dbo.Custom", "Customers", "T")]
    [InlineData("EXEC dbo.CustOrderH", "CustOrderHist", "P")]
    [InlineData("DECLARE @Total int;\nSELECT @Tot", "@Total", "@")]
    public async Task Each_kind_has_its_own_badge(string typed, string name, string badge)
    {
        await using var s = await WebAppFixture.WithSqlOrSkipAsync(output, database: "Northwind");
        var page = s.Page;
        await s.SetEditorTextAsync(typed);
        await WaitForColumnsAsync(page, typed);
        await CaretFromEndAsync(page, 0);
        await page.Keyboard.PressAsync("Control+Space");
        var list = page.Locator(".cm-tooltip-autocomplete");
        await Assertions.Expect(list).ToBeVisibleAsync(new() { Timeout = 10_000 });

        // The engine's reply can replace the first (local) list once: read the settled one.
        await page.WaitForTimeoutAsync(1_000);
        if (await list.CountAsync() == 0) await page.Keyboard.PressAsync("Control+Space");
        var item = list.Locator("li").Filter(new() { HasTextString = name }).First;
        await Assertions.Expect(item).ToBeVisibleAsync(new() { Timeout = 10_000 });
        var content = await item.Locator(".cm-completionIcon").EvaluateAsync<string>("i => getComputedStyle(i, '::after').content");
        output.WriteLine($"{name}: {content}");
        Assert.Equal($"\"{badge}\"", content);
    }
}
