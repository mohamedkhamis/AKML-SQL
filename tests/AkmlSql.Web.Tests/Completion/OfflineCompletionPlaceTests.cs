using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Schema.Models;
using AkmlSql.Web.Services;
using MessagePack;
using Xunit;

namespace AkmlSql.Web.Tests.Completion;

/// <summary>
/// UI test 2026-12-29, CX-5: with the engine gone, <c>FROM dbo.Cust</c> listed columns first and Tab wrote
/// <c>dbo.CustomerID</c>. The caret is the <c>|</c> in each text.
/// </summary>
public sealed class OfflineCompletionPlaceTests
{
    private static SchemaPhaseObject Object(string schema, string name, DbObjectType type, params string[] columns) => new()
    {
        SchemaName = schema, ObjectName = name, ObjectType = (int)type,
        Columns = columns.Select(c => new SchemaPhaseColumn { Name = c, TypeName = "int" }).ToArray(),
    };

    private static readonly SchemaPhaseObject[] Everything =
    {
        Object("dbo", "Customers", DbObjectType.Table, "CustomerID", "CustomerName", "Country"),
        Object("dbo", "Orders", DbObjectType.Table, "OrderID", "CustomerID"),
        Object("dbo", "Order Details", DbObjectType.Table, "Unit Price", "OrderID"),
        Object("dbo", "CustomerView", DbObjectType.View, "ViewColumn"),
        Object("dbo", "CustomerList", DbObjectType.InlineFunction),
        Object("dbo", "CustomerProc", DbObjectType.Procedure),
        Object("dbo", "CustomerCount", DbObjectType.ScalarFunction),
        Object("sales", "Invoices", DbObjectType.Table, "InvoiceID"),
    };

    private static async Task<CompletionItem[]> AtAsync(string marked, bool columns = true)
    {
        byte[] Blob(int phase) => MessagePackSerializer.Serialize(new SchemaPhasePayload
        {
            DatabaseName = "Northwind", Phase = phase, Checksum = "t",
            Schemas = Everything.Select(o => phase == 2 ? o : Object(o.SchemaName, o.ObjectName, (DbObjectType)o.ObjectType))
                .GroupBy(o => o.SchemaName).Select(g => new SchemaPhaseSchema { Name = g.Key, Objects = g.ToArray() }).ToArray(),
        });
        var store = new SchemaCacheStore(new InMemoryIndexedDbAdapter());
        await store.SetAsync(new SchemaSnapshot { ServerCanonicalIdentity = "s", DatabaseName = "Northwind", PhaseA = Blob(1), PhaseB = columns ? Blob(2) : null });
        var bridge = new EngineBridge(() => new FakeBridgeWebSocket(_ => null!), new DiagnosticsRingBuffer(new InMemoryIndexedDbAdapter()));
        var caret = marked.IndexOf('|');
        var response = await new CompletionService(bridge, store).CompleteAsync(
            new CompletionRequest { CursorOffset = caret }, CancellationToken.None, marked.Remove(caret, 1));
        return response.Items;
    }

    private static string[] Labels(IEnumerable<CompletionItem> items) => items.Select(i => i.DisplayText).ToArray();

    private static readonly string[] AllOfDbo = { "Customers", "Orders", "Order Details", "CustomerView", "CustomerList" };
    private static readonly string[] Writable = { "Customers", "Orders", "Order Details", "CustomerView" };

    [Theory]
    [InlineData("SELECT * FROM dbo.Cust|")]
    [InlineData("SELECT * FROM dbo.|")]
    [InlineData("SELECT * FROM dbo.Cust| WHERE 1 = 1")]
    [InlineData("SELECT * FROM [dbo].Cust|")]
    [InlineData("SELECT * FROM \"dbo\".Cust|")]
    [InlineData("SELECT * FROM DBO . Cust|")]
    [InlineData("SELECT * FROM -- the list\r\n  dbo.Cust|")]
    [InlineData("SELECT * FROM /* from */ dbo./* x */Cust|")]
    [InlineData("SELECT * FROM Northwind.dbo.Cust|")]
    [InlineData("SELECT * FROM sales.Invoices i LEFT JOIN dbo.Cust|")]
    [InlineData("SELECT 'it''s FROM' AS a FROM dbo.Cust|")]
    [InlineData("SELECT * FROM dbo.Cust|omers c WHERE c.CustomerID = 1")]
    public async Task After_FROM_and_JOIN_a_schema_offers_its_own_objects_only(string text) =>
        Assert.Equal(AllOfDbo, Labels(await AtAsync(text)));

    [Theory]
    [InlineData("INSERT INTO dbo.|")]
    [InlineData("UPDATE dbo.Cust|")]
    [InlineData("DELETE FROM dbo.Cust|")]
    [InlineData("MERGE dbo.Cust|")]
    [InlineData("MERGE INTO dbo.Cust|")]
    [InlineData("update dbo.Cust|")]
    public async Task What_is_written_to_is_a_table_or_a_view(string text) =>
        Assert.Equal(Writable, Labels(await AtAsync(text)));

    [Theory]
    [InlineData("TRUNCATE TABLE dbo.|")]
    [InlineData("ALTER TABLE dbo.Cust|")]
    public async Task After_TABLE_only_tables_are_offered(string text) =>
        Assert.Equal(new[] { "Customers", "Orders", "Order Details" }, Labels(await AtAsync(text)));

    /// <summary>As the engine does: the name comes with its schema, or a table outside dbo would not be found.</summary>
    [Theory]
    [InlineData("SELECT * FROM Cust|")]
    [InlineData("SELECT * FROM |")]
    public async Task Without_a_schema_every_object_is_offered_with_its_schema_and_no_column(string text)
    {
        var items = await AtAsync(text);

        Assert.DoesNotContain(items, i => i.ObjectType is (int)CompletionObjectType.Column or (int)CompletionObjectType.Keyword or (int)CompletionObjectType.Procedure);
        Assert.Equal("dbo.Customers", items.Single(i => i.DisplayText == "dbo.Customers").InsertText);
        Assert.Equal("sales.Invoices", items.Single(i => i.DisplayText == "sales.Invoices").InsertText);
        Assert.Equal("dbo.[Order Details]", items.Single(i => i.DisplayText == "dbo.Order Details").InsertText);
        Assert.All(items.Where(i => i.ObjectType == (int)CompletionObjectType.Schema), s => Assert.True(s.SortPriority > items.Single(i => i.DisplayText == "dbo.Customers").SortPriority));
    }

    /// <summary>The editor puts a name with brackets in place of the bracket already typed; one without would be written inside it.</summary>
    [Fact]
    public async Task In_an_open_bracket_every_part_is_written_with_its_own()
    {
        Assert.Equal("[Customers]", (await AtAsync("SELECT * FROM dbo.[Cust|")).Single(i => i.DisplayText == "Customers").InsertText);
        Assert.Equal("[Customers]", (await AtAsync("SELECT * FROM dbo.[Cust|]")).Single(i => i.DisplayText == "Customers").InsertText);
        Assert.Equal("[dbo].[Order Details]", (await AtAsync("SELECT * FROM [Order De|")).Single(i => i.DisplayText == "dbo.Order Details").InsertText);
        Assert.Equal("[Country]", (await AtAsync("SELECT c.[Cou|] FROM dbo.Customers c")).Single(i => i.DisplayText == "Country").InsertText);
    }

    // Review of CX-5: the closing quote right after the caret opened a name of its own, up to the end, and took the FROM with it.
    [Theory]
    [InlineData("SELECT c.\"Cou|\" FROM dbo.Customers c")]
    [InlineData("SELECT c.\"|\" FROM dbo.Customers c")]
    [InlineData("SELECT * FROM dbo.Customers c WHERE c.Co|")]
    [InlineData("SELECT c.| FROM dbo.Customers c")]
    [InlineData("SELECT c.Co|, 1 FROM dbo.Customers AS c JOIN dbo.Orders o ON o.CustomerID = c.CustomerID")]
    [InlineData("SELECT Customers.| FROM Customers")]
    [InlineData("SELECT Customers.|")]
    [InlineData("SELECT dbo.Customers.| FROM dbo.Customers")]
    [InlineData("SELECT [my c].| FROM [dbo].[Customers] AS [my c]")]
    [InlineData("SELECT * FROM dbo.Orders o JOIN dbo.Customers c ON c.|")]
    [InlineData("UPDATE c SET c.| FROM dbo.Customers c")]
    [InlineData("SELECT * FROM dbo.Orders o WHERE EXISTS (SELECT 1 FROM dbo.Customers c WHERE c.|)")]
    [InlineData("SELECT * FROM dbo.Orders c;\nSELECT c.| FROM dbo.Customers c;\nSELECT * FROM sales.Invoices c")]
    [InlineData("SELECT * FROM dbo.Orders c\nGO\nSELECT c.| FROM dbo.Customers c")]
    [InlineData("SELECT * FROM dbo.Orders c\nSELECT c.| FROM dbo.Customers c\nDELETE c FROM dbo.Orders c")]
    [InlineData("-- FROM dbo.Orders c\nSELECT c.| FROM dbo.Customers c")]
    public async Task After_an_alias_or_a_table_the_columns_of_that_table_are_offered(string text)
    {
        var items = await AtAsync(text);

        Assert.Equal(new[] { "CustomerID", "CustomerName", "Country" }, Labels(items));
        Assert.All(items, i => Assert.Equal("dbo.Customers", i.SourceObject));
    }

    [Fact]
    public async Task A_name_that_needs_brackets_gets_them()
    {
        Assert.Equal("[Order Details]", (await AtAsync("SELECT * FROM dbo.Ord|")).Single(i => i.DisplayText == "Order Details").InsertText);
        Assert.Equal("[Unit Price]", (await AtAsync("SELECT d.| FROM dbo.[Order Details] d")).First().InsertText);
    }

    /// <summary>The cache is one database's: under another one's name its tables would be wrong.</summary>
    [Theory]
    [InlineData("SELECT * FROM Payroll.dbo.|")]
    [InlineData("SELECT * FROM nosuch.|")]
    public async Task Names_the_cache_does_not_know_offer_nothing(string text) => Assert.Empty(await AtAsync(text));

    /// <summary>The words that end in one of the keywords and mean something else, and every other place, keep the list they had.</summary>
    [Theory]
    [InlineData("SELECT Cust|")]
    [InlineData("SELECT * FROM dbo.Customers |")]
    [InlineData("SELECT * FROM dbo.Customers c WHERE |")]
    [InlineData("SELECT * FROM dbo.Customers WHERE Country IS DISTINCT FROM Cou|")]
    [InlineData("MERGE dbo.Customers t USING dbo.Orders s ON 1 = 1 WHEN MATCHED THEN UPDATE S|")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS TABLE A|")]
    [InlineData("SELECT x.| FROM (SELECT 1 AS a) x")]
    [InlineData("SELECT [FROM] Cust|")]
    [InlineData("SELECT 'FROM dbo.|")]
    [InlineData("SELECT 1 -- FROM dbo.|")]
    [InlineData("SELECT 1 /* FROM dbo.|")]
    public async Task Everywhere_else_the_list_is_the_one_from_before(string text)
    {
        var items = await AtAsync(text);

        Assert.Contains(items, i => i.DisplayText == "SELECT");
        Assert.Contains(items, i => i.DisplayText == "Customers.Country");
    }

    /// <summary>Before the columns are cached there is nothing to say after <c>c.</c>, so the list stays; the objects are known.</summary>
    [Fact]
    public async Task Without_cached_columns_the_objects_are_still_offered()
    {
        Assert.Equal(AllOfDbo, Labels(await AtAsync("SELECT * FROM dbo.Cust|", columns: false)));
        Assert.Contains(await AtAsync("SELECT c.| FROM dbo.Customers c", columns: false), i => i.DisplayText == "SELECT");
    }
}
