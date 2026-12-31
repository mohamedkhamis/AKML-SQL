// Unit tests for akml-activity.js (UI test 2026-12-29, AD-25, AD-26, AD-39). Run with:
//   node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"
import { test, beforeEach, afterEach } from 'node:test';
import assert from 'node:assert/strict';
import { clearIncompleteDates, closeWhenLeft, ignoreHeldEnter, incompleteDates, showFromTop } from '../../../src/AkmlSql.Web/wwwroot/js/akml-activity.js';

class Element {
    constructor(...inside) { this.inside = inside; this.dataset = {}; this.listeners = []; }
    contains(el) { return el === this || this.inside.some(i => i === el || i.contains?.(el)); }
    addEventListener(type, fn, capture) { this.listeners.push({ type, fn, capture }); }
    removeEventListener(type, fn) { this.listeners = this.listeners.filter(l => l.type !== type || l.fn !== fn); }
    fire(type, e) { for (const l of [...this.listeners]) if (l.type === type) l.fn(e); return e; }
}
const key = (k, repeat) => ({ key: k, repeat, prevented: false, preventDefault() { this.prevented = true; } });

let saved;
beforeEach(() => { saved = globalThis.document; });
afterEach(() => { globalThis.document = saved; });

test('only the repeats of a held Enter are held back', () => {
    const root = new Element();
    ignoreHeldEnter(root);
    ignoreHeldEnter(root);
    assert.equal(root.listeners.length, 1);
    assert.equal(root.fire('keydown', key('Enter', false)).prevented, false);
    assert.equal(root.fire('keydown', key('Enter', true)).prevented, true);
    assert.equal(root.fire('keydown', key('a', true)).prevented, false);
    assert.doesNotThrow(() => ignoreHeldEnter(null));
});

test('the open list closes on a press or a focus outside it, and on nothing else', () => {
    const box = new Element(), list = new Element(box), other = new Element();
    globalThis.document = new Element(list, other);
    const calls = [], shown = [];
    list.lastElementChild = { scrollIntoView: o => shown.push(o.block) };
    closeWhenLeft(list, { invokeMethodAsync: async (name) => { calls.push(name); } });
    closeWhenLeft(list, null);
    assert.deepEqual(shown, ['nearest', 'nearest']);
    assert.equal(document.listeners.length, 2);
    document.fire('pointerdown', { target: other });
    assert.deepEqual(calls, []);   // it is not open
    list.open = true;
    document.fire('pointerdown', { target: box });
    document.fire('focusin', { target: box });
    assert.deepEqual(calls, []);
    document.fire('pointerdown', { target: other });
    document.fire('focusin', { target: other });
    assert.deepEqual(calls, ['CloseEvents', 'CloseEvents']);
    document.inside = [other];     // another tab of the page: the list is gone, and so are its listeners
    document.fire('pointerdown', { target: other });
    assert.equal(calls.length, 2);
    assert.equal(document.listeners.length, 0);
});

test('the new page is shown from its beginning with the focus on the same button', () => {
    const done = [];
    const page = { scrollTop: 900, getBoundingClientRect: () => ({ top: 40 }) };
    const top = {
        closest: s => s === '.akml-main' ? page : null, getBoundingClientRect: () => ({ top: -500 }),
        // It scrolls every box around it, the window too: in a small one the menu went off the top.
        scrollIntoView: () => assert.fail('the whole window moves'),
        querySelector: s => s === '#next' ? { focus: o => done.push(o.preventScroll) } : null,
    };
    globalThis.getComputedStyle = () => ({ scrollMarginTop: '12px' });
    try {
        showFromTop(top, '#next');
        assert.equal(page.scrollTop, 900 - 540 - 12);
        assert.deepEqual(done, [true]);
        assert.doesNotThrow(() => { showFromTop(null, '#next'); showFromTop(top, '#gone'); });
    } finally { delete globalThis.getComputedStyle; }
});

test('a date without its time is found, and cleared with the filters', () => {
    const box = (testid, badInput) => ({ dataset: { testid }, validity: { badInput }, value: badInput ? 'half' : 'whole' });
    const from = box('audit-from', true), to = box('audit-to', false);
    const root = { querySelectorAll: s => s === 'input[type="datetime-local"]' ? [from, to] : [] };
    assert.deepEqual(incompleteDates(root), ['audit-from']);
    clearIncompleteDates(root);
    assert.deepEqual([from.value, to.value], ['', 'whole']);
    assert.deepEqual(incompleteDates(null), []);
    assert.doesNotThrow(() => clearIncompleteDates(null));
});
