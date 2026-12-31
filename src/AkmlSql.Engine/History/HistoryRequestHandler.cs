using System.Globalization;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Models.History;
using MessagePack;
using Serilog;

namespace AkmlSql.Engine.History;

/// <summary>
/// Handles MessageType 40 (HistoryRecord) and MessageType 41 (HistorySearch) requests from the shell.
/// Deserializes requests, delegates to the SQLite history database, and returns responses.
/// <para>
/// Spec 048 (T091, research R16): with <paramref name="scopes"/>, a request that has a Team scope uses the Team store's
/// history database instead: a record is stamped with the caller, a search lists only the caller's rows (or, with
/// <c>activity.review</c>, the <c>ForUserId</c> user's, read-only and audited), and an action whose entries are not all the
/// caller's is refused whole — except a read by a reviewer. Without a scope (the named pipe, a browser before Team mode was
/// ever on) nothing changes.
/// </para>
/// </summary>
public class HistoryRequestHandler(HistoryDatabase database, IHistoryScopes? scopes = null)
{
    private readonly HistoryDatabase _database = database ?? throw new ArgumentNullException(nameof(database));
    private readonly IHistoryScopes? _scopes = scopes;

    private async Task<HistoryCallerScope?> ScopeAsync() =>
        _scopes == null ? null : await _scopes.ResolveAsync().ConfigureAwait(false);

    /// <summary>The actions that only read; a reviewer may run them on another user's entries.</summary>
    private static bool IsRead(int action) => action is HistoryActions.GetFullSql or HistoryActions.GetEntries
        or HistoryActions.GetDiff or HistoryActions.GetVersions or HistoryActions.GetFilterValues;

    /// <summary>
    /// The database a Team-scoped action runs on, or why it is refused: every entry it names must be the caller's; a reviewer's
    /// read of one other user's entries runs on that user's rows and is audited; Export and ReconcileOpen are for SSMS.
    /// </summary>
    private async Task<(HistoryDatabase? Database, string? Refusal)> ScopeActionAsync(HistoryCallerScope scope, HistoryActionRequest request)
    {
        if (request.Action is HistoryActions.Export or HistoryActions.ReconcileOpen) return (null, HistoryTeamTexts.NotFromBrowser);
        var ids = request.EntryIds ?? Array.Empty<long>();
        if (await scope.Database.OwnsAllAsync(ids, scope.UserId).ConfigureAwait(false))
            return (scope.Database.ForUser(scope.UserId), null);
        // HS-3: none of the entries is the caller's: a deletion would take 0 runs and 0 versions, as when they are gone. Whether they
        // are somebody else's is not said; only a reviewer, who may read them, is told that they are read-only.
        var owners = await scope.Database.OwnersOfAsync(ids).ConfigureAwait(false);
        if (request.Action == HistoryActions.CountDeletion && (scope.CanReview ? owners.Count == 0 : !owners.Contains(scope.UserId)))
            return (scope.Database.ForUser(scope.UserId), null);
        if (!scope.CanReview) return (null, HistoryTeamTexts.NotFound);
        if (owners.Count != 1 || !await scope.Database.OwnsAllAsync(ids, owners[0]).ConfigureAwait(false))
            return (null, HistoryTeamTexts.NotFound);
        if (!IsRead(request.Action)) return (null, HistoryTeamTexts.ReviewReadOnly);
        _scopes!.AuditReview(scope.UserId, owners[0]);
        return (scope.Database.ForUser(owners[0]), null);
    }

    /// <summary>
    /// Handles a HistoryRecord RPC request. Inserts the execution record into the
    /// history database and returns a <see cref="HistoryRecordResponse"/>.
    /// </summary>
    public async Task<RpcMessage?> HandleRecordAsync(RpcMessage request)
    {
        try
        {
            if (request.Payload == null)
            {
                return CreateRecordResponse(request.RequestId, new HistoryRecordResponse
                {
                    Success = false,
                    Error = "Payload required"
                });
            }

            var recordRequest = MessagePackSerializer.Deserialize<HistoryRecordRequest>(request.Payload);

            // Spec 048: the engine stamps the caller; the browser never names a user.
            var scope = await ScopeAsync();
            var db = scope == null ? _database : scope.Database.ForUser(scope.UserId);
            var entryId = await db.InsertEntryAsync(
                recordRequest.SqlText,
                recordRequest.Truncated,
                recordRequest.Server,
                recordRequest.Database,
                recordRequest.Username,
                recordRequest.DurationMs,
                recordRequest.RowCount,
                // Spec 040 (HIS-14): a draft is stored as "not executed" and never counted as a run.
                recordRequest.IsDraft ? (int)Core.Models.History.ExecutionStatus.NotExecuted : recordRequest.Status,
                recordRequest.ErrorMessage,
                recordRequest.Source,
                recordRequest.TabTitle,
                sessionKey: recordRequest.SessionKey,
                kind: recordRequest.Kind);

            Log.Debug("History record saved: EntryId={EntryId}, Server={Server}, Database={Database}",
                entryId, recordRequest.Server, recordRequest.Database);

            // If RequestId is 0, this was a fire-and-forget notification — no response needed
            if (request.RequestId == 0)
            {
                return null;
            }

            return CreateRecordResponse(request.RequestId, new HistoryRecordResponse
            {
                Success = true,
                EntryId = entryId
            });
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to record history entry");

            // If fire-and-forget, silently fail
            if (request.RequestId == 0)
            {
                return null;
            }

            return CreateRecordResponse(request.RequestId, new HistoryRecordResponse
            {
                Success = false,
                Error = ex.Message
            });
        }
    }

    /// <summary>
    /// Handles a HistorySearch RPC request. Deserializes the search request, converts
    /// it to a <see cref="HistoryFilter"/>, executes the search, and returns the results.
    /// </summary>
    public async Task<RpcMessage?> HandleSearchAsync(RpcMessage request)
    {
        try
        {
            if (request.Payload == null)
            {
                return CreateSearchResponse(request.RequestId, new HistorySearchResponse
                {
                    Success = false,
                    Error = "Payload required"
                });
            }

            var searchRequest = MessagePackSerializer.Deserialize<HistorySearchRequest>(request.Payload);

            var filter = FilterOf(searchRequest);

            // Spec 048 (FR-043): the caller's own rows, or with activity.review another user's, read-only and audited.
            var db = _database;
            if (await ScopeAsync() is { } scope)
            {
                var target = string.IsNullOrEmpty(searchRequest.ForUserId) ? scope.UserId : searchRequest.ForUserId!;
                if (!string.Equals(target, scope.UserId, StringComparison.Ordinal))
                {
                    if (!scope.CanReview)
                    {
                        return CreateSearchResponse(request.RequestId, new HistorySearchResponse
                        {
                            Success = false,
                            Error = HistoryTeamTexts.ReviewNotAllowed
                        });
                    }
                    _scopes!.AuditReview(scope.UserId, target);
                }
                db = scope.Database.ForUser(target);
            }

            var (entries, totalCount, hasMore) = await db.SearchPageAsync(filter);

            Log.Debug("History search: {Count} results returned (total={Total}), SearchText={Search}, Server={Server}",
                entries.Count, totalCount, searchRequest.SearchText, searchRequest.Server);

            return CreateSearchResponse(request.RequestId, new HistorySearchResponse
            {
                Success = true,
                Entries = entries.ToArray(),
                TotalCount = totalCount,
                HasMore = hasMore,
            });
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to execute history search");

            return CreateSearchResponse(request.RequestId, new HistorySearchResponse
            {
                Success = false,
                Error = ex.Message
            });
        }
    }

    /// <summary>
    /// Handles a HistoryAction RPC request (MessageType 42). Dispatches on the Action field:
    /// GetFullSql(0), ToggleFavorite(1), Delete(2), Export(3), GetDiff(4), DeleteAll(5).
    /// </summary>
    public async Task<RpcMessage?> HandleActionAsync(RpcMessage request)
    {
        try
        {
            if (request.Payload == null)
            {
                return CreateActionResponse(request.RequestId, new HistoryActionResponse
                {
                    Success = false,
                    Error = "Payload required"
                });
            }

            var actionRequest = MessagePackSerializer.Deserialize<HistoryActionRequest>(request.Payload);

            var db = _database;
            if (await ScopeAsync() is { } scope)
            {
                var (scoped, refusal) = await ScopeActionAsync(scope, actionRequest);
                if (refusal != null)
                {
                    return CreateActionResponse(request.RequestId, new HistoryActionResponse
                    {
                        Success = false,
                        Error = refusal
                    });
                }
                db = scoped!;
            }

            switch (actionRequest.Action)
            {
                case HistoryActions.GetFullSql:
                {
                    if (actionRequest.EntryIds.Length == 0)
                    {
                        return CreateActionResponse(request.RequestId, new HistoryActionResponse
                        {
                            Success = false,
                            Error = "EntryIds required for GetFullSql"
                        });
                    }

                    var fullSql = await db.GetFullSqlAsync(actionRequest.EntryIds[0]);
                    return CreateActionResponse(request.RequestId, new HistoryActionResponse
                    {
                        Success = fullSql != null,
                        FullSqlText = fullSql,
                        Error = fullSql == null ? HistoryActions.NotFound : null
                    });
                }

                case HistoryActions.GetEntries:
                {
                    // Spec 040 (HIS-14): restore on start reopens these.
                    var entries = await db.GetEntriesAsync(actionRequest.EntryIds ?? Array.Empty<long>());
                    return CreateActionResponse(request.RequestId, new HistoryActionResponse
                    {
                        Success = true,
                        Entries = entries.ToArray()
                    });
                }

                case HistoryActions.GetDiff:
                {
                    if (actionRequest.EntryIds.Length < 2)
                    {
                        return CreateActionResponse(request.RequestId, new HistoryActionResponse
                        {
                            Success = false,
                            Error = "Exactly 2 EntryIds required for GetDiff"
                        });
                    }

                    var (sql1, sql2) = await db.GetEntriesForDiffAsync(
                        actionRequest.EntryIds[0], actionRequest.EntryIds[1]);
                    return CreateActionResponse(request.RequestId, new HistoryActionResponse
                    {
                        Success = sql1 != null && sql2 != null,
                        DiffLeftSql = sql1,
                        DiffRightSql = sql2,
                        Error = (sql1 == null || sql2 == null) ? "One or both entries not found" : null
                    });
                }

                case HistoryActions.ToggleFavorite:
                {
                    if (actionRequest.EntryIds.Length == 0)
                    {
                        return CreateActionResponse(request.RequestId, new HistoryActionResponse
                        {
                            Success = false,
                            Error = "EntryIds required for ToggleFavorite"
                        });
                    }

                    // Spec 040 (HIS-04): GroupScope stars the whole grouped query.
                    var isFavorite = actionRequest.GroupScope == true
                        ? await db.ToggleFavoriteGroupAsync(actionRequest.EntryIds[0])
                        : await db.ToggleFavoriteAsync(actionRequest.EntryIds[0]);
                    return CreateActionResponse(request.RequestId, new HistoryActionResponse
                    {
                        Success = true,
                        IsFavorite = isFavorite
                    });
                }

                case HistoryActions.Delete:
                {
                    if (actionRequest.EntryIds.Length == 0)
                    {
                        return CreateActionResponse(request.RequestId, new HistoryActionResponse
                        {
                            Success = false,
                            Error = "EntryIds required for Delete"
                        });
                    }

                    // Spec 040 (HIS-04): GroupScope deletes the whole grouped query of each id
                    // (several when the user selected several rows).
                    var deletedCount = actionRequest.GroupScope == true
                        ? await db.DeleteGroupsAsync(actionRequest.EntryIds)
                        : await db.DeleteEntriesAsync(actionRequest.EntryIds);
                    return CreateActionResponse(request.RequestId, new HistoryActionResponse
                    {
                        Success = true,
                        DeletedCount = deletedCount
                    });
                }

                case HistoryActions.CountDeletion:
                {
                    var (runs, count) = await db.CountDeletionAsync(actionRequest.EntryIds ?? Array.Empty<long>(), actionRequest.GroupScope == true);
                    return CreateActionResponse(request.RequestId, new HistoryActionResponse
                    {
                        Success = true,
                        RunCount = runs,
                        VersionCount = count
                    });
                }

                case HistoryActions.DeleteAll:
                {
                    await db.DeleteAllNonFavoriteAsync();
                    return CreateActionResponse(request.RequestId, new HistoryActionResponse
                    {
                        Success = true
                    });
                }

                case HistoryActions.CountOlder:
                {
                    var older = actionRequest.EntryIds.Length == 0
                        ? null
                        : await db.CountOlderAsync(actionRequest.EntryIds[0], actionRequest.KeepFavorites ?? true, actionRequest.GroupScope == true);
                    return CreateActionResponse(request.RequestId, new HistoryActionResponse
                    {
                        Success = older != null,
                        EntryCount = older,
                        Error = older == null ? HistoryActions.NotFound : null
                    });
                }

                case HistoryActions.RemoveOlderThan:
                {
                    if (actionRequest.EntryIds.Length == 0)
                    {
                        return CreateActionResponse(request.RequestId, new HistoryActionResponse
                        {
                            Success = false,
                            Error = "EntryIds required for RemoveOlderThan"
                        });
                    }

                    // HS-2: GroupScope removes whole entries of the list; without it (an earlier page, SSMS without grouping) single runs.
                    if (actionRequest.GroupScope == true)
                    {
                        var older = await db.DeleteRowsOlderThanAsync(actionRequest.EntryIds[0], actionRequest.KeepFavorites ?? true);
                        return CreateActionResponse(request.RequestId, new HistoryActionResponse
                        {
                            Success = older != null,
                            DeletedCount = older?.Runs ?? 0,
                            EntryCount = older?.Rows,
                            Error = older == null ? HistoryActions.NotFound : null
                        });
                    }

                    var removed = await db.DeleteEntriesOlderThanAsync(
                        actionRequest.EntryIds[0], actionRequest.KeepFavorites ?? true);
                    return CreateActionResponse(request.RequestId, new HistoryActionResponse
                    {
                        Success = true,
                        DeletedCount = removed
                    });
                }

                case HistoryActions.Export:
                {
                    if (string.IsNullOrEmpty(actionRequest.ExportPath))
                    {
                        return CreateActionResponse(request.RequestId, new HistoryActionResponse
                        {
                            Success = false,
                            Error = "ExportPath required for Export"
                        });
                    }

                    if (!actionRequest.ExportFormat.HasValue)
                    {
                        return CreateActionResponse(request.RequestId, new HistoryActionResponse
                        {
                            Success = false,
                            Error = "ExportFormat required for Export"
                        });
                    }

                    // Validate export path is absolute
                    if (!Path.IsPathRooted(actionRequest.ExportPath))
                    {
                        return CreateActionResponse(request.RequestId, new HistoryActionResponse
                        {
                            Success = false,
                            Error = "ExportPath must be an absolute path"
                        });
                    }

                    // Canonicalize and validate the path
                    var canonicalPath = Path.GetFullPath(actionRequest.ExportPath);

                    var filter = actionRequest.Filter == null ? new HistoryFilter() : FilterOf(actionRequest.Filter);

                    var exportFormat = (ExportFormat)actionRequest.ExportFormat.Value;
                    await db.ExportAsync(filter, exportFormat, canonicalPath);

                    return CreateActionResponse(request.RequestId, new HistoryActionResponse
                    {
                        Success = true,
                        ExportPath = canonicalPath
                    });
                }

                case HistoryActions.Rename:
                {
                    if (actionRequest.EntryIds.Length == 0)
                    {
                        return CreateActionResponse(request.RequestId, new HistoryActionResponse
                        {
                            Success = false,
                            Error = "EntryIds required for Rename"
                        });
                    }

                    if (string.IsNullOrEmpty(actionRequest.NewName))
                    {
                        return CreateActionResponse(request.RequestId, new HistoryActionResponse
                        {
                            Success = false,
                            Error = "NewName required for Rename"
                        });
                    }

                    await db.UpdateTabTitleAsync(actionRequest.EntryIds[0], actionRequest.NewName);
                    return CreateActionResponse(request.RequestId, new HistoryActionResponse
                    {
                        Success = true
                    });
                }

                case HistoryActions.GetVersions:
                {
                    if (actionRequest.EntryIds.Length == 0)
                    {
                        return CreateActionResponse(request.RequestId, new HistoryActionResponse
                        {
                            Success = false,
                            Error = "EntryIds required for GetVersions"
                        });
                    }

                    // Spec 040 (HIS-04): GroupScope lists the grouped query's runs and snapshots,
                    // each with the server and database it ran on (HIS-12).
                    var versions = actionRequest.GroupScope == true
                        ? (await db.GetVersionsForGroupAsync(actionRequest.EntryIds[0]))
                            .Select(v => new HistoryVersionDto { Id = v.Id, SqlText = v.SqlText, SavedAt = v.SavedAt, Server = v.Server, Database = v.Database, Kind = (int)v.Kind, IsEntry = v.IsEntry })
                        : (await db.GetVersionsAsync(actionRequest.EntryIds[0]))
                            .Select(v => new HistoryVersionDto { Id = v.Id, SqlText = v.SqlText, SavedAt = v.SavedAt });
                    return CreateActionResponse(request.RequestId, new HistoryActionResponse
                    {
                        Success = true,
                        Versions = versions.ToArray()
                    });
                }

                case HistoryActions.SetOpenStatus:
                {
                    // Spec 040 (HIS-02): by session key and owning shell — every run of the query.
                    if (!string.IsNullOrEmpty(actionRequest.SessionKey) && actionRequest.OwnerPid.HasValue
                        && actionRequest.IsOpen.HasValue)
                    {
                        await db.SetOpenStatusBySessionAsync(
                            actionRequest.SessionKey!, actionRequest.IsOpen.Value, actionRequest.OwnerPid.Value);
                        return CreateActionResponse(request.RequestId, new HistoryActionResponse
                        {
                            Success = true
                        });
                    }

                    if (actionRequest.EntryIds.Length == 0 || !actionRequest.IsOpen.HasValue)
                    {
                        return CreateActionResponse(request.RequestId, new HistoryActionResponse
                        {
                            Success = false,
                            Error = "EntryIds and IsOpen required for SetOpenStatus"
                        });
                    }

                    await db.SetOpenStatusAsync(actionRequest.EntryIds, actionRequest.IsOpen.Value);
                    return CreateActionResponse(request.RequestId, new HistoryActionResponse
                    {
                        Success = true
                    });
                }

                case HistoryActions.SaveVersion:
                {
                    if (string.IsNullOrEmpty(actionRequest.NewName) || string.IsNullOrEmpty(actionRequest.SqlText))
                    {
                        return CreateActionResponse(request.RequestId, new HistoryActionResponse
                        {
                            Success = false,
                            Error = "NewName (source path) and SqlText required for SaveVersion"
                        });
                    }

                    var saved = await db.SaveVersionBySourceAsync(
                        actionRequest.NewName, actionRequest.SqlText, actionRequest.SessionKey);
                    return CreateActionResponse(request.RequestId, new HistoryActionResponse
                    {
                        Success = saved
                    });
                }

                case HistoryActions.GetFilterValues:
                {
                    // Spec 040 (HIS-07): the lists behind the filter menu.
                    var (servers, databases) = await db.GetFilterValuesAsync();
                    return CreateActionResponse(request.RequestId, new HistoryActionResponse
                    {
                        Success = true,
                        Servers = servers.ToArray(),
                        Databases = databases.ToArray(),
                    });
                }

                case HistoryActions.ReconcileOpen:
                {
                    // Spec 040 (HIS-02): sent once by a shell after the engine connects.
                    if (!actionRequest.OwnerPid.HasValue)
                    {
                        return CreateActionResponse(request.RequestId, new HistoryActionResponse
                        {
                            Success = false,
                            Error = "OwnerPid required for ReconcileOpen"
                        });
                    }

                    var restorable = await db.ReconcileOpenAsync(
                        actionRequest.OwnerPid.Value, actionRequest.OpenSessionKeys ?? Array.Empty<string>());
                    return CreateActionResponse(request.RequestId, new HistoryActionResponse
                    {
                        Success = true,
                        RestorableEntryIds = restorable
                    });
                }

                default:
                    return CreateActionResponse(request.RequestId, new HistoryActionResponse
                    {
                        Success = false,
                        Error = $"Unknown action: {actionRequest.Action}"
                    });
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to handle history action");
            return CreateActionResponse(request.RequestId, new HistoryActionResponse
            {
                Success = false,
                Error = ex.Message
            });
        }
    }

    /// <summary>
    /// Legacy HandleAsync method — delegates to HandleRecordAsync for backward compatibility.
    /// </summary>
    public Task<RpcMessage?> HandleAsync(RpcMessage request)
    {
        return HandleRecordAsync(request);
    }

    private static RpcMessage CreateRecordResponse(int requestId, HistoryRecordResponse response)
    {
        return new RpcMessage
        {
            MessageType = MessageTypes.HistoryRecordResult,
            RequestId = requestId,
            Payload = MessagePackSerializer.Serialize(response)
        };
    }

    private static RpcMessage CreateSearchResponse(int requestId, HistorySearchResponse response)
    {
        return new RpcMessage
        {
            MessageType = MessageTypes.HistorySearchResult,
            RequestId = requestId,
            Payload = MessagePackSerializer.Serialize(response)
        };
    }

    private static RpcMessage CreateActionResponse(int requestId, HistoryActionResponse response)
    {
        return new RpcMessage
        {
            MessageType = MessageTypes.HistoryActionResult,
            RequestId = requestId,
            Payload = MessagePackSerializer.Serialize(response)
        };
    }

    private static HistoryFilter FilterOf(HistorySearchRequest f)
    {
        var filter = new HistoryFilter
        {
            SearchText = f.SearchText,
            Server = f.Server,
            Database = f.Database,
            Status = f.Status,
            FavoritesOnly = f.FavoritesOnly,
            Deduplicate = f.Deduplicate,
            Offset = f.Offset,
            Limit = f.Limit > 0 ? f.Limit : 100,
            IsOpen = f.IsOpen,
            NameFilter = f.NameFilter,
            CamelCaseTokens = f.CamelCaseTokens,
            PathFilter = f.PathFilter,
            SqlOnly = f.SqlOnly,
            Kind = f.Kind
        };

        // ISO 8601 date strings
        if (!string.IsNullOrEmpty(f.DateFrom) &&
            DateTime.TryParse(f.DateFrom, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var dateFrom))
        {
            filter.DateFrom = dateFrom;
        }

        if (!string.IsNullOrEmpty(f.DateTo) &&
            DateTime.TryParse(f.DateTo, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var dateTo))
        {
            filter.DateTo = dateTo;
        }

        return filter;
    }
}
