#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Models.History;
using AkmlSql.Shell.Shared.Ipc;
using Serilog;

namespace AkmlSql.Shell.Shared.History
{
    /// <summary>
    /// MVVM ViewModel for the SQL History tool window.
    /// Manages filter state, search execution, pagination, action commands
    /// (copy, open in new tab, re-execute, compare, toggle favorite, delete, export),
    /// and the observable collection of history entries displayed in the WPF list view.
    /// </summary>
    internal class HistoryViewModel : INotifyPropertyChanged
    {
        private string _searchText = string.Empty;
        private string? _selectedServer;
        private string? _selectedDatabase;
        private int? _selectedStatus;
        private DateTime? _dateFrom;
        private DateTime? _dateTo;
        private bool _favoritesOnly;
        private bool? _isOpenFilter;
        private bool _isDisconnected;
        private int _totalCount;
        private bool _isLoading;
        private int _currentOffset;
        private HistoryEntryDto? _selectedEntry;
        private const int PageSize = 100;

        // Spec 040 (HIS-03): rows the last page returned. "More" needs a full last page AND fewer
        // rows than the total — the old rule added the offset to the already-accumulated list,
        // so it counted every earlier page twice and stopped after page two.
        private int _lastPageCount;
        private int _lastLimit = PageSize;
        private bool? _hasMore;

        // Spec 040 (HIS-01): full text per entry for the preview, cleared on every refresh.
        private readonly Dictionary<long, string> _previewCache = new Dictionary<long, string>();

        private readonly IRpcClientAccessor _rpc;

        /// <summary>
        /// Raised when a "Compare" action completes with the two sides for the side-by-side diff
        /// (spec 040, HIS-10: each side carries a name and a time for its header).
        /// </summary>
        internal event Action<HistoryCompareSide, HistoryCompareSide>? CompareRequested;

        /// <summary>
        /// Raised when an "Open query" action completes with the full SQL text.
        /// The event handler receives the SQL text, server, database and the entry's session key
        /// (spec 040: the new document adopts it, so running it again continues the session).
        /// </summary>
        internal event Action<string, string?, string?, string?>? OpenInNewTabRequested;

        /// <summary>
        /// Raised when a "Re-execute" action completes: the SQL text and the server and database it
        /// ran on (spec 040, HIS-12: re-execute uses the entry's connection).
        /// </summary>
        internal event Action<string, string?, string?>? ReExecuteRequested;

        /// <summary>
        /// Raised after a refresh found several of the rows that were selected before it: the list
        /// selects them all again (a refresh rebuilds the rows, which clears the list's selection).
        /// </summary>
        internal event Action<IReadOnlyList<HistoryEntryDto>>? SelectionRestored;

        public HistoryViewModel() : this(EngineRpcClientAccessor.Instance) { }

        /// <summary>Spec 040: the engine client is injectable so paging and row actions are testable.</summary>
        internal HistoryViewModel(IRpcClientAccessor rpc)
        {
            _rpc = rpc ?? throw new ArgumentNullException(nameof(rpc));
            Entries = new ObservableCollection<HistoryEntryDto>();
            SelectedEntries = new ObservableCollection<HistoryEntryDto>();
            Servers = new ObservableCollection<string>();
            Databases = new ObservableCollection<string>();

            // Search/filter commands
            SearchCommand = new RelayCommand(_ => ExecuteSearchAsync(), _ => !IsLoading);
            ClearFiltersCommand = new RelayCommand(_ => ExecuteClearFiltersAsync(), _ => !IsLoading);
            LoadMoreCommand = new RelayCommand(_ => ExecuteLoadMoreAsync(), _ => !IsLoading && HasMoreEntries);

            // US3 action commands
            // Spec 040 (HIS-11): a row menu passes its row; otherwise the selected entry.
            CopySqlCommand = new RelayCommand(p => ExecuteCopySqlAsync(p as HistoryEntryDto ?? SelectedEntry),
                p => !IsLoading && (p is HistoryEntryDto || SelectedEntry != null));
            OpenInNewTabCommand = new RelayCommand(p => ExecuteOpenInNewTabAsync(p as HistoryEntryDto ?? SelectedEntry),
                p => !IsLoading && (p is HistoryEntryDto || SelectedEntry != null));
            ReExecuteCommand = new RelayCommand(p => ExecuteReExecuteAsync(p as HistoryEntryDto ?? SelectedEntry),
                p => !IsLoading && (p is HistoryEntryDto || SelectedEntry != null));
            // Spec 040 (HIS-12): "Compare…" on a row compares the two selected rows, or the row's
            // previous version with its current text.
            CompareCommand = new RelayCommand(p => ExecuteCompareAsync(p as HistoryEntryDto),
                p => !IsLoading && (p is HistoryEntryDto || SelectedEntries.Count == 2 || SelectedEntry != null));

            // US9 action commands. Spec 040 (HIS-04): a row's star / delete pass that row as the
            // command parameter; without one, the selected entry.
            ToggleFavoriteCommand = new RelayCommand(p => ExecuteToggleFavoriteAsync(p as HistoryEntryDto ?? SelectedEntry),
                p => !IsLoading && (p is HistoryEntryDto || SelectedEntry != null));
            DeleteCommand = new RelayCommand(p => ExecuteDeleteAsync(DeleteTargets(p as HistoryEntryDto)),
                p => !IsLoading && (p is HistoryEntryDto || SelectedEntry != null));
            RemoveOlderThanCommand = new RelayCommand(p => ExecuteRemoveOlderThanAsync(p as HistoryEntryDto ?? SelectedEntry),
                p => !IsLoading && (p is HistoryEntryDto || SelectedEntry != null));
            ExportCommand = new RelayCommand(_ => ExecuteExportAsync(), _ => !IsLoading);

            // Spec 040 (HIS-10/HIS-11/HIS-12)
            RenameCommand = new RelayCommand(p => _ = RenameEntryAsync(p as HistoryEntryDto ?? SelectedEntry),
                p => !IsLoading && (p is HistoryEntryDto || SelectedEntry != null));
            ClearHistoryCommand = new RelayCommand(_ => _ = ClearHistoryAsync(), _ => !IsLoading);
            CompareWithCurrentCommand = new RelayCommand(p => _ = CompareWithCurrentAsync(SelectedEntry, p as HistoryVersionDto),
                p => !IsLoading && SelectedEntry != null && p is HistoryVersionDto);
            OpenDocument = (sql, server, database, key) => OpenInNewTabRequested?.Invoke(sql, server, database, key);
            Execute = (sql, server, database) => ReExecuteRequested?.Invoke(sql, server, database);
            ShowCompare = (left, right) => CompareRequested?.Invoke(left, right);

            // Spec 040 (HIS-07/HIS-09)
            AdvancedSearch = new HistoryAdvancedSearch();
            ActiveFilterChips = new ObservableCollection<HistoryFilterChip>();
            RetryCommand = new RelayCommand(_ => ExecuteRetryAsync());
        }

        #region Spec 040 — search as you type, Advanced search, live refresh, reconnect

        /// <summary>
        /// Test seam: runs <c>action</c> once after <c>delay</c>; disposing the result cancels it.
        /// Production uses a one-shot DispatcherTimer (callers are on the UI thread).
        /// </summary>
        internal Func<TimeSpan, Action, IDisposable> Scheduler { get; set; } = DispatcherSchedule;

        /// <summary>Test seam: the local time Advanced search periods count back from.</summary>
        internal Func<DateTime> Clock { get; set; } = () => DateTime.Now;

        internal static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(250);
        internal static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(5);

        private IDisposable? _pendingSearch;
        private IDisposable? _probe;
        private bool _suppressSearchDelay;

        /// <summary>The Advanced search panel's filters.</summary>
        public HistoryAdvancedSearch AdvancedSearch { get; }

        /// <summary>The active filters as removable chips under the search box.</summary>
        public ObservableCollection<HistoryFilterChip> ActiveFilterChips { get; }

        /// <summary>"Retry" on the disconnected overlay: searches again at once.</summary>
        public ICommand RetryCommand { get; }

        private static IDisposable DispatcherSchedule(TimeSpan delay, Action action)
        {
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = delay };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                action();
            };
            timer.Start();
            return new StopOnDispose(timer);
        }

        private sealed class StopOnDispose : IDisposable
        {
            private readonly System.Windows.Threading.DispatcherTimer _timer;
            public StopOnDispose(System.Windows.Threading.DispatcherTimer timer) => _timer = timer;
            public void Dispose() => _timer.Stop();
        }

        /// <summary>Typing searches 250 ms after the last change (one search, not one per key).</summary>
        private void ScheduleSearch()
        {
            if (_suppressSearchDelay) return;
            _pendingSearch?.Dispose();
            _pendingSearch = Scheduler(SearchDelay, () =>
            {
                _pendingSearch = null;
                _ = RunSearchAsync(resetOffset: true);
            });
        }

        /// <summary>Enter in the search box: search now, dropping any delayed search.</summary>
        internal void SearchNow()
        {
            _pendingSearch?.Dispose();
            _pendingSearch = null;
            _ = RunSearchAsync(resetOffset: true);
        }

        /// <summary>Sets a filter property without starting a delayed search (the caller searches).</summary>
        private void Quietly(Action change)
        {
            _suppressSearchDelay = true;
            try { change(); }
            finally { _suppressSearchDelay = false; }
        }

        /// <summary>While the engine is down, checks every 5 s and reloads once it is back.</summary>
        private void StartProbe()
        {
            if (_probe != null) return;
            _probe = Scheduler(ProbeInterval, () =>
            {
                _probe = null;
                if (_rpc.IsConnected) _ = RunSearchAsync(resetOffset: true);
                else StartProbe();
            });
        }

        private void StopProbe()
        {
            _probe?.Dispose();
            _probe = null;
        }

        private async void ExecuteRetryAsync()
        {
            try
            {
                StopProbe();
                await RunSearchAsync(resetOffset: true);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "HistoryViewModel: retry failed");
            }
        }

        private IDisposable? _pendingRefresh;

        /// <summary>
        /// A run or draft reached History (ExecutionCapture.HistoryRecorded, marshalled to the UI
        /// thread): refresh once, shortly after the last of a burst, keeping the selection.
        /// </summary>
        internal void OnHistoryRecorded()
        {
            _pendingRefresh?.Dispose();
            _pendingRefresh = Scheduler(TimeSpan.FromMilliseconds(300), () =>
            {
                _pendingRefresh = null;
                _ = HandleHistoryRecordedAsync();
            });
        }

        /// <summary>Re-queries the first page, keeping the selected queries (by id, else by their session).</summary>
        internal Task HandleHistoryRecordedAsync() => RefreshKeepingSelectionAsync();

        /// <summary>The rows that a refresh reads after the last one it keeps: that many new queries can arrive before it leaves the list.</summary>
        private const int RowsAfterSelection = 20;

        internal async Task RefreshKeepingSelectionAsync()
        {
            // Every selected row, not just the first: a run in another tab, a draft or a closed tab
            // refreshes History, and the rows picked for Delete or Compare must stay picked.
            var keep = SelectedEntries.Count > 1 ? SelectedEntries.ToArray()
                : SelectedEntry != null ? new[] { SelectedEntry } : Array.Empty<HistoryEntryDto>();
            // The version being read stays too, or Re-execute would run another one than the user chose.
            _versionToKeep = _selectedEntry != null && _selectedVersion != null
                ? (_selectedEntry, HistoryEntryVersions.HashOf(_selectedVersion.SqlText)) : null;
            // As many rows as were loaded: with the first page alone, a row further down lost the selection to the first row. So did the
            // last of them when a new query pushed it off the list.
            var last = keep.Length == 0 ? -1 : keep.Max(e => Entries.IndexOf(e));
            await SearchInternalAsync(resetOffset: true, Math.Max(_currentOffset + PageSize, last + 1 + RowsAfterSelection), keep);
        }

        /// <summary>The refreshed row for <paramref name="kept"/>: the same id, else the row its run belongs to.</summary>
        private HistoryEntryDto? Refreshed(HistoryEntryDto kept) =>
            Entries.FirstOrDefault(e => e.Id == kept.Id) ?? Entries.FirstOrDefault(e => HistoryRow.IsSame(e, kept));

        /// <summary>The Advanced search filters, applied: they become the search's filters, then it runs.</summary>
        internal async Task ApplyAdvancedSearchAsync()
        {
            var (from, to) = AdvancedSearch.Range(Clock());
            Quietly(() =>
            {
                DateFrom = from;
                DateTo = to;
                SelectedServer = AdvancedSearch.Server;
                SelectedDatabase = AdvancedSearch.Database;
                FavoritesOnly = AdvancedSearch.Starred;
                IsOpenFilter = AdvancedSearch.OpenOnly ? true : (bool?)null;
            });
            RebuildChips();
            SaveAdvancedSearchIfRemembered();
            await SearchInternalAsync(resetOffset: true);
        }

        private void RebuildChips()
        {
            ActiveFilterChips.Clear();
            void Add(string kind, string label) =>
                ActiveFilterChips.Add(new HistoryFilterChip(kind, label, new RelayCommand(p => _ = RemoveChipAsync((HistoryFilterChip)p!))));

            if (AdvancedSearch.Period != "all") Add("period", AdvancedSearch.PeriodLabel());
            if (AdvancedSearch.Server != null) Add("server", "Server: " + AdvancedSearch.Server);
            if (AdvancedSearch.Database != null) Add("database", "Database: " + AdvancedSearch.Database);
            if (AdvancedSearch.Starred) Add("starred", "Starred");
            if (AdvancedSearch.OpenOnly) Add("open", "Open");
        }

        /// <summary>Removing a chip clears just that filter and searches again.</summary>
        internal Task RemoveChipAsync(HistoryFilterChip chip)
        {
            switch (chip.Kind)
            {
                case "period": AdvancedSearch.Period = "all"; AdvancedSearch.From = AdvancedSearch.To = null; break;
                case "server": AdvancedSearch.Server = null; break;
                case "database": AdvancedSearch.Database = null; break;
                case "starred": AdvancedSearch.Starred = false; break;
                case "open": AdvancedSearch.OpenOnly = false; break;
            }
            return ApplyAdvancedSearchAsync();
        }

        private void SaveAdvancedSearchIfRemembered()
        {
            try
            {
                if (!SettingsProvider().History.RememberAdvancedSearch) return;
                var settings = Core.Config.ConfigManager.Load();
                settings.History.AdvancedSearch = AdvancedSearch.ToState();
                Core.Config.ConfigManager.Save(settings);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "HistoryViewModel: could not save the advanced search settings");
            }
        }

        /// <summary>Starts from the remembered Advanced search filters, when remembering is on.</summary>
        internal void LoadRememberedAdvancedSearch()
        {
            try
            {
                var history = SettingsProvider().History;
                if (!history.RememberAdvancedSearch || history.AdvancedSearch == null) return;
                AdvancedSearch.Load(history.AdvancedSearch);
                var (from, to) = AdvancedSearch.Range(Clock());
                Quietly(() =>
                {
                    DateFrom = from;
                    DateTo = to;
                    SelectedServer = AdvancedSearch.Server;
                    SelectedDatabase = AdvancedSearch.Database;
                    FavoritesOnly = AdvancedSearch.Starred;
                    IsOpenFilter = AdvancedSearch.OpenOnly ? true : (bool?)null;
                });
                RebuildChips();
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "HistoryViewModel: could not load the advanced search settings");
            }
        }

        /// <summary>Fills the server and database lists for the Advanced search panel from all of History.</summary>
        internal async Task LoadFilterValuesAsync()
        {
            if (!_rpc.IsConnected) return;
            try
            {
                var response = await _rpc.SendRequestAsync<HistoryActionResponse, HistoryActionRequest>(
                    MessageTypes.HistoryAction, new HistoryActionRequest { Action = HistoryActions.GetFilterValues }, timeoutMs: 5000);
                if (response?.Success != true) return;
                Servers.Clear();
                foreach (var s in response.Servers ?? Array.Empty<string>()) Servers.Add(s);
                Databases.Clear();
                foreach (var d in response.Databases ?? Array.Empty<string>()) Databases.Add(d);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "HistoryViewModel: could not load the filter values");
            }
        }

        #endregion

        #region Spec 040 — version-aware row actions and their seams (HIS-10/HIS-11/HIS-12)

        private HistoryVersionDto? _selectedVersion;
        private HistoryVersionDto[] _versions = Array.Empty<HistoryVersionDto>();
        private (HistoryEntryDto Entry, string Hash)? _versionToKeep;

        /// <summary>
        /// The version of <see cref="SelectedEntry"/> marked in the versions pane; null while none is (they are being loaded, or there
        /// is only one): then the entry's own run is meant. The preview, the place under it and every action use it (UI test
        /// 2026-12-29, HS-1).
        /// </summary>
        public HistoryVersionDto? SelectedVersion
        {
            get => _selectedVersion;
            set => SetField(ref _selectedVersion, value);
        }

        /// <summary>
        /// Reads the versions of <paramref name="entry"/>, newest first, and which of them is the entry itself (-1: unknown). With a
        /// search or a filter that is often not the newest (HS-1). Null when the engine did not answer.
        /// </summary>
        private async Task<(HistoryVersionDto[] Versions, int Own)?> ReadVersionsAsync(HistoryEntryDto entry)
        {
            if (!_rpc.IsConnected) return null;
            // Spec 040 (HIS-04): the whole row's runs and snapshots, the same set the row's "M versions" counts.
            var response = await _rpc.SendRequestAsync<HistoryActionResponse, HistoryActionRequest>(
                MessageTypes.HistoryAction,
                new HistoryActionRequest { Action = HistoryActions.GetVersions, EntryIds = new[] { entry.Id }, GroupScope = true },
                timeoutMs: 10000);
            if (response?.Success != true || response.Versions == null) return null;

            // An older engine does not say which version the entry is: that takes the entry's whole text.
            var fullSql = response.Versions.Any(v => v.IsEntry != null) ? null : await GetPreviewTextAsync(entry);
            return HistoryEntryVersions.For(entry, fullSql, response.Versions);
        }

        /// <summary>
        /// The versions of the selected <paramref name="entry"/> for the versions pane, and the index of the one to mark: the entry's
        /// own, or after a refresh the one that was being read. Null when there is no answer or another entry was chosen meanwhile.
        /// </summary>
        internal async Task<(HistoryVersionDto[] Versions, int Shown)?> LoadVersionsAsync(HistoryEntryDto entry)
        {
            var read = await ReadVersionsAsync(entry);
            if (read is not { } found || !ReferenceEquals(entry, _selectedEntry)) return null;
            var kept = _versionToKeep is { } keep && ReferenceEquals(Refreshed(keep.Entry), entry)
                ? Array.FindIndex(found.Versions, v => HistoryEntryVersions.HashOf(v.SqlText) == keep.Hash) : -1;
            _versionToKeep = null;
            _versions = found.Versions;
            return (found.Versions, kept >= 0 ? kept : found.Own);
        }

        /// <summary>When and where the text on the screen ran: the marked version's run, else the entry's own.</summary>
        internal (string? Time, string? Server, string? Database) ShownRun =>
            _selectedEntry == null ? default : RunOf(_selectedEntry, VersionFor(_selectedEntry));

        private static (string? Time, string? Server, string? Database) RunOf(HistoryEntryDto entry, HistoryVersionDto? version) =>
            version == null ? (entry.ExecutedAt, entry.Server, entry.Database) : (version.SavedAt, version.Server, version.Database);

        /// <summary>Opens text in a new query tab: SQL, server, database, session key.</summary>
        internal Action<string, string?, string?, string?> OpenDocument { get; set; }

        /// <summary>Switches to the open document with this full name; false when it can't.</summary>
        internal Func<string, bool> ActivateDocument { get; set; } = _ => false;

        /// <summary>The full name of the open document holding a session key, or null.</summary>
        internal Func<string, string?> FindOpenDocument { get; set; } = DocumentSessionKeys.TryFindDocument;

        internal Action<string> SetClipboard { get; set; } = text => Clipboard.SetText(text);

        /// <summary>Runs text against a server and database (Re-execute).</summary>
        internal Action<string, string?, string?> Execute { get; set; }

        internal Action<HistoryCompareSide, HistoryCompareSide> ShowCompare { get; set; }

        /// <summary>A short message for the status bar.</summary>
        internal Action<string> Notify { get; set; } = text => StatusBar.StatusBarManager.ShowTransient(text, 4);

        /// <summary>Asks for a query's new name (given the current one); null when cancelled.</summary>
        internal Func<string, string?> PromptRename { get; set; } = _ => null;

        /// <summary>"Rename query" on the row menu and F2.</summary>
        public ICommand RenameCommand { get; }

        /// <summary>The toolbar's "Clear history…": removes everything except starred queries.</summary>
        public ICommand ClearHistoryCommand { get; }

        /// <summary>"Compare with current" on a version row (the parameter).</summary>
        public ICommand CompareWithCurrentCommand { get; }

        /// <summary>The marked version when <paramref name="entry"/> is the selected row.</summary>
        private HistoryVersionDto? VersionFor(HistoryEntryDto entry) =>
            _selectedVersion != null && ReferenceEquals(entry, _selectedEntry) ? _selectedVersion : null;

        /// <summary>
        /// The text an action uses and where it ran: the marked version's, else the entry's own. A PostgreSQL run has no place SSMS
        /// can connect to.
        /// </summary>
        private async Task<(string? Text, string? Server, string? Database)> ActionTextAsync(HistoryEntryDto entry)
        {
            var version = VersionFor(entry);
            var text = version != null ? version.SqlText : await GetFullSqlAsync(entry.Id);
            if (HistoryQueryOpener.IsPostgreSql(entry)) return (text, null, null);
            var run = RunOf(entry, version);
            return (text, run.Server, run.Database);
        }

        /// <summary>Whether the text of <paramref name="entry"/> on the screen is its query's newest version, the one its open tab holds.</summary>
        private async Task<bool> IsNewestVersionAsync(HistoryEntryDto entry)
        {
            if (VersionFor(entry) is { } shown) return ReferenceEquals(shown, _versions.FirstOrDefault());
            if (entry.VersionCount <= 1 || !_rpc.IsConnected) return true;
            return await ReadVersionsAsync(entry) is { Own: 0 };
        }

        /// <summary>
        /// Open query (row menu, Open button, Enter). A query open in a tab here switches to that tab when
        /// its newest version is shown; anything else opens in a new tab.
        /// </summary>
        internal async Task OpenEntryAsync(HistoryEntryDto entry)
        {
            if (entry == null) return;
            if (!string.IsNullOrEmpty(entry.SessionKey)
                && FindOpenDocument(entry.SessionKey!) is { } document
                && await IsNewestVersionAsync(entry)
                && ActivateDocument(document)) return;

            var (text, server, database) = await ActionTextAsync(entry);
            if (text != null) OpenDocument(text, server, database, entry.SessionKey);
        }

        internal async Task CopyEntryAsync(HistoryEntryDto entry)
        {
            if (entry == null) return;
            var (text, _, _) = await ActionTextAsync(entry);
            if (text == null) return;
            try { SetClipboard(text); }
            catch (System.Runtime.InteropServices.ExternalException ex) { Log.Debug(ex, "HistoryViewModel: clipboard busy"); }
        }

        internal async Task ReExecuteEntryAsync(HistoryEntryDto entry)
        {
            if (entry == null) return;
            if (HistoryQueryOpener.IsPostgreSql(entry))
            {
                Notify("This query ran on PostgreSQL, so SSMS can't run it again. Open or copy it instead.");
                return;
            }
            var (text, server, database) = await ActionTextAsync(entry);
            if (text != null) Execute(text, server, database);
        }

        /// <summary>
        /// "Compare with current": an earlier version against the query's newest one. The entry's own text is not always that: with a
        /// search or a filter the entry is the newest run that matches (HS-1).
        /// </summary>
        internal async Task CompareWithCurrentAsync(HistoryEntryDto? entry, HistoryVersionDto? version)
        {
            if (entry == null || version == null) return;
            var newest = ReferenceEquals(entry, _selectedEntry) ? _versions.FirstOrDefault() : null;
            var current = newest?.SqlText ?? await GetFullSqlAsync(entry.Id);
            if (current == null) return;
            var name = HistoryRowDisplay.DisplayNameFor(entry);
            ShowCompare(new HistoryCompareSide(name, version.SavedAt, version.SqlText),
                        new HistoryCompareSide(name + " (current)", newest?.SavedAt ?? entry.ExecutedAt, current));
        }

        /// <summary>True when the query is open in a tab (here or in another SSMS).</summary>
        internal bool IsOpenInTab(HistoryEntryDto entry) =>
            entry.IsOpen || (!string.IsNullOrEmpty(entry.SessionKey) && FindOpenDocument(entry.SessionKey!) != null);

        /// <summary>
        /// Rename query. Refused while the query is open: an open query takes its tab's name, so a
        /// new name would be replaced at the next run.
        /// </summary>
        internal async Task<bool> RenameEntryAsync(HistoryEntryDto? entry)
        {
            if (entry == null) return false;
            var current = HistoryRowDisplay.DisplayNameFor(entry);
            if (IsOpenInTab(entry))
            {
                Notify($"'{current}' is open in a tab. Close it to rename the query.");
                return false;
            }

            string? newName;
            try
            {
                newName = PromptRename(current)?.Trim();
            }
            catch (Exception ex)
            {
                // the command runs this fire-and-forget: say so, or a failed prompt is invisible
                Log.Warning(ex, "HistoryViewModel: the rename prompt failed");
                return false;
            }
            if (string.IsNullOrEmpty(newName) || newName == current || !_rpc.IsConnected) return false;

            try
            {
                var response = await _rpc.SendRequestAsync<HistoryActionResponse, HistoryActionRequest>(
                    MessageTypes.HistoryAction,
                    new HistoryActionRequest { Action = HistoryActions.Rename, EntryIds = new[] { entry.Id }, NewName = newName },
                    timeoutMs: 5000);
                if (response?.Success != true)
                {
                    Log.Warning("HistoryViewModel: rename failed: {Error}", response?.Error);
                    Notify("The query could not be renamed. Try again.");
                    return false;
                }
                entry.TabTitle = newName;
                await RefreshKeepingSelectionAsync();
                return true;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "HistoryViewModel: rename failed");
                Notify("The query could not be renamed. Try again.");
                return false;
            }
        }

        /// <summary>"Clear history…": after confirmation, removes every query except starred ones.</summary>
        internal async Task ClearHistoryAsync()
        {
            if (!_rpc.IsConnected) return;
            if (!ConfirmPrompt("Remove all queries except starred ones? This can't be undone.")) return;
            try
            {
                var response = await _rpc.SendRequestAsync<HistoryActionResponse, HistoryActionRequest>(
                    MessageTypes.HistoryAction, new HistoryActionRequest { Action = HistoryActions.DeleteAll }, timeoutMs: 30000);
                if (response?.Success == true) await SearchInternalAsync(resetOffset: true);
                else Log.Warning("HistoryViewModel: clear history failed: {Error}", response?.Error);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "HistoryViewModel: clear history failed");
            }
        }

        #endregion

        #region Properties

        /// <summary>Full-text search query.</summary>
        public string SearchText
        {
            get => _searchText;
            set
            {
                // Spec 040 (HIS-07): search as you type.
                if (SetField(ref _searchText, value)) ScheduleSearch();
            }
        }

        /// <summary>Selected server filter (null = all servers).</summary>
        public string? SelectedServer
        {
            get => _selectedServer;
            set => SetField(ref _selectedServer, value);
        }

        /// <summary>Selected database filter (null = all databases).</summary>
        public string? SelectedDatabase
        {
            get => _selectedDatabase;
            set => SetField(ref _selectedDatabase, value);
        }

        /// <summary>Selected status filter (null = all statuses).</summary>
        public int? SelectedStatus
        {
            get => _selectedStatus;
            set => SetField(ref _selectedStatus, value);
        }

        /// <summary>Date range lower bound (null = no lower bound).</summary>
        public DateTime? DateFrom
        {
            get => _dateFrom;
            set => SetField(ref _dateFrom, value);
        }

        /// <summary>Date range upper bound (null = no upper bound).</summary>
        public DateTime? DateTo
        {
            get => _dateTo;
            set => SetField(ref _dateTo, value);
        }

        /// <summary>When true, only show favorite entries.</summary>
        public bool FavoritesOnly
        {
            get => _favoritesOnly;
            set => SetField(ref _favoritesOnly, value);
        }

        /// <summary>Filter by open/closed tab status. Null = all, true = open, false = closed.</summary>
        public bool? IsOpenFilter
        {
            get => _isOpenFilter;
            set => SetField(ref _isOpenFilter, value);
        }

        /// <summary>
        /// True when the last search could not run because the out-of-process engine was not
        /// connected. Drives the "History unavailable" affordance so a pipe-down state is not
        /// silently indistinguishable from a genuinely empty result.
        /// </summary>
        public bool IsDisconnected
        {
            get => _isDisconnected;
            set => SetField(ref _isDisconnected, value);
        }

        /// <summary>Total number of matching entries across all pages.</summary>
        public int TotalCount
        {
            get => _totalCount;
            set
            {
                if (SetField(ref _totalCount, value))
                {
                    OnPropertyChanged(nameof(HasMoreEntries));
                }
            }
        }

        /// <summary>Whether a search request is currently in flight.</summary>
        public bool IsLoading
        {
            get => _isLoading;
            set
            {
                if (SetField(ref _isLoading, value))
                {
                    // Re-evaluate CanExecute on all commands
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        /// <summary>Whether there are more entries available beyond the loaded ones.</summary>
        /// <remarks>
        /// The engine says (<see cref="HistorySearchResponse.HasMore"/>): a CamelCase search is
        /// filtered in memory, so its pages come back short while more matches follow.
        /// </remarks>
        public bool HasMoreEntries => _hasMore ?? (_lastPageCount == _lastLimit && Entries.Count < TotalCount);

        /// <summary>Spec 040 test seam: where settings come from (grouping on/off). Production reads config.</summary>
        internal Func<Core.Config.AppSettings> SettingsProvider { get; set; } = Core.Config.ConfigManager.Load;

        /// <summary>
        /// Spec 040 (HIS-04) seam: asks the user to confirm a destructive row action; true = go
        /// ahead. Defaults to a Yes/No message box.
        /// </summary>
        internal Func<string, bool> ConfirmPrompt { get; set; } = text =>
            MessageBox.Show(text, Core.Constants.ProductName, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

        /// <summary>Count of entries in the current page that are marked as favorite.
        /// Bound to the star badge on the Starred filter tab. Refreshed after every search.</summary>
        public int StarredCount => Entries.Count(e => e.IsFavorite);

        /// <summary>Observable collection of history entries for the current page.</summary>
        public ObservableCollection<HistoryEntryDto> Entries { get; }

        /// <summary>Currently selected single entry (for single-selection actions).</summary>
        public HistoryEntryDto? SelectedEntry
        {
            get => _selectedEntry;
            set
            {
                if (!ReferenceEquals(value, _selectedEntry))
                {
                    // A version belongs to the row it was picked on. Before the change is announced: that loads the new row's versions.
                    SelectedVersion = null;
                    _versions = Array.Empty<HistoryVersionDto>();
                }
                if (SetField(ref _selectedEntry, value))
                {
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        /// <summary>
        /// Currently selected entries (for multi-selection actions like Compare and Delete).
        /// Updated by the UI control when selection changes.
        /// </summary>
        public ObservableCollection<HistoryEntryDto> SelectedEntries { get; }

        /// <summary>Distinct server names for the filter dropdown.</summary>
        public ObservableCollection<string> Servers { get; }

        /// <summary>Distinct database names for the filter dropdown.</summary>
        public ObservableCollection<string> Databases { get; }

        #endregion

        #region Commands

        /// <summary>Executes a search with current filter values, replacing existing results.</summary>
        public ICommand SearchCommand { get; }

        /// <summary>Resets all filters and re-executes the search.</summary>
        public ICommand ClearFiltersCommand { get; }

        /// <summary>Loads the next page of results, appending to existing entries.</summary>
        public ICommand LoadMoreCommand { get; }

        /// <summary>Copies the full SQL text of the selected entry to clipboard.</summary>
        public ICommand CopySqlCommand { get; }

        /// <summary>Opens the full SQL text of the selected entry in a new editor tab.</summary>
        public ICommand OpenInNewTabCommand { get; }

        /// <summary>Re-executes the selected entry's SQL in the active connection.</summary>
        public ICommand ReExecuteCommand { get; }

        /// <summary>Compares two selected entries side-by-side (requires exactly 2 selections).</summary>
        public ICommand CompareCommand { get; }

        /// <summary>Toggles the favorite flag on the selected entry.</summary>
        public ICommand ToggleFavoriteCommand { get; }

        /// <summary>Deletes the selected entries from history.</summary>
        public ICommand DeleteCommand { get; }

        /// <summary>Spec 030 T074 — removes all history older than the selected entry (favorites kept).</summary>
        public ICommand RemoveOlderThanCommand { get; }

        /// <summary>Exports history entries to a file (CSV, JSON, or SQL).</summary>
        public ICommand ExportCommand { get; }

        #endregion

        #region Public Methods

        /// <summary>
        /// Initializes the ViewModel by loading distinct servers/databases for dropdowns
        /// and performing an initial search.
        /// </summary>
        public async void InitializeAsync()
        {
            try
            {
                await LoadFilterDropdownsAsync();
                LoadRememberedAdvancedSearch(); // spec 040 (HIS-07)
                await SearchInternalAsync(resetOffset: true);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "HistoryViewModel: initialization failed");
            }
        }

        /// <summary>
        /// Called by the UI when the ListView selection changes to update SelectedEntries.
        /// </summary>
        internal void UpdateSelectedEntries(System.Collections.IList selectedItems)
        {
            SelectedEntries.Clear();
            if (selectedItems != null)
            {
                foreach (var item in selectedItems)
                {
                    if (item is HistoryEntryDto dto)
                    {
                        SelectedEntries.Add(dto);
                    }
                }
            }

            // Update SelectedEntry to the first selected item
            SelectedEntry = SelectedEntries.Count > 0 ? SelectedEntries[0] : null;
            CommandManager.InvalidateRequerySuggested();
        }

        /// <summary>
        /// Cycles the open/closed tab filter behind the toolbar's two folder toggles and
        /// re-runs the search. <paramref name="open"/> is the button that was clicked
        /// (true = "open only", false = "closed only"). Clicking the button for the state
        /// that is already active clears the filter back to "all"; clicking the other button
        /// switches straight to it. Open and closed are mutually exclusive — mirrors the
        /// Redgate SQL History behaviour (report §3 rec #1).
        /// </summary>
        public void ToggleOpenFilter(bool open)
        {
            // A search is in flight — mutating the filter now would paint the toggle active
            // without re-running the search (active-looking filter over an unfiltered list).
            // Ignore the click, like a disabled button.
            if (IsLoading) return;

            IsOpenFilter = (IsOpenFilter == open) ? (bool?)null : open;
            if (SearchCommand.CanExecute(null))
                SearchCommand.Execute(null);
        }

        #endregion

        #region Search Methods

        private async void ExecuteSearchAsync()
        {
            try
            {
                await SearchInternalAsync(resetOffset: true);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "HistoryViewModel: search failed");
            }
        }

        private async void ExecuteClearFiltersAsync()
        {
            try
            {
                Quietly(() =>
                {
                    SearchText = string.Empty;
                    SelectedServer = null;
                    SelectedDatabase = null;
                    SelectedStatus = null;
                    DateFrom = null;
                    DateTo = null;
                    FavoritesOnly = false;
                    IsOpenFilter = null;
                    AdvancedSearch.Reset();
                });
                RebuildChips();
                _pendingSearch?.Dispose();

                await SearchInternalAsync(resetOffset: true);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "HistoryViewModel: clear filters failed");
            }
        }

        private async void ExecuteLoadMoreAsync()
        {
            try
            {
                await SearchInternalAsync(resetOffset: false);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "HistoryViewModel: load more failed");
            }
        }

        /// <summary>Runs a search now (first page, or the next page) and completes when it has.</summary>
        internal Task RunSearchAsync(bool resetOffset) => SearchInternalAsync(resetOffset);

        private int _search;   // the newest search; the answer to one before it is not shown

        /// <param name="rows">How many rows a search from the start reads.</param>
        /// <param name="keep">The rows to select again, when the list has them.</param>
        private async Task SearchInternalAsync(bool resetOffset, int rows = PageSize, IReadOnlyList<HistoryEntryDto>? keep = null)
        {
            if (!_rpc.IsConnected)
            {
                Log.Debug("HistoryViewModel: engine not connected, cannot search");
                IsDisconnected = true;
                StartProbe();
                return;
            }

            StopProbe();
            IsDisconnected = false;
            IsLoading = true;
            // A recorded run refreshes the list by itself, also while the next page is being read. Both answers used to move the offset, and
            // a page was missing in the middle of the list from then on.
            var search = ++_search;
            var offset = resetOffset ? 0 : _currentOffset + PageSize;

            try
            {
                if (resetOffset) _previewCache.Clear();
                var response = await _rpc.SendRequestAsync<HistorySearchResponse, HistorySearchRequest>(
                    MessageTypes.HistorySearch, BuildSearchRequest(offset, rows), timeoutMs: 10000);
                if (search != _search) return;

                if (response.Success)
                {
                    if (resetOffset)
                    {
                        Entries.Clear();
                    }

                    var page = response.Entries ?? Array.Empty<HistoryEntryDto>();
                    foreach (var entry in page)
                    {
                        Entries.Add(entry);
                    }

                    _lastPageCount = page.Length;
                    _lastLimit = rows;
                    _currentOffset = offset + rows - PageSize;   // the next page follows the last row read
                    _hasMore = response.HasMore;
                    TotalCount = response.TotalCount;
                    OnPropertyChanged(nameof(HasMoreEntries));
                    OnPropertyChanged(nameof(StarredCount));

                    // Spec 040 (HIS-09): a new search selects its first row; a refresh keeps the
                    // selected queries (by id, or by their session when a new run replaced a row).
                    if (resetOffset)
                    {
                        var kept = (keep ?? Array.Empty<HistoryEntryDto>())
                            .Select(Refreshed).Where(e => e != null).Select(e => e!).Distinct().ToList();
                        SelectedEntry = kept.FirstOrDefault() ?? Entries.FirstOrDefault();
                        if (kept.Count > 1)
                        {
                            SelectedEntries.Clear();
                            foreach (var entry in kept) SelectedEntries.Add(entry);
                            SelectionRestored?.Invoke(kept);
                        }
                    }
                }
                else
                {
                    Log.Warning("HistoryViewModel: search returned error: {Error}", response.Error);
                }
            }
            finally
            {
                if (search == _search) IsLoading = false;
            }
        }

        /// <summary>The search box, the filters and the grouping setting as one request: the list's, and Export's.</summary>
        private HistorySearchRequest BuildSearchRequest(int offset, int limit)
        {
            // Read deduplication preference from config
            var settings = SettingsProvider();
            var deduplicate = settings.History.Deduplication;

            // Parse advanced search syntax (prefix filters, wildcards, etc.)
            var parsed = HistorySearchParser.Parse(SearchText);

            // If the search text contains prefix filters, apply them to override the UI filter fields
            var effectiveServer = SelectedServer;
            var effectiveDatabase = SelectedDatabase;
            var effectiveFavoritesOnly = FavoritesOnly;
            var effectiveSearchText = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim();

            if (parsed.HasPrefixes)
            {
                if (parsed.ServerFilter != null) effectiveServer = parsed.ServerFilter;
                if (parsed.DatabaseFilter != null) effectiveDatabase = parsed.DatabaseFilter;
                if (parsed.StarredFilter.HasValue) effectiveFavoritesOnly = parsed.StarredFilter.Value;
                // Use the SQL filter as FTS5 query if specified, otherwise use the plain text query
                effectiveSearchText = !string.IsNullOrWhiteSpace(parsed.SqlFilter)
                    ? parsed.SqlFilter
                    : (!string.IsNullOrWhiteSpace(parsed.PlainTextQuery) ? parsed.PlainTextQuery : null);
            }
            else if (parsed.CamelCaseTokens?.Count > 0)
            {
                // CamelCase tokens (e.g. "PC") were extracted and will be applied as an in-memory
                // post-filter. Do NOT pass them to FTS5 as a literal query — FTS5 would return no
                // results for "PC" when the actual matches are "ProductCategory", "price_calc", etc.
                // Use PlainTextQuery (the non-CamelCase remainder) for FTS5 so that broad results
                // are returned and the post-filter narrows them down correctly.
                effectiveSearchText = string.IsNullOrWhiteSpace(parsed.PlainTextQuery)
                    ? null
                    : parsed.PlainTextQuery.Trim();
            }

            // Determine effective open/closed filter from tab or search prefix
            bool? effectiveIsOpen = IsOpenFilter;
            if (parsed.HasPrefixes && parsed.OpenFilter.HasValue)
                effectiveIsOpen = parsed.OpenFilter.Value;

            // Extract name filter from parsed search prefixes
            string? effectiveNameFilter = null;
            if (parsed.HasPrefixes && parsed.NameFilter != null)
                effectiveNameFilter = parsed.NameFilter;

            // Spec 040 (HIS-07): path: and date:[… TO …] from the search box.
            var effectiveDateFrom = parsed.DateFrom ?? DateFrom;
            var effectiveDateTo = parsed.DateTo ?? DateTo;

            return new HistorySearchRequest
            {
                SearchText = effectiveSearchText,
                Server = effectiveServer,
                Database = effectiveDatabase,
                Status = SelectedStatus,
                DateFrom = effectiveDateFrom?.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
                DateTo = effectiveDateTo?.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
                FavoritesOnly = effectiveFavoritesOnly,
                Deduplicate = deduplicate,
                Offset = offset,
                Limit = limit,
                IsOpen = effectiveIsOpen,
                NameFilter = effectiveNameFilter,
                CamelCaseTokens = parsed.CamelCaseTokens?.ToArray(),
                PathFilter = parsed.PathFilter,
                // sql: means the SQL text only, as its help says.
                SqlOnly = parsed.HasPrefixes && !string.IsNullOrWhiteSpace(parsed.SqlFilter),
            };
        }

        private bool HasSearchOrFilter =>
            !string.IsNullOrWhiteSpace(SearchText) || !string.IsNullOrEmpty(SelectedServer) || !string.IsNullOrEmpty(SelectedDatabase)
            || SelectedStatus != null || DateFrom != null || DateTo != null || FavoritesOnly || IsOpenFilter != null;

        /// <summary>What Export writes: every run of what the list shows, with the filters typed into the search box as well.</summary>
        internal HistorySearchRequest ExportFilter() => BuildSearchRequest(0, int.MaxValue);

        private async Task LoadFilterDropdownsAsync()
        {
            await Task.CompletedTask; // Placeholder — dropdowns are populated from search results
        }

        /// <summary>
        /// Updates the filter dropdown lists based on current search results.
        /// Called after each successful search to keep dropdowns current.
        /// </summary>
        internal void RefreshDropdownsFromEntries()
        {
            var serverSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dbSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Preserve existing items
            foreach (var s in Servers) serverSet.Add(s);
            foreach (var d in Databases) dbSet.Add(d);

            // Add from current entries
            foreach (var entry in Entries)
            {
                if (!string.IsNullOrEmpty(entry.Server)) serverSet.Add(entry.Server);
                if (!string.IsNullOrEmpty(entry.Database)) dbSet.Add(entry.Database);
            }

            // Only update if changed
            if (serverSet.Count != Servers.Count)
            {
                Servers.Clear();
                foreach (var s in serverSet) Servers.Add(s);
            }

            if (dbSet.Count != Databases.Count)
            {
                Databases.Clear();
                foreach (var d in dbSet) Databases.Add(d);
            }
        }

        #endregion

        #region Action Command Implementations (US3)

        /// <summary>
        /// Sends a GetFullSql action to the engine, retrieves the full SQL text,
        /// and copies it to the clipboard.
        /// </summary>
        private async void ExecuteCopySqlAsync(HistoryEntryDto? entry)
        {
            try
            {
                if (entry != null) await CopyEntryAsync(entry);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "HistoryViewModel: copy SQL failed");
            }
        }

        /// <summary>
        /// Sends a GetFullSql action to the engine and raises OpenInNewTabRequested
        /// so the UI control can open the SQL in a new editor tab via DTE.
        /// </summary>
        private async void ExecuteOpenInNewTabAsync(HistoryEntryDto? entry)
        {
            try
            {
                if (entry != null) await OpenEntryAsync(entry);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "HistoryViewModel: open in new tab failed");
            }
        }

        /// <summary>
        /// Sends a GetFullSql action to the engine and raises ReExecuteRequested
        /// so the UI control can paste the SQL into the active editor and execute.
        /// </summary>
        private async void ExecuteReExecuteAsync(HistoryEntryDto? entry)
        {
            try
            {
                if (entry != null) await ReExecuteEntryAsync(entry);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "HistoryViewModel: re-execute failed");
            }
        }

        /// <summary>
        /// Sends a GetDiff action with two entry IDs and raises CompareRequested
        /// with the two SQL texts for side-by-side comparison.
        /// </summary>
        private async void ExecuteCompareAsync(HistoryEntryDto? row)
        {
            try
            {
                if (!_rpc.IsConnected) return;

                // One row (or a row outside a two-row selection): its previous version against its current text.
                if (SelectedEntries.Count != 2 || (row != null && !SelectedEntries.Contains(row)))
                {
                    await ComparePreviousVersionAsync(row ?? SelectedEntry);
                    return;
                }

                var first = SelectedEntries[0];
                var second = SelectedEntries[1];
                var id1 = first.Id;
                var id2 = second.Id;

                IsLoading = true;
                try
                {
                    var actionRequest = new HistoryActionRequest
                    {
                        Action = HistoryActions.GetDiff,
                        EntryIds = new[] { id1, id2 }
                    };

                    var response = await _rpc.SendRequestAsync<HistoryActionResponse, HistoryActionRequest>(
                        MessageTypes.HistoryAction, actionRequest, timeoutMs: 10000);

                    if (response.Success && response.DiffLeftSql != null && response.DiffRightSql != null)
                    {
                        ShowCompare(SideOf(first, response.DiffLeftSql), SideOf(second, response.DiffRightSql));
                    }
                    else
                    {
                        Log.Warning("HistoryViewModel: compare returned error: {Error}", response.Error);
                        var gone = response.Error?.IndexOf("not found", StringComparison.OrdinalIgnoreCase) >= 0;
                        Notify(gone ? "One of the queries is no longer in History." : CompareFailed);
                        if (gone) await RefreshKeepingSelectionAsync();
                    }
                }
                finally
                {
                    IsLoading = false;
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "HistoryViewModel: compare failed");
                Notify(CompareFailed);
            }
        }

        private const string CompareFailed = "The queries could not be compared. Try again.";

        /// <summary>One side of a comparison: the version of <paramref name="entry"/> on the screen, else its own text.</summary>
        private HistoryCompareSide SideOf(HistoryEntryDto entry, string ownText)
        {
            var version = VersionFor(entry);
            return new HistoryCompareSide(HistoryRowDisplay.DisplayNameFor(entry), RunOf(entry, version).Time, version?.SqlText ?? ownText);
        }

        /// <summary>
        /// Compares the version of a query on the screen with its newest one; when that is the newest, the version before it with it.
        /// </summary>
        private async Task ComparePreviousVersionAsync(HistoryEntryDto? entry)
        {
            if (entry == null) return;
            var (versions, own) = await ReadVersionsAsync(entry) ?? (Array.Empty<HistoryVersionDto>(), -1);
            if (versions.Length < 2)
            {
                Notify("This query has no earlier versions to compare.");
                return;
            }
            var shown = VersionFor(entry) is { } version
                ? Array.FindIndex(versions, v => HistoryEntryVersions.HashOf(v.SqlText) == HistoryEntryVersions.HashOf(version.SqlText))
                : own;
            var left = versions[shown > 0 ? shown : 1];
            var name = HistoryRowDisplay.DisplayNameFor(entry);
            ShowCompare(new HistoryCompareSide(name, left.SavedAt, left.SqlText),
                        new HistoryCompareSide(name + " (current)", versions[0].SavedAt, versions[0].SqlText));
        }

        /// <summary>
        /// Spec 040 (HIS-01, FR-010): the entry's complete text for the preview — the list rows
        /// carry only the first 500 characters. Cached per entry until the next refresh, and it
        /// does not raise <see cref="IsLoading"/>, so selecting a row never flashes the list.
        /// </summary>
        internal async Task<string?> GetPreviewTextAsync(HistoryEntryDto entry)
        {
            if (entry == null) return null;
            if (_previewCache.TryGetValue(entry.Id, out var cached)) return cached;
            if (!_rpc.IsConnected) return entry.SqlText;

            try
            {
                var response = await _rpc.SendRequestAsync<HistoryActionResponse, HistoryActionRequest>(
                    MessageTypes.HistoryAction,
                    new HistoryActionRequest { Action = HistoryActions.GetFullSql, EntryIds = new[] { entry.Id } },
                    timeoutMs: 10000);
                if (response.Success && response.FullSqlText != null)
                {
                    _previewCache[entry.Id] = response.FullSqlText;
                    return response.FullSqlText;
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "HistoryViewModel: preview text for entry {Id} failed", entry.Id);
            }
            return entry.SqlText;
        }

        /// <summary>
        /// Helper: sends a GetFullSql action and returns the full SQL text.
        /// </summary>
        private async Task<string?> GetFullSqlAsync(long entryId)
        {
            if (!_rpc.IsConnected) return null;

            IsLoading = true;
            try
            {
                var actionRequest = new HistoryActionRequest
                {
                    Action = HistoryActions.GetFullSql,
                    EntryIds = new[] { entryId }
                };

                var response = await _rpc.SendRequestAsync<HistoryActionResponse, HistoryActionRequest>(
                    MessageTypes.HistoryAction, actionRequest, timeoutMs: 10000);

                if (response.Success)
                {
                    return response.FullSqlText;
                }

                Log.Warning("HistoryViewModel: GetFullSql returned error: {Error}", response.Error);
                return null;
            }
            finally
            {
                IsLoading = false;
            }
        }

        #endregion

        #region Action Command Implementations (US9)

        private async void ExecuteToggleFavoriteAsync(HistoryEntryDto? entry)
        {
            try
            {
                if (entry != null) await ToggleFavoriteEntryAsync(entry);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "HistoryViewModel: toggle favorite failed");
            }
        }

        /// <summary>
        /// Spec 040 (HIS-04, FR-014): stars or un-stars the row's query. With grouping on, the whole
        /// grouped query (every run) changes, so the star stays after the next run; the row takes
        /// the state the engine returns.
        /// </summary>
        internal async Task ToggleFavoriteEntryAsync(HistoryEntryDto entry)
        {
            if (entry == null || !_rpc.IsConnected) return;

            IsLoading = true;
            try
            {
                var response = await _rpc.SendRequestAsync<HistoryActionResponse, HistoryActionRequest>(
                    MessageTypes.HistoryAction,
                    new HistoryActionRequest
                    {
                        Action = HistoryActions.ToggleFavorite,
                        EntryIds = new[] { entry.Id },
                        GroupScope = GroupingOn() ? true : (bool?)null,
                    },
                    timeoutMs: 10000);

                if (response.Success)
                {
                    entry.IsFavorite = response.IsFavorite ?? !entry.IsFavorite;
                    await RefreshKeepingSelectionAsync();
                }
                else
                {
                    Log.Warning("HistoryViewModel: ToggleFavorite returned error: {Error}", response.Error);
                }
            }
            finally
            {
                IsLoading = false;
            }
        }

        /// <summary>
        /// What Delete removes: every selected row when several are selected and the command comes
        /// from the keyboard or from one of them; otherwise the row it was invoked on (a row's own
        /// menu acts on its own row, HIS-04).
        /// </summary>
        internal IReadOnlyList<HistoryEntryDto> DeleteTargets(HistoryEntryDto? row)
        {
            var selected = SelectedEntries.ToList();
            if (row == null)
                return selected.Count > 0 ? selected
                    : SelectedEntry != null ? new[] { SelectedEntry } : Array.Empty<HistoryEntryDto>();
            return selected.Count > 1 && selected.Contains(row) ? selected : new[] { row };
        }

        private async void ExecuteDeleteAsync(IReadOnlyList<HistoryEntryDto> entries)
        {
            try
            {
                if (entries.Count > 0) await DeleteEntriesAsync(entries);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "HistoryViewModel: delete failed");
            }
        }

        /// <summary>
        /// Spec 040 (HIS-04, FR-014): removes the row's query after confirmation. With grouping on,
        /// that is the whole grouped query — every run, its versions and its session — so nothing
        /// of it reappears on the next refresh.
        /// </summary>
        internal Task DeleteEntryAsync(HistoryEntryDto entry) =>
            entry == null ? Task.CompletedTask : DeleteEntriesAsync(new[] { entry });

        private void NotifyGone(int count) =>
            Notify(count == 1 ? "This query is no longer in History." : "These queries are no longer in History.");

        private bool _deleting;

        /// <summary>Removes <paramref name="entries"/> (each with its group's runs) after asking once.</summary>
        internal async Task DeleteEntriesAsync(IReadOnlyList<HistoryEntryDto> entries)
        {
            if (entries == null || entries.Count == 0 || !_rpc.IsConnected || _deleting) return;
            _deleting = true;
            try
            {
                var question = entries.Count == 1
                    ? $"Remove '{HistoryRowDisplay.DisplayNameFor(entries[0])}' and its history?"
                    : $"Remove {entries.Count} queries and their history?";
                var goes = await CountDeletionAsync(entries);
                if (goes?.VersionCount == 0)
                {
                    NotifyGone(entries.Count);
                    await RefreshKeepingSelectionAsync();
                    return;
                }
                var again = string.Empty;
                while (true)
                {
                    if (!ConfirmPrompt(again + question + " " + HistoryDeletionText.For(entries.Count, goes?.RunCount, goes?.VersionCount, "removed"))) return;
                    // A run recorded while the question was open goes too. More than the question named is asked about again.
                    var now = goes == null ? null : await CountDeletionAsync(entries);
                    if (now == null || !(now.RunCount > goes!.RunCount || now.VersionCount > goes.VersionCount)) break;
                    goes = now;
                    again = entries.Count == 1 ? "This query ran again meanwhile. " : "Some of these queries ran again meanwhile. ";
                }

                IsLoading = true;
                var response = await _rpc.SendRequestAsync<HistoryActionResponse, HistoryActionRequest>(
                    MessageTypes.HistoryAction,
                    new HistoryActionRequest
                    {
                        Action = HistoryActions.Delete,
                        EntryIds = entries.Select(e => e.Id).ToArray(),
                        GroupScope = GroupingOn() ? true : (bool?)null,
                    },
                    timeoutMs: 10000);

                if (response.Success)
                {
                    Log.Information("HistoryViewModel: deleted {Count} entries", response.DeletedCount);
                    if (response.DeletedCount == 0) NotifyGone(entries.Count);   // deleted elsewhere while the question was open
                    await RefreshKeepingSelectionAsync();
                }
                else
                {
                    Log.Warning("HistoryViewModel: Delete returned error: {Error}", response.Error);
                    Notify(entries.Count == 1 ? "The query could not be removed. Try again." : "The queries could not be removed. Try again.");
                }
            }
            finally
            {
                IsLoading = false;
                _deleting = false;
            }
        }

        /// <summary>
        /// How much a deletion of <paramref name="entries"/> takes (UI test 2026-12-29, HS-3). The engine counts now: an entry's own number is the
        /// runs that match the search, and it may have run again since the list was read. Null when it cannot say (an older one).
        /// </summary>
        private async Task<HistoryActionResponse?> CountDeletionAsync(IReadOnlyList<HistoryEntryDto> entries)
        {
            try
            {
                return await _rpc.SendRequestAsync<HistoryActionResponse, HistoryActionRequest>(
                    MessageTypes.HistoryAction,
                    new HistoryActionRequest
                    {
                        Action = HistoryActions.CountDeletion,
                        EntryIds = entries.Select(e => e.Id).ToArray(),
                        GroupScope = GroupingOn() ? true : (bool?)null,
                    },
                    timeoutMs: 3000);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "HistoryViewModel: could not count what a deletion takes");
                return null;
            }
        }

        /// <summary>Whether History shows one row per query (the "Group repeated runs" setting).</summary>
        private bool GroupingOn()
        {
            try { return SettingsProvider().History.Deduplication; }
            catch (Exception) { return true; }
        }

        /// <summary>
        /// Spec 030 T074 (FR-041) — removes every history entry older than the selected one
        /// (favorites kept; the selected entry itself is kept). Prompts for confirmation first.
        /// </summary>
        private async void ExecuteRemoveOlderThanAsync(HistoryEntryDto? entry)
        {
            try
            {
                if (entry != null) await RemoveOlderThanAsync(entry);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "HistoryViewModel: remove older than failed");
            }
        }

        /// <summary>
        /// Spec 040 (HIS-12): "Remove queries older than this…" on a row, with the row's time in
        /// the confirmation.
        /// </summary>
        internal async Task RemoveOlderThanAsync(HistoryEntryDto entry)
        {
            if (!_rpc.IsConnected || _removingOlder) return;
            _removingOlder = true;
            try
            {
                // UI test 2026-12-29, HS-2: with grouping whole queries go, those that last ran before this one; it and newer ones keep all
                // their versions. Without it a row is a run, and runs go.
                var grouping = GroupingOn();
                var counted = await OlderAsync(HistoryActions.CountOlder, entry, grouping, timeoutMs: 3000);
                if (counted?.Error == HistoryActions.NotFound)
                {
                    NotifyGone(1);
                    await RefreshKeepingSelectionAsync();
                    return;
                }
                var older = counted?.Success == true ? counted.EntryCount : null;
                if (older == 0)
                {
                    Notify($"There are no older {(grouping ? "queries" : "runs")} to remove. Starred queries are kept.");
                    return;
                }

                var when = DateTime.TryParse(entry.ExecutedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
                    ? HistoryTimeFormat.Absolute(at.ToLocalTime())
                    : entry.ExecutedAt;
                var what = !grouping ? older is { } runs ? $"Remove the {Count(runs, "run", "runs")} before {when}?" : $"Remove all runs before {when}?"
                    : older is { } n ? $"Remove the {Count(n, "query", "queries")} that last ran before {when}, with all {(n == 1 ? "its" : "their")} runs and versions?"
                    : $"Remove what is older than {when}?";
                var hidden = HasSearchOrFilter ? " Queries that the search or the filters hide are removed too." : string.Empty;
                // An older engine removes single runs in any case.
                var unknown = grouping && older == null ? " How many queries go is not known, and this one and newer ones can lose earlier runs and versions." : string.Empty;
                if (!ConfirmPrompt($"{what} Starred queries are kept.{hidden}{unknown} This can't be undone.")) return;

                IsLoading = true;
                var removed = await OlderAsync(HistoryActions.RemoveOlderThan, entry, grouping, timeoutMs: 10000);
                if (removed?.Success == true)
                {
                    Log.Information("HistoryViewModel: RemoveOlderThan removed {Count} runs", removed.DeletedCount);
                    Notify(removed.EntryCount is { } entries ? $"Removed {Count(entries, "older query", "older queries")}." : $"Removed {Count(removed.DeletedCount, "older run", "older runs")}.");
                }
                else if (removed?.Error == HistoryActions.NotFound) NotifyGone(1);
                else Notify("The engine did not confirm the removal. Check the list and try again.");
                await RefreshKeepingSelectionAsync();
            }
            finally
            {
                IsLoading = false;
                _removingOlder = false;
            }
        }

        private bool _removingOlder;

        private static string Count(int n, string one, string many) => $"{n:N0} {(n == 1 ? one : many)}";

        /// <summary>Counts or removes what is older than <paramref name="entry"/>; null when the engine did not answer.</summary>
        private async Task<HistoryActionResponse?> OlderAsync(int action, HistoryEntryDto entry, bool grouping, int timeoutMs)
        {
            try
            {
                return await _rpc.SendRequestAsync<HistoryActionResponse, HistoryActionRequest>(MessageTypes.HistoryAction,
                    new HistoryActionRequest { Action = action, EntryIds = new[] { entry.Id }, KeepFavorites = true, GroupScope = grouping ? true : (bool?)null },
                    timeoutMs: timeoutMs);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "HistoryViewModel: history action {Action} had no answer", action);
                return null;
            }
        }

        /// <summary>
        /// Shows a SaveFileDialog and exports history entries in the chosen format.
        /// The export uses the current filter criteria to select entries.
        /// </summary>
        private async void ExecuteExportAsync()
        {
            try
            {
                if (!_rpc.IsConnected) return;

                // Show SaveFileDialog (must be on UI thread — we are, since this is a command handler)
                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "Export SQL History",
                    Filter = "CSV files (*.csv)|*.csv|JSON files (*.json)|*.json|SQL files (*.sql)|*.sql",
                    DefaultExt = ".csv",
                    FileName = "sql-history-export"
                };

                if (dialog.ShowDialog() != true)
                    return;

                // Determine export format from filter index
                int exportFormat;
                switch (dialog.FilterIndex)
                {
                    case 2: exportFormat = 1; break; // JSON
                    case 3: exportFormat = 2; break; // SQL
                    default: exportFormat = 0; break; // CSV
                }

                IsLoading = true;
                try
                {
                    var actionRequest = new HistoryActionRequest
                    {
                        Action = HistoryActions.Export,
                        ExportFormat = exportFormat,
                        ExportPath = dialog.FileName,
                        Filter = ExportFilter()
                    };

                    var response = await _rpc.SendRequestAsync<HistoryActionResponse, HistoryActionRequest>(
                        MessageTypes.HistoryAction, actionRequest, timeoutMs: 60000);

                    if (response.Success)
                    {
                        Log.Information("HistoryViewModel: exported history to {Path}", response.ExportPath);
                        MessageBox.Show(
                            $"History exported successfully to:\n{response.ExportPath}",
                            "Export Complete",
                            MessageBoxButton.OK,
                            MessageBoxImage.Information);
                    }
                    else
                    {
                        Log.Warning("HistoryViewModel: Export returned error: {Error}", response.Error);
                        MessageBox.Show(
                            $"Export failed: {response.Error}",
                            "Export Error",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                }
                finally
                {
                    IsLoading = false;
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "HistoryViewModel: export failed");
            }
        }

        #endregion

        #region INotifyPropertyChanged

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        #endregion
    }

    /// <summary>
    /// Lightweight ICommand implementation for MVVM command binding.
    /// </summary>
    internal class RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
        : ICommand
    {
        private readonly Action<object?> _execute = execute ?? throw new ArgumentNullException(nameof(execute));

        public bool CanExecute(object? parameter)
        {
            return canExecute?.Invoke(parameter) ?? true;
        }

        public void Execute(object? parameter)
        {
            _execute(parameter);
        }

        public event EventHandler? CanExecuteChanged
        {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }
    }
}
