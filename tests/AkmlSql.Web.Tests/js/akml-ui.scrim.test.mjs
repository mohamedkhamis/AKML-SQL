// The press on the grey area around a dialog (akml-ui.js, UI test 2026-12-29, AI-18). Run with:
//   node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"
//
// The browser moves the focus to the page body when the pressed element cannot take it. A dialog that stays open is then deaf to
// Escape and Tab starts somewhere else. The usual way to get there: a double click whose first click opened the dialog.
import { test } from 'node:test';
import assert from 'node:assert/strict';

const listeners = {};
globalThis.document = { addEventListener(type, handler) { (listeners[type] ??= []).push(handler); } };
await import('../../../src/AkmlSql.Web/wwwroot/js/akml-ui.js');

/** Presses the mouse on an element with these classes; true when the browser's own focus change was stopped. */
function press(...classes) {
    let stopped = false;
    const target = { classList: { contains: (c) => classes.includes(c) } };
    for (const handler of listeners.mousedown ?? []) handler({ target, preventDefault() { stopped = true; } });
    return stopped;
}

test('a press on the grey area leaves the focus in the dialog', () => {
    assert.equal(press('akml-scrim'), true);
    assert.equal(press('akml-scrim', 'akml-connmgr-scrim'), true);
});

test('a press in the dialog or on the page is the browser\'s own', () => {
    assert.equal(press('akml-dialog'), false);
    assert.equal(press('akml-input'), false);
    assert.equal(press(), false);
});

test('a target without classes is no error', () => {
    for (const handler of listeners.mousedown ?? []) handler({ target: globalThis.document, preventDefault() { assert.fail(); } });
});
