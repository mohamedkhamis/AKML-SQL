// The focus and the keys of a page that replaces the workspace (akml-ui.js focusAfterWork, UI test 2026-12-29, SI-14). Run with:
//   node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"
//
// A session that ends while SQL is typed shows the sign-in page. Its first box took the focus, at once and then after a pause of
// a second, and the rest of the SQL went into it: each line was a failed sign-in, and three of them lock the account.
import { test, beforeEach, mock } from 'node:test';
import assert from 'node:assert/strict';

let listeners = {};
let now = 0;
let workspace = false;
let passwordPage = false;
mock.method(performance, 'now', () => now);
const body = { name: 'body' };
globalThis.document = {
    body, activeElement: body,
    addEventListener(type, handler) { (listeners[type] ??= []).push(handler); },
    removeEventListener(type, handler) { listeners[type] = (listeners[type] ?? []).filter(h => h !== handler); },
    querySelector(selector) { return (selector === '.akml-team-workspace' && workspace) || (selector === '.akml-password-due-host' && passwordPage) ? {} : null; },
    contains(el) { return el?.gone !== true; },
};
let loads = 0;
// Each call is a page that was just loaded.
const load = () => { listeners = {}; document.activeElement = body; return import(`../../../src/AkmlSql.Web/wwwroot/js/akml-ui.js?load=${++loads}`); };

const element = (name, children = []) => ({ name, focus() { document.activeElement = this; }, contains(el) { return el === this || children.includes(el); } });
const press = (key, more = {}) => {
    const e = { key, prevented: false, preventDefault() { this.prevented = true; }, ...more };
    for (const handler of [...(listeners.keydown ?? [])]) handler(e);
    now += 100;
    return e;
};
let username, password, card;

beforeEach(() => { now += 60000; workspace = passwordPage = false; username = element('username'); password = element('password'); card = element('card', [username, password]); });

/** The page after its user typed SQL and the session ended. */
async function afterWork() {
    const ui = await load();
    workspace = true;
    press('S');
    workspace = false;
    return ui;
}

test('a page that was just opened: the box has the focus at once, also after a key', async () => {
    const ui = await load();
    press('a');
    assert.equal(ui.cameAfterWork(), false);
    ui.focusAfterWork(card, password);
    assert.equal(document.activeElement, password);
    assert.equal(press('Tab').prevented, false);
});

test('after work in the page the card has the focus, and no pause gives it to a box', async () => {
    const ui = await afterWork();
    assert.equal(ui.cameAfterWork(), true);
    ui.focusAfterWork(card, password);
    now += 600000;
    for (const key of [...'FROM Orders o', 'Enter', ' ', '/']) assert.equal(press(key).prevented, true, key);
    assert.equal(document.activeElement, card);
});

test('a click in the workspace is work too', async () => {
    const ui = await load();
    workspace = true;
    for (const handler of listeners.pointerdown) handler({});
    assert.equal(ui.cameAfterWork(), true);
});

test('Tab in the middle of the typing stays, and Tab after a pause goes to the box', async () => {
    const ui = await afterWork();
    ui.focusAfterWork(card, password);
    press('Enter');
    for (const shiftKey of [false, true]) assert.equal(press('Tab', { shiftKey }).prevented, true);
    assert.equal(document.activeElement, card);
    now += 2000;   // since the last key that was not Tab
    assert.equal(press('Tab').prevented, true);
    assert.equal(document.activeElement, password);
    assert.equal(press('Tab').prevented, false);
});

test('Shift+Tab after a pause and the keys of the browser are left alone', async () => {
    const ui = await afterWork();
    ui.focusAfterWork(card, password);
    now += 3000;
    assert.equal(press('Tab', { shiftKey: true }).prevented, false);
    assert.equal(press('r', { ctrlKey: true }).prevented, false);
    assert.equal(press('F5').prevented, false);
});

test('a box the user clicked takes the keys from then on', async () => {
    const ui = await afterWork();
    ui.focusAfterWork(card, password);
    username.focus();
    assert.equal(press('a').prevented, false);
    assert.equal(press('Tab').prevented, false);
    assert.equal(press('Enter').prevented, false);
});

test('a box that already has the focus keeps it', async () => {
    const ui = await afterWork();
    username.focus();
    ui.focusAfterWork(card, password);
    assert.equal(document.activeElement, username);
});

test('with the focus nowhere the keys are held as well, and in a dialog above the page they are not', async () => {
    const ui = await afterWork();
    ui.focusAfterWork(card, password);
    document.activeElement = body;
    assert.equal(press('Tab').prevented, true);
    element('dialog').focus();
    assert.equal(press('a').prevented, false);
});

test('a dialog that was open when the session ended keeps the focus, and its end gives no box the keys', async () => {
    const ui = await afterWork();
    const cancel = element('cancel');
    cancel.closest = (selector) => (selector.includes('aria-modal') ? {} : null);
    cancel.focus();
    ui.focusAfterWork(card, password);
    assert.equal(document.activeElement, cancel);
    assert.equal(press('Enter').prevented, false, 'the dialog has its keys');
    document.activeElement = body;   // closed, and what had the focus before it is gone
    assert.equal(press('a').prevented, true);
    now += 2000;
    press('Tab');
    assert.equal(document.activeElement, password);
});

test('a dialog of the workspace under the cover that holds the card does not keep the focus', async () => {
    const ui = await afterWork();
    const cover = element('cover', [card]);
    card.closest = (selector) => (selector.includes('aria-modal') ? cover : null);
    const box = element('box');
    box.closest = (selector) => (selector.includes('aria-modal') ? element('dialog', [box]) : null);
    box.focus();
    ui.focusAfterWork(card, password);
    assert.equal(document.activeElement, card, 'the card says what the page is and which keys count');
    assert.equal(press('a').prevented, true);
    now += 2000;
    press('Tab');
    assert.equal(document.activeElement, password);
});

// LE-6: a first sign-in has no workspace yet. The session ended while the new password was typed: the rest of it went into the
// password box of the sign-in page, and Enter sent it.
test('typing on the change-password page of a first sign-in is work too', async () => {
    const ui = await load();
    passwordPage = true;
    element('new password').focus();
    press('v');
    passwordPage = false;   // the session ended, and the sign-in page is there
    document.activeElement = body;
    assert.equal(ui.cameAfterWork(), true);
    ui.focusAfterWork(card, password);
    assert.equal(document.activeElement, card);
    for (const key of ['w', 'Enter']) assert.equal(press(key).prevented, true, key);
    assert.equal(document.activeElement, card);
});

test('a click on that page is work too', async () => {
    const ui = await load();
    passwordPage = true;
    element('current password').focus();
    for (const handler of listeners.pointerdown) handler({});
    assert.equal(ui.cameAfterWork(), true);
});

test('the Enter that signed in, still held down when that page comes, is not', async () => {
    const ui = await load();
    press('Enter');
    passwordPage = true;   // the box that had the focus went with the sign-in page
    press('Enter', { repeat: true });
    assert.equal(ui.cameAfterWork(), false);
    ui.focusAfterWork(card, password);
    assert.equal(document.activeElement, password);
});

test('a card that is gone ends it, and no element is no error', async () => {
    const ui = await afterWork();
    ui.focusAfterWork(card, password);
    card.gone = true;
    document.activeElement = body;
    assert.equal(press('a').prevented, false);
    ui.focusAfterWork(null, null);
    assert.equal(press('a').prevented, false);
});
