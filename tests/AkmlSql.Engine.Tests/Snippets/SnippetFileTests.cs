using System.Text.Json;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Snippets;
using AkmlSql.Engine.Snippets.Models;
using Xunit;

namespace AkmlSql.Engine.Tests.Snippets;

/// <summary>
/// UI test 2026-12-29, SN-1 and SN-3: a snippet is its id, not its file name. Two snippets may share a shortcode and both are
/// kept; a changed shortcode moves the snippet's file, so neither the old text nor the old snippet comes back. File names
/// people already have (<c>{shortcode}.akmlsnippet</c> or their own) keep working.
/// </summary>
public sealed class SnippetFileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "akml_snippet_files_" + Guid.NewGuid().ToString("N"));
    private string Personal => Path.Combine(_root, "personal");
    private string Shared => Path.Combine(_root, "shared");
    private readonly SnippetRequestHandler _handler;

    public SnippetFileTests()
    {
        Directory.CreateDirectory(Personal);
        Directory.CreateDirectory(Shared);
        _handler = new SnippetRequestHandler(Personal, Path.Combine(_root, "built-in"), Shared, sharedReadOnly: true);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static string Json(string? id, string shortcode, string body, string dialect = "sqlserver", string? modified = null)
    {
        var metadata = new Dictionary<string, object> { ["shortcode"] = shortcode, ["name"] = "Title of " + shortcode, ["dialect"] = dialect };
        if (id != null) metadata["id"] = id;
        if (modified != null) metadata["modified"] = modified;
        return JsonSerializer.Serialize(new Dictionary<string, object> { ["metadata"] = metadata, ["body"] = new[] { body } });
    }

    private void Save(string id, string shortcode, string body, string dialect = "sqlserver")
    {
        var reply = _handler.HandleSave(new() { SnippetJson = Json(id, shortcode, body, dialect) });
        Assert.True(reply.Success, reply.ErrorMessage);
    }

    private void Put(string fileName, string json) => File.WriteAllText(Path.Combine(Personal, fileName), json);

    private string[] Files() => Directory.EnumerateFiles(Personal).Select(f => Path.GetFileName(f)!).OrderBy(f => f, StringComparer.Ordinal).ToArray();

    /// <summary>"id shortcode body" of every snippet of a kind.</summary>
    private string[] List(int kind = 0) => _handler.HandleList(new() { Kind = kind, IncludeContent = true }).Snippets
        .Select(s => $"{s.Id} {s.Shortcode} {JsonDocument.Parse(s.SnippetJson!).RootElement.GetProperty("body")[0].GetString()}").OrderBy(s => s, StringComparer.Ordinal).ToArray();

    [Fact]
    public void Two_snippets_with_one_shortcode_are_both_kept()
    {
        Save("a", "mysel", "SELECT 1");
        Save("b", "mysel", "SELECT 2");

        Assert.Equal(new[] { "a mysel SELECT 1", "b mysel SELECT 2" }, List());
        Assert.Equal(new[] { "mysel.akmlsnippet", "mysel.b.akmlsnippet" }, Files());

        // each is edited and deleted on its own
        Save("b", "mysel", "SELECT 22");
        Save("a", "mysel", "SELECT 11");
        Assert.Equal(new[] { "a mysel SELECT 11", "b mysel SELECT 22" }, List());
        Assert.True(_handler.HandleDelete(new() { SnippetId = "a" }).Success);
        Save("b", "mysel", "SELECT 222");
        Assert.Equal(new[] { "b mysel SELECT 222" }, List());
        Assert.Single(Files());
    }

    [Fact]
    public void A_shortcode_used_in_the_other_database_kind_or_in_other_letter_case_is_no_clash()
    {
        Save("a", "mysel", "SELECT TOP 1 1");
        Save("b", "mysel", "SELECT 1 LIMIT 1", "postgresql");
        Save("c", "MySel", "SELECT 3");

        Assert.Equal(new[] { "a mysel SELECT TOP 1 1", "c MySel SELECT 3" }, List());
        Assert.Equal(new[] { "b mysel SELECT 1 LIMIT 1" }, List(kind: 1));
        // WD-2: and each is the one its own kind of server gets.
        Assert.Equal("SELECT TOP 1 1", _handler.HandleExpand(new() { Shortcode = "mysel" }).ExpandedText);
        Assert.Equal("SELECT 1 LIMIT 1", _handler.HandleExpand(new() { Shortcode = "mysel" }, dialect: SnippetDialects.PostgreSql).ExpandedText);
    }

    [Theory]
    [InlineData("zsel", "asel")]   // the old file used to be read last and win
    [InlineData("asel", "zsel")]   // the old file used to come back when the new one was deleted
    public void A_changed_shortcode_moves_the_file_and_a_deleted_snippet_stays_deleted(string before, string after)
    {
        Save("a", before, "SELECT 1 AS old_text");
        Save("a", after, "SELECT 2 AS new_text");

        Assert.Equal(new[] { $"a {after} SELECT 2 AS new_text" }, List());
        Assert.Equal(new[] { after + ".akmlsnippet" }, Files());
        Assert.False(_handler.HandleExpand(new() { Shortcode = before }).Success);
        Assert.Equal("SELECT 2 AS new_text", _handler.HandleExpand(new() { Shortcode = after }).ExpandedText);

        Assert.True(_handler.HandleDelete(new() { SnippetId = "a" }).Success);
        _handler.ReloadIndex();
        Assert.Empty(List());
        Assert.Empty(Files());
    }

    [Fact]
    public void A_shortcode_changed_to_one_another_snippet_uses_keeps_both()
    {
        Save("a", "one", "SELECT 1");
        Save("b", "two", "SELECT 2");
        Save("b", "one", "SELECT 2");

        Assert.Equal(new[] { "a one SELECT 1", "b one SELECT 2" }, List());
        Assert.Equal(new[] { "one.akmlsnippet", "one.b.akmlsnippet" }, Files());
    }

    [Fact]
    public void An_id_that_cannot_be_a_file_name_still_keeps_both()
    {
        Save("a", "mysel", "SELECT 1");
        Save("../x:y*", "mysel", "SELECT 2");

        Assert.Equal(2, List().Length);
        Assert.Equal(2, Files().Length);
        Assert.Equal(2, Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).Count());
    }

    [Fact]
    public void A_file_with_a_name_of_its_own_is_edited_in_place_and_an_unreadable_file_is_not_replaced()
    {
        Put("my favourite.akmlsnippet", Json("a", "fav", "SELECT 1"));
        Put("broken.akmlsnippet", "{ not finished");
        _handler.ReloadIndex();

        Save("a", "fav", "SELECT 2");
        Save("b", "broken", "SELECT 3");

        Assert.Equal(new[] { "a fav SELECT 2", "b broken SELECT 3" }, List());
        Assert.Contains("my favourite.akmlsnippet", Files());
        Assert.Equal("{ not finished", File.ReadAllText(Path.Combine(Personal, "broken.akmlsnippet")));
    }

    [Fact]
    public void A_hand_written_file_without_an_id_keeps_one_id_so_an_edit_replaces_it()
    {
        Put("fav.akmlsnippet", Json(null, "fav", "SELECT 1"));
        _handler.ReloadIndex();
        var id = Assert.Single(_handler.HandleList(new()).Snippets).Id;
        _handler.ReloadIndex();
        Assert.Equal(id, Assert.Single(_handler.HandleList(new()).Snippets).Id);

        Save(id, "fav", "SELECT 2");

        Assert.Equal(new[] { $"{id} fav SELECT 2" }, List());
        Assert.Equal(new[] { "fav.akmlsnippet" }, Files());
    }

    [Theory]
    [InlineData("asel", "zsel")]
    [InlineData("zsel", "asel")]
    public void Two_files_an_earlier_release_left_with_one_id_are_two_snippets_and_the_newer_keeps_the_id(string old, string renamed)
    {
        // Earlier releases kept the old file when a shortcode changed.
        Put(old + ".akmlsnippet", Json("a", old, "SELECT 1", modified: "2026-01-01T00:00:00Z"));
        Put(renamed + ".akmlsnippet", Json("a", renamed, "SELECT 2", modified: "2026-02-01T00:00:00Z"));
        _handler.ReloadIndex();

        Assert.Contains($"a {renamed} SELECT 2", List());
        var other = Assert.Single(_handler.HandleList(new()).Snippets, s => s.Id != "a");
        Assert.Equal(old, other.Shortcode);

        Save("a", renamed, "SELECT 3");                       // the edit is the one shown afterwards
        Assert.Contains($"a {renamed} SELECT 3", List());
        Assert.True(_handler.HandleDelete(new() { SnippetId = other.Id }).Success);
        Assert.Equal(new[] { $"a {renamed} SELECT 3" }, List());
    }

    [Fact]
    public void An_import_never_replaces_another_snippet_and_the_same_file_twice_is_one_snippet()
    {
        Save("a", "mysel", "SELECT 1 AS mine");
        Assert.True(_handler.HandleImport(new() { FileContent = Json("colleague", "mysel", "SELECT 2 AS theirs"), SourceFormat = 4 }).Success);
        Assert.Equal(new[] { "a mysel SELECT 1 AS mine", "colleague mysel SELECT 2 AS theirs" }, List());

        // an exported file of a snippet that has another shortcode by now
        Save("a", "renamed", "SELECT 1 AS mine");
        Assert.True(_handler.HandleImport(new() { FileContent = Json("a", "older", "SELECT 0 AS exported"), SourceFormat = 4 }).Success);
        Assert.Contains("a renamed SELECT 1 AS mine", List());
        Assert.Contains(List(), s => s.EndsWith(" older SELECT 0 AS exported", StringComparison.Ordinal));

        // one file with one id twice
        Assert.True(_handler.HandleImport(new() { FileContent = "[" + Json("twice", "t1", "SELECT 1") + "," + Json("twice", "t2", "SELECT 2") + "]", SourceFormat = 4 }).Success);
        Assert.Contains("twice t1 SELECT 1", List());
        Assert.Contains(List(), s => s.EndsWith(" t2 SELECT 2", StringComparison.Ordinal));

        // SQL Prompt's files have no id
        const string xml = "<Snippet><Title>quick</Title><Shortcut>qk</Shortcut><Code>SELECT 9</Code></Snippet>";
        Assert.True(_handler.HandleImport(new() { FileContent = xml, SourceFormat = 1 }).Success);
        Assert.True(_handler.HandleImport(new() { FileContent = xml, SourceFormat = 1 }).Success);
        Assert.Single(List(), s => s.EndsWith(" qk SELECT 9", StringComparison.Ordinal));
    }

    [Fact]
    public void An_import_of_a_team_snippets_file_is_your_own_copy()
    {
        File.WriteAllText(Path.Combine(Shared, "team.x.akmlsnippet"), Json("team.x", "shared1", "SELECT 1"));
        _handler.ReloadIndex();

        Assert.True(_handler.HandleImport(new() { FileContent = Json("team.x", "shared1", "SELECT 2"), SourceFormat = 4 }).Success);

        Assert.Equal(new[] { 1, 2 }, _handler.HandleList(new()).Snippets.Select(s => s.Source).OrderBy(s => s));
    }

    [Fact]
    public void Two_snippets_with_one_shortcode_expand_each_by_its_id()
    {
        // SSMS's Snippet Manager and Surround With asked by shortcode only: both rows gave one text, and Save wrote it over the other.
        Save("a", "rep", "SELECT 1 AS report_a");
        Save("b", "rep", "SELECT 2 AS report_b");

        Assert.Equal("SELECT 1 AS report_a", _handler.HandleExpand(new() { Shortcode = "rep", SnippetId = "a" }).ExpandedText);
        Assert.Equal("SELECT 2 AS report_b", _handler.HandleExpand(new() { Shortcode = "rep", SnippetId = "b" }).ExpandedText);
        var gone = _handler.HandleExpand(new() { Shortcode = "rep", SnippetId = "deleted-meanwhile" });
        Assert.False(gone.Success);   // never another snippet in its place
        Assert.Equal("This snippet no longer exists. Refresh the list.", gone.ErrorMessage);
    }

    [Theory]
    [InlineData("0-first")]   // "rep.0-first.akmlsnippet" sorts before "rep.akmlsnippet"
    [InlineData("z-last")]
    public void A_typed_shortcode_of_two_snippets_is_always_the_one_whose_file_has_that_name(string secondId)
    {
        Save("a", "rep", "SELECT 1 AS report_a");
        Save(secondId, "rep", "SELECT 2 AS report_b");
        for (var i = 0; i < 20; i++) Save("more" + i, "rep", "SELECT " + (i + 3));   // List.Sort keeps no order from 17 entries on
        _handler.ReloadIndex();

        Assert.Equal("SELECT 1 AS report_a", _handler.HandleExpand(new() { Shortcode = "rep" }).ExpandedText);
    }

    private sealed class CountingLoader : SnippetLoader
    {
        public int Reads;
        public override List<(Snippet Snippet, SnippetSourceType Source, string? FilePath)> LoadFromDirectory(string directoryPath, SnippetSourceType sourceType)
        {
            if (sourceType == SnippetSourceType.Personal) Reads++;
            return base.LoadFromDirectory(directoryPath, sourceType);
        }
    }

    [Fact]
    public void An_import_reads_your_folder_once_however_many_snippets_the_file_has()
    {
        // It read every file again for every snippet: 300 snippets took 30 seconds, and SSMS waits 10.
        var loader = new CountingLoader();
        var handler = new SnippetRequestHandler(Personal, Path.Combine(_root, "built-in"), loader: loader);
        loader.Reads = 0;
        var many = "[" + string.Join(",", Enumerable.Range(0, 60).Select(i => Json("im" + i, "im" + i / 2, "SELECT " + i))) + "]";

        var reply = handler.HandleImport(new() { FileContent = many, SourceFormat = 4 });

        Assert.Equal(60, reply.ImportedCount);
        Assert.Equal(60, handler.HandleList(new()).Snippets.Length);
        Assert.Equal(60, Files().Length);
        Assert.Equal(2, loader.Reads);   // before the first is written, and for the list afterwards

        Assert.Equal(60, handler.HandleImport(new() { FileContent = many, SourceFormat = 4 }).ImportedCount);
        Assert.Equal(60, Files().Length);   // the same file again is the same snippets
    }

    [Fact]
    public async Task Snippets_saved_at_the_same_time_with_one_shortcode_are_all_kept()
    {
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => Save("id" + i, "same", "SELECT " + i))));
        _handler.ReloadIndex();
        Assert.Equal(8, List().Length);
    }
}
