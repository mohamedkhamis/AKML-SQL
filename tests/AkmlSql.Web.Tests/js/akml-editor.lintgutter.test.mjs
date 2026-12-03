// Unit tests for the lint gutter's place in the accessibility tree (PR #262 review, TH7) in akml-editor.js. Run with:
//   node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"
//
// CodeMirror hides its whole gutter strip from assistive technology (aria-hidden="true" on .cm-gutters). The editor makes a
// finding's gutter marker a tab stop, so that its tooltip opens from the keyboard, and a tab stop inside a hidden subtree
// is focusable content a screen reader is told does not exist (axe: aria-hidden-focus, serious). exposeLintGutter moves
// the hiding from the strip to its other gutters (line numbers, folding), one by one, and nameLintMarker gives the marker
// the role its accessible name needs. CodeMirror builds the strip again for every state it is handed (a query tab
// switch), so both run again whenever the editor's DOM changes; they must be safe to repeat.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { exposeLintGutter, nameLintMarker } from '../../../src/AkmlSql.Web/wwwroot/js/akml-editor.js';

/** The little of an element these helpers touch: classes, attributes, children, tabIndex. */
function el(classes, attrs = {}, children = []) {
    const names = classes.split(' ').filter(Boolean);
    const a = { ...attrs };
    return {
        classList: { contains: c => names.includes(c) },
        children,
        tabIndex: -1,
        getAttribute: n => (n in a ? a[n] : null),
        setAttribute: (n, v) => { a[n] = String(v); },
        removeAttribute: n => { delete a[n]; },
        hasAttribute: n => n in a,
        attrs: a,
    };
}

function strip() {
    const numbers = el('cm-gutter cm-lineNumbers');
    const fold = el('cm-gutter cm-foldGutter');
    const lint = el('cm-gutter cm-gutter-lint');
    return { numbers, fold, lint, gutters: el('cm-gutters cm-gutters-before', { 'aria-hidden': 'true' }, [numbers, lint, fold]) };
}

test('the strip is no longer hidden, the lint gutter is exposed and every other gutter stays hidden', () => {
    const s = strip();
    assert.equal(exposeLintGutter(s.gutters), true);
    assert.equal(s.gutters.hasAttribute('aria-hidden'), false);
    assert.equal(s.lint.hasAttribute('aria-hidden'), false);
    assert.equal(s.numbers.getAttribute('aria-hidden'), 'true');
    assert.equal(s.fold.getAttribute('aria-hidden'), 'true');
});

test('a second pass over the same strip changes nothing', () => {
    const s = strip();
    exposeLintGutter(s.gutters);
    assert.equal(exposeLintGutter(s.gutters), false);
    assert.equal(s.gutters.hasAttribute('aria-hidden'), false);
    assert.equal(s.numbers.getAttribute('aria-hidden'), 'true');
});

test('a strip with no lint gutter stays hidden as CodeMirror made it', () => {
    const numbers = el('cm-gutter cm-lineNumbers');
    const gutters = el('cm-gutters', { 'aria-hidden': 'true' }, [numbers]);
    assert.equal(exposeLintGutter(gutters), false);
    assert.equal(gutters.getAttribute('aria-hidden'), 'true');
    assert.equal(numbers.hasAttribute('aria-hidden'), false);
    assert.equal(exposeLintGutter(null), false);
});

test('a marker is a tab stop with a role that may carry its name', () => {
    const marker = el('cm-lint-marker cm-lint-marker-warning');
    nameLintMarker(marker);
    assert.equal(marker.tabIndex, 0);
    assert.equal(marker.getAttribute('role'), 'img', 'aria-label is not allowed on a div with no role');
    assert.equal(marker.getAttribute('aria-label'), 'SQL diagnostics');
});
