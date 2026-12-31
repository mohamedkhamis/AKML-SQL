// Unit test for the icon sprite's loader (UI test 2026-12-29, CN-21). Run with:
//   node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"
//
// An icon first drawn while the engine was down stayed blank. The sprite is now part of the page; when the first request for it
// fails, the loader asks again.
import { test } from 'node:test';
import assert from 'node:assert/strict';

test('the sprite is put into the page once, also when the first requests fail', async () => {
    const answers = [() => Promise.reject(new TypeError('Failed to fetch')), () => Promise.resolve({ ok: false, status: 503 }), () => Promise.resolve({ ok: true, text: async () => '<svg/>' })];
    const asked = [], waits = [], inserted = [];
    const sprite = { nodeName: 'svg', attrs: {}, setAttribute(k, v) { this.attrs[k] = v; } };
    globalThis.fetch = url => { asked.push(url); return answers.shift()(); };
    globalThis.DOMParser = class { parseFromString() { return { documentElement: sprite }; } };
    globalThis.document = { importNode: n => n, body: { firstChild: null, insertBefore: n => inserted.push(n) } };
    const realTimeout = globalThis.setTimeout;
    globalThis.setTimeout = (fn, ms) => { waits.push(ms); return realTimeout(fn, 0); };
    try {
        await import('../../../src/AkmlSql.Web/wwwroot/js/akml-icons.js');
        for (let i = 0; i < 50 && inserted.length === 0; i++) await new Promise(r => realTimeout(r, 5));
    } finally {
        globalThis.setTimeout = realTimeout;
    }

    assert.deepEqual(inserted, [sprite]);
    assert.equal(sprite.attrs['aria-hidden'], 'true');
    assert.deepEqual(waits, [500, 1000]);
    assert.deepEqual(asked, Array(3).fill('lib/icons/akml-icons.svg'));
});
