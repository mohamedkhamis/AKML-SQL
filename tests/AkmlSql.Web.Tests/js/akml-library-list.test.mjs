// UI test 2026-12-29: the list of Saved queries comes back to where it was scrolled to, in the same folder only (LQ-24), and in a
// small window the page scrolls to what was just chosen (LQ-18).
import test from 'node:test';
import assert from 'node:assert/strict';
import { bringIntoView, keepScroll, keepWordsHere, wordsWereHere } from '../../../src/AkmlSql.Web/wwwroot/js/akml-library-list.js';

globalThis.MutationObserver = class {
    constructor(changed) { this.changed = changed; }
    observe(target, options) { assert.deepEqual(options.attributeFilter, ['data-place']); target.placeChanged = this.changed; }
};

function section(place) {
    const list = { scrollTop: 0, classList: { contains: (c) => c === 'akml-library-rows' } };
    let onScroll;
    return {
        list,
        dataset: { place },
        querySelector: (s) => (s === '.akml-library-rows' ? list : null),
        addEventListener: (type, handler, capture) => { assert.equal(type, 'scroll'); assert.equal(capture, true); onScroll = handler; },
        scrollTo(top) { list.scrollTop = top; onScroll({ target: list }); },
    };
}

test('the same place comes back to its scroll position', () => {
    const first = section('|f1');
    keepScroll(first);
    first.scrollTo(900);
    const again = section('|f1');
    keepScroll(again);
    assert.equal(again.list.scrollTop, 900);
});

test('another place starts at its top', () => {
    const first = section('|f1');
    keepScroll(first);
    first.scrollTo(900);
    const other = section('|f2');
    keepScroll(other);
    assert.equal(other.list.scrollTop, 0);
});

test('a place left for another one and chosen again starts at its top', () => {
    const page = section('|f1');
    keepScroll(page);
    page.scrollTo(900);
    page.dataset.place = '|f2';
    page.placeChanged();
    page.dataset.place = '|f1';
    page.placeChanged();
    const again = section('|f1');
    keepScroll(again);
    assert.equal(again.list.scrollTop, 0);
});

test('a scroll of something else in the pane is not the list', () => {
    const first = section('|f3');
    keepScroll(first);
    first.scrollTo(50);
    let handler;
    const odd = { ...section('|f3'), addEventListener: (_t, h) => { handler = h; } };
    keepScroll(odd);
    handler({ target: { classList: { contains: () => false }, scrollTop: 7 } });
    const again = section('|f3');
    keepScroll(again);
    assert.equal(again.list.scrollTop, 50);
});

// A window of 400 below a header of 50, and a part of the page in it.
function part(top, height) {
    const box = { scrollTop: 100, getBoundingClientRect: () => ({ top: 50, bottom: 450, height: 400 }) };
    return { box, closest: (s) => (s === '.akml-main' ? box : null), getBoundingClientRect: () => ({ top, height }) };
}

test('a part below the window comes up as far as its first part needs, and no further', () => {
    const long = part(440, 2000);
    bringIntoView(long);
    assert.equal(long.box.scrollTop, 100 + (440 + 240 - 450));
    const short = part(440, 60);
    bringIntoView(short);
    assert.equal(short.box.scrollTop, 100 + (440 + 60 - 450));
});

test('a part that is in the window stays where it is; one above it comes back to its top', () => {
    const seen = part(150, 2000);
    bringIntoView(seen);
    assert.equal(seen.box.scrollTop, 100);
    const above = part(-30, 2000);
    bringIntoView(above);
    assert.equal(above.box.scrollTop, 100 - 80);
});

test('no list, no harm', () => {
    bringIntoView(null);
    bringIntoView({ closest: () => null });
    keepScroll(null);
    keepScroll({ dataset: { place: 'x' }, querySelector: () => null, addEventListener() {} });
});

// The module as the browser has it after the page was loaded at `url`; sessionStorage outlives the load.
const kept = new Map();
let loads = 0;
async function loadedAt(url) {
    globalThis.sessionStorage = { getItem: (k) => kept.get(k) ?? null, setItem: (k, v) => kept.set(k, String(v)) };
    globalThis.location = { href: url };
    Object.defineProperty(globalThis, 'performance', { configurable: true, value: { getEntriesByType: (t) => (t === 'navigation' ? [{ name: url }] : []) } });
    return import(`../../../src/AkmlSql.Web/wwwroot/js/akml-library-list.js?load=${++loads}`);
}

// Signing in and out load the page again with its address (LQ-24): the next person must not be told about the folder of the one before.
test('an address belongs to the account that came to it in this window, and only that address', async () => {
    kept.clear();
    assert.equal((await loadedAt('http://x/f1')).addressOwner('|f1'), null);
    (await loadedAt('http://x/f1')).ownAddress('ana', '|f1');
    assert.equal((await loadedAt('http://x/f1')).addressOwner('|f1'), 'ana');
    assert.equal((await loadedAt('http://x/f2')).addressOwner('|f2'), null);   // a link that was opened
    (await loadedAt('http://x/f3')).ownAddress('', '|f3');
    assert.equal((await loadedAt('http://x/f3')).addressOwner('|f3'), '');     // without Team mode
    kept.set([...kept.keys()][0], 'not json');
    assert.equal((await loadedAt('http://x/f3')).addressOwner('|f3'), null);
});

// Review of CB-2: only the address a load left behind is of the one before; the next person's own click on a link to the same place is not.
test('a link followed later in the page belongs to whoever follows it', async () => {
    kept.clear();
    (await loadedAt('http://x/history?user=dev')).ownAddress('ana', 'dev', 'history');
    const page = await loadedAt('http://x/history?user=dev');           // the next person signed in
    assert.equal(page.addressOwner('dev', 'history'), 'ana');
    assert.equal(page.addressOwner('dev', 'history'), null);           // the same address again, from Activity
    const other = await loadedAt('http://x/editor');
    globalThis.location.href = 'http://x/history?user=dev';
    assert.equal(other.addressOwner('dev', 'history'), null);
});

// Review of CB-2: History has an address of its own, and one page must not make the other forget whose it was.
test('two pages keep the owner of their address apart', async () => {
    kept.clear();
    const page = await loadedAt('http://x/a');
    page.ownAddress('ana', 'dev', 'history');
    page.ownAddress('ana', '|f1');
    assert.equal((await loadedAt('http://x/a')).addressOwner('dev', 'history'), 'ana');
    assert.equal((await loadedAt('http://x/a')).addressOwner('|f1'), 'ana');
    assert.equal((await loadedAt('http://x/a')).addressOwner('dev'), null);
});

// Review of CB-4: Back comes to the entry of the browser's history where the words were typed, a link makes a new one.
test('the words belong to the entry they were typed at, and what the router keeps there stays', () => {
    let writes = 0;
    globalThis.history = { state: { _index: 4, userState: 'x' }, replaceState(s) { writes++; this.state = s; } };
    assert.equal(wordsWereHere(), false);
    keepWordsHere();
    keepWordsHere();
    assert.equal(wordsWereHere(), true);
    assert.equal(writes, 1);   // not one for each letter
    assert.deepEqual({ _index: history.state._index, userState: history.state.userState }, { _index: 4, userState: 'x' });
    globalThis.history = { state: null, replaceState() { throw new Error('too many'); } };
    assert.equal(wordsWereHere(), false);
    keepWordsHere();
    delete globalThis.history;
});

test('without session storage nobody owns an address', async () => {
    const { ownAddress, addressOwner } = await loadedAt('http://x/f1');
    Object.defineProperty(globalThis, 'sessionStorage', { configurable: true, get() { throw new Error('blocked'); } });
    ownAddress('ana', '|f1');
    assert.equal(addressOwner('|f1'), null);
    delete globalThis.sessionStorage;
});
