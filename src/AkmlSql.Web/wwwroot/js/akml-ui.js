// Spec 041 (research X9, R5, R7, R58, N21) — the browser helpers every modal or keyboard-driven surface
// shares: the dialog host, the context menu, the cell-value dialog, the tab strip and the connection
// manager (whose module re-exports the focus helpers from here, so its callers did not change).
//
// WHY one module: the focus lifecycle has to be one STACK for the whole page. A menu that opens a
// dialog stashes focus twice; with the old single slot (akml-connection-manager.js) the dialog
// overwrote the menu's return target and focus was lost when both closed.
//
// Every export is a safe no-op when its element is gone (components unmount on close).

// ── Focus lifecycle ─────────────────────────────────────────────────────────────────────────────

// One entry per open surface: the element that had the focus, the dialog that element was in, and the panel that opened.
const _focusStack = [];

let _helpCleanup = null;

/** Native titles remain available to the pointer; keyboard users get dismissible help too. */
export function installHelpTooltips() {
    disposeHelpTooltips();
    let owner = null;
    let tip = null;
    let previousDescription = null;
    let titleWatch = null;
    const close = () => {
        titleWatch?.disconnect();
        titleWatch = null;
        tip?.remove();
        if (owner) {
            if (previousDescription) owner.setAttribute('aria-describedby', previousDescription);
            else owner.removeAttribute('aria-describedby');
        }
        tip = owner = null;
    };
    const focus = e => {
        close();
        // Spec 043 (FR-012): a query tab's help names the keys that move between tabs and close one.
        const el = e.target.closest?.('.akml-editor-toolbar [title], .cm-lint-marker[title], .akml-doctabs [role="tab"][title]');
        if (!el || !el.title) return;
        owner = el;
        previousDescription = el.getAttribute('aria-describedby');
        tip = document.createElement('div');
        tip.id = 'akml-keyboard-help';
        tip.className = 'akml-keyboard-help';
        tip.setAttribute('role', 'tooltip');
        tip.textContent = el.title;
        // UI review 2026-12-03 (TH7): inside the page's main landmark, where every control that has this help is. On <body>
        // the help was content outside all landmarks (axe: region). It is position:fixed, so its place does not change.
        (el.closest?.('main') || document.body).appendChild(tip);
        el.setAttribute('aria-describedby', [previousDescription, tip.id].filter(Boolean).join(' '));
        const box = el.getBoundingClientRect();
        tip.style.left = `${Math.max(4, Math.min(box.left, window.innerWidth - tip.offsetWidth - 4))}px`;
        tip.style.top = `${Math.min(box.bottom + 4, window.innerHeight - tip.offsetHeight - 4)}px`;
        // UI test 2026-12-29, RT-8: Execute got the focus back from the Connect dialog while the query ran, and "A query is running"
        // stood over the editor long after it. Help whose text is out of date goes; the next focus shows the new text.
        if (typeof MutationObserver === 'function') {
            titleWatch = new MutationObserver(close);
            titleWatch.observe(el, { attributes: true, attributeFilter: ['title'] });
        }
    };
    const key = e => { if (e.key === 'Escape') close(); };
    document.addEventListener('focusin', focus);
    document.addEventListener('focusout', close);
    document.addEventListener('click', close);   // pressed: the help has done its work, and it would stand over the editor
    document.addEventListener('keydown', key, true);
    _helpCleanup = () => {
        close();
        document.removeEventListener('focusin', focus);
        document.removeEventListener('focusout', close);
        document.removeEventListener('click', close);
        document.removeEventListener('keydown', key, true);
    };
}

export function disposeHelpTooltips() {
    _helpCleanup?.();
    _helpCleanup = null;
}

const MODAL = '[aria-modal="true"]';

/**
 * Remember the element that has focus, to hand focus back to it on close. Call once when a modal
 * surface opens. `panel` is the panel that is opening: the element, or a selector (the last match in the page is taken).
 * An element already inside that panel is NOT stashed (a second call while the panel holds focus must not
 * overwrite the real return target); one in a dialog underneath is (UI test 2026-12-29, CN-17: with the shared class
 * .akml-dialog it was skipped too, and closing took the entry of the dialog underneath). Returns true when an
 * element was stashed: only then call restoreFocus.
 */
export function stashFocus(panel) {
    const active = document.activeElement;
    const opening = typeof panel === 'string' ? Array.from(document.querySelectorAll(panel)).pop() : panel;
    if (active && opening && typeof opening.contains === 'function' && opening.contains(active)) return false;
    // Safari does not focus a button that is clicked: then the dialog on top is where the user was.
    const modal = active?.closest?.(MODAL) ?? openTraps().filter(p => p !== opening).pop();
    _focusStack.push({ el: active, modal, panel: opening });
    return true;
}

/** Return focus to the element stashed when this surface opened. When that element cannot take it any more (removed,
 *  disabled), the focus goes to the dialog it was in, never to an entry of a surface that is still open. Returns false
 *  when there is no place left: the caller chooses one (focusIfLost), or the title of the page when focusPageTitleIfLost was
 *  asked for it meanwhile. Safe when nothing is stashed. */
export function restoreFocus() {
    const closing = _focusStack[_focusStack.length - 1]?.panel;
    const back = giveFocusBack();
    return focusAwaitedTitle(closing) || back;
}

function giveFocusBack() {
    while (_focusStack.length > 0) {
        const { el, modal } = _focusStack.pop();
        if (takeFocus(el)) return true;
        if (modal && document.contains(modal)) return focusBackInto(modal, el);
        const next = _focusStack[_focusStack.length - 1];
        if (document.contains(el) || (next?.panel && document.contains(next.panel))) return false;
    }
    return false;
}

/**
 * UI test 2026-12-29, AD-2: a cover over the whole page is gone (`coverSelector` finds the panel it called stashFocus with). The
 * focus goes back to where it was. A dialog may have opened under the cover meanwhile, when nothing there could take the focus:
 * then that dialog has it, and closing the dialog brings it back to where it was before the cover.
 */
export function uncoverFocus(coverSelector) {
    const at = _focusStack.findIndex(entry => entry.panel?.matches?.(coverSelector));
    if (at < 0) return false;
    const [cover] = _focusStack.splice(at, 1);
    const later = _focusStack.slice(at);
    returnPast(cover.panel, later, cover.el, cover.modal);
    const dialog = later.map(entry => entry.panel).filter(panel => panel && document.contains(panel)).pop();
    if (dialog) return focusPanel(dialog);
    if (takeFocus(cover.el)) return true;
    return !!cover.modal && document.contains(cover.modal) && focusBackInto(cover.modal, cover.el);
}

/** The surfaces that opened under a cover stashed the focus of the cover, or none. Closing the first of them brings the focus back to
 *  `el` (in the dialog `modal`), where it was before the cover; closing one above it, to the one below. */
function returnPast(cover, opened, el, modal) {
    for (const entry of opened) {
        if (!entry.el || entry.el === document.body || cover?.contains(entry.el)) Object.assign(entry, { el, modal });
        el = null;
        modal = entry.panel;
    }
}

/** Focus an element; true when it really has the focus (a disabled or removed one does not take it). */
function takeFocus(el) {
    if (!el || el === document.body || typeof el.focus !== 'function' || !document.contains(el)) return false;
    if (isDisabled(el)) return false;   // it stays document.activeElement for a frame after it was disabled
    try { el.focus(); } catch { return false; }
    return document.activeElement === el || (typeof el.contains === 'function' && el.contains(document.activeElement));
}

const isDisabled = (el) => el.matches?.(':disabled') === true;

/** The focus is nowhere: on the page body, or on a control that was removed, disabled or hidden with its panel. The browser takes it
 *  from a disabled or hidden one a frame later. */
function focusIsLost() {
    const active = document.activeElement;
    return !active || active === document.body || isDisabled(active) || !document.contains(active) || active.getClientRects?.().length === 0;
}

/**
 * After a change that may have taken away the element that had the focus (a deleted row, a button that went): move the focus
 * into `containerEl`, to `preferSelector` when it matches. Focus that is somewhere stays there. True when it was moved.
 */
export function focusIfLost(containerEl, preferSelector) {
    if (!focusIsLost()) return false;
    focusFirst(containerEl, preferSelector);
    return !focusIsLost();
}

/** The same for one element that is not a control: text that took the place of what had the focus (UI test 2026-12-29, CC-1). */
export function focusElementIfLost(el) {
    if (focusIsLost()) el?.focus?.({ preventScroll: true });
}

/** For an answer that comes late (UI test 2026-12-29, CC-7): its button takes the focus, but out of no dialog that was opened
 *  meanwhile. There it only comes into view. */
export function focusUnlessDialog(el) {
    if (openTraps().length === 0) focusElement(el);
    else try { el?.scrollIntoView?.({ block: 'nearest' }); } catch { /* detached */ }
}

/**
 * UI test 2026-12-29 (LQ-5): a dialog over the SQL editor closed, and what had the focus before cannot take it any more (the results
 * of the tab before, nothing on a fresh page), or the dialog opened a query there: the editor has the keyboard. Never past another
 * dialog that is still open. True when the editor took it.
 */
export function focusSqlEditor(closingPanel) {
    if (openTraps().some(p => p !== closingPanel)) return false;
    return takeFocus(document.querySelector('.akml-workspace .cm-content'));
}

/**
 * UI test 2026-12-29 (PO-4, PO-5): another page opened, or a section left the page, and the focus went with it: the title of
 * the page takes it, so Tab goes on from there and a screen reader reads where it is. Focus that is somewhere stays there, and
 * the page never scrolls. An open dialog keeps the focus; the title takes it when the dialog closes and what had it before is gone.
 */
export function focusPageTitleIfLost() {
    _titleAwaited = document.querySelector(MODAL) !== null;
    return !_titleAwaited && focusTitle();
}

let _titleAwaited = false;

/**
 * The last open dialog closes: the title takes the focus now when it was asked to and the focus did not go back. `closing` is the
 * dialog, which may still be in the page with the focus in it. True when the title has the focus.
 */
export function focusAwaitedTitle(closing) {
    if (_focusStack.length > 0 || !_titleAwaited) return false;
    _titleAwaited = false;
    return focusTitle(closing);
}

function focusTitle(closing) {
    const title = document.querySelector('main h1');
    if (!title || !(focusIsLost() || closing?.contains?.(document.activeElement))) return false;
    if (!title.hasAttribute('tabindex')) title.setAttribute('tabindex', '-1');
    title.focus({ preventScroll: true });
    return document.activeElement === title;
}

/**
 * UI test 2026-12-29, CD-5, "Skip to content": the SQL editor where the page is one, else the place a page marks with data-skip-target
 * (Settings: the title of the section, which comes after the list of sections), else the title of the page. One that is not shown is
 * passed over.
 */
export function skipToContent() {
    if (focusSqlEditor()) return true;
    return ['main [data-skip-target]', 'main h1', 'main'].some(selector => {
        const el = document.querySelector(selector);
        if (el && !el.hasAttribute('tabindex')) el.setAttribute('tabindex', '-1');
        return takeFocus(el);
    });
}

// ── A page that comes in place of the workspace ──────────────────────────────────────────────────────

// UI test 2026-12-29, SI-14: whether somebody worked in this page since it was loaded, and when the last keys were pressed.
let _worked = false;
let _lastKey = -Infinity;
const NOT_TYPING = ['Tab', 'Shift', 'Control', 'Alt', 'AltGraph', 'Meta', 'CapsLock', 'Escape'];
// The change-password page of a first sign-in has no workspace under it (LE-6): the rest of the new password went into the sign-in form
// when the session ended. With the focus nowhere that page is only just coming, and the key is the Enter that signed in, still held down.
const noteWork = () => {
    const placed = document.activeElement && document.activeElement !== document.body;
    _worked ||= !!(document.querySelector?.('.akml-team-workspace') || (placed && document.querySelector?.('.akml-password-due-host')));
};
globalThis.document?.addEventListener?.('pointerdown', noteWork, true);
globalThis.document?.addEventListener?.('keydown', (e) => {
    noteWork();
    if (!NOT_TYPING.includes(e.key)) _lastKey = performance.now();
}, true);

/** True when the page that shows now came in place of a workspace, or of a change-password page, that was in use: its keys may still be
 *  meant for that. */
export function cameAfterWork() { return _worked; }

/** How long nobody may have typed before Tab is a choice, and not the indent of a line that is still being typed. */
const TYPING_PAUSE_MS = 2000;

/**
 * Focus `targetEl` on a page that may have come in place of the workspace. UI test 2026-12-29, SI-14: a session that ended while
 * SQL was typed sent the rest of the SQL into the username or the password, and Enter sent that as a sign-in; three of them lock
 * the account. After work in this page `containerEl` (tabindex="-1") has the focus instead, and the keys go nowhere until the
 * user clicks a box, or presses Tab after a pause: that goes to `targetEl`. No timer moves the focus: a pause to think looks the
 * same as the end of typing. A dialog that was open stays above the sign-in page and keeps the focus; the cover that asks for a
 * new password lies above such a dialog and takes it (LE-6: the keys went on into the dialog, which nobody could see).
 */
export function focusAfterWork(containerEl, targetEl) {
    const inside = () => { const a = document.activeElement; return !!a && a !== containerEl && !!containerEl?.contains?.(a); };
    if (inside()) return;
    if (!_worked) { focusElement(targetEl); return; }
    if (!document.activeElement?.closest?.(MODAL) || containerEl?.closest?.(MODAL)) focusElement(containerEl);
    const onKey = (e) => {
        if (!containerEl || !document.contains(containerEl) || inside()) { document.removeEventListener('keydown', onKey, true); return; }
        const active = document.activeElement;
        if (active && active !== document.body && active !== containerEl) return;   // a dialog above the page
        if (e.ctrlKey || e.altKey || e.metaKey) return;
        if (e.key === 'Tab') {
            const chosen = performance.now() - _lastKey >= TYPING_PAUSE_MS;
            if (chosen && e.shiftKey) return;
            e.preventDefault();
            if (chosen) focusElement(targetEl);
        } else if (e.key === 'Enter' || e.key?.length === 1) {
            e.preventDefault();   // Space scrolls the page, and "/" opens a search in Firefox
        }
    };
    document.addEventListener('keydown', onKey, true);
}

/**
 * UI test 2026-12-29, CN-8: `el` is made inert for as long as something covers it (the server is out of reach), and the browser
 * then takes the focus away from what is in it. The cover (`coverSelector`) has the focus meanwhile; when `el` can be used again
 * the element that had it gets it back, so typing goes on where it was; when that one is gone, the control around it (the grid
 * of a cell), the open dialog or the page's heading. A dialog that opened under the cover (a save that failed comes back with its
 * reason) could not take the focus: it has it now, and what was typed went into the page behind it. A field marked data-keeps-open
 * (the grid's cell editor saves and closes when it is left) does not hear that it lost the focus: the person did not leave it.
 * Idempotent per element; the observer goes with it.
 */
export function keepFocusOverInert(el, coverSelector) {
    if (!el || el.dataset.akmlKeepsFocus === '1' || typeof MutationObserver !== 'function') return;
    el.dataset.akmlKeepsFocus = '1';
    let kept = null, before = null, cover = null;
    const notLeft = (e) => { if (e.target === kept?.active) e.stopImmediatePropagation(); };
    const hold = (on) => ['blur', 'focusout', 'change'].forEach(type => (on ? addEventListener : removeEventListener)(type, notLeft, true));
    new MutationObserver(() => {
        if (el.hasAttribute('inert')) {
            before ??= { stack: [..._focusStack], traps: openTraps() };
            cover = document.querySelector(coverSelector) ?? cover;
            const active = document.activeElement;   // the browser moves the focus with the next frame, not yet
            if (!focusIsLost() && el.contains(active)) {
                const around = [];
                for (let p = active.parentElement; p && p !== el; p = p.parentElement) if (p.tabIndex >= 0) around.push(p);
                kept = { active, modal: active.closest(MODAL), around };
                if ('keepsOpen' in active.dataset) hold(true);
            }
            if (kept || focusIsLost()) takeFocus(cover);
        } else {
            const { active, modal, around } = kept ?? {}, { stack, traps } = before ?? { stack: _focusStack, traps: openTraps() };
            if (active && 'keepsOpen' in active.dataset) hold(false);
            kept = before = null;
            returnPast(cover, _focusStack.filter(entry => !stack.includes(entry)), active, modal);
            const opened = openTraps().filter(p => el.contains(p) && !traps.includes(p)).pop();
            if (opened && !openTraps().some(p => p.contains(document.activeElement))) { focusPanel(opened); return; }
            if (!active || !focusIsLost() || takeFocus(active) || around.some(takeFocus)) return;
            const dialog = modal && document.contains(modal) ? modal : openTraps().filter(p => el.contains(p)).pop();
            if (dialog) { focusBackInto(dialog, active); return; }
            const heading = el.querySelector('main h1');
            if (heading && !heading.hasAttribute('tabindex')) heading.setAttribute('tabindex', '-1');
            if (!takeFocus(heading)) focusFirst(el.querySelector('main'));
        }
    }).observe(el, { attributes: true, attributeFilter: ['inert'] });
}

/** After a save that was refused: focus the first field marked aria-invalid="true" in the form. False when there is none. */
export function focusFirstInvalid(panelEl) {
    if (!panelEl || typeof panelEl.querySelectorAll !== 'function') return false;
    return Array.from(panelEl.querySelectorAll('[aria-invalid="true"]')).some(el => el.offsetParent !== null && takeFocus(el));
}

/** What a form says about a refused save comes into view with the field that has the focus, which stays in view when there is no room
 *  for both: on a phone the last messages were below the edge (UI test 2026-12-29, AD-34). */
export function showBesideFocus(messagesEl) {
    const field = document.activeElement;
    for (const el of [messagesEl, field?.closest?.('.akml-field') ?? field])
        try { if (el && typeof el.scrollIntoView === 'function') el.scrollIntoView({ block: 'nearest' }); } catch { /* detached */ }
}

/** Focus a text box with its text selected, so typing replaces a prefilled name. The dialog it is in starts there. */
export function selectText(inputEl) {
    const panel = inputEl?.closest?.(MODAL);
    if (panel) _startAt.set(panel, inputEl);
    focusElement(inputEl);
    try { if (inputEl && typeof inputEl.select === 'function') inputEl.select(); } catch { /* detached */ }
}

/** Focus one element (an ElementReference from Blazor). No-op when it is gone. */
export function focusElement(el) {
    try { if (el && typeof el.focus === 'function') el.focus(); } catch { /* detached */ }
}

// Where a panel's focus started (a selector, or the element), for the case that the focused element goes away while it is open.
const _startAt = new WeakMap();

/** Move focus into a panel: `preferSelector` first when it matches a visible element, else the first
 *  focusable element, else the panel itself (tabindex=-1 so it can still receive Escape). */
export function focusFirst(panelEl, preferSelector) {
    if (preferSelector && panelEl) _startAt.set(panelEl, preferSelector);
    if (preferSelector && panelEl && typeof panelEl.querySelector === 'function') {
        const preferred = panelEl.querySelector(preferSelector);
        if (preferred && typeof preferred.focus === 'function' && preferred.offsetParent !== null) {
            try { preferred.focus(); return; } catch { /* detached — fall through */ }
        }
    }
    const first = getFocusable(panelEl).find(el => !el.classList?.contains?.('akml-skip'));   // only Tab goes there (CD-5)
    if (first) {
        try { first.focus(); } catch { /* detached */ }
    } else if (panelEl && typeof panelEl.focus === 'function') {
        try { panelEl.focus(); } catch { /* detached */ }
    }
}

/**
 * UI review 2026-12-03 (IT1 = PS3 = TV7): cancel the browser's default for Enter in a text box that confirms on Enter (the
 * dialog's prompt). The dialog closes on the key-down and focus goes back to the control that opened it; without this
 * the same press's keypress went to that control: a button was clicked again (the prompt reopened), the editor got a
 * blank line. An Enter that ends an IME composition is left to the browser. Blazor cannot do this itself: its
 * preventDefault is per event, not per key. Idempotent per element; the listener leaves with the element.
 * The key's repeats while it stays down are held back too (holdRestOfKey).
 */
export function suppressEnterDefault(inputEl) {
    if (!inputEl || inputEl.dataset.akmlEnterSuppressed === '1') return;
    inputEl.dataset.akmlEnterSuppressed = '1';
    inputEl.addEventListener('keydown', (e) => {
        if (e.key !== 'Enter' || e.isComposing || e.keyCode === 229) return;
        e.preventDefault();
        if (!e.repeat) holdRestOfKey(e.key);
    });
}

/** In a search box over a list, Up and Down move the mark in the list (the box's own @onkeydown): the browser would also put the
 *  caret at the start or the end of the text (UI test 2026-12-29, LQ-8). Every other key stays with the box. Idempotent per element. */
export function trapUpDown(inputEl) {
    if (!inputEl || inputEl.dataset.akmlUpDownTrapped === '1') return;
    inputEl.dataset.akmlUpDownTrapped = '1';
    inputEl.addEventListener('keydown', (e) => {
        if ((e.key === 'ArrowUp' || e.key === 'ArrowDown') && !e.isComposing) e.preventDefault();
    });
}

/**
 * UI test 2026-12-29 (LQ-4): one key press does one thing. The control that acted on the key-down has closed and the focus is
 * elsewhere while the key is still down, so its repeats and its key-up (Space presses a button there) would act on whatever
 * has the focus now. They go nowhere until the key is let go. Other keys are not touched.
 */
function holdRestOfKey(key) {
    const onDown = (e) => {
        if (e.key !== key) return;
        if (!e.repeat) { release(); return; }   // a new press: the key-up went to another window
        e.preventDefault();
        e.stopImmediatePropagation();
    };
    const onUp = (e) => {
        if (e.key !== key) return;
        e.preventDefault();
        release();
    };
    const release = () => {
        document.removeEventListener('keydown', onDown, true);
        document.removeEventListener('keyup', onUp, true);
    };
    document.addEventListener('keydown', onDown, true);
    document.addEventListener('keyup', onUp, true);
}

/**
 * A double click on a button or a list entry of a dialog is one press. The first click closes the dialog, and the second landed on the
 * page under it: a word of the opened query was selected, or a row was pressed (UI test 2026-12-29, LQ-5). After a click on one of
 * them, the rest of the same series of clicks goes nowhere. Idempotent per element.
 */
export function holdDoubleClick(panelEl) {
    if (!panelEl || panelEl.dataset.akmlClickHeld === '1') return;
    panelEl.dataset.akmlClickHeld = '1';
    const types = ['mousedown', 'mouseup', 'click', 'dblclick'];
    panelEl.addEventListener('click', (first) => {
        if (first.detail !== 1 || !first.target?.closest?.('button, [role="option"]')) return;   // 0: the keyboard
        const hold = (e) => {
            if (e.detail > 1) { e.preventDefault(); e.stopImmediatePropagation(); }
            else if (e.type === 'mousedown') types.forEach(t => document.removeEventListener(t, hold, true));
        };
        types.forEach(t => document.addEventListener(t, hold, true));
    });
}

/**
 * One press of Enter on a button, link or box does one thing: the repeats of the key while it stays down are held back.
 * trapTab does this for a dialog; holdEnterRepeats for a form that is part of a page.
 */
function enterOnce(e) {
    if (e.key !== 'Enter' || e.isComposing || !e.target?.matches?.('button, a[href], input')) return false;
    if (e.repeat) e.preventDefault(); else holdRestOfKey(e.key);
    return true;
}

/** Enter held down in a form of a page sends it once and presses nothing that takes its place (UI test 2026-12-29, SI-19).
 *  Idempotent per element; the listener leaves with the element. */
export function holdEnterRepeats(panelEl) {
    if (!panelEl || panelEl.dataset.akmlEnterOnce === '1') return;
    panelEl.dataset.akmlEnterOnce = '1';
    panelEl.addEventListener('keydown', enterOnce);
}

/** The second press of a double click does nothing when the first one took its button away: it would land on whatever is there
 *  now, or on nothing, and take the focus from the form that just opened (UI test 2026-12-29, SI-19). Idempotent per element. */
export function holdSecondPress(areaEl) {
    if (!areaEl || areaEl.dataset.akmlPressOnce === '1') return;
    areaEl.dataset.akmlPressOnce = '1';
    let pressed = null, held = false;
    areaEl.addEventListener('mousedown', (e) => {
        held = e.detail > 1 && !!pressed && !document.contains(pressed);
        if (held) e.preventDefault();
        else pressed = e.target;
    });
    // Its click too, before anything else hears of it: Save as… moved under the mouse when Use in editor went (WD-1).
    areaEl.addEventListener('click', (e) => {
        if (!held) return;
        held = false;
        e.preventDefault();
        e.stopPropagation();
    }, true);
}

// The panels that keep the focus, oldest first, the one that had it last, and the element it was on.
let _traps = [];
let _focusedTrap = null;
let _lastFocused = null;
// A control that lost the focus only because it was disabled, and the panel that has the focus in the meantime.
let _parked = null;

function openTraps() {
    _traps = _traps.filter(t => document.contains(t.panel));
    return _traps.map(t => t.panel);
}

const noteFocusedTrap = (e) => {
    _focusedTrap = openTraps().filter(p => p.contains(e.target)).pop() ?? null;
    _lastFocused = e.target;
    if (e.target !== _parked?.panel) _parked = null;   // the user went on
};

/** Keep the focus inside a modal panel: Tab past the last focusable wraps to the first, Shift+Tab past the
 *  first wraps to the last. The focus does not fall to the page body, where Escape and Tab do nothing for the panel: when the
 *  focused control is removed while the panel is open (a deleted entry), the focus goes back to where the panel started; when it
 *  is only disabled (a list that loads), the panel has the focus until the control is enabled again; and a press on the dimmed
 *  page beside the panel does not take the focus.
 *  Idempotent per element; the listeners leave with the element. */
export function trapTab(panelEl) {
    if (!panelEl || panelEl.dataset.akmlTrapped === '1') return;
    panelEl.dataset.akmlTrapped = '1';
    const onKeyDown = (e) => {
        // A held Enter: the press that opened this dialog does not press its buttons or send its form (a box sends it by
        // itself), and the one that closes it does nothing else.
        if (enterOnce(e) || e.key !== 'Tab') return;
        const focusables = getFocusable(panelEl);
        if (focusables.length === 0) {
            e.preventDefault();
            return;
        }
        const first = focusables[0];
        const last = focusables[focusables.length - 1];
        const active = document.activeElement;
        if (active === panelEl && _parked?.panel === panelEl) {
            // On from the control that is disabled now, as if it still had the focus.
            const at = (f) => _parked.el.compareDocumentPosition(f);
            const next = e.shiftKey ? focusables.filter(f => at(f) & 2 /* before it */).pop() : focusables.find(f => at(f) & 4 /* after it */);
            e.preventDefault();
            takeFocus(next ?? (e.shiftKey ? last : first));
            return;
        }
        if (e.shiftKey) {
            if (active === first || active === panelEl || !panelEl.contains(active)) {
                e.preventDefault();
                try { last.focus(); } catch { /* ignore */ }
            }
        } else if (active === last || !panelEl.contains(active) 
            // A text that has the focus, with only disabled buttons after it (UI test 2026-12-29, LN-3).
            || (!focusables.includes(active) && !focusables.some(f => active.compareDocumentPosition(f) & 4))) {
            e.preventDefault();
            try { first.focus(); } catch { /* ignore */ }
        }
    };
    panelEl.addEventListener('keydown', onKeyDown);
    const scrim = panelEl.parentElement?.classList?.contains('akml-scrim') ? panelEl.parentElement : null;
    const onScrimDown = (e) => { if (e.target === scrim) e.preventDefault(); };
    scrim?.addEventListener('mousedown', onScrimDown);
    const observer = typeof MutationObserver !== 'function' ? null : new MutationObserver(() => {
        if (_parked?.panel === panelEl && document.activeElement === panelEl && takeFocus(_parked.el)) return;
        // After the frame: the component may put the focus somewhere itself.
        if (_focusedTrap === panelEl && focusIsLost()) requestAnimationFrame(() => {
            if (_focusedTrap === panelEl && focusIsLost() && document.contains(panelEl)) focusBackInto(panelEl, _lastFocused);
        });
    });
    observer?.observe(panelEl, { childList: true, subtree: true, attributes: true, attributeFilter: ['disabled'] });
    if (_traps.length === 0) document.addEventListener('focusin', noteFocusedTrap);
    _traps.push({ panel: panelEl, onKeyDown, observer, scrim, onScrimDown });
    if (panelEl.contains(document.activeElement)) { _focusedTrap = panelEl; _lastFocused = document.activeElement; }
}

/** Undo trapTab for a panel that stays in the page. A panel that is removed needs no call. */
export function untrapTab(panelEl) {
    const trap = _traps.find(t => t.panel === panelEl);
    if (!trap) return;
    _traps = _traps.filter(t => t !== trap);
    if (_focusedTrap === panelEl) _focusedTrap = null;
    if (_parked?.panel === panelEl) _parked = null;
    panelEl.removeEventListener('keydown', trap.onKeyDown);
    trap.scrim?.removeEventListener('mousedown', trap.onScrimDown);
    trap.observer?.disconnect();
    delete panelEl.dataset.akmlTrapped;
}

/**
 * The focus of an open panel is lost: give it back to the element that had it. When that one is only disabled, the panel itself
 * takes it until then, not a text box: refreshing the database list put the keyboard into the connection's name, and what was
 * typed next changed it (UI test 2026-12-29, CN-17). When it is gone, the focus goes to where the panel started.
 */
function focusBackInto(panelEl, el) {
    if (el && panelEl.contains(el)) {
        if (takeFocus(el)) return true;
        if (isDisabled(el) && takeFocus(panelEl)) {
            _parked = { panel: panelEl, el };
            return true;
        }
    }
    return focusPanel(panelEl);
}

/** Focus where a panel started: the control focusFirst preferred, else the panel itself (it names the dialog). */
function focusPanel(panelEl) {
    const at = _startAt.get(panelEl), start = typeof at === 'string' ? panelEl.querySelector(at) : at;
    if ((start && start.offsetParent !== null && takeFocus(start)) || takeFocus(panelEl)) return true;
    focusFirst(panelEl);
    return !focusIsLost();
}

function getFocusable(panelEl) {
    if (!panelEl || typeof panelEl.querySelectorAll !== 'function') return [];
    const selector = [
        'a[href]',
        'button:not([disabled])',
        'input:not([disabled])',
        'select:not([disabled])',
        'textarea:not([disabled])',
        '[tabindex]:not([tabindex="-1"])',
    ].join(',');
    const nodes = Array.prototype.slice.call(panelEl.querySelectorAll(selector));
    return nodes.filter((el) => {
        if (el.getAttribute('tabindex') === '-1') return false;
        return el.offsetParent !== null || el === document.activeElement;
    });
}

// ── Tab strips (Shared/TabStrip.razor) ──────────────────────────────────────────────────────────

const TAB_STRIP_KEYS = new Set(['ArrowLeft', 'ArrowRight', 'Home', 'End']);

/** Cancel the browser's default for the keys a tab strip owns (Arrow scrolling the page, Home/End
 *  jumping it). Only these: an unconditional preventDefault would also cancel Tab and trap focus.
 *  TabStrip's own @onkeydown still runs and moves the selection. Idempotent per element.
 *  Spec 043: a closable strip's tabs are divs, so Space (which would scroll the page) is theirs too; a strip of
 *  button tabs keeps Space for the button's own click. A closable strip also cancels the middle-button press. */
export function trapTabStripKeys(el, closable) {
    if (!el || el.dataset.akmlTabTrapped === '1') return;
    el.dataset.akmlTabTrapped = '1';
    el.addEventListener('keydown', (e) => {
        if (TAB_STRIP_KEYS.has(e.key) || (closable && e.key === ' ' && e.target?.getAttribute?.('role') === 'tab')) e.preventDefault();
    });
    // A closable strip closes a tab on a middle-button release; cancelling the press stops the browser's autoscroll.
    if (closable) el.addEventListener('mousedown', (e) => { if (e.button === 1) e.preventDefault(); });
}

/**
 * Spec 043 (review of US1): after a query tab was closed, give focus to the tab now active (element id `tabId`) when the closed
 * tab had it — its element is gone, so focus fell to the page body. Focus anywhere else (the editor, a dialog) stays put.
 */
export function refocusTabStrip(list, tabId, doc = (typeof document === 'undefined' ? null : document)) {
    if (!list || !doc) return false;
    const active = doc.activeElement;
    if (active && active !== doc.body) return false;
    const tab = doc.getElementById(tabId);
    if (!tab || !list.contains(tab) || typeof tab.focus !== 'function') return false;
    tab.focus();
    return true;
}

/** Spec 043: scroll the tab with element id `tabId` into view inside the strip `list` (the active query tab).
 *  UI review 2026-12-03 (IT3): a closable tab's close button is its sibling inside `.akml-tab-item`, so that item is what
 *  has to be in view; scrolling only the tab left the close button cut off at the strip's edge, where no click reached it. */
export function revealTab(list, tabId) {
    const tab = list && document.getElementById(tabId);
    const target = (tab && typeof tab.closest === 'function' && tab.closest('.akml-tab-item')) || tab;
    if (target && typeof target.scrollIntoView === 'function') target.scrollIntoView({ block: 'nearest', inline: 'nearest' });
}

/**
 * UI review 2026-12-03 (IT3): a closable strip (the query tabs) that overflows. Its active tab is brought back into view
 * when the strip changes size (the window narrowed, a side panel opened) — TabStrip reveals it only when it changes, so it
 * could be left wholly out of view — and a vertical mouse wheel scrolls the strip sideways, as only a horizontal wheel
 * did. A strip that fits, Shift+wheel (the browser's own sideways scroll) and Ctrl+wheel (zoom) are left alone.
 * Idempotent per element; a browser without ResizeObserver keeps the wheel only.
 */
export function watchClosableStrip(list) {
    if (!list || list.dataset.akmlStripWatched === '1') return;
    list.dataset.akmlStripWatched = '1';
    if (typeof ResizeObserver === 'function') {
        new ResizeObserver(() => {
            const item = list.querySelector('.akml-tab-item[data-active="true"]');
            if (item && typeof item.scrollIntoView === 'function') item.scrollIntoView({ block: 'nearest', inline: 'nearest' });
        }).observe(list);
    }
    if (typeof list.addEventListener === 'function') {
        list.addEventListener('wheel', (e) => {
            if (e.shiftKey || e.ctrlKey || Math.abs(e.deltaY) <= Math.abs(e.deltaX)) return;
            if (list.scrollWidth <= list.clientWidth) return;
            list.scrollLeft += e.deltaY;
            e.preventDefault();
        }, { passive: false });
    }
}

// ── Keyboard lists (Pages/History.razor, Pages/Snippets.razor) ──────────────────────────────────────

const LIST_KEYS = new Set(['ArrowUp', 'ArrowDown', 'Home', 'End']);

/** Review WEB-13: cancel the browser's default for the keys a list owns (Arrow scrolling, Home/End jumping), and for Space
 *  when the list itself has focus (a listbox: Space selects, it does not scroll). Tab is left alone, so focus can always
 *  leave. The list's own @onkeydown still runs. Idempotent per element. */
export function trapListKeys(el) {
    if (!el || el.dataset.akmlListTrapped === '1') return;
    el.dataset.akmlListTrapped = '1';
    el.addEventListener('keydown', (e) => {
        if (LIST_KEYS.has(e.key) || (e.key === ' ' && e.target === el)) e.preventDefault();
    });
}

/** Re-review REV-08: scroll the list so the option with this id is fully visible, the least distance needed, without
 *  scrolling the page or moving focus (a listbox with aria-activedescendant keeps focus on itself). */
export function revealInList(listEl, optionId) {
    const option = typeof document !== 'undefined' ? document.getElementById(optionId) : null;
    if (!listEl || !option) return;
    const list = listEl.getBoundingClientRect();
    const box = option.getBoundingClientRect();
    if (box.top < list.top) listEl.scrollTop -= (list.top - box.top);
    else if (box.bottom > list.bottom) listEl.scrollTop += (box.bottom - list.bottom);
}

/** Focus the element with this id, if it is there (a list moving its one tab stop). */
export function focusById(id) {
    const el = document.getElementById(id);
    if (el && typeof el.focus === 'function') el.focus();
}

// ── Context menus (Shared/ContextMenu.razor) ────────────────────────────────────────────────────

/**
 * Pure: where to put a menu of size (w, h) opened at (x, y) in a viewport (vw, vh) so it stays
 * visible. Overflowing the right edge opens it to the left of the pointer; overflowing the bottom
 * opens it above; a menu bigger than the window is pinned to the top-left margin.
 */
export function clampToViewport(x, y, w, h, vw, vh, margin = 4) {
    let left = x;
    if (left + w > vw - margin) left = x - w;
    if (left < margin) left = margin;
    let top = y;
    if (top + h > vh - margin) top = y - h;
    if (top < margin) top = margin;
    return { left, top };
}

/**
 * Pure (UI test 2026-12-29, ER-3): the height a menu of height h opened at y is limited to, or null when it fits below or above. A
 * server with many databases gave a list that ran out of the window, where the pointer could not reach its end. It scrolls on the
 * side with more room, so it does not cover the button it belongs to; in a very low window it covers what it must.
 */
export function menuHeightLimit(y, h, vh, margin = 4) {
    const below = vh - margin - y;
    const above = y - margin;
    if (h <= below || h <= above) return null;
    return Math.min(h, Math.max(below, above, Math.min(160, vh - 2 * margin)));
}

const MENU_KEYS = new Set(['Enter', ' ', 'ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'Home', 'End', 'Tab']);

/**
 * UI test 2026-12-29 (LQ-4): cancel the browser's default for the keys a menu acts on in its own key-down handler. The command
 * runs on the key-down and the focus moves on, so the same press of Enter clicked the button that had the focus next: the menu
 * opened again, or the dialog the command opened was cancelled. Idempotent per element.
 */
export function trapMenuKeys(panelEl) {
    if (!panelEl || panelEl.dataset.akmlMenuTrapped === '1') return;
    panelEl.dataset.akmlMenuTrapped = '1';
    panelEl.addEventListener('keydown', (e) => {
        if (!MENU_KEYS.has(e.key)) return;
        e.preventDefault();
        if ((e.key === 'Enter' || e.key === ' ') && !e.repeat) holdRestOfKey(e.key);
    });
}

/** Position a rendered menu panel at (x, y), kept inside the viewport, and focus its first item. */
export function placeMenu(panelEl, x, y) {
    if (!panelEl || typeof panelEl.getBoundingClientRect !== 'function') return;
    let r = panelEl.getBoundingClientRect();
    // A menu with submenus does not scroll: that would cut them off.
    const limit = panelEl.querySelector?.('[aria-haspopup]') ? null : menuHeightLimit(y, r.height, window.innerHeight);
    if (limit !== null) {
        panelEl.style.maxHeight = `${limit}px`;
        panelEl.style.overflowY = 'auto';
        r = panelEl.getBoundingClientRect();
    }
    const pos = clampToViewport(x, y, r.width, r.height, window.innerWidth, window.innerHeight);
    panelEl.style.left = `${pos.left}px`;
    panelEl.style.top = `${pos.top}px`;
    panelEl.style.visibility = 'visible';
}

/** Pure: how far a box goes sideways to stand in a window this wide; one that is wider than the window shows its start. */
export function shiftInto(left, right, vw, margin = 4) {
    if (left < margin) return margin - left;
    return right > vw - margin ? Math.max(vw - margin - right, margin - left) : 0;
}

/**
 * UI test 2026-12-29 (GR-14): move an open menu that is anchored to its button into the window. The status bar has two lines on a
 * narrow window, with the account button at the left, and the menu ran out there: "Sign out" could not be read.
 */
export function keepInWindow(el) {
    if (!el || typeof el.getBoundingClientRect !== 'function') return;
    el.style.translate = '';
    const r = el.getBoundingClientRect();
    const shift = shiftInto(r.left, r.right, window.innerWidth);
    if (shift) el.style.translate = `${shift}px 0`;
}

// ── Clipboard (research R5, N14) ────────────────────────────────────────────────────────────────

/**
 * Write text to the clipboard. Uses the Clipboard API in a secure context; otherwise — the web
 * edition is served over plain http on a LAN, where navigator.clipboard is unavailable — a hidden
 * <textarea> + document.execCommand('copy'). Focus goes back to the element that had it, so a
 * keyboard user stays in the grid. Resolves true when the text was copied.
 */
export async function copyText(text) {
    const value = text == null ? '' : String(text);
    try {
        if (globalThis.isSecureContext && globalThis.navigator && globalThis.navigator.clipboard
            && typeof globalThis.navigator.clipboard.writeText === 'function') {
            await globalThis.navigator.clipboard.writeText(value);
            return true;
        }
    } catch { /* permission denied or not focused — fall through to the legacy path */ }
    return legacyCopy(value);
}

function legacyCopy(value) {
    const doc = globalThis.document;
    if (!doc || !doc.body || typeof doc.createElement !== 'function') return false;
    const previous = doc.activeElement;
    const ta = doc.createElement('textarea');
    ta.value = value;
    ta.setAttribute('readonly', '');
    ta.setAttribute('aria-hidden', 'true');
    ta.style.position = 'fixed';
    ta.style.top = '0';
    ta.style.left = '0';
    ta.style.opacity = '0';
    doc.body.appendChild(ta);
    try {
        ta.select();
        return doc.execCommand('copy') === true;
    } catch {
        return false;
    } finally {
        ta.remove();
        try { if (previous && typeof previous.focus === 'function') previous.focus(); } catch { /* detached */ }
    }
}

/**
 * Spec 046 (FR-024) — the AI chat log follows a new answer only when the reader is already at the
 * bottom. True when `el` is scrolled to within `threshold` px of its end (or has nothing to scroll);
 * a missing element counts as at the bottom.
 */
export function isAtBottom(el, threshold = 8) {
    if (!el) return true;
    return el.scrollTop + el.clientHeight >= el.scrollHeight - threshold;
}

/** Spec 046 (FR-024) — scroll a log to its end. No-op when the element is gone. */
export function scrollToBottom(el) {
    try { if (el) el.scrollTop = el.scrollHeight; } catch { /* detached */ }
}

/**
 * A press on the grey area around a dialog leaves the focus where it is. The browser would move it to the page body, and a dialog that
 * stays open is then deaf to Escape: the second click of a double click whose first click opened the dialog lands there (UI test
 * 2026-12-29, AI-18). Click handlers of the area still run.
 */
if (typeof document !== 'undefined') {
    document.addEventListener?.('mousedown', (e) => { if (e.target?.classList?.contains('akml-scrim')) e.preventDefault(); });
}

/** Scroll an element to the top of its scroll container (the results pane's "jump to set"). */
export function scrollToElement(el) {
    try { if (el && typeof el.scrollIntoView === 'function') el.scrollIntoView({ block: 'start', behavior: 'smooth' }); } catch { /* detached */ }
}

/** Spec 041 (T175) — click an element by id (the editor's hidden file input, for the Open command). */
export function clickElement(id) {
    const el = typeof document !== 'undefined' ? document.getElementById(id) : null;
    if (!el || typeof el.click !== 'function') return false;
    el.click();
    return true;
}
