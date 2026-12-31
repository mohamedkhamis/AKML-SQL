using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace AkmlSql.Web.Shared.Admin;

/// <summary>
/// UI test 2026-12-29 (AD-11, AD-33): one press of a button is one action. The second click of a double click and the clicks of an
/// Enter that stays down came after the answer to the first one, and stored again or repeated the refusal. In a list they also reach
/// the button that took the place of the first one: the next person's password went with the one that was done with.
/// </summary>
internal sealed class OnePress
{
    private bool _repeated;

    /// <summary>For <c>@onkeydown</c> of an element around the buttons: the browser sends it before the click of the key.</summary>
    public void KeyDown(KeyboardEventArgs e) => _repeated = e is { Key: "Enter", Repeat: true };

    /// <summary><see cref="KeyDown"/> for a list that can be long: it is not drawn again for every key pressed in it.</summary>
    public EventCallback<KeyboardEventArgs> Keys => new(null, (Action<KeyboardEventArgs>)KeyDown);

    /// <summary>The click belongs to the press before it. The mark is for one click only: left standing, it swallowed every later
    /// press that has no click count, such as Space.</summary>
    public bool IsRest(MouseEventArgs e)
    {
        var repeated = _repeated;
        _repeated = false;
        return e.Detail > 1 || (e.Detail == 0 && repeated);
    }
}
