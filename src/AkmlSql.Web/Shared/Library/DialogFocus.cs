using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace AkmlSql.Web.Shared.Library;

/// <summary>
/// UI test 2026-12-29 (LQ-5): the keyboard of a saved-query dialog, on the focus stack of <c>akml-ui.js</c>. It remembers what had
/// the focus, moves it in, keeps Tab inside, and gives it back once, whichever way the dialog closes; the SQL editor has it when
/// nothing is left to give it back to.
/// Until the dialog has the focus, what is typed goes into the query in the editor: the module is handed in by a component that
/// has it already, and nothing is awaited before the focus moves.
/// </summary>
internal sealed class DialogFocus(IJSRuntime js) : IAsyncDisposable
{
    private bool _own;
    private bool _stashed;
    private bool _closed;
    private ElementReference _panel;

    /// <summary>The module, once <see cref="OpenAsync"/> has it; null without JavaScript (a test host).</summary>
    public IJSObjectReference? Ui { get; private set; }

    /// <summary>After the first render. <paramref name="selectText"/>: the first control is a box whose suggestion typing replaces.</summary>
    public async Task OpenAsync(IJSObjectReference? loaded, ElementReference panel, ElementReference first, bool selectText = false)
    {
        _panel = panel;
        try
        {
            Ui = loaded;
            if (Ui == null)
            {
                Ui = await js.InvokeAsync<IJSObjectReference>("import", "./js/akml-ui.js");
                _own = true;
            }
            if (_closed) return;
            if (Ui == null) { await first.FocusAsync(); return; }
            // The calls run in the page in this order; waiting for an answer in between would only leave the keyboard outside.
            _stashed = true;
            var stash = Ui.InvokeAsync<bool>("stashFocus", panel);
            var focus = selectText ? Ui.InvokeVoidAsync("selectText", first) : first.FocusAsync();
            if (!await stash) _stashed = false;
            await focus;
            await Ui.InvokeVoidAsync("trapTab", panel);
            await Ui.InvokeVoidAsync("holdDoubleClick", panel);
        }
        catch (JSDisconnectedException) { /* tab closing */ }
        catch (JSException) { /* element gone */ }
        catch (InvalidOperationException) { /* no JS (prerender, a test host) */ }
    }

    /// <summary>Before the answer is given, so that what follows it (another dialog) finds the focus where it belongs.
    /// <paramref name="toEditor"/>: the dialog opened a query, which has the keyboard then, wherever the dialog was opened from.</summary>
    public async Task CloseAsync(bool toEditor = false)
    {
        _closed = true;
        if (!_stashed || Ui == null) return;
        _stashed = false;
        try
        {
            if (!await Ui.InvokeAsync<bool>("restoreFocus") || toEditor) await Ui.InvokeAsync<bool>("focusSqlEditor", _panel);
        }
        catch (JSDisconnectedException) { }
        catch (JSException) { }
        catch (ObjectDisposedException) { /* the session ended: the module went with the workspace, before the dialog did */ }
    }

    /// <summary>Also for a dialog that is taken away without an answer (the session ended).</summary>
    public async ValueTask DisposeAsync()
    {
        await CloseAsync();
        if (!_own || Ui == null) return;
        try { await Ui.DisposeAsync(); }
        catch (JSDisconnectedException) { }
    }
}
