// Unit tests for akml-ui.js (spec 041 T013, research X9/R5/N21). Run with:
//   node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"
//
// akml-ui.js holds the focus helpers every modal surface shares (dialog host, context menu, cell
// value dialog, connection manager), the tab-strip key trap and the clipboard write. These pin:
//   * the focus stash is a STACK — a menu that opens a dialog must hand focus back to the menu's
//     opener, not lose it (the old single slot in akml-connection-manager.js did);
//   * copyText falls back to execCommand('copy') when the Clipboard API is unavailable (the web
//     edition is served over plain http on a LAN, which is not a secure context);
//   * trapTabStripKeys cancels only the keys the tab strip owns.
import { test, beforeEach } from 'node:test';
import assert from 'node:assert/strict';

// ── Minimal DOM stand-ins ─────────────────────────────────────────────────────────────────────
function element(name, inside = null) {
    return {
        name,
        focused: 0,
        focus() { this.focused++; globalThis.document.activeElement = this; },
        closest(sel) { return inside && inside === sel ? {} : null; },
    };
}

let copied;          // what execCommand('copy') "copied"
let execResult;      // what execCommand returns
let appended;        // elements appended to body (and still attached)

beforeEach(() => {
    copied = null;
    execResult = true;
    appended = [];
    globalThis.document = {
        activeElement: null,
        contains(el) { return el !== null && el.detached !== true; },
        // One open panel: it holds every element made with that panel's selector (the second argument of element()).
        querySelectorAll: (sel) => [{ contains: (el) => el.closest(sel) !== null }],
        addEventListener() { },
        removeEventListener() { },
        body: {
            appendChild(el) { appended.push(el); el.attached = true; },
        },
        createElement(tag) {
            assert.equal(tag, 'textarea');
            return {
                value: '', style: {}, attrs: {},
                setAttribute(k, v) { this.attrs[k] = v; },
                select() { globalThis.document._selected = this; },
                remove() { this.attached = false; },
            };
        },
        execCommand(cmd) {
            assert.equal(cmd, 'copy');
            copied = globalThis.document._selected ? globalThis.document._selected.value : null;
            if (execResult === 'throw') throw new Error('denied');
            return execResult;
        },
    };
    delete globalThis.isSecureContext;
    delete globalThis.navigator;
});

const ui = await import('../../../src/AkmlSql.Web/wwwroot/js/akml-ui.js');

// ── Focus stash stack ─────────────────────────────────────────────────────────────────────────
test('the focus stash is a stack: the last stashed element is restored first', () => {
    const a = element('a');
    const b = element('b');
    document.activeElement = a;
    assert.equal(ui.stashFocus(), true);
    document.activeElement = b;
    assert.equal(ui.stashFocus(), true);

    ui.restoreFocus();
    assert.equal(document.activeElement, b);
    ui.restoreFocus();
    assert.equal(document.activeElement, a);
    ui.restoreFocus();                       // empty stack: a harmless no-op
    assert.equal(document.activeElement, a);
});

test('an element inside the panel is not stashed, so the real return target survives', () => {
    const opener = element('opener');
    const insidePanel = element('field', '.akml-dialog');
    document.activeElement = opener;
    ui.stashFocus('.akml-dialog');
    document.activeElement = insidePanel;
    assert.equal(ui.stashFocus('.akml-dialog'), false);

    ui.restoreFocus();
    assert.equal(document.activeElement, opener);
});

test('a detached element is skipped on restore', () => {
    const gone = element('gone');
    document.activeElement = gone;
    ui.stashFocus();
    gone.detached = true;
    document.activeElement = null;
    ui.restoreFocus();
    assert.equal(gone.focused, 0);
});

// ── copyText ──────────────────────────────────────────────────────────────────────────────────
test('copyText uses the Clipboard API in a secure context', async () => {
    let written = null;
    globalThis.isSecureContext = true;
    globalThis.navigator = { clipboard: { writeText: async (t) => { written = t; } } };

    assert.equal(await ui.copyText('a\tb'), true);
    assert.equal(written, 'a\tb');
    assert.equal(copied, null, 'the legacy path must not run');
});

test('copyText falls back to execCommand when the context is not secure (http on a LAN)', async () => {
    globalThis.isSecureContext = false;
    globalThis.navigator = { clipboard: { writeText: async () => { throw new Error('should not be called'); } } };
    const grid = element('grid');
    document.activeElement = grid;

    assert.equal(await ui.copyText('NULL\t1'), true);
    assert.equal(copied, 'NULL\t1');
    assert.equal(appended.length, 1);
    assert.equal(appended[0].attached, false, 'the helper textarea is removed');
    assert.equal(document.activeElement, grid, 'focus goes back to the element that had it');
});

test('copyText falls back when the Clipboard API rejects', async () => {
    globalThis.isSecureContext = true;
    globalThis.navigator = { clipboard: { writeText: async () => { throw new Error('denied'); } } };

    assert.equal(await ui.copyText('x'), true);
    assert.equal(copied, 'x');
});

test('copyText reports false when every path fails', async () => {
    globalThis.isSecureContext = false;
    execResult = 'throw';
    assert.equal(await ui.copyText('x'), false);

    execResult = false;
    assert.equal(await ui.copyText('x'), false);
});

test('copyText copies null as an empty string', async () => {
    globalThis.isSecureContext = false;
    assert.equal(await ui.copyText(null), true);
    assert.equal(copied, '');
});

// ── trapTabStripKeys ──────────────────────────────────────────────────────────────────────────
function stripElement() {
    const listeners = [];
    return {
        dataset: {},
        addEventListener(type, fn) { assert.equal(type, 'keydown'); listeners.push(fn); },
        fire(key) {
            const e = { key, prevented: false, preventDefault() { this.prevented = true; } };
            listeners.forEach(fn => fn(e));
            return e.prevented;
        },
        count: () => listeners.length,
    };
}

test('trapTabStripKeys cancels only the keys the tab strip owns', () => {
    const el = stripElement();
    ui.trapTabStripKeys(el);
    for (const key of ['ArrowLeft', 'ArrowRight', 'Home', 'End']) {
        assert.equal(el.fire(key), true, `${key} is owned by the tab strip`);
    }
    for (const key of ['Tab', 'Enter', ' ', 'ArrowDown', 'ArrowUp', 'a', 'Escape']) {
        assert.equal(el.fire(key), false, `${key} keeps its default`);
    }
});

test('trapTabStripKeys is idempotent per element', () => {
    const el = stripElement();
    ui.trapTabStripKeys(el);
    ui.trapTabStripKeys(el);
    assert.equal(el.count(), 1);
});

test('trapTabStripKeys tolerates a missing element', () => {
    assert.doesNotThrow(() => ui.trapTabStripKeys(null));
});

// Spec 043 (T016, R10): the query tabs are div tabs, so Space on a tab would scroll the page.
function closableStripElement() {
    const listeners = { keydown: [], mousedown: [] };
    return {
        dataset: {},
        addEventListener(type, fn) { listeners[type].push(fn); },
        fire(key, role) {
            const e = { key, target: { getAttribute: (n) => (n === 'role' ? role : null) }, prevented: false, preventDefault() { this.prevented = true; } };
            listeners.keydown.forEach(fn => fn(e));
            return e.prevented;
        },
        press(button) {
            const e = { button, prevented: false, preventDefault() { this.prevented = true; } };
            listeners.mousedown.forEach(fn => fn(e));
            return e.prevented;
        },
    };
}

test('trapTabStripKeys on a closable strip also owns Space on a tab, never on its close button', () => {
    const el = closableStripElement();
    ui.trapTabStripKeys(el, true);
    assert.equal(el.fire(' ', 'tab'), true);
    assert.equal(el.fire(' ', null), false);
    assert.equal(el.fire('Tab', 'tab'), false);
    assert.equal(el.fire('ArrowRight', 'tab'), true);
});

test('trapTabStripKeys on a closable strip cancels only the middle-button press', () => {
    const el = closableStripElement();
    ui.trapTabStripKeys(el, true);
    assert.equal(el.press(1), true);
    assert.equal(el.press(0), false);
    assert.equal(el.press(2), false);
});

test('revealTab scrolls the named tab into view and tolerates a missing one', () => {
    const calls = [];
    const saved = globalThis.document;
    globalThis.document = { getElementById: (id) => (id === 'doc-tab-q2' ? { scrollIntoView: (o) => calls.push(o) } : null) };
    try {
        ui.revealTab({}, 'doc-tab-q2');
        assert.deepEqual(calls, [{ block: 'nearest', inline: 'nearest' }]);
        assert.doesNotThrow(() => ui.revealTab({}, 'doc-tab-missing'));
        assert.doesNotThrow(() => ui.revealTab(null, 'doc-tab-q2'));
    } finally {
        globalThis.document = saved;
    }
});

// UI review 2026-12-03 (IT3): the close button is a sibling of the role=tab element, both inside .akml-tab-item. Scrolling only
// the tab into view left its close button cut off at the strip's edge, where it could not be clicked.
test('revealTab scrolls the whole tab item into view, so the close button beside the tab is shown too', () => {
    const calls = [];
    const item = { scrollIntoView: (o) => calls.push(['item', o]) };
    const tab = { scrollIntoView: (o) => calls.push(['tab', o]), closest: (sel) => (sel === '.akml-tab-item' ? item : null) };
    const saved = globalThis.document;
    globalThis.document = { getElementById: (id) => (id === 'doc-tab-q12' ? tab : null) };
    try {
        ui.revealTab({}, 'doc-tab-q12');
        assert.deepEqual(calls, [['item', { block: 'nearest', inline: 'nearest' }]]);
    } finally {
        globalThis.document = saved;
    }
});

test('revealTab scrolls the tab itself when it has no item around it (a strip that is not closable)', () => {
    const calls = [];
    const tab = { scrollIntoView: (o) => calls.push(o), closest: () => null };
    const saved = globalThis.document;
    globalThis.document = { getElementById: () => tab };
    try {
        ui.revealTab({}, 'ai-tab-chat');
        assert.deepEqual(calls, [{ block: 'nearest', inline: 'nearest' }]);
    } finally {
        globalThis.document = saved;
    }
});

// UI review 2026-12-03 (IT3): after the window (or a side panel) narrowed the strip, the active tab was left out of view.
function observedStrip(active, size = { scrollWidth: 1334, clientWidth: 1150 }) {
    const listeners = {};
    return {
        dataset: {},
        scrollLeft: 0,
        ...size,
        querySelector(sel) { assert.equal(sel, '.akml-tab-item[data-active="true"]'); return active; },
        addEventListener(type, fn, opts) { listeners[type] = { fn, opts }; },
        listeners,
    };
}

function wheel(init) {
    return { deltaX: 0, deltaY: 0, shiftKey: false, ctrlKey: false, prevented: false, preventDefault() { this.prevented = true; }, ...init };
}

test('watchClosableStrip shows the active tab again whenever the strip changes size', () => {
    const observers = [];
    const saved = globalThis.ResizeObserver;
    globalThis.ResizeObserver = class { constructor(fn) { this.fn = fn; this.targets = []; observers.push(this); } observe(el) { this.targets.push(el); } };
    try {
        const calls = [];
        const list = observedStrip({ scrollIntoView: (o) => calls.push(o) });
        ui.watchClosableStrip(list);
        ui.watchClosableStrip(list);
        assert.equal(observers.length, 1, 'one observer per strip');
        assert.deepEqual(observers[0].targets, [list]);

        observers[0].fn();
        assert.deepEqual(calls, [{ block: 'nearest', inline: 'nearest' }]);

        const empty = observedStrip(null);
        ui.watchClosableStrip(empty);
        assert.doesNotThrow(() => observers[1].fn(), 'a strip with no active tab is left alone');
    } finally {
        if (saved) globalThis.ResizeObserver = saved; else delete globalThis.ResizeObserver;
    }
});

test('watchClosableStrip lets a vertical wheel scroll an overflowing strip sideways', () => {
    const list = observedStrip(null);
    ui.watchClosableStrip(list);
    const handler = list.listeners.wheel;
    assert.ok(handler, 'a wheel listener');
    assert.equal(handler.opts?.passive, false, 'it must be able to cancel the page scroll');

    const down = wheel({ deltaY: 100 });
    handler.fn(down);
    assert.equal(list.scrollLeft, 100);
    assert.equal(down.prevented, true);

    // A horizontal wheel (or Shift+wheel) is the browser's own; Ctrl+wheel is zoom.
    for (const e of [wheel({ deltaX: 40 }), wheel({ deltaY: 100, shiftKey: true }), wheel({ deltaY: 100, ctrlKey: true })]) {
        handler.fn(e);
        assert.equal(e.prevented, false);
    }
    assert.equal(list.scrollLeft, 100);

    // A strip that fits leaves the wheel to the page.
    const fits = observedStrip(null, { scrollWidth: 600, clientWidth: 600 });
    ui.watchClosableStrip(fits);
    const e = wheel({ deltaY: 100 });
    fits.listeners.wheel.fn(e);
    assert.equal(e.prevented, false);
    assert.equal(fits.scrollLeft, 0);
});

test('watchClosableStrip tolerates a missing strip and a browser without ResizeObserver', () => {
    const saved = globalThis.ResizeObserver;
    delete globalThis.ResizeObserver;
    try {
        assert.doesNotThrow(() => ui.watchClosableStrip(null));
        assert.doesNotThrow(() => ui.watchClosableStrip(observedStrip(null)));
    } finally {
        if (saved) globalThis.ResizeObserver = saved;
    }
});

// UI review 2026-12-03 (IT1 = PS3 = TV7): the dialog's prompt confirms on the Enter key-down, closes and hands focus back to the
// control that opened it. Unless that key-down's default is cancelled, the browser sends the same press's keypress to the
// control that has focus now: a button is clicked (the prompt opens again), the editor gets a blank line.
function promptInput() {
    const listeners = [];
    return {
        dataset: {},
        addEventListener(type, fn) { assert.equal(type, 'keydown'); listeners.push(fn); },
        fire(init) {
            const e = { prevented: false, preventDefault() { this.prevented = true; }, ...init };
            listeners.forEach(fn => fn(e));
            return e.prevented;
        },
        count: () => listeners.length,
    };
}

test('suppressEnterDefault cancels the default of Enter in a prompt input, and of no other key', () => {
    const input = promptInput();
    ui.suppressEnterDefault(input);
    assert.equal(input.fire({ key: 'Enter' }), true);
    assert.equal(input.fire({ key: 'Enter', repeat: true }), true, 'a held Enter must not reach the opener either');
    assert.equal(input.fire({ key: 'Enter', shiftKey: true }), true);
    for (const key of ['a', ' ', 'Tab', 'Escape', 'Backspace', 'ArrowLeft', 'Process']) {
        assert.equal(input.fire({ key }), false, `${key} keeps its default`);
    }
});

test('suppressEnterDefault leaves an Enter that ends an IME composition to the browser', () => {
    const input = promptInput();
    ui.suppressEnterDefault(input);
    assert.equal(input.fire({ key: 'Enter', isComposing: true }), false);
    assert.equal(input.fire({ key: 'Enter', keyCode: 229 }), false);
});

test('suppressEnterDefault is idempotent per element and tolerates a missing one', () => {
    const input = promptInput();
    ui.suppressEnterDefault(input);
    ui.suppressEnterDefault(input);
    assert.equal(input.count(), 1);
    assert.doesNotThrow(() => ui.suppressEnterDefault(null));
});

// UI review 2026-12-03 (TH7): the keyboard help of a focused toolbar button was appended to <body>, outside every landmark
// (axe: region). It belongs in the landmark of the control it describes.
function helpDocument() {
    const listeners = {};
    const body = { children: [], appendChild(el) { this.children.push(el); } };
    const doc = {
        body,
        addEventListener(type, fn) { listeners[type] = fn; },
        removeEventListener(type) { delete listeners[type]; },
        createElement() {
            return { style: {}, attrs: {}, offsetWidth: 80, offsetHeight: 20, setAttribute(k, v) { this.attrs[k] = v; }, remove() { this.removed = true; } };
        },
    };
    return { doc, body, fire: (type, e) => listeners[type]?.(e) };
}

function helpOwner(main) {
    const owner = {
        title: 'AI assistance (Ctrl+Shift+A)',
        attrs: {},
        getAttribute(k) { return this.attrs[k] ?? null; },
        setAttribute(k, v) { this.attrs[k] = v; },
        removeAttribute(k) { delete this.attrs[k]; },
        getBoundingClientRect: () => ({ left: 100, bottom: 40 }),
        closest: (sel) => (sel === 'main' ? main : owner),
    };
    return owner;
}

test('keyboard help is added inside the main landmark of the control it describes', () => {
    const { doc, body, fire } = helpDocument();
    const main = { children: [], appendChild(el) { this.children.push(el); } };
    const savedDoc = globalThis.document;
    const savedWindow = globalThis.window;
    globalThis.document = doc;
    globalThis.window = { innerWidth: 1440, innerHeight: 900 };
    try {
        ui.installHelpTooltips();
        const owner = helpOwner(main);
        fire('focusin', { target: owner });
        assert.equal(main.children.length, 1);
        assert.equal(body.children.length, 0);
        assert.equal(main.children[0].attrs.role, 'tooltip');
        assert.equal(owner.attrs['aria-describedby'], 'akml-keyboard-help');

        fire('focusout', {});
        assert.equal(main.children[0].removed, true);

        // Pressed, it keeps the focus (Execute while a query runs): the help goes, or it stands over the editor.
        fire('focusin', { target: owner });
        fire('click', { target: owner });
        assert.equal(main.children[1].removed, true);

        // A control outside <main> (none today) still gets its help, on the page body.
        const outside = helpOwner(null);
        fire('focusin', { target: outside });
        assert.equal(body.children.length, 1);
    } finally {
        ui.disposeHelpTooltips();
        globalThis.document = savedDoc;
        globalThis.window = savedWindow;
    }
});

// UI test 2026-12-29, RT-8: "A query is running" stood under Execute until the focus moved, long after the run.
test('keyboard help goes when the title of its control changes', () => {
    const { doc, fire } = helpDocument();
    const main = { children: [], appendChild(el) { this.children.push(el); } };
    const watches = [];
    const saved = { document: globalThis.document, window: globalThis.window, MutationObserver: globalThis.MutationObserver };
    globalThis.document = doc;
    globalThis.window = { innerWidth: 1440, innerHeight: 900 };
    globalThis.MutationObserver = class {
        constructor(changed) { this.changed = changed; watches.push(this); }
        observe(el, options) { this.el = el; this.options = options; }
        disconnect() { this.el = null; }
    };
    try {
        ui.installHelpTooltips();
        const execute = helpOwner(main);
        execute.title = 'A query is running';
        fire('focusin', { target: execute });
        assert.equal(main.children[0].textContent, 'A query is running');
        assert.equal(watches[0].el, execute);
        assert.deepEqual(watches[0].options, { attributes: true, attributeFilter: ['title'] });

        execute.title = 'Execute (F5)';
        watches[0].changed();
        assert.equal(main.children[0].removed, true);
        assert.equal(execute.getAttribute('aria-describedby'), null);
        assert.equal(watches[0].el, null);   // no longer watched

        fire('focusin', { target: execute });
        assert.equal(main.children[1].textContent, 'Execute (F5)');
    } finally {
        ui.disposeHelpTooltips();
        Object.assign(globalThis, saved);
    }
});

// Spec 043 (review of US1): a closed query tab that had focus hands it to the tab now active.
function fakeStrip() {
    const body = { name: 'body' };
    const tab = { focused: 0, focus() { this.focused++; doc.activeElement = this; } };
    const list = { contains: (n) => n === tab };
    const doc = { body, activeElement: body, getElementById: (id) => (id === 'doc-tab-q1' ? tab : null) };
    return { body, tab, list, doc };
}

test('refocusTabStrip focuses the active tab when the closed one had focus (focus fell to the page body)', () => {
    const { tab, list, doc } = fakeStrip();
    assert.equal(ui.refocusTabStrip(list, 'doc-tab-q1', doc), true);
    assert.equal(tab.focused, 1);
    assert.equal(doc.activeElement, tab);
});

test('refocusTabStrip leaves focus that is elsewhere (the editor, a dialog) where it is', () => {
    const { tab, list, doc } = fakeStrip();
    const editor = { name: 'cm-content' };
    doc.activeElement = editor;
    assert.equal(ui.refocusTabStrip(list, 'doc-tab-q1', doc), false);
    assert.equal(tab.focused, 0);
    assert.equal(doc.activeElement, editor);
});

test('refocusTabStrip tolerates a missing strip, tab or document', () => {
    const { list, doc } = fakeStrip();
    assert.equal(ui.refocusTabStrip(null, 'doc-tab-q1', doc), false);
    assert.equal(ui.refocusTabStrip(list, 'doc-tab-gone', doc), false);
    assert.equal(ui.refocusTabStrip({ contains: () => false }, 'doc-tab-q1', doc), false);
    assert.equal(ui.refocusTabStrip(list, 'doc-tab-q1', null), false);
});

// ── trapListKeys (review WEB-13: History and Snippets lists) ──────────────────────────────────
function listElement() {
    const listeners = [];
    const el = {
        dataset: {},
        addEventListener(type, fn) { assert.equal(type, 'keydown'); listeners.push(fn); },
        fire(key, target = el) {
            const e = { key, target, prevented: false, preventDefault() { this.prevented = true; } };
            listeners.forEach(fn => fn(e));
            return e.prevented;
        },
        count: () => listeners.length,
    };
    return el;
}

test('trapListKeys cancels the list keys, Space only on the list itself, and never Tab', () => {
    const el = listElement();
    ui.trapListKeys(el);
    for (const key of ['ArrowUp', 'ArrowDown', 'Home', 'End']) {
        assert.equal(el.fire(key), true, `${key} is owned by the list`);
    }
    assert.equal(el.fire(' '), true, 'Space selects in a focused listbox');
    assert.equal(el.fire(' ', {}), false, 'Space on a button or checkbox inside keeps its default');
    for (const key of ['Tab', 'Enter', 'Escape', 'a']) {
        assert.equal(el.fire(key), false, `${key} keeps its default`);
    }
});

// ── revealInList (re-review REV-08) ───────────────────────────────────────────────────────────
function scrollList(top, bottom) {
    return { scrollTop: 0, getBoundingClientRect() { return { top, bottom }; } };
}

function withOption(rect, fn) {
    const saved = globalThis.document.getElementById;
    globalThis.document.getElementById = id => id === 'opt' ? { getBoundingClientRect: () => rect } : null;
    try { fn(); } finally { globalThis.document.getElementById = saved; }
}

test('revealInList scrolls the least needed to show an option below the list, and above it', () => {
    const list = scrollList(100, 856);
    withOption({ top: 882, bottom: 924 }, () => ui.revealInList(list, 'opt'));
    assert.equal(list.scrollTop, 68, 'down by exactly the hidden part');

    list.scrollTop = 300;
    withOption({ top: 60, bottom: 102 }, () => ui.revealInList(list, 'opt'));
    assert.equal(list.scrollTop, 260, 'up by exactly the hidden part');
});

test('revealInList leaves a visible option, a missing option and a missing list alone', () => {
    const list = scrollList(100, 856);
    withOption({ top: 200, bottom: 242 }, () => ui.revealInList(list, 'opt'));
    assert.equal(list.scrollTop, 0);
    withOption({ top: 900, bottom: 942 }, () => ui.revealInList(list, 'other'));
    assert.equal(list.scrollTop, 0);
    assert.doesNotThrow(() => withOption({ top: 0, bottom: 1 }, () => ui.revealInList(null, 'opt')));
});

test('trapListKeys is idempotent per element and tolerates a missing one', () => {
    const el = listElement();
    ui.trapListKeys(el);
    ui.trapListKeys(el);
    assert.equal(el.count(), 1);
    assert.doesNotThrow(() => ui.trapListKeys(null));
});

// ── clampToViewport (context menus) ───────────────────────────────────────────────────────────
test('a menu longer than the window scrolls on the side with more room (UI test 2026-12-29, ER-3)', () => {
    assert.equal(ui.menuHeightLimit(82, 400, 900), null);        // fits below
    assert.equal(ui.menuHeightLimit(850, 400, 900), null);       // fits above
    assert.equal(ui.menuHeightLimit(82, 2000, 900), 814);        // under the toolbar button, down to the edge
    assert.equal(ui.menuHeightLimit(700, 2000, 900), 696);       // above
    assert.equal(ui.menuHeightLimit(82, 2000, 200), 160);        // a very low window
});

test('clampToViewport keeps a menu inside the window, flipping at the right and bottom edges', () => {
    assert.deepEqual(ui.clampToViewport(10, 20, 200, 100, 1000, 800), { left: 10, top: 20 });
    // Would overflow right: open to the left of the pointer instead.
    assert.deepEqual(ui.clampToViewport(950, 20, 200, 100, 1000, 800), { left: 750, top: 20 });
    // Would overflow bottom: open above the pointer.
    assert.deepEqual(ui.clampToViewport(10, 780, 200, 100, 1000, 800), { left: 10, top: 680 });
    // Bigger than the window: pinned to the top-left margin.
    assert.deepEqual(ui.clampToViewport(10, 10, 2000, 2000, 1000, 800), { left: 4, top: 4 });
});

test('a menu anchored to its button moves into the window (UI test 2026-12-29, GR-14)', () => {
    assert.equal(ui.shiftInto(500, 774, 1440), 0);
    assert.equal(ui.shiftInto(-159, 115, 800), 163);
    assert.equal(ui.shiftInto(700, 974, 800), -178);
    assert.equal(ui.shiftInto(100, 500, 300), -96);   // wider than the window: its start is seen

    const before = globalThis.window;
    globalThis.window = { ...before, innerWidth: 800 };
    try {
        const menu = left => ({ style: { translate: '5px 0' }, getBoundingClientRect() { return { left, right: left + 274 }; } });
        const out = menu(-159), inside = menu(300);
        ui.keepInWindow(out);
        ui.keepInWindow(inside);
        ui.keepInWindow(null);
        assert.equal(out.style.translate, '163px 0');
        assert.equal(inside.style.translate, '');
    } finally { globalThis.window = before; }
});

// Spec 041 (T175) — the Open command clicks the editor's hidden file input, as the toolbar's Open label does.
test('clickElement clicks the element with that id, and is quiet when there is none', () => {
    let clicks = 0;
    globalThis.document.getElementById = (id) => (id === 'akml-doc-open-input' ? { click() { clicks++; } } : null);

    assert.equal(ui.clickElement('akml-doc-open-input'), true);
    assert.equal(clicks, 1);
    assert.equal(ui.clickElement('nothing-here'), false);
});
