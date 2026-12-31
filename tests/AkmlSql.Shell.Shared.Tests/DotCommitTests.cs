#nullable enable
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Shell.Shared.Editor.Completion;
using Xunit;

namespace AkmlSql.Shell.Shared.Tests
{
    /// <summary>
    /// What a dot does to the word before it while a suggestion is highlighted. UI scan of 2026-11-03 (S1): <c>FROM dbo.</c>
    /// became <c>FROM dbo.Orders.</c>. UI test of 2026-12-29, live check in SSMS: with <c>SELECT * FROM dbo.Orders o</c>, typing
    /// <c>WHERE o.</c> at a normal speed gave <c>WHERE OrderID.</c>, because the list for <c>o</c> had OrderID highlighted.
    /// </summary>
    public class DotCommitTests
    {
        private static CompletionItemModel Item(CompletionObjectType type, string text, string? source = null) => new()
        {
            DisplayText = text,
            InsertText = text,
            SourceObject = source ?? string.Empty,
            ObjectType = (int)type,
        };

        private static readonly CompletionItemModel OrderId = Item(CompletionObjectType.Column, "OrderID", "dbo.Orders");

        /// <summary>The caret (|) is right after the dot that was just typed.</summary>
        private static bool Accepts(CompletionItemModel item, string script)
        {
            var dot = script.IndexOf('|') - 1;
            var text = script.Remove(dot + 1, 1);
            Assert.Equal('.', text[dot]);
            var start = dot;
            while (start > 0 && CompletionController.IsIdentifierChar(text[start - 1])) start--;
            return DotCommit.Accepts(item, text, start, dot);
        }

        [Theory]
        [InlineData("SELECT * FROM dbo.Orders o WHERE o.|")]
        [InlineData("SELECT * FROM dbo.Orders o\r\nORDER BY o.|")]
        [InlineData("SELECT o.| FROM dbo.Orders o")]
        [InlineData("SELECT o.|")]
        [InlineData("SELECT Ord.| FROM dbo.Orders")]
        [InlineData("SELECT OrderID.| FROM dbo.Orders")]
        public void A_dot_never_turns_what_was_typed_into_a_column(string script) => Assert.False(Accepts(OrderId, script));

        [Fact]
        public void A_dot_after_an_alias_does_not_commit_a_column_displayed_under_that_alias()
        {
            var price = Item(CompletionObjectType.Column, "p.UnitPrice", "dbo.Products");
            price.FilterText = "UnitPrice";
            Assert.False(Accepts(price, "SELECT * FROM dbo.Products p JOIN dbo.Orders o ON p.|"));
            Assert.False(Accepts(price, "SELECT * FROM dbo.Products p JOIN dbo.Orders o ON Unit.|"));
        }

        [Theory]
        [InlineData("Orders", "SELECT * FROM dbo.|")]
        [InlineData("Orders", "SELECT * FROM DBO.|")]
        [InlineData("Orders", "SELECT * FROM Ord.|")]
        [InlineData("sysdiagrams", "SELECT * FROM sys.|")]
        [InlineData("MasterData", "SELECT * FROM master.|")]
        [InlineData("SalesOrders", "SELECT * FROM Sales.|")]
        public void A_dot_never_commits_a_table(string table, string script)
        {
            Assert.False(Accepts(CompletionExactMatchTests.Table(table, 67), script));
            Assert.False(Accepts(Item(CompletionObjectType.View, "dbo." + table, "dbo." + table), script));
        }

        [Theory]
        [InlineData(CompletionObjectType.Keyword)]
        [InlineData(CompletionObjectType.Snippet)]
        [InlineData(CompletionObjectType.Function)]
        [InlineData(CompletionObjectType.Procedure)]
        [InlineData(CompletionObjectType.Alias)]
        [InlineData(CompletionObjectType.Parameter)]
        [InlineData(CompletionObjectType.SmartAction)]
        public void A_dot_does_not_commit_what_owns_nothing(CompletionObjectType type)
        {
            Assert.False(Accepts(Item(type, "ob"), "SELECT ob.|"));
            Assert.False(Accepts(Item(type, "OBJECT_ID"), "SELECT ob.|"));
        }

        /// <summary>Not even one that starts with the letters: <c>T.c.value(…)</c> became <c>T.HumanResources.value(…)</c>.</summary>
        [Theory]
        [InlineData("SELECT * FROM db.|")]
        [InlineData("UPDATE d SET d.| = 1 FROM dbo.Orders d")]
        [InlineData("SELECT * FROM Northwind.d.|")]
        [InlineData("SELECT T.d.| FROM @x.nodes('/r') T(d)")]
        [InlineData("SELECT * FROM [dbo].|")]
        [InlineData("SELECT * FROM Northwind..|")]
        public void A_dot_never_commits_a_schema_or_a_database(string script)
        {
            Assert.False(Accepts(CompletionExactMatchTests.Schema("dbo"), script));
            Assert.False(Accepts(Item(CompletionObjectType.Database, "dbo"), script));
        }

        private static readonly CompletionItemModel Document = Item(CompletionObjectType.Variable, "@document");

        [Theory]
        [InlineData("DECLARE @document xml; SELECT @doc.|")]
        [InlineData("DECLARE @document xml; SELECT @DOC.|")]
        [InlineData("DECLARE @document xml, @docs int; SELECT @doc.|")]
        public void A_dot_completes_a_variable(string script) => Assert.True(Accepts(Document, script));

        [Theory]
        [InlineData("DECLARE @d xml\r\nGO\r\nDECLARE @document xml; SELECT @d.|")]
        [InlineData("DECLARE @document xml; SELECT doc.| FROM dbo.Docs doc")]
        [InlineData("DECLARE @document xml; SELECT d.|")]
        [InlineData("DECLARE @document xml; SELECT .|")]
        public void A_dot_does_not_write_a_variable_over_another_name(string script) => Assert.False(Accepts(Document, script));
    }

    /// <summary>
    /// The other half of the same check: at 60 to 150 ms per key the list that opened after <c>o.</c> was the one for <c>o</c>,
    /// because its answer came after the dot and the right one, a moment later, was dropped.
    /// </summary>
    public class CompletionRequestsTests
    {
        private readonly CompletionRequests _requests = new();

        [Fact]
        public void The_answer_for_the_word_before_the_dot_is_not_shown_after_the_dot()
        {
            var word = _requests.Start(place: 36, caret: 37);
            _requests.Stop();
            var columns = _requests.Start(place: 38, caret: 38);

            Assert.Equal(AnswerUse.Ignore, _requests.Answered(word, place: 38, caret: 38, matches: true));
            Assert.False(_requests.WasShownFor(columns));
            Assert.Equal(AnswerUse.Show, _requests.Answered(columns, place: 38, caret: 38, matches: true));
            Assert.True(_requests.WasShownFor(columns));
        }

        [Fact]
        public void The_first_fitting_answer_for_the_word_is_shown_and_the_later_ones_are_not()
        {
            var c = _requests.Start(14, 15);
            var cu = _requests.Start(14, 16);
            var cus = _requests.Start(14, 17);

            Assert.Equal(AnswerUse.Ignore, _requests.Answered(c, 14, 17, matches: false));
            Assert.Equal(AnswerUse.Show, _requests.Answered(cu, 14, 17, matches: true));
            Assert.Equal(AnswerUse.Ignore, _requests.Answered(cus, 14, 17, matches: true));
        }

        [Fact]
        public void An_answer_that_does_not_fit_the_letters_typed_since_asks_again()
        {
            var dot = _requests.Start(18, 18);
            Assert.Equal(AnswerUse.AskAgain, _requests.Answered(dot, 18, 21, matches: false));

            var word = _requests.Start(18, 21);
            Assert.Equal(AnswerUse.Show, _requests.Answered(word, 18, 21, matches: true));
        }

        [Fact]
        public void Nothing_that_fits_the_word_as_it_is_closes_the_box()
        {
            var word = _requests.Start(18, 21);
            Assert.Equal(AnswerUse.Close, _requests.Answered(word, 18, 21, matches: false));
        }

        [Fact]
        public void The_answer_for_a_longer_word_is_not_the_list_of_the_shorter_one()
        {
            var cust = _requests.Start(14, 18);
            Assert.Equal(AnswerUse.AskAgain, _requests.Answered(cust, 14, 16, matches: true));

            var cu = _requests.Start(14, 16);
            Assert.Equal(AnswerUse.Ignore, _requests.Answered(cust, 14, 16, matches: true));
            Assert.Equal(AnswerUse.Show, _requests.Answered(cu, 14, 16, matches: true));
        }

        [Fact]
        public void An_answer_from_before_the_box_was_closed_does_not_fill_the_next_one()
        {
            // WHERE c, Backspace, s: the list for c has only what holds a c.
            var c = _requests.Start(14, 15);
            _requests.Stop();
            var s = _requests.Start(14, 15);

            Assert.Equal(AnswerUse.Ignore, _requests.Answered(c, 14, 15, matches: true));
            Assert.Equal(AnswerUse.Show, _requests.Answered(s, 14, 15, matches: true));
        }

        [Theory]
        [InlineData("SELECT * FROM dbo.", 18)]
        [InlineData("SELECT * FROM dbo.[", 18)]
        [InlineData("SELECT * FROM dbo.\"", 18)]
        [InlineData("SELECT * FROM dbo.[Cus", 18)]
        [InlineData("SELECT * FROM dbo.Cus", 18)]
        [InlineData("SELECT * FROM [Order De", 21)]
        [InlineData("[", 0)]
        [InlineData("", 0)]
        public void An_opening_bracket_is_part_of_the_name(string typed, int place) =>
            Assert.Equal(place, CompletionRequests.PlaceOf(i => typed[i], typed.Length));

        [Fact]
        public void After_FROM_the_keywords_go_unless_only_they_fit()
        {
            var models = new[]
            {
                CompletionExactMatchTests.Table("Orders", 830),
                new CompletionItemModel { DisplayText = "WHERE", InsertText = "WHERE", ObjectType = (int)CompletionObjectType.Keyword },
                new CompletionItemModel { DisplayText = "whe", InsertText = "WHERE 1 = 1", ObjectType = (int)CompletionObjectType.Snippet },
            };

            Assert.Equal(2, CompletionRequests.ObjectsOnly(models, "FROM", "", prefixOnly: false).Length);
            Assert.Equal(2, CompletionRequests.ObjectsOnly(models, "FROM", "Ord", prefixOnly: false).Length);
            Assert.Equal(3, CompletionRequests.ObjectsOnly(models, "FROM", "WH", prefixOnly: false).Length);
        }

        /// <summary><c>INSERT in</c> fits the view Invoices too, and with nothing typed yet every object fits.</summary>
        [Theory]
        [InlineData("DELETE", "FROM", "")]
        [InlineData("DELETE", "FROM", "f")]
        [InlineData("insert", "INTO", "")]
        [InlineData("INSERT", "INTO", "in")]
        public void FROM_and_INTO_stay_in_the_list_after_DELETE_and_INSERT(string after, string keyword, string typed)
        {
            var models = new[]
            {
                CompletionExactMatchTests.Table("Invoices", 2155),
                CompletionExactMatchTests.Table("Alphabetical list of products", 69),
                new CompletionItemModel { DisplayText = keyword, InsertText = keyword, ObjectType = (int)CompletionObjectType.Keyword },
                new CompletionItemModel { DisplayText = "OUTPUT", InsertText = "OUTPUT", ObjectType = (int)CompletionObjectType.Keyword },
            };

            Assert.Equal(new[] { "dbo.Invoices", "dbo.Alphabetical list of products", keyword },
                System.Array.ConvertAll(CompletionRequests.ObjectsOnly(models, after, typed, prefixOnly: false), m => m.DisplayText));
        }

        /// <summary><c>INSERT INTO int</c> and Tab wrote INSERT INTO INTO when the engine offered INTO once more.</summary>
        [Theory]
        [InlineData("INTO", "INTO", "in")]
        [InlineData("INTO", "FROM", "")]
        [InlineData("FROM", "FROM", "")]
        [InlineData("DELETE", "INTO", "in")]
        [InlineData("INSERT", "FROM", "")]
        [InlineData("UPDATE", "FROM", "")]
        public void FROM_and_INTO_go_after_any_other_keyword(string after, string keyword, string typed)
        {
            var models = new[]
            {
                CompletionExactMatchTests.Table("Invoices", 2155),
                new CompletionItemModel { DisplayText = keyword, InsertText = keyword, ObjectType = (int)CompletionObjectType.Keyword },
            };

            Assert.Equal("dbo.Invoices", Assert.Single(CompletionRequests.ObjectsOnly(models, after, typed, prefixOnly: false)).DisplayText);
        }

        [Fact]
        public void The_newest_answer_closes_the_box_when_the_caret_has_left_the_word()
        {
            var older = _requests.Start(14, 15);
            var newest = _requests.Start(14, 16);

            Assert.Equal(AnswerUse.Ignore, _requests.Answered(older, 40, 40, matches: true));
            Assert.Equal(AnswerUse.Close, _requests.Answered(newest, 40, 40, matches: true));
        }

        [Theory]
        [InlineData(14, "Orders", "Orders", true)]
        [InlineData(14, "ORDERS", "Orders", true)]
        [InlineData(14, "", "", true)]
        [InlineData(14, "Order", "Orders", false)]     // an arrow key inside the name
        [InlineData(14, "Customers", "", false)]       // a name pasted into the open list
        [InlineData(14, "", "Ord", false)]             // Ctrl+Backspace
        [InlineData(31, "Orders", "Orders", false)]    // a click behind the same name on another line
        public void The_box_stays_only_while_it_belongs_to_the_text_at_the_caret(int place, string word, string filter, bool stays)
        {
            Assert.Equal(AnswerUse.Show, _requests.Answered(_requests.Start(14, 14), 14, 14, matches: true));
            Assert.Equal(stays, _requests.FitsCaret(place, word, filter));
        }

        [Fact]
        public void A_request_that_brought_nothing_closes_the_box_only_when_no_newer_one_is_on_its_way()
        {
            var older = _requests.Start(14, 15);
            var newest = _requests.Start(14, 16);

            Assert.Equal(AnswerUse.Ignore, _requests.BroughtNothing(older));
            Assert.Equal(AnswerUse.Close, _requests.BroughtNothing(newest));
            Assert.Equal(AnswerUse.Ignore, _requests.BroughtNothing(newest));
        }

        [Fact]
        public void Nothing_opens_the_box_again_once_it_was_closed_or_filled()
        {
            var request = _requests.Start(14, 15);
            _requests.Stop();
            Assert.Equal(AnswerUse.Ignore, _requests.Answered(request, 14, 15, matches: true));

            var shown = _requests.Start(14, 15);
            Assert.Equal(AnswerUse.Show, _requests.Answered(shown, 14, 15, matches: true));
            Assert.Equal(AnswerUse.Ignore, _requests.BroughtNothing(shown));
        }

        [Fact]
        public void The_letters_typed_while_the_list_after_FROM_is_on_its_way_expect_objects_too()
        {
            Assert.Equal("FROM", _requests.Start(14, 14, "FROM").ObjectsAfter);
            Assert.Equal("FROM", _requests.Start(14, 15).ObjectsAfter);
            Assert.Null(_requests.Start(18, 18).ObjectsAfter);

            _requests.Start(14, 14, "FROM");
            _requests.Stop();
            Assert.Null(_requests.Start(14, 14).ObjectsAfter);
        }
    }

    /// <summary>While "Loading…" is shown, the rows of the previous list must not come back with the next letter: Tab commits the selected one.</summary>
    [Collection("AkmlSql ThemeRegistry")]
    public class CompletionPopupLoadingTests
    {
        [StaFact]
        public void Letters_typed_while_the_list_is_loading_do_not_select_from_the_previous_list()
        {
            var popup = new AkmlCompletionPopup();
            popup.SetItems(CompletionExactMatchTests.NorthwindFromList());
            popup.SetFilter("dbo");
            Assert.NotNull(popup.GetSelectedItem());

            popup.Hide();
            popup.ShowLoading();
            popup.SetFilter("Ord");
            Assert.Null(popup.GetSelectedItem());

            // The new list is filtered by what was typed meanwhile.
            popup.SetItems(new[]
            {
                new CompletionItemModel { DisplayText = "ShipCity", InsertText = "ShipCity", ObjectType = 2 },
                new CompletionItemModel { DisplayText = "OrderDate", InsertText = "OrderDate", ObjectType = 2 },
            });
            Assert.Equal("OrderDate", popup.GetSelectedItem()!.InsertText);
        }
    }
}
