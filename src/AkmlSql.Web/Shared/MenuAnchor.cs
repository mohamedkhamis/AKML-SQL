using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace AkmlSql.Web.Shared;

/// <summary>
/// UI test 2026-12-29, ER-3: where the menu of a toolbar button opens. Under the button, at its left edge, however the button was
/// pressed: Enter, Space and Down have no pointer position, and the menu opened in the corner of the window.
/// </summary>
internal static class MenuAnchor
{
    /// <summary>The corner under <paramref name="button"/>; the window's own corner when the page cannot say.</summary>
    public static async Task<(double X, double Y)> UnderAsync(IJSRuntime js, ElementReference button)
    {
        try
        {
            var module = await js.InvokeAsync<IJSObjectReference>("import", "./js/akml-menu-anchor.js");
            if (module == null) return default;
            await using (module)
                return await module.InvokeAsync<double[]?>("cornerOf", button) is { Length: 2 } corner ? (corner[0], corner[1]) : default;
        }
        catch (JSDisconnectedException) { return default; }   // tab closing
        catch (JSException) { return default; }
        catch (InvalidOperationException) { return default; } // no JS (prerender)
    }
}
