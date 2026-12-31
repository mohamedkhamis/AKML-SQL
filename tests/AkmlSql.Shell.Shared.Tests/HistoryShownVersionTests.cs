#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AkmlSql.Core;
using AkmlSql.Core.Config;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Models.History;
using AkmlSql.Shell.Shared.History;
using Xunit;

namespace AkmlSql.Shell.Shared.Tests
{
    /// <summary>
    /// UI test 2026-12-29, HS-1 — with a search or a filter a row is the newest run that matches, often not the newest version. The
    /// version marked in the Versions pane, the text and place shown, and what Open, Copy SQL, Re-execute and Compare take are always
    /// the same one. Built headlessly, as <see cref="HistoryKeyboardTests"/>.
    /// </summary>
    [Collection("AkmlSql AppData isolation")]
    public sealed class HistoryShownVersionTests : AppDataIsolatedTest
    {
        public HistoryShownVersionTests() : base("akmlsql-history-shown-version-test-") { }

        private const string V1 = "SELECT 1 AS first_version", V2 = "SELECT 2 AS second_version", V3 = "SELECT 3 AS third_version";

        private sealed class Harness
        {
            public HistoryViewModel Vm = null!;
            public HistoryToolWindowControl Control = null!;
            public FakeRpcClientAccessor Fake = null!;
            public HistoryEntryDto Row = null!;
            public string? Activated, Notified;
            public (string Sql, string? Server, string? Database)? Opened, Executed;
            public string? Copied;
            public HistoryCompareSide? Left, Right;

            public ListBox Versions => Find<ListBox>("Versions");
            public string Marked => Versions.SelectedItem is ListBoxItem i ? AutomationProperties.GetName(i).Split(' ')[0] : "none";

            /// <summary>The text shown, then the line under it: server, database, version.</summary>
            public string Preview => new System.Windows.Documents.TextRange(Text.Document.ContentStart, Text.Document.ContentEnd).Text.Trim();
            private RichTextBox Text => Descendants(Control).OfType<RichTextBox>().First();
            public string Bar => string.Join(" | ", Control.ShownPlaceText);

            private T Find<T>(string name) where T : DependencyObject =>
                Descendants(Control).OfType<T>().Single(e => AutomationProperties.GetName(e) == name);
        }

        private static HistoryVersionDto Version(long id, string sql, string database, bool? isEntry, string server = "srv-a") => new HistoryVersionDto
        {
            Id = id, SqlText = sql, Server = server, Database = database, Kind = isEntry == null ? null : 0, IsEntry = isEntry,
            SavedAt = $"2026-09-28T10:00:0{id}.0000000Z",
        };

        /// <summary>One query, three versions in three places; the row is the run of <paramref name="rowId"/>, as a filter finds it.</summary>
        private static Harness Build(long rowId = 1, bool currentEngine = true, Action<Harness>? before = null)
        {
            var h = new Harness { Fake = new FakeRpcClientAccessor() };
            HistoryVersionDto Of(long id, string sql, string db) => Version(id, sql, db, currentEngine ? id == rowId : (bool?)null);
            h.Fake.Respond<HistoryActionRequest>(MessageTypes.HistoryAction, r => new HistoryActionResponse
            {
                Success = true,
                FullSqlText = r.EntryIds[0] == 1 ? V1 : r.EntryIds[0] == 2 ? V2 : V3,
                Versions = r.Action == HistoryActions.GetVersions ? new[] { Of(3, V3, "db3"), Of(2, V2, "db2"), Of(1, V1, "db1") } : null,
            });

            h.Row = Row(rowId);
            h.Fake.Respond<HistorySearchRequest>(MessageTypes.HistorySearch,
                _ => new HistorySearchResponse { Success = true, TotalCount = 1, Entries = new[] { h.Row } });

            h.Vm = new HistoryViewModel(h.Fake)
            {
                SettingsProvider = () => new AppSettings(),
                Scheduler = (_, _) => new NoOp(),
                FindOpenDocument = _ => null,
            };
            h.Control = new HistoryToolWindowControl(h.Vm);
            h.Vm.OpenDocument = (sql, server, database, _) => h.Opened = (sql, server, database);
            h.Vm.Execute = (sql, server, database) => h.Executed = (sql, server, database);
            h.Vm.SetClipboard = text => h.Copied = text;
            h.Vm.ShowCompare = (left, right) => { h.Left = left; h.Right = right; };
            h.Vm.Notify = text => h.Notified = text;
            h.Vm.ActivateDocument = d => { h.Activated = d; return true; };
            before?.Invoke(h);
            h.Vm.Entries.Add(h.Row);
            h.Vm.SelectedEntry = h.Row;
            return h;
        }

        private static HistoryEntryDto Row(long id, int kind = 0) => new HistoryEntryDto
        {
            Id = id, SqlText = id == 1 ? V1 : id == 2 ? V2 : V3, TabTitle = "q", SessionKey = "a", Server = "srv-a", Database = "db" + id,
            ExecutedAt = $"2026-09-28T10:00:0{id}.0000000Z", VersionCount = 3, Kind = kind,
        };

        private sealed class NoOp : IDisposable { public void Dispose() { } }

        /// <summary>Everything the user sees and everything an action takes is version <paramref name="n"/>.</summary>
        private static void AssertAllAre(Harness h, int n)
        {
            var (sql, db) = (n == 1 ? V1 : n == 2 ? V2 : V3, "db" + n);
            Assert.Equal("v" + n, h.Marked);
            Assert.Equal(sql, h.Preview);
            Assert.Equal($"srv-a | {db} | v{n} of 3 | {HistoryTimeFormat.Absolute(DateTime.Parse($"2026-09-28T10:00:0{n}Z"))}", h.Bar);

            h.Vm.OpenEntryAsync(h.Vm.SelectedEntry!).GetAwaiter().GetResult();
            h.Vm.CopyEntryAsync(h.Vm.SelectedEntry!).GetAwaiter().GetResult();
            h.Vm.ReExecuteEntryAsync(h.Vm.SelectedEntry!).GetAwaiter().GetResult();
            Assert.Equal((sql, "srv-a", db), h.Opened);
            Assert.Equal(sql, h.Copied);
            Assert.Equal((sql, "srv-a", db), h.Executed);

            h.Vm.CompareCommand.Execute(h.Vm.SelectedEntry);
            Assert.Equal(n == 3 ? V2 : sql, h.Left!.Text);
            Assert.Equal(V3, h.Right!.Text);
        }

        [StaTheory]
        [InlineData(1, true)]
        [InlineData(2, true)]
        [InlineData(3, true)]
        [InlineData(1, false)]
        [InlineData(2, false)]
        public void Choosing_a_row_marks_and_uses_its_own_version(int rowId, bool currentEngine) =>
            AssertAllAre(Build(rowId, currentEngine), rowId);

        [StaTheory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void Choosing_a_version_uses_that_version(int n)
        {
            // The row under a filter is version 1: "v3 (current)" used to run version 1's text and name its place.
            var h = Build();
            h.Versions.SelectedIndex = 3 - n;
            AssertAllAre(h, n);
        }

        [StaFact]
        public void Only_the_newest_version_is_called_current()
        {
            var h = Build();
            Assert.Equal(new[] { "v3 (current)", "v2", "v1" },
                h.Versions.Items.Cast<ListBoxItem>().Select(i => string.Join(" ", AutomationProperties.GetName(i).Split(' ').TakeWhile(w => w.StartsWith("v") || w == "(current)"))));
        }

        [StaFact]
        public void An_open_query_is_switched_to_only_for_its_newest_version()
        {
            var h = Build(before: x => x.Vm.FindOpenDocument = _ => @"C:\q.sql");
            h.Vm.OpenEntryAsync(h.Row).GetAwaiter().GetResult();
            Assert.Null(h.Activated);
            Assert.Equal((V1, "srv-a", "db1"), h.Opened);

            h.Versions.SelectedIndex = 0;
            h.Vm.OpenEntryAsync(h.Row).GetAwaiter().GetResult();
            Assert.Equal(@"C:\q.sql", h.Activated);
        }

        [StaFact]
        public void The_menu_of_a_row_that_is_not_selected_opens_that_rows_version()
        {
            // Its tab holds version 3; the row, found with a filter, shows version 1.
            var h = Build(rowId: 3, before: x => x.Vm.FindOpenDocument = _ => @"C:\q.sql");
            h.Fake.Respond<HistoryActionRequest>(MessageTypes.HistoryAction, r => new HistoryActionResponse
            {
                Success = true, FullSqlText = V1,
                Versions = r.Action == HistoryActions.GetVersions ? new[] { Version(3, V3, "db3", false), Version(1, V1, "db1", true) } : null,
            });
            var other = Row(1);
            h.Vm.OpenEntryAsync(other).GetAwaiter().GetResult();
            Assert.Null(h.Activated);
            Assert.Equal((V1, "srv-a", "db1"), h.Opened);
        }

        [StaFact]
        public void Compare_with_current_compares_with_the_newest_version()
        {
            var h = Build();   // the row's own text is version 1
            h.Vm.CompareWithCurrentCommand.Execute(((ListBoxItem)h.Versions.Items[1]).Tag);
            Assert.Equal(V2, h.Left!.Text);
            Assert.Equal(V3, h.Right!.Text);
            Assert.StartsWith("q (current)", h.Right.Header);
        }

        [StaFact]
        public void Two_rows_are_compared_as_they_are_shown()
        {
            var h = Build();
            h.Fake.Respond<HistoryActionRequest>(MessageTypes.HistoryAction,
                _ => new HistoryActionResponse { Success = true, DiffLeftSql = V1, DiffRightSql = "OTHER" });
            h.Versions.SelectedIndex = 1;
            var other = new HistoryEntryDto { Id = 9, SqlText = "OTHER", TabTitle = "o", SessionKey = "b" };
            h.Vm.SelectedEntries.Clear();
            h.Vm.SelectedEntries.Add(h.Row);
            h.Vm.SelectedEntries.Add(other);

            h.Vm.CompareCommand.Execute(null);

            Assert.Equal(V2, h.Left!.Text);
            Assert.Equal("OTHER", h.Right!.Text);
        }

        [StaFact]
        public void A_refresh_keeps_the_version_being_read()
        {
            // A run in any tab refreshes History: Re-execute must not turn to another version than the one the user chose.
            var h = Build();
            h.Versions.SelectedIndex = 1;
            var refreshed = Row(1);
            h.Row = refreshed;

            h.Vm.RefreshKeepingSelectionAsync().GetAwaiter().GetResult();

            Assert.Same(refreshed, h.Vm.SelectedEntry);
            AssertAllAre(h, 2);
        }

        [StaFact]
        public void A_long_query_with_one_version_is_shown_whole_after_a_version_of_another_row()
        {
            var h = Build();
            var whole = "SELECT '" + new string('x', 600) + "'";
            h.Fake.Respond<HistoryActionRequest>(MessageTypes.HistoryAction, r => new HistoryActionResponse
            {
                Success = true, FullSqlText = whole,
                Versions = r.Action == HistoryActions.GetVersions ? new[] { Version(9, whole, "db9", true) } : null,
            });
            var other = new HistoryEntryDto { Id = 9, SqlText = whole.Substring(0, 500), SessionKey = "b", Server = "srv-a", Database = "db9", VersionCount = 1 };
            h.Vm.Entries.Add(other);

            h.Vm.SelectedEntry = other;

            Assert.Equal(whole, h.Preview);
            Assert.Equal("none", h.Marked);
            Assert.StartsWith("srv-a | db9 | v1 of 1", h.Bar);
        }

        [StaFact]
        public void Of_a_session_on_two_kinds_of_server_a_refresh_keeps_the_same_row()
        {
            // HS-2: both rows carry the session's key.
            var h = Build(rowId: 3, before: x =>
            {
                x.Row = Row(3, (int)DatabaseKind.PostgreSql);
                x.Fake.Respond<HistorySearchRequest>(MessageTypes.HistorySearch, _ => new HistorySearchResponse
                { Success = true, TotalCount = 2, Entries = new[] { Row(20), Row(30, (int)DatabaseKind.PostgreSql) } });
            });
            h.Vm.RefreshKeepingSelectionAsync().GetAwaiter().GetResult();
            Assert.Equal(30, h.Vm.SelectedEntry!.Id);
        }

        [StaFact]
        public void A_PostgreSQL_query_is_not_run_on_a_SQL_Server_of_that_name()
        {
            var h = Build(rowId: 3, before: x => x.Row = Row(3, (int)DatabaseKind.PostgreSql));
            h.Fake.Respond<HistoryActionRequest>(MessageTypes.HistoryAction, _ => new HistoryActionResponse { Success = true, FullSqlText = V3 });
            h.Vm.SelectedVersion = null;

            h.Vm.ReExecuteEntryAsync(h.Row).GetAwaiter().GetResult();
            h.Vm.OpenEntryAsync(h.Row).GetAwaiter().GetResult();

            Assert.Null(h.Executed);
            Assert.Contains("PostgreSQL", h.Notified);
            Assert.Equal((V3, null, null), h.Opened);
        }

        private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            var stack = new Stack<DependencyObject>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                yield return node;
                foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) stack.Push(child);
            }
        }
    }
}
