using System.Linq;
using System.Text.Json;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Shell.Shared.Snippets;
using Xunit;

namespace AkmlSql.Shell.Shared.Tests
{
    /// <summary>
    /// UI test 2026-12-29, SN-1: two snippets can share a shortcode. The Snippet Manager asked the engine for a text by shortcode,
    /// so both rows showed one text and Save wrote it over the other. It now edits what the list delivered for that very row.
    /// </summary>
    public class SnippetManagerBodyTests
    {
        private static SnippetInfo Info(string id, string name, params string[] body) => new SnippetInfo
        {
            Id = id,
            Shortcode = "rep",
            Name = name,
            Category = "Reports",
            Source = 1,
            SnippetJson = JsonSerializer.Serialize(new
            {
                metadata = new
                {
                    id, shortcode = "rep", name, category = "Reports", author = "Mona", version = "2.0", created = "2026-01-02T03:04:05Z",
                    context = new[] { "after_from" }, surroundsWith = true, dialect = "sqlserver"
                },
                body
            })
        };

        [Fact]
        public void Each_row_edits_its_own_text_also_when_two_share_a_shortcode()
        {
            var vm = new SnippetManagerViewModel();
            var a = Info("a", "Report A", "SELECT 1 AS report_a");
            var b = Info("b", "Report B", "SELECT 2 AS report_b");

            vm.SelectedSnippet = a;
            Assert.Equal("SELECT 1 AS report_a", vm.EditBody);
            vm.SelectedSnippet = b;
            Assert.Equal("SELECT 2 AS report_b", vm.EditBody);
        }

        [Fact]
        public void The_text_is_edited_as_it_was_written_with_its_markers()
        {
            // The expanded text had lost $CURSOR$ and had today's date in the place of $DATE$; Save stored that.
            var vm = new SnippetManagerViewModel { SelectedSnippet = Info("a", "A", "-- $DATE$", "BEGIN", "$SELECTEDTEXT$$CURSOR$", "END") };
            Assert.Equal("-- $DATE$\nBEGIN\n$SELECTEDTEXT$$CURSOR$\nEND", vm.EditBody);
        }

        [Fact]
        public void A_saved_snippet_keeps_what_the_dialog_does_not_show()
        {
            var vm = new SnippetManagerViewModel { SelectedSnippet = Info("a", "Report A", "SELECT 1") };
            vm.EditName = "Report A (new title)";
            vm.EditTags = "x, y";

            using var saved = JsonDocument.Parse(vm.ToJson("a"));
            var metadata = saved.RootElement.GetProperty("metadata");
            Assert.Equal("a", metadata.GetProperty("id").GetString());
            Assert.Equal("Report A (new title)", metadata.GetProperty("name").GetString());
            Assert.Equal(new[] { "x", "y" }, metadata.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
            Assert.Equal("Mona", metadata.GetProperty("author").GetString());
            Assert.True(metadata.GetProperty("surroundsWith").GetBoolean());   // else it left the Surround With list
            Assert.Equal("after_from", metadata.GetProperty("context")[0].GetString());
            Assert.Equal("2026-01-02T03:04:05Z", metadata.GetProperty("created").GetString());
            Assert.Equal("SELECT 1", saved.RootElement.GetProperty("body")[0].GetString());
        }

        [Fact]
        public void A_new_snippet_takes_nothing_from_the_one_that_was_selected()
        {
            var vm = new SnippetManagerViewModel { SelectedSnippet = Info("a", "Report A", "SELECT 1") };
            vm.NewSnippet();
            vm.EditShortcode = "n";
            vm.EditBody = "SELECT 2\r\nGO";

            using var saved = JsonDocument.Parse(vm.ToJson("new"));
            Assert.False(saved.RootElement.GetProperty("metadata").TryGetProperty("author", out _));
            Assert.Equal(new[] { "SELECT 2", "GO" }, saved.RootElement.GetProperty("body").EnumerateArray().Select(t => t.GetString()));
        }

        [Fact]
        public void A_duplicate_still_surrounds()
        {
            var vm = new SnippetManagerViewModel { SelectedSnippet = Info("a", "Report A", "SELECT 1") };
            vm.DuplicateSnippet();
            using var saved = JsonDocument.Parse(vm.ToJson("copy"));
            Assert.Equal("copy", saved.RootElement.GetProperty("metadata").GetProperty("id").GetString());
            Assert.True(saved.RootElement.GetProperty("metadata").GetProperty("surroundsWith").GetBoolean());
        }
    }
}
