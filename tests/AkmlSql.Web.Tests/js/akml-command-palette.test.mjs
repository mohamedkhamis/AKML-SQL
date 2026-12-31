// Unit test for the command palette's key trap (UI test 2026-12-29, LQ-4). Run with:
//   node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"
//
// Enter in the search box runs the command on the key-down; the palette closes and the editor has the focus again. The rest of
// the same key press then typed a blank line into the query.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { init, trapKeys } from '../../../src/AkmlSql.Web/wwwroot/js/akml-command-palette.js';

test('the palette cancels the default of Enter, Tab and the arrows in its search box, and of no other key', () => {
    globalThis.document ??= { addEventListener() { }, removeEventListener() { } };
    const listeners = [];
    const input = { dataset: {}, addEventListener(type, fn) { assert.equal(type, 'keydown'); listeners.push(fn); } };
    trapKeys(input);
    trapKeys(input);
    const prevented = (key) => {
        const e = { key, prevented: false, preventDefault() { this.prevented = true; } };
        listeners.forEach(fn => fn(e));
        return e.prevented;
    };
    for (const key of ['Enter', 'Tab', 'ArrowUp', 'ArrowDown']) assert.equal(prevented(key), true, key);
    for (const key of ['a', ' ', 'Escape', 'Home']) assert.equal(prevented(key), false, `${key} keeps its default`);
});

// UI test 2026-12-29, AD-2: the change-password page covers the workspace, and the palette would open unseen under it.
test('Ctrl+P does not open the palette under the change-password page, and does not print either', () => {
    const before = globalThis.document;
    let covered = true, listener;
    const opened = [];
    globalThis.document = {
        activeElement: null,
        addEventListener(_, fn) { listener = fn; },
        querySelector: (s) => (covered && s === '.akml-password-due' ? {} : null),
    };
    try {
        init({ invokeMethodAsync: (name) => { opened.push(name); } });
        const press = () => {
            const e = { ctrlKey: true, code: 'KeyP', prevented: false, preventDefault() { this.prevented = true; }, stopPropagation() { } };
            listener(e);
            return e.prevented;
        };
        assert.equal(press(), true);
        assert.deepEqual(opened, []);
        covered = false;
        assert.equal(press(), true);
        assert.deepEqual(opened, ['Open']);
    } finally { globalThis.document = before; }
});
