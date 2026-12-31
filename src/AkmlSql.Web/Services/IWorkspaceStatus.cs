using System;
using System.Linq;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Web.Services;

/// <summary>Where the last (or current) execution stands.</summary>
public enum ExecutionPhase
{
    Idle,
    Running,
    Succeeded,
    Failed,

    /// <summary>The user cancelled the run (<see cref="ExecuteStatus.Cancelled"/>): not a failure of the script.</summary>
    Cancelled,
}

/// <summary>
/// Spec 041 (research R41, X8) — the one place the editor page reports what is happening, read by the
/// results pane's running indicator and the status bar's segments (FR-027, FR-083): the execution phase
/// and outcome, rows and time, the caret and the last action's message. Replaces the
/// editor toolbar's free-text status line for execution.
/// </summary>
public interface IWorkspaceStatus
{
    ExecutionPhase Phase { get; }

    /// <summary>When the current or last execution began; null before the first.</summary>
    DateTimeOffset? StartedAt { get; }

    /// <summary>While running: time since <see cref="StartedAt"/>, counting up. Afterwards: the
    /// engine's elapsed time (or the time to failure).</summary>
    long ElapsedMs { get; }

    /// <summary>Spec 043: the status clock's now; a query tab's running clock counts from its own start against it.</summary>
    DateTimeOffset Now => DateTimeOffset.UtcNow;

    /// <summary>Rows returned across every result set, or rows affected when there was no set.</summary>
    long RowCount { get; }

    /// <summary>UI test 2026-12-29, ER-2: a result of the last run was cut: which, why, and what to do; null when every row is there.</summary>
    string? MoreRows => null;

    /// <summary>The status-bar outcome text: "Executing query…", "Query executed successfully.",
    /// "Query completed with errors." or "Query was cancelled by user."; null before the first execution.</summary>
    string? Outcome { get; }

    string? ErrorMessage { get; }

    int CaretLine { get; }

    int CaretColumn { get; }

    event Action? Changed;

    void SetCaret(int line, int column);

    /// <summary>
    /// Forget the last execution's outcome (phase, rows, time) - the connection changed, so "196 rows · 28 ms" and "Query executed
    /// successfully." describe another server.
    /// </summary>
    void ClearOutcome();

    /// <summary>Spec 043 (T036): show a query tab's run: the active tab's, on activation and whenever its run changes.</summary>
    void Show(RunSnapshot run);

    /// <summary>
    /// What the last editor action said ("Formatted.", "Applied: Expand INSERT columns."); null when there is none. The status
    /// bar shows it for <see cref="WorkspaceStatus.NoticeLifetime"/> after <see cref="NoticeAt"/>. It used to sit at the end of the
    /// editor toolbar, where a long message pushed the toolbar onto a second row and the editor down with it.
    /// </summary>
    string? Notice => null;

    /// <summary>When <see cref="Notice"/> was set; null when there is none.</summary>
    DateTimeOffset? NoticeAt => null;

    /// <summary>Say what an editor action did; null or blank clears it.</summary>
    void SetNotice(string? text) { }

    /// <summary>
    /// UI review 2026-12-03 (EG11, IT7): whether <see cref="Notice"/> reports a failure ("Format failed: …", a rejected Apply). The
    /// status bar marks it as one; a failure drawn like "Formatted." read as a success.
    /// </summary>
    bool NoticeIsError => false;

    /// <summary>Say what an editor action did, marked as a failure when <paramref name="isError"/>; null or blank clears it.</summary>
    void SetNotice(string? text, bool isError) => SetNotice(text);
}

/// <summary>
/// Spec 043 (T036) — one query tab's run as the status bar shows it. Every tab keeps its own; the status bar shows the active
/// tab's, so a switch shows that tab's outcome and rows (FR-005) and a run finishing in another tab changes nothing on screen.
/// </summary>
/// <param name="ElapsedMs">The run's time once it ended (while running, the status counts up from <paramref name="StartedAt"/>).</param>
/// <param name="Outcome">Spec 047 (WEB-005): words that replace the phase's ("Parse failed: 1 syntax error.", "Cancelling query…"); null for
/// any other run.</param>
/// <param name="MoreRows">ER-2: which result was cut, why, and what to do; null when none was.</param>
public sealed record RunSnapshot(ExecutionPhase Phase, DateTimeOffset? StartedAt, long ElapsedMs, long RowCount, string? ErrorMessage,
    string? Outcome = null, string? MoreRows = null)
{
    /// <summary>No run yet (or its outcome was cleared).</summary>
    public static RunSnapshot Idle { get; } = new(ExecutionPhase.Idle, null, 0, 0, null);

    /// <summary>A run that began at <paramref name="startedAt"/>.</summary>
    public static RunSnapshot Running(DateTimeOffset startedAt) => new(ExecutionPhase.Running, startedAt, 0, 0, null);

    /// <summary>A run's reply: rows returned across every set (rows affected when there was none), its time and its error.</summary>
    public static RunSnapshot Of(ExecuteQueryResult result, DateTimeOffset? startedAt = null)
    {
        if (result == null) throw new ArgumentNullException(nameof(result));
        var sets = result.ResultSets ?? Array.Empty<ExecuteResultSet>();
        long rows = sets.Length > 0 ? sets.Sum(s => (long)(s.Rows?.Length ?? 0)) : Math.Max(0, result.TotalRowsAffected);
        // A cancel is the user's doing, not an error of the script (UI scan 2026-11-03, W2): it is reported as such.
        var phase = result.Status switch
        {
            ExecuteStatus.Ok => ExecutionPhase.Succeeded,
            ExecuteStatus.Cancelled => ExecutionPhase.Cancelled,
            _ => ExecutionPhase.Failed,
        };
        // Spec 048 (T111, web-ui.md §7): a script refused before anything ran says so in the status bar.
        // Live QA cycle 2 (M2): a script refused because it could not be read is a syntax problem, not a permission one.
        var outcome = !AkmlSql.Core.Team.StatementRefusalTexts.IsRefusal(result) ? null
            : (result.MessageDetails ?? Array.Empty<ExecuteMessageDto>()).Any(m => m.Kind == ExecuteMessageKind.Error
                && AkmlSql.Core.Team.StatementRefusalTexts.IsSyntaxText(m.Text)) ? NotRunSyntax : NotRunPermission;
        // UI test 2026-12-29, AD-17: the engine stopped it; the reason is the error (the outcome's tooltip) and in Messages.
        if (phase == ExecutionPhase.Cancelled && !string.IsNullOrEmpty(result.StoppedReason)) outcome = WorkspaceStatus.StoppedText;
        return new(phase, startedAt, result.ElapsedMs, rows, phase == ExecutionPhase.Succeeded ? null : result.ErrorMessage, outcome,
            AkmlSql.Web.Shared.Grid.ResultsFooterText.CappedRun(sets));
    }

    /// <summary>Spec 048: the status bar's outcome for a script the user's role may not run.</summary>
    public const string NotRunPermission = "Not run: permission";

    /// <summary>Live QA cycle 2 (M2): the status bar's outcome for a script AKML could not read, so could not check.</summary>
    public const string NotRunSyntax = "Not run: syntax error";
}

/// <summary>The app's <see cref="IWorkspaceStatus"/> (one per browser tab).</summary>
public sealed class WorkspaceStatus : IWorkspaceStatus
{
    public const string RunningText = "Executing query…";

    /// <summary>UI test 2026-12-29, FS-4: Cancel was pressed, and the server has not ended the statement yet.</summary>
    public const string CancellingText = "Cancelling query…";
    public const string SucceededText = "Query executed successfully.";
    public const string FailedText = "Query completed with errors.";

    /// <summary>SSMS's words for a run the user cancelled; the Messages tab says the same (MessagesView).</summary>
    public const string CancelledText = "Query was cancelled by user.";

    /// <summary>A run the engine stopped because its connection was taken away or changed (AD-17).</summary>
    public const string StoppedText = "Query was stopped.";

    /// <summary>Spec 047 (WEB-005): what Parse found, said in its own words (a run keeps <see cref="FailedText"/>).</summary>
    public const string ParseFailedOne = "Parse failed: 1 syntax error.";
    public const string ParseFailedMany = "Parse failed: {0} syntax errors.";
    public const string ParseSucceeded = "Parse succeeded.";

    /// <summary>UI test 2026-12-29, ER-7: no syntax error was found, and the script was not checked to its end either.</summary>
    public const string NotParsed = "Not parsed: see Messages.";
    public const string ParseCancelled = "Parse was cancelled by user.";
    public const string ParseStopped = "Parse was stopped.";

    private readonly Func<DateTimeOffset> _clock;
    private long _elapsedMs;

    public WorkspaceStatus() : this(() => DateTimeOffset.UtcNow) { }

    /// <summary>Tests pass a clock so elapsed time is deterministic.</summary>
    public WorkspaceStatus(Func<DateTimeOffset> clock) => _clock = clock ?? throw new ArgumentNullException(nameof(clock));

    /// <inheritdoc />
    public DateTimeOffset Now => _clock();

    public event Action? Changed;

    public ExecutionPhase Phase { get; private set; } = ExecutionPhase.Idle;

    public DateTimeOffset? StartedAt { get; private set; }

    public long ElapsedMs => Phase == ExecutionPhase.Running && StartedAt.HasValue
        ? (long)Math.Max(0, (_clock() - StartedAt.Value).TotalMilliseconds)
        : _elapsedMs;

    public long RowCount { get; private set; }

    public string? MoreRows { get; private set; }

    // Spec 047 (WEB-005): the words of a finished Parse, or of a run that is being cancelled; null for every other run.
    private string? _outcome;

    public string? Outcome => _outcome ?? Phase switch
    {
        ExecutionPhase.Running => RunningText,
        ExecutionPhase.Succeeded => SucceededText,
        ExecutionPhase.Failed => FailedText,
        ExecutionPhase.Cancelled => CancelledText,
        _ => null,
    };

    public string? ErrorMessage { get; private set; }

    public int CaretLine { get; private set; } = 1;

    public int CaretColumn { get; private set; } = 1;

    /// <summary>How long the status bar shows an action's <see cref="Notice"/>.</summary>
    public static readonly TimeSpan NoticeLifetime = TimeSpan.FromSeconds(12);

    public string? Notice { get; private set; }

    public DateTimeOffset? NoticeAt { get; private set; }

    public bool NoticeIsError { get; private set; }

    public void SetNotice(string? text) => SetNotice(text, isError: false);

    public void SetNotice(string? text, bool isError)
    {
        Notice = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        NoticeAt = Notice == null ? null : _clock();
        NoticeIsError = Notice != null && isError;
        Changed?.Invoke();
    }

    public void Show(RunSnapshot run)
    {
        run ??= RunSnapshot.Idle;
        Phase = run.Phase;
        StartedAt = run.StartedAt;
        _elapsedMs = run.ElapsedMs;
        RowCount = run.RowCount;
        MoreRows = run.MoreRows;
        ErrorMessage = run.ErrorMessage;
        _outcome = run.Outcome;
        // Every query tab's run starts here (Editor.BeginRun): a run that starts after the last action's message replaces it.
        // Showing a tab whose run began earlier (on activation), or a finished run, keeps it.
        // Installed run on 1.26.1123.1213: "Already formatted: nothing to change." stayed beside a new run for its whole 12 s.
        if (run.Phase == ExecutionPhase.Running && run.StartedAt is { } started && NoticeAt is { } noticed && started >= noticed)
        {
            Notice = null;
            NoticeAt = null;
            NoticeIsError = false;
        }
        Changed?.Invoke();
    }

    public void SetCaret(int line, int column)
    {
        if (line == CaretLine && column == CaretColumn) return;
        CaretLine = line;
        CaretColumn = column;
        Changed?.Invoke();
    }

    public void ClearOutcome()
    {
        if (Phase is ExecutionPhase.Idle or ExecutionPhase.Running) return;      // a run in flight reports its own outcome
        Phase = ExecutionPhase.Idle;
        StartedAt = null;
        _elapsedMs = 0;
        RowCount = 0;
        MoreRows = null;
        ErrorMessage = null;
        _outcome = null;
        Changed?.Invoke();
    }
}
