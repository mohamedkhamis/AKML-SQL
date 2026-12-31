// UI test 2026-12-29, CN-18: the Connect dialog leaves room for the messages on a narrow window; the room is their height.
import test from 'node:test';
import assert from 'node:assert/strict';

const style = new Map();
let bars = [], asked = '';
let panel = null, modal = null;   // the AI panel, and a dialog that is open
globalThis.document = {
    documentElement: { style: { setProperty: (k, v) => style.set(k, v), removeProperty: k => style.delete(k), getPropertyValue: k => style.get(k) ?? '' } },
    querySelectorAll: selector => { asked = selector; return bars; },
    querySelector: selector => selector.includes('aria-modal') ? modal : panel,
};
globalThis.window = { innerHeight: 900, innerWidth: 1440 };
let tick = null;
globalThis.setInterval = f => { tick = f; return 1; };
globalThis.clearInterval = () => { tick = null; };
let observed = null, notify = null, stopped = 0;
globalThis.ResizeObserver = class {
    constructor(callback) { notify = callback; }
    observe(el) { observed = el; }
    disconnect() { stopped++; observed = null; }
};
const { watch, unwatch, liftOver, shiftBeside } = await import('../../../src/AkmlSql.Web/wwwroot/js/akml-toasts.js');

const messages = (offsetHeight, hovered = () => false) => ({
    offsetHeight,
    matches: hovered,
    getBoundingClientRect() {   // as the browser places it: 40 above the lower edge, and up by the lift
        const bottom = 860 - (parseFloat(style.get('--akml-toast-lift')) || 0);
        const right = 1424 - (parseFloat(style.get('--akml-toast-shift')) || 0);
        return { left: right - 420, right, top: bottom - this.offsetHeight, bottom };
    },
});

test('the height of the messages is published while they are there and follows them', () => {
    const stack = messages(56);
    watch(stack);
    assert.equal(observed, stack);
    assert.equal(style.get('--akml-toast-space'), '56px');
    stack.offsetHeight = 120;
    notify();
    assert.equal(style.get('--akml-toast-space'), '120px');
    unwatch();
    assert.equal(style.has('--akml-toast-space'), false);
    assert.equal(stopped, 1);
});

test('they go up while the bar is there, not from under the pointer, and come back', () => {
    const rect = (left, top, right, bottom) => ({ left, top, right, bottom, width: right - left });
    const bar = { getBoundingClientRect: () => rect(250, 832, 1440, 869), closest: () => null };
    let hovered = false;
    watch(messages(60, () => hovered));
    assert.equal(style.has('--akml-toast-lift'), false);
    bars = [bar];
    hovered = true;
    tick();
    assert.equal(style.has('--akml-toast-lift'), false);
    hovered = false;
    tick();
    assert.equal(style.get('--akml-toast-lift'), '36px');
    tick();
    assert.equal(style.get('--akml-toast-lift'), '36px');   // it stays there
    bars = [{ ...bar, closest: () => ({ getBoundingClientRect: () => rect(250, 300, 1440, 830) }) }];   // scrolled out of the list of results
    tick();
    assert.equal(style.has('--akml-toast-lift'), false);
    bars = [bar];
    tick();
    unwatch();
    assert.equal(style.has('--akml-toast-lift'), false);
    assert.equal(tick, null);
    bars = [];
});

// CA-4: a message that stays covered the chat's Send button and its box.
test('the messages go beside the open AI panel, and back when it closes or a dialog opens', () => {
    const at = (left, right) => ({ getBoundingClientRect: () => ({ left, right, width: right - left }) });
    panel = at(1060, 1440);
    watch(messages(60));
    assert.equal(style.get('--akml-toast-shift'), '380px');
    tick();
    assert.equal(style.get('--akml-toast-shift'), '380px');   // it stays there
    bars = [{ getBoundingClientRect: () => ({ left: 250, top: 832, right: 1060, bottom: 869, width: 810 }), closest: () => null }];
    tick();
    assert.equal(style.get('--akml-toast-lift'), '36px');   // where it is now there is a bar with Apply
    modal = {};
    tick();
    assert.equal(style.has('--akml-toast-shift'), false);   // the dialogs keep their own place for messages (CN-18)
    modal = null;
    bars = [];
    tick();
    assert.equal(style.get('--akml-toast-shift'), '380px');
    panel = at(0, 0);   // hidden
    tick();
    assert.equal(style.has('--akml-toast-shift'), false);
    panel = at(1060, 1440);
    tick();
    unwatch();
    assert.equal(style.has('--akml-toast-shift'), false);
    panel = null;
});

test('beside the AI panel only where a message can still be read', () => {
    assert.equal(shiftBeside({ left: 684, right: 1024, width: 340 }, 1024), 340);
    assert.equal(shiftBeside({ left: 120, right: 460, width: 340 }, 460), 0);
    assert.equal(shiftBeside(null, 1440), 0);
});

// CN-5: the bar with Discard and Apply is not under the messages. The window is 1440 x 900; the messages end 40 above its lower edge.
const box = (left, top, right, bottom) => ({ left, top, right, bottom });
const stack = (height) => box(1004, 860 - height, 1424, 860);

test('the messages go above a bar with buttons they would cover', () => {
    assert.equal(liftOver(stack(60), [box(250, 832, 1440, 869)], 900), 36);   // 8 between the two
    assert.equal(liftOver(stack(60), [], 900), 0);
    assert.equal(liftOver(stack(60), [box(250, 700, 1440, 737)], 900), 0);   // well above them
    assert.equal(liftOver(stack(60), [box(250, 832, 900, 869)], 900), 0);   // beside them (the AI panel is open)
});

test('above two bars when there is no room between them, and between them when there is', () => {
    const low = box(250, 832, 1440, 869);
    assert.equal(liftOver(stack(60), [box(250, 760, 1440, 797), low], 900), 108);
    assert.equal(liftOver(stack(60), [box(250, 700, 1440, 737), low], 900), 36);
});

test('where the window has no room above the bar they stay where they were', () => {
    assert.equal(liftOver(box(4, 100, 380, 260), [box(0, 90, 390, 127)], 300), 0);
});

test('watching again replaces the first one, and nothing to watch takes the room back', () => {
    const before = stopped;
    watch(messages(10));
    watch(messages(20));
    assert.equal(stopped, before + 1);
    assert.equal(style.get('--akml-toast-space'), '20px');
    watch(null);
    assert.equal(style.has('--akml-toast-space'), false);
    unwatch();   // twice is harmless
});

// The message about an engine restart stays until it is closed (CN-10): on History it covered Re-execute and Open.
test('the status bar, the row above a grid, the bar under the preview of History and the chat box count as bars with buttons', () => {
    watch(messages(60));
    assert.deepEqual(asked.split(',').map(s => s.trim()), ['.akml-status', '.akml-results-applybar', '.akml-results-legend', '.akml-hist-meta-bar', '.akml-chat-composer', '.akml-chat-composer-footer']);
    unwatch();
});

// GR-14: on a narrow window the status bar has two lines, and the messages lay on Connect and the account button.
test('the messages stay where they are above one line of the status bar and go up for two', () => {
    assert.equal(liftOver(stack(60), [box(0, 868, 1440, 900)], 900), 0);
    assert.equal(liftOver(stack(60), [box(0, 847, 1440, 900)], 900), 21);
    assert.equal(liftOver(stack(60), [box(0, 847, 1440, 900), box(250, 810, 1440, 847)], 900), 58);   // with a grid's bar right above it
});
