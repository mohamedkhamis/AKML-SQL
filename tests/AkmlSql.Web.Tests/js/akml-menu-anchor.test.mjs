// Unit tests for akml-menu-anchor.js (UI review 2026-12-03, PS4 / TM4). Run with:
//   node --test tests/AkmlSql.Web.Tests/js/akml-menu-anchor.test.mjs
// A menu opened with Enter or Space has no pointer position; it opens under the focused button instead.
import { test } from 'node:test';
import assert from 'node:assert/strict';

const anchor = await import('../../../src/AkmlSql.Web/wwwroot/js/akml-menu-anchor.js');

const rect = (left, top, width, height) => ({ left, top, width, height, right: left + width, bottom: top + height });

test('the anchor is the button\'s left edge, just under it', () => {
    assert.deepEqual(anchor.anchorBelow(rect(749, 283, 26, 24)), [749, 311]);
});

test('a box with no size is no anchor', () => {
    assert.equal(anchor.anchorBelow(rect(0, 0, 0, 0)), null);
    assert.equal(anchor.anchorBelow(null), null);
});

test('cornerOf reads the menu button itself, focused or not (UI test 2026-12-29, ER-3)', () => {
    assert.deepEqual(anchor.cornerOf({ getBoundingClientRect: () => rect(8, 50, 171, 28) }), [8, 82]);
    assert.equal(anchor.cornerOf({ getBoundingClientRect: () => rect(0, 0, 0, 0) }), null);
    assert.equal(anchor.cornerOf(null), null);
});

test('focusedCorner reads the focused element', () => {
    const button = { getBoundingClientRect: () => rect(758, 101, 28, 26) };
    const doc = { body: {}, activeElement: button };
    assert.deepEqual(anchor.focusedCorner(doc), [758, 131]);
});

test('nothing focused (the body) gives no anchor, so the caller keeps the pointer position', () => {
    const body = { getBoundingClientRect: () => rect(0, 0, 1440, 900) };
    assert.equal(anchor.focusedCorner({ body, activeElement: body }), null);
    assert.equal(anchor.focusedCorner({ body, activeElement: null }), null);
    assert.equal(anchor.focusedCorner(null), null);
});
