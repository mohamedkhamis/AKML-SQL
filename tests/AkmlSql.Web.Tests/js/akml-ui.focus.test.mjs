// Unit tests for the focus lifecycle and the menu keys of akml-ui.js (UI test 2026-12-29, CN-17 and LQ-4). Run with:
//   node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"
//
// CN-17: a dialog opened from inside another dialog left the keyboard behind both of them, because the dialog below was taken
// for the one that was opening and the wrong entry was given back. LQ-4: a menu command chosen with Enter gave the rest of the
// same key press to whatever had the focus next: the menu opened again, or the dialog the command opened was cancelled.
import { test, beforeEach, afterEach } from 'node:test';
import assert from 'node:assert/strict';

// ── A small page: elements that know their parent, their classes and whether they can take the focus ──────────────────
class Node {
    constructor(name, { classes = [], modal = false, focusable = false, invalid = false } = {}) {
        Object.assign(this, { name, classes, modal, focusable, invalid, children: [], parent: null, dataset: {}, disabled: false, listeners: {}, selected: 0 });
    }
    add(...kids) { for (const k of kids) { k.parent = this; this.children.push(k); } return this; }
    remove() {
        if (this.contains(document.activeElement)) document.activeElement = document.body;   // what the browser does
        this.parent.children = this.parent.children.filter(k => k !== this);
        this.parent = null;
    }
    /** The browser takes the focus away a frame later: until then document.activeElement is still the disabled control. */
    disable({ late = true } = {}) {
        this.disabled = true;
        if (!late && document.activeElement === this) document.activeElement = document.body;
    }
    enable() { this.disabled = false; }
    get parentElement() { return this.parent; }
    get classList() { return { contains: c => this.classes.includes(c) }; }
    compareDocumentPosition(n) { const order = document.all(); return order.indexOf(n) < order.indexOf(this) ? 2 : 4; }
    get isConnected() { return document.contains(this); }
    get offsetParent() { return this.isConnected ? this.parent : null; }
    contains(n) { for (; n; n = n.parent) if (n === this) return true; return false; }
    all() { return this.children.flatMap(k => [k, ...k.all()]); }
    is(selector) {
        return selector.split(',').map(s => s.trim()).some(s =>
            s === '#' + this.name
            || (s.startsWith('.') && this.classes.includes(s.slice(1)))
            || (s.includes('aria-modal') && this.modal)
            || (s.includes('aria-invalid') && this.invalid)
            || (s === 'button:not([disabled])' && this.focusable && !this.disabled)
            || (s === ':disabled' && this.disabled)
            || (s === '[role="option"]' && this.option)
            || (s === 'button' && this.focusable && !this.field && !this.option)
            || (s === 'input' && this.field === 'input'));
    }
    matches(selector) { return this.is(selector); }
    closest(selector) { for (let n = this; n; n = n.parent) if (n.is(selector)) return n; return null; }
    querySelectorAll(selector) { return this.all().filter(n => n.is(selector)); }
    querySelector(selector) { return this.querySelectorAll(selector)[0] ?? null; }
    getAttribute(k) { return k === 'tabindex' && this.modal ? '-1' : null; }
    focus() {
        if (this.disabled || !this.isConnected || !(this.focusable || this.modal)) return;
        for (let n = this; n; n = n.parent) if (n.inert) return;
        document.activeElement = this;
        fire(document, 'focusin', { target: this });
    }
    select() { this.selected++; }
    addEventListener(type, fn) { (this.listeners[type] ??= []).push(fn); }
    removeEventListener(type, fn) { this.listeners[type] = (this.listeners[type] ?? []).filter(f => f !== fn); }
}
function fire(el, type, init = {}) {
    const e = { target: el, prevented: false, stopped: false, repeat: false, ...init,
        preventDefault() { this.prevented = true; }, stopPropagation() { this.stopped = true; }, stopImmediatePropagation() { this.stopped = true; } };
    for (const fn of [...(el.listeners[type] ?? [])]) { fn(e); }
    return e;
}
/** A key event the way the page sees it: the document's capturing listeners first, then the panel around the target. */
function key(target, k, init = {}, type = 'keydown') {
    const first = fire(document, type, { key: k, target, ...init });
    if (first.stopped) return { ...first, reached: false };
    const e = { key: k, target, ...init };
    let prevented = first.prevented;
    for (let n = target; n && n !== document; n = n.parent) prevented = fire(n, type, e).prevented || prevented;
    return { prevented, reached: true };
}

const button = (name, more) => new Node(name, { focusable: true, ...more });
const dialog = (name, ...kids) => new Node(name, { modal: true, classes: ['akml-dialog'] }).add(...kids);

let page, observers, savedDocument;
const saved = {};
beforeEach(() => {
    savedDocument = globalThis.document;
    const body = new Node('body');
    globalThis.document = Object.assign(new Node('#document'), { body });
    document.add(body);
    document.activeElement = body;
    page = new Node('page'); body.add(page);
    observers = [];
    for (const k of ['MutationObserver', 'requestAnimationFrame', 'addEventListener', 'removeEventListener']) saved[k] = globalThis[k];
    globalThis.MutationObserver = class { constructor(fn) { this.fn = fn; observers.push(this); } observe(el, o) { this.el = el; this.options = o; } disconnect() { this.off = true; } };
    globalThis.requestAnimationFrame = fn => { fn(); return 1; };
});
afterEach(() => {
    while (ui.restoreFocus()) { /* leave no entry for the next test */ }
    globalThis.document = savedDocument;
    for (const [k, v] of Object.entries(saved)) if (v === undefined) delete globalThis[k]; else globalThis[k] = v;
});
/** The page changed: every live observer hears about it, as after a render. */
const rendered = () => observers.filter(o => !o.off).forEach(o => o.fn([]));

const ui = await import('../../../src/AkmlSql.Web/wwwroot/js/akml-ui.js');

/** The page of CN-17: "Connect to database" open over the page, with the focus on its Delete button. */
function connectDialog() {
    const opener = button('status-connection'), name = button('conn-name'), close = button('conn-close'), del = button('conn-delete');
    const connect = dialog('connect', close, name, del);
    page.add(opener);
    opener.focus();
    document.body.add(connect);
    assert.equal(ui.stashFocus('.akml-dialog'), true);
    ui.focusFirst(connect, '#conn-name');
    ui.trapTab(connect);
    del.focus();
    return { opener, name, close, del, connect };
}

// ── A text of a dialog has the focus, and only disabled buttons come after it (LN-3) ─────────────────────────────────
test('Tab from the last text of a dialog stays in the dialog', () => {
    const close = button('close'), add = button('add'), wait = button('wait'), connect = button('connect'), panel = dialog('connect-dialog', close, add, wait, connect);
    wait.getAttribute = k => k === 'tabindex' ? '-1' : null;   // a text the dialog put the focus on, not a stop of Tab
    connect.disable();
    document.body.add(panel);
    ui.focusFirst(panel, '#wait');
    ui.trapTab(panel);
    assert.equal(document.activeElement, wait);

    assert.equal(key(wait, 'Tab').prevented, true);
    assert.equal(document.activeElement, close);

    wait.focus();
    connect.enable();
    assert.equal(key(wait, 'Tab').prevented, false);   // the browser goes on to Connect by itself
});

// ── A double click on a button, or an entry of a list, of a dialog (LQ-5) ────────────────────────────────────────────
for (const kind of ['button', 'option']) test(`the second click of a double click on a ${kind} that closed a dialog does not reach the page under it`, () => {
    const save = button('save'), box = new Node('name', { focusable: true }), panel = dialog('save-dialog', box, save);
    save.option = kind === 'option';
    box.field = 'input';
    document.body.add(panel);
    ui.holdDoubleClick(panel);
    ui.holdDoubleClick(panel);
    const click = (target, type, detail) => fire(document, type, { target, type, detail });

    fire(panel, 'click', { target: box, type: 'click', detail: 1 });
    assert.equal(click(box, 'mousedown', 2).stopped, false, 'a double click in a box selects a word');

    fire(panel, 'click', { target: save, type: 'click', detail: 0 });   // Enter on the button
    assert.equal(click(page, 'mousedown', 2).stopped, false);

    fire(panel, 'click', { target: save, type: 'click', detail: 1 });
    panel.remove();
    for (const type of ['mousedown', 'mouseup', 'click', 'dblclick']) {
        const e = click(page, type, 2);
        assert.ok(e.stopped && e.prevented, type);
    }
    assert.equal(click(page, 'mousedown', 1).stopped, false, 'a new click counts');
    assert.equal(click(page, 'mousedown', 2).stopped, false, 'and so does a double click of its own');
});

// ── Back to the SQL editor (LQ-5) ───────────────────────────────────────────────────────────────────────────────────
test('the SQL editor takes the focus when a closing dialog has nowhere to give it back to, but not past another dialog', () => {
    const editor = new Node('editor', { focusable: true }), box = button('box'), list = dialog('list', box);
    page.add(editor);
    editor.is = s => s === '.akml-workspace .cm-content';
    document.body.add(list);
    ui.stashFocus(list);   // a fresh page: the focus is on the body
    box.focus();
    ui.trapTab(list);
    assert.equal(ui.restoreFocus(), false);

    const other = dialog('question', button('yes'));
    document.body.add(other);
    ui.trapTab(other);
    assert.equal(ui.focusSqlEditor(list), false);
    other.remove();

    assert.equal(ui.focusSqlEditor(list), true);
    assert.equal(document.activeElement, editor);
    editor.remove();
    assert.equal(ui.focusSqlEditor(list), false, 'a page without the editor');
});

// ── "Skip to content" (CD-5) ─────────────────────────────────────────────────────────────────────────────────────────────
test('skip to content goes to the SQL editor, on another page to its title, and nothing but Tab goes to the button', () => {
    const skip = button('skip', { classes: ['akml-skip'] }), nav = button('nav'), editor = new Node('editor', { focusable: true }), title = button('title');
    title.hasAttribute = () => false; title.setAttribute = (k, v) => { title[k] = v; };
    editor.is = s => s === '.akml-workspace .cm-content';
    title.is = s => s === 'main h1';
    page.add(skip, nav, editor, title);

    ui.focusFirst(page);
    assert.equal(document.activeElement, nav, 'a page that looks for a place for the focus passes the button over');

    skip.focus();
    assert.equal(ui.skipToContent(), true);
    assert.equal(document.activeElement, editor);
    assert.equal(title.tabindex, undefined);

    editor.remove();
    skip.focus();
    assert.equal(ui.skipToContent(), true);
    assert.equal(document.activeElement, title);
    assert.equal(title.tabindex, '-1');
});

test('skip to content goes where the page says it begins, and past a place that cannot take the focus', () => {
    const heading = (name, selector) => {
        const node = button(name);
        node.hasAttribute = () => false; node.setAttribute = (k, v) => { node[k] = v; }; node.is = s => s === selector;
        return node;
    };
    const skip = button('skip', { classes: ['akml-skip'] }), main = heading('main', 'main');
    const title = heading('title', 'main h1'), section = heading('section', 'main [data-skip-target]');
    main.add(title, section);
    page.add(skip, main);

    skip.focus();
    assert.equal(ui.skipToContent(), true);
    assert.equal(document.activeElement, section, 'Settings: past the list of sections');
    assert.equal(section.tabindex, '-1');

    section.focusable = false;   // not shown
    skip.focus();
    assert.equal(ui.skipToContent(), true);
    assert.equal(document.activeElement, title);

    title.focusable = false;     // the results fill the editor page
    skip.focus();
    assert.equal(ui.skipToContent(), true);
    assert.equal(document.activeElement, main);
});

// ── The page is covered while the server is out of reach (CN-8) ─────────────────────────────────────────────────────────
function coveredPage() {
    const editor = button('editor'), field = button('field'), user = dialog('user', field), cover = new Node('cover', { modal: true, classes: ['cover'] });
    page.add(editor, user);
    page.inert = false;
    page.hasAttribute = () => page.inert;
    ui.keepFocusOverInert(page, '.cover');
    return {
        editor, field, user, cover,
        down() { page.inert = true; document.body.add(cover); rendered(); },
        up() { page.inert = false; cover.remove(); rendered(); },
        /** A dialog of the page opens, the way DialogHost does it. */
        open(name) {
            const box = button(name + '-box'), panel = dialog(name, button(name + '-x'), box);
            page.add(panel);
            ui.stashFocus(panel);
            ui.focusFirst(panel, '#' + box.name);
            ui.trapTab(panel);
            return { panel, box, close() { panel.remove(); return ui.restoreFocus(); } };
        },
    };
}

test('the editor has the focus again when the cover goes, and the cover has it meanwhile', () => {
    const p = coveredPage();
    p.editor.focus();
    p.down();
    assert.equal(document.activeElement, p.cover);
    p.down();   // another render of the same outage
    p.up();
    assert.equal(document.activeElement, p.editor);
});

test('a field that is gone when the server is back hands the focus to its dialog', () => {
    const p = coveredPage();
    p.field.focus();
    p.down();
    p.field.remove();
    p.up();
    assert.equal(document.activeElement, p.user);
});

test('a control that is gone and was in no dialog hands the focus to the open dialog, else to the page\'s heading', () => {
    const p = coveredPage();
    const title = button('admin-title');
    title.hasAttribute = () => false; title.setAttribute = (k, v) => { title[k] = v; };
    const main = button('main'); main.add(title);
    page.add(main);
    const find = page.querySelector.bind(page);
    page.querySelector = s => s === 'main h1' ? title : find(s);
    p.editor.focus();
    p.down();
    p.editor.remove();
    p.up();
    assert.equal(document.activeElement, title);
    assert.equal(title.tabindex, '-1');

    const row = button('row'); page.add(row); row.focus();
    ui.trapTab(p.user);
    p.down();
    row.remove();
    p.up();
    assert.equal(document.activeElement, p.user);
    ui.untrapTab(p.user);
});

// FS-3: a save that got no answer opened its dialog again under the cover. The focus went back to the editor behind it, and the
// name that was typed next went into the query.
test('a dialog that opened under the cover has the focus when the cover goes, and gives it back to where it was before', () => {
    const p = coveredPage();
    p.editor.focus();
    p.down();
    const save = p.open('save');
    assert.equal(document.activeElement, p.cover, 'nothing under the cover takes the focus');
    p.up();
    assert.equal(document.activeElement, save.box);
    assert.equal(save.close(), true);
    assert.equal(document.activeElement, p.editor);
});

test('a dialog that opened under the cover with a name to type over has the focus in that box', () => {
    const p = coveredPage();
    p.editor.focus();
    p.down();
    const name = button('name'), save = dialog('save', button('close'), name);
    page.add(save);
    ui.stashFocus(save);
    ui.selectText(name);
    ui.trapTab(save);
    assert.equal(document.activeElement, p.cover);
    p.up();
    assert.equal(document.activeElement, name);
    assert.equal(name.selected, 1);
});

test('a dialog that opened under the cover above another one gives the focus back to its place in that one', () => {
    const p = coveredPage();
    p.editor.focus();
    const connect = p.open('connect'), del = button('delete');
    connect.panel.add(del);
    del.focus();
    p.down();
    const question = p.open('question');
    p.up();
    assert.equal(document.activeElement, question.box);
    question.close();
    assert.equal(document.activeElement, del);
    connect.close();
    assert.equal(document.activeElement, p.editor);
});

test('two dialogs that opened under the cover: the focus is in the upper one, then in the one below, then where it was', () => {
    const p = coveredPage();
    p.editor.focus();
    p.down();
    const connect = p.open('connect'), question = p.open('question');
    p.up();
    assert.equal(document.activeElement, question.box);
    question.close();
    assert.equal(document.activeElement, connect.box);
    connect.close();
    assert.equal(document.activeElement, p.editor);
});

test('a dialog that opened under the cover takes a focus that was nowhere before, and one that is open already keeps it', () => {
    const p = coveredPage();
    p.down();
    const first = p.open('first');
    p.up();
    assert.equal(document.activeElement, first.box);
    p.down();
    p.up();
    assert.equal(document.activeElement, first.box, 'open since before this cover');
    assert.equal(first.close(), false, 'the caller chooses a place');
});

// CN-8: the cell editor saved the half-typed value when the cover took the focus, and went; the rest was typed into nothing.
test('a cell editor under the cover does not hear that it lost the focus, so it stays open', () => {
    const global = new Node('window');
    globalThis.addEventListener = (t, f) => global.addEventListener(t, f);
    globalThis.removeEventListener = (t, f) => global.removeEventListener(t, f);
    const p = coveredPage(), cell = button('cell'), other = button('other');
    cell.dataset.keepsOpen = '';
    page.add(cell, other);
    const heard = (el, type) => !fire(global, type, { target: el }).stopped;
    cell.focus();
    assert.ok(heard(cell, 'blur'), 'a click elsewhere still commits');
    p.down();
    for (const type of ['blur', 'change', 'focusout']) assert.equal(heard(cell, type), false, type);
    assert.ok(heard(other, 'change'), 'other fields are not concerned');
    p.up();
    assert.equal(document.activeElement, cell);
    assert.ok(heard(cell, 'blur'));

    other.focus();
    p.down();
    assert.ok(heard(other, 'change'), 'an ordinary field keeps its change event: its value would be lost');
    p.up();
});

test('a control that is gone hands the focus to the nearest control around it before the page\'s heading', () => {
    const p = coveredPage(), grid = button('grid'), input = button('input');
    grid.tabIndex = 0;
    const title = button('admin-title');
    const find = page.querySelector.bind(page);
    page.querySelector = s => s === 'main h1' ? title : find(s);
    page.add(title, grid.add(input));
    input.focus();
    p.down();
    input.remove();
    p.up();
    assert.equal(document.activeElement, grid);
});

test('focus that was nowhere stays nowhere, and an earlier outage is forgotten', () => {
    const p = coveredPage();
    p.editor.focus();
    p.down(); p.up();
    document.activeElement = document.body;
    p.down();
    assert.equal(document.activeElement, p.cover);
    p.up();
    assert.equal(document.activeElement, document.body);
});

// ── One dialog above another ─────────────────────────────────────────────────────────────────────────────────────────
for (const how of ['selector', 'element']) {
    test(`a dialog opened from inside another gives the focus back inside the one below (${how})`, () => {
        const { opener, del, connect } = connectDialog();
        const cancel = button('cancel'), question = dialog('question', cancel);
        document.body.add(question);

        assert.equal(ui.stashFocus(how === 'element' ? question : '.akml-dialog'), true);
        ui.trapTab(question);
        cancel.focus();
        question.remove();
        assert.equal(ui.restoreFocus(), true);
        assert.equal(document.activeElement, del);

        connect.remove();
        ui.restoreFocus();
        assert.equal(document.activeElement, opener, 'the dialog below still returns to its own opener');
    });
}

test('a second call while the opening dialog already has the focus stores nothing', () => {
    const { del, opener, connect } = connectDialog();
    del.focus();
    assert.equal(ui.stashFocus('.akml-dialog'), false);
    assert.equal(ui.stashFocus(connect), false);
    connect.remove();
    ui.restoreFocus();
    assert.equal(document.activeElement, opener);
});

test('when the element below is gone, the focus stays in its dialog, not behind it', () => {
    const { name, connect, opener } = connectDialog();
    const row = button('row');
    connect.add(row);
    row.focus();
    const cancel = button('cancel'), question = dialog('question', cancel);
    document.body.add(question);
    ui.stashFocus(question);
    cancel.focus();
    question.remove();
    row.remove();

    assert.equal(ui.restoreFocus(), true);
    assert.equal(document.activeElement, name, 'where the dialog started');
    connect.remove();
    ui.restoreFocus();
    assert.equal(document.activeElement, opener);
});

test('a dialog without a preferred field takes the focus itself', () => {
    const row = button('row'), below = dialog('below', button('x'), row);
    document.body.add(below);
    ui.trapTab(below);
    row.focus();
    const question = dialog('question', button('ok'));
    document.body.add(question);
    ui.stashFocus(question);
    question.remove();
    row.remove();
    ui.restoreFocus();
    assert.equal(document.activeElement, below);
});

test('a button that never had the focus (a click in Safari) still returns the focus to the dialog below', () => {
    const { connect } = connectDialog();
    document.activeElement = document.body;
    const question = dialog('question', button('ok'));
    document.body.add(question);
    ui.stashFocus(question);
    question.remove();
    ui.restoreFocus();
    assert.ok(connect.contains(document.activeElement));
});

// ── AD-2: a cover over the whole page (the change-password page) ──────────────────────────────────────────────────────
function coverPage() {
    const box = button('box'), cover = new Node('cover', { modal: true, classes: ['cover'] }).add(box);
    document.body.add(cover);
    ui.stashFocus(cover);
    box.focus();
    return { cover, box };
}

test('a cover that goes gives the focus back, also into the dialog it covered', () => {
    const { del, connect } = connectDialog();
    const { cover } = coverPage();
    cover.remove();
    assert.equal(ui.uncoverFocus('.cover'), true);
    assert.equal(document.activeElement, del);
    connect.remove();
    assert.equal(ui.restoreFocus(), true);
    assert.equal(document.activeElement.name, 'status-connection');
});

test('a question that opened under the cover has the focus afterwards, and gives it back to where it was before', () => {
    const editor = button('editor');
    page.add(editor);
    editor.focus();
    const { cover, box } = coverPage();
    const cancel = button('cancel'), question = dialog('question', cancel);
    document.body.add(question);
    ui.stashFocus(question);      // the page under the cover is inert: the question cannot take the focus
    ui.trapTab(question);
    assert.equal(document.activeElement, box);
    cover.remove();

    assert.equal(ui.uncoverFocus('.cover'), true);
    assert.ok(question.contains(document.activeElement), 'not behind the question');
    question.remove();
    assert.equal(ui.restoreFocus(), true);
    assert.equal(document.activeElement, editor);
});

test('without a cover on the stack nothing moves', () => {
    const row = button('row');
    page.add(row);
    row.focus();
    assert.equal(ui.uncoverFocus('.cover'), false);
    assert.equal(document.activeElement, row);
});

test('restoreFocus says when the element is gone from the page, so the caller can choose a place', () => {
    const row = button('row');
    page.add(row);
    row.focus();
    ui.stashFocus();
    row.remove();
    assert.equal(ui.restoreFocus(), false);
    assert.equal(document.activeElement, document.body);
});

test('an entry left over by a surface that never gave it back does not hide the right one', () => {
    const { opener, connect } = connectDialog();
    const gone = button('gone'), left = dialog('left', button('x'));
    page.add(gone);
    gone.focus();
    document.body.add(left);
    ui.stashFocus(left);
    left.remove(); gone.remove(); connect.remove();
    ui.restoreFocus();
    assert.equal(document.activeElement, opener);
});

// ── Focus lost while a dialog is open ────────────────────────────────────────────────────────────────────────────────
test('trapTab brings the focus back when the focused control of the open dialog is removed', () => {
    const { name, connect } = connectDialog();
    const row = button('row');
    connect.add(row);
    row.focus();
    row.remove();
    rendered();
    assert.equal(document.activeElement, name);
});

// The button that refreshes the database list is disabled while it loads. The focus went to the connection's name, and what was
// typed next changed the name.
for (const late of [true, false]) test(`a control that is only disabled keeps its place: the dialog itself has the focus until it is enabled again (late: ${late})`, () => {
    const { del, connect } = connectDialog();
    assert.deepEqual(observers[0].options.attributeFilter, ['disabled']);
    del.disable({ late });
    rendered();
    assert.equal(document.activeElement, connect, 'Escape works, and typing changes no field');
    rendered();
    assert.equal(document.activeElement, connect);
    del.enable();
    rendered();
    assert.equal(document.activeElement, del);
});

test('a control that was disabled does not take the focus back from where the user went', () => {
    const { name, del, connect } = connectDialog();
    del.disable();
    rendered();
    name.focus();
    del.enable();
    rendered();
    assert.equal(document.activeElement, name);
    connect.focus();
    del.disable(); del.enable();
    rendered();
    assert.equal(document.activeElement, connect, 'nor later');
});

test('a control that was disabled and enabled within one frame has the focus again', () => {
    const { del } = connectDialog();
    const frames = [];
    globalThis.requestAnimationFrame = fn => frames.push(fn);
    del.disable();
    rendered();
    del.enable();
    frames.forEach(fn => fn());
    assert.equal(document.activeElement, del);
});

test('Tab goes on from the control that is disabled, not from the start of the dialog', () => {
    const { close, name, del, connect } = connectDialog();
    const connectButton = button('conn-connect');
    connect.add(connectButton);
    for (const [shiftKey, expected] of [[false, connectButton], [true, name]]) {
        del.focus();
        del.disable();
        rendered();
        assert.equal(key(connect, 'Tab', { shiftKey }).prevented, true);
        assert.equal(document.activeElement, expected);
        del.enable();
    }
    connectButton.focus();
    connectButton.disable();
    rendered();
    key(connect, 'Tab');
    assert.equal(document.activeElement, close, 'the last one wraps');
});

test('Shift+Tab on the dialog itself stays in the dialog', () => {
    const { del, connect } = connectDialog();
    connect.focus();
    assert.equal(key(connect, 'Tab', { shiftKey: true }).prevented, true);
    assert.equal(document.activeElement, del);
});

test('a question about a control that is disabled when it closes gives the focus to the dialog below, not to a text box', () => {
    const { del, connect } = connectDialog();
    const cancel = button('cancel'), question = dialog('question', cancel);
    document.body.add(question);
    ui.stashFocus(question);
    cancel.focus();
    question.remove();
    del.disable();                              // the deleted connection: nothing is selected any more
    assert.equal(ui.restoreFocus(), true);
    assert.equal(document.activeElement, connect);
});

test('a press on the dimmed page beside a dialog leaves the focus in the dialog', () => {
    const ok = button('ok'), question = dialog('question', ok), scrim = new Node('scrim', { classes: ['akml-scrim'] }).add(question);
    document.body.add(scrim);
    ui.trapTab(question);
    const press = target => fire(scrim, 'mousedown', { target }).prevented;
    assert.equal(press(scrim), true);
    assert.equal(press(ok), false, 'a control in the dialog keeps the browser\'s own action');
    assert.equal(press(question), false);
    ui.untrapTab(question);
    assert.equal(press(scrim), false);
});

test('trapTab leaves the focus alone while it is somewhere, in this dialog or in one above', () => {
    const { del } = connectDialog();
    rendered();
    assert.equal(document.activeElement, del);

    const ok = button('ok'), question = dialog('question', ok);
    document.body.add(question);
    ui.stashFocus(question);
    ui.trapTab(question);
    ok.focus();
    rendered();
    assert.equal(document.activeElement, ok);
    question.remove();                          // focus is on the body until restoreFocus runs
    observers[0].fn([]);
    assert.equal(document.activeElement, document.body, 'the dialog below did not have the focus, so it does not take it');
    ui.restoreFocus();
});

test('untrapTab lets Tab go again and stops watching', () => {
    const { connect, close, del } = connectDialog();
    del.focus();
    assert.equal(key(del, 'Tab').prevented, true, 'Tab on the last control wraps');
    assert.equal(document.activeElement, close);
    ui.untrapTab(connect);
    del.focus();
    assert.equal(key(del, 'Tab').prevented, false);
    assert.equal(observers[0].off, true);
    assert.doesNotThrow(() => ui.untrapTab(null));
});

// ── Small helpers for the dialogs and pages ──────────────────────────────────────────────────────────────────────────
test('focusIfLost moves the focus only when it is gone', () => {
    const a = button('a'), b = button('b'), list = new Node('list').add(a, b);
    page.add(list);
    a.focus();
    assert.equal(ui.focusIfLost(list, '#b'), false);
    assert.equal(document.activeElement, a);
    a.remove();
    assert.equal(ui.focusIfLost(list, '#b'), true);
    assert.equal(document.activeElement, b);
    b.disable();
    assert.equal(ui.focusIfLost(list), false, 'nothing left to take it');
});

// UI test 2026-12-29: F8 and Ctrl+R hide the panel that has the focus. The browser still calls its control active for a frame.
test('focusIfLost takes the focus out of a panel that was hidden', () => {
    const cell = button('cell'), strip = button('strip'), workspace = new Node('workspace').add(cell, strip);
    page.add(workspace);
    cell.getClientRects = () => [{}];
    cell.focus();
    assert.equal(ui.focusIfLost(workspace, '#strip'), false);
    cell.getClientRects = () => [];
    assert.equal(ui.focusIfLost(workspace, '#strip'), true);
    assert.equal(document.activeElement, strip);
});

// UI test 2026-12-29, CC-1: "Loading..." took the place of Try again while the list was read again.
test('focusElementIfLost moves the focus only when it is gone, and bears an element that left', () => {
    const retry = button('retry'), text = button('text');
    page.add(retry, text);
    retry.focus();
    ui.focusElementIfLost(text);
    assert.equal(document.activeElement, retry);
    retry.remove();
    assert.doesNotThrow(() => ui.focusElementIfLost(null));
    ui.focusElementIfLost(text);
    assert.equal(document.activeElement, text);
});

// ── The title of the page (PO-4, PO-5) ───────────────────────────────────────────────────────────────────────────────
/** A page whose title is no control: it takes the focus once it has a tabindex, as in the browser. */
function titledPage() {
    const title = new Node('title');
    title.hasAttribute = () => title.focusable;
    title.setAttribute = (k, v) => { assert.deepEqual([k, v], ['tabindex', '-1']); title.focusable = true; };
    const focus = title.focus;
    title.focus = (options) => { title.options = options; focus.call(title); };
    page.add(title);
    const find = document.querySelector.bind(document);
    document.querySelector = s => s === 'main h1' ? (title.isConnected ? title : null)
        : s === '[aria-modal="true"]' ? find('aria-modal') : find(s);
    return title;
}

test('focusPageTitleIfLost gives a focus that is nowhere to the title of the page, without scrolling', () => {
    const link = button('link'), title = titledPage();
    page.add(link);
    link.focus();
    link.remove();
    assert.equal(ui.focusPageTitleIfLost(), true);
    assert.equal(document.activeElement, title);
    assert.deepEqual(title.options, { preventScroll: true });
});

test('focusPageTitleIfLost leaves a focus that is somewhere, an open dialog and a page without a title alone', () => {
    const box = button('box'), title = titledPage();
    page.add(box);
    box.focus();
    assert.equal(ui.focusPageTitleIfLost(), false);
    assert.equal(document.activeElement, box);

    box.remove();
    const question = dialog('question', button('ok'));
    document.body.add(question);
    assert.equal(ui.focusPageTitleIfLost(), false, 'the dialog takes the focus itself');
    question.remove();

    title.remove();
    assert.equal(ui.focusPageTitleIfLost(), false);
    assert.equal(document.activeElement, document.body);
});

test('focusPageTitleIfLost asked while a dialog is open is done when the dialog closes and its opener is gone', () => {
    // The question "Delete agent" was open when the section went away: Escape left the focus on the page body.
    const { opener, del, connect } = connectDialog(), title = titledPage();
    const question = dialog('question', button('cancel'));
    document.body.add(question);
    ui.stashFocus(question);
    opener.remove();
    assert.equal(ui.focusPageTitleIfLost(), false);

    question.remove();
    assert.equal(ui.restoreFocus(), true);
    assert.equal(document.activeElement, del, 'the dialog below has it first');
    connect.remove();
    assert.equal(ui.restoreFocus(), true);
    assert.equal(document.activeElement, title);
});

test('the title takes the focus also from a surface that is still in the page while it closes (the command palette)', () => {
    const field = button('field'), title = titledPage(), search = button('search');
    page.add(field);
    field.focus();
    const palette = dialog('palette', search);
    document.body.add(palette);
    search.focus();
    assert.equal(ui.focusAwaitedTitle(palette), false, 'nobody asked for it');
    field.remove();
    ui.focusPageTitleIfLost();
    assert.equal(document.activeElement, search);
    assert.equal(ui.focusAwaitedTitle(palette), true);
    assert.equal(document.activeElement, title);
    page.add(field);
    field.focus();
    assert.equal(ui.focusAwaitedTitle(palette), false, 'once');
});

test('restoreFocus gives the title a focus that is still in the dialog that closes, never one in a dialog that stays open', () => {
    const { opener, connect } = connectDialog(), title = titledPage();
    opener.remove();
    ui.focusPageTitleIfLost();
    assert.equal(ui.restoreFocus(), true);   // "Connect to database" asks before the render that takes it away
    assert.equal(document.activeElement, title);
    connect.remove();

    const save = button('save'), stays = dialog('stays', save);   // open, and not on the focus stack
    document.body.add(stays);
    save.focus();
    ui.focusPageTitleIfLost();
    const question = dialog('question', button('cancel'));
    document.body.add(question);
    ui.stashFocus(question);
    question.remove();
    ui.restoreFocus();
    assert.equal(document.activeElement, save);
});

test('restoreFocus takes the title only when it was asked for, and never in place of an opener that is still there', () => {
    const { opener, connect } = connectDialog();
    titledPage();
    ui.focusPageTitleIfLost();
    connect.remove();
    ui.restoreFocus();
    assert.equal(document.activeElement, opener);

    const next = dialog('next', button('ok'));
    document.body.add(next);
    ui.stashFocus(next);
    opener.remove();
    next.remove();
    assert.equal(ui.restoreFocus(), false, 'the caller chooses a place');
    assert.equal(document.activeElement, document.body);
});

test('focusFirstInvalid focuses the first field marked wrong', () => {
    const ok = button('name'), wrong = button('server', { invalid: true }), alsoWrong = button('port', { invalid: true });
    const form = dialog('form', ok, wrong, alsoWrong);
    document.body.add(form);
    ok.focus();
    assert.equal(ui.focusFirstInvalid(form), true);
    assert.equal(document.activeElement, wrong);
    wrong.invalid = alsoWrong.invalid = false;
    ok.focus();
    assert.equal(ui.focusFirstInvalid(form), false);
    assert.equal(document.activeElement, ok);
    assert.equal(ui.focusFirstInvalid(null), false);
});

test('showBesideFocus brings the messages into view, then the field that has the focus', () => {
    const seen = [], messages = button('messages'), box = button('min-length');
    for (const el of [messages, box]) el.scrollIntoView = (how) => seen.push([el.id ?? el.name, how.block]);
    document.body.add(messages);
    document.body.add(box);
    box.focus();

    ui.showBesideFocus(messages);

    assert.equal(seen.length, 2);
    assert.deepEqual(seen.map(s => s[1]), ['nearest', 'nearest']);
    assert.notEqual(seen[0][0], seen[1][0]);
    box.closest = (selector) => selector === '.akml-field' ? { scrollIntoView: () => seen.push(['with its label']) } : null;
    ui.showBesideFocus(null);
    assert.deepEqual(seen.at(-1), ['with its label']);
});

test('selectText focuses a prefilled box with its text selected', () => {
    const box = button('name');
    page.add(box);
    ui.selectText(box);
    assert.equal(document.activeElement, box);
    assert.equal(box.selected, 1);
    assert.doesNotThrow(() => ui.selectText(null));
});

// ── One key press, one action ────────────────────────────────────────────────────────────────────────────────────────
function openMenu() {
    const opener = button('more'), item = button('delete-folder'), menu = new Node('menu', { classes: ['akml-menu'] }).add(item);
    page.add(opener, menu);
    ui.trapMenuKeys(menu);
    ui.trapMenuKeys(menu);
    item.focus();
    return { opener, item, menu };
}

test('trapMenuKeys cancels the default of the keys the menu acts on, and of no other key', () => {
    const { item, menu } = openMenu();
    assert.equal(menu.listeners.keydown.length, 1, 'once per element');
    for (const k of ['Enter', ' ', 'ArrowDown', 'ArrowUp', 'ArrowLeft', 'ArrowRight', 'Home', 'End', 'Tab']) {
        assert.equal(key(item, k).prevented, true, k);
        key(item, k, {}, 'keyup');
    }
    for (const k of ['a', 'Escape', 'F5']) assert.equal(key(item, k).prevented, false, k);
    assert.doesNotThrow(() => ui.trapMenuKeys(null));
});

for (const k of ['Enter', ' ']) {
    test(`the rest of a held ${JSON.stringify(k)} that chose a command reaches nothing else`, () => {
        const { item, menu } = openMenu();
        key(item, k);
        menu.remove();
        const cancel = button('cancel');
        document.body.add(dialog('question', cancel));
        cancel.focus();

        assert.deepEqual([key(cancel, k, { repeat: true }).prevented, key(cancel, k, { repeat: true }).reached], [true, false]);
        assert.equal(key(cancel, k, {}, 'keyup').prevented, true, 'Space presses a button when it is let go');
        const next = key(cancel, k);
        assert.deepEqual([next.prevented, next.reached], [false, true], 'the next press is the dialog\'s own');
        assert.deepEqual([document.listeners.keydown.length, document.listeners.keyup.length], [0, 0], 'nothing stays behind');
    });
}

test('another key pressed meanwhile is not held back', () => {
    const { item, menu } = openMenu();
    key(item, 'Enter');
    menu.remove();
    const box = button('name');
    page.add(box);
    assert.deepEqual([key(box, 'a').prevented, key(box, 'a').reached], [false, true]);
    key(box, 'Enter', {}, 'keyup');
});

test('suppressEnterDefault also holds back the rest of the press that confirmed', () => {
    const box = button('name'), opener = button('opener');
    page.add(box, opener);
    ui.suppressEnterDefault(box);
    box.focus();
    key(box, 'Enter');
    opener.focus();
    assert.equal(key(opener, 'Enter', { repeat: true }).reached, false);
    key(opener, 'Enter', {}, 'keyup');
    assert.equal(key(opener, 'Enter').prevented, false);
});

test('a held Enter does not press the buttons of the dialog it opened', () => {
    const cancel = button('cancel'), opener = button('opener'), question = dialog('question', cancel);
    page.add(opener);
    document.body.add(question);
    ui.trapTab(question);
    cancel.focus();
    assert.equal(key(cancel, 'Enter', { repeat: true }).prevented, true, 'the press belongs to the button that opened the dialog');
    assert.equal(key(cancel, 'Enter').prevented, false, 'a press of its own works');
    question.remove();
    opener.focus();
    assert.equal(key(opener, 'Enter', { repeat: true }).reached, false, 'and does not open the dialog again');
    key(opener, 'Enter', {}, 'keyup');
});

test('a held Enter sends a form of the page once, and does not press what takes its place (UI test 2026-12-29, SI-19)', () => {
    const box = button('password-current'), area = dialog('password-area', box), again = button('change-password');
    box.field = 'input';
    page.add(area); page.add(again);
    ui.holdEnterRepeats(area);
    ui.holdEnterRepeats(area);
    assert.equal(area.listeners.keydown.length, 1, 'once per form');
    box.focus();
    assert.equal(key(box, 'Enter', { repeat: true }).prevented, true, 'the press that opened the form does not send it');
    assert.equal(key(box, 'Enter').prevented, false, 'a press of its own sends it');
    again.focus();
    assert.equal(key(again, 'Enter', { repeat: true }).reached, false, 'and does not open the form again');
    key(again, 'Enter', {}, 'keyup');
    assert.equal(key(again, 'Enter').reached, true);
});

test('the second press of a double click does not take the focus from what the first one opened (UI test 2026-12-29, SI-19)', () => {
    const open = button('change-password'), area = dialog('password-area', open);
    page.add(area);
    ui.holdSecondPress(area);
    ui.holdSecondPress(area);
    assert.equal(area.listeners.mousedown.length, 1, 'once per area');
    const down = (target, detail) => fire(area, 'mousedown', { target, detail }).prevented;
    assert.equal(down(open, 1), false);
    assert.equal(down(open, 2), false, 'a double click on something that stays selects a word there');
    assert.equal(down(open, 1), false);
    open.remove();
    const box = button('password-current');
    area.add(box);
    assert.equal(down(area, 2), true);
    assert.equal(down(box, 3), true);
    assert.equal(down(box, 1), false, 'the next click is one of its own');
    assert.equal(down(box, 2), false);
});

test('nor does it press the button that moved under the mouse (UI test 2026-12-29, WD-1)', () => {
    const use = button('use-in-editor'), saveAs = button('save-as'), area = dialog('toolbar', use, saveAs);
    page.add(area);
    ui.holdSecondPress(area);
    const press = (target, detail) => { fire(area, 'mousedown', { target, detail }); return fire(area, 'click', { target, detail }).stopped; };
    assert.equal(press(use, 1), false);
    use.remove();
    assert.equal(press(saveAs, 2), true);
    assert.equal(press(saveAs, 1), false, 'a click of its own presses it');
    assert.equal(press(saveAs, 2), false);
    assert.equal(fire(area, 'click', { target: saveAs, detail: 0 }).stopped, false, 'and so does Enter');
});

test('a held Enter does not send the form of the dialog it opened, and the one that sends it does nothing else', () => {
    const name = button('role-name'), notes = button('notes'), edit = button('edit'), editor = dialog('role-editor', name, notes);
    name.field = 'input'; notes.field = 'textarea';
    page.add(edit);
    document.body.add(editor);
    ui.trapTab(editor);
    name.focus();
    assert.equal(key(name, 'Enter', { repeat: true }).prevented, true, 'the browser would send the form: the role was saved unchanged');
    assert.equal(key(notes, 'Enter', { repeat: true }).prevented, false, 'a held Enter types lines in a text area');
    assert.equal(key(name, 'Enter', { isComposing: true }).prevented, false);
    assert.equal(document.listeners.keydown?.length ?? 0, 0, 'an Enter that ends a composition is not held back');
    assert.equal(key(name, 'Enter').prevented, false, 'a press of its own sends it');
    editor.remove();
    edit.focus();
    assert.equal(key(edit, 'Enter', { repeat: true }).reached, false, 'and does not open the dialog again');
    key(edit, 'Enter', {}, 'keyup');
});

test('trapUpDown keeps the caret where it is and leaves every other key to the box', () => {
    const box = button('search');
    page.add(box);
    ui.trapUpDown(box);
    ui.trapUpDown(box);
    for (const name of ['ArrowUp', 'ArrowDown']) assert.equal(key(box, name).prevented, true, name);
    for (const name of [' ', 'a', 'Home', 'End', 'ArrowLeft', 'Tab', 'Enter']) assert.equal(key(box, name).prevented, false, name);
    assert.equal(key(box, 'ArrowDown', { isComposing: true }).prevented, false, 'the list of an input method');
    assert.doesNotThrow(() => ui.trapUpDown(null));
});

// UI test 2026-12-29, CC-7: the answer to a password reset came while the question about leaving the page was open.
test('focusUnlessDialog focuses the button, but takes the focus out of no open dialog', () => {
    const seen = [], copy = button('copy'), stay = button('stay');
    copy.scrollIntoView = (how) => seen.push(how.block);
    document.body.add(copy);
    ui.focusUnlessDialog(copy);
    assert.equal(document.activeElement, copy);

    const question = dialog('question', stay);
    document.body.add(question);
    ui.trapTab(question);
    stay.focus();
    ui.focusUnlessDialog(copy);
    assert.equal(document.activeElement, stay);
    assert.deepEqual(seen, ['nearest']);   // it can be read behind the question

    question.remove();
    ui.focusUnlessDialog(copy);
    assert.equal(document.activeElement, copy);
    ui.focusUnlessDialog(null);
});
