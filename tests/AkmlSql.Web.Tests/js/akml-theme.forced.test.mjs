// Unit tests for the theme under a Windows contrast theme (UI test 2026-12-29, VA-1). Run with:
//   node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"
//
// Forced colours remove the fill that marks a selected row, cell or tab in the Light and Dark themes, so nothing showed what was
// selected. The high-contrast theme is written for forced colours: it is shown while they are on, whatever the user chose.
import { test, beforeEach } from 'node:test';
import assert from 'node:assert/strict';

const DARK = '(prefers-color-scheme: dark)', CONTRAST = '(prefers-contrast: more)', FORCED = '(forced-colors: active)';
const on = new Set(), listeners = { [DARK]: [], [CONTRAST]: [], [FORCED]: [] };   // the module listens once per page
let link, hrefs;

beforeEach(() => {
    on.clear();
    hrefs = [];
    link = { attrs: {}, getAttribute(k) { return this.attrs[k] ?? null; }, set href(v) { this.attrs.href = v; hrefs.push(v); }, get href() { return 'http://x/' + this.attrs.href; } };
    globalThis.window = {
        localStorage: { items: {}, getItem(k) { return this.items[k] ?? null; }, setItem(k, v) { this.items[k] = v; }, removeItem(k) { delete this.items[k]; } },
        matchMedia: (q) => ({
            get matches() { return on.has(q); },
            addEventListener(_, fn) { listeners[q].push(fn); },
        }),
    };
    globalThis.document = { getElementById: () => link, documentElement: { dataset: {} } };
});
/** The system setting changes while the page is open. */
function set(query, value) { if (value) on.add(query); else on.delete(query); listeners[query].forEach(fn => fn()); }
const shown = () => document.documentElement.dataset.akmlTheme;

const theme = await import('../../../src/AkmlSql.Web/wwwroot/js/akml-theme.js');

for (const mode of ['light', 'dark', 'system']) {
    test(`${mode}: a contrast theme that is on gives the high-contrast theme`, () => {
        on.add(FORCED);
        theme.apply(mode, true);
        assert.equal(shown(), 'high-contrast');
        assert.equal(link.attrs.href, theme.THEMES['high-contrast']);
        assert.equal(theme.effective(), 'high-contrast');
        assert.equal(window.localStorage.items[theme.MIRROR_KEY], mode, 'the choice itself is kept');
    });

    test(`${mode}: turning the contrast theme on and off changes the page while it is open`, () => {
        theme.apply(mode);
        const own = mode === 'system' ? 'light' : mode;
        assert.equal(shown(), own);
        set(FORCED, true);
        assert.equal(shown(), 'high-contrast');
        set(FORCED, false);
        assert.equal(shown(), own);
    });
}

test('the page can ask whether a contrast theme is on', () => {
    assert.equal(theme.contrastThemeOn(), false);
    on.add(FORCED);
    assert.equal(theme.contrastThemeOn(), true);
});

test('only System follows the system colours, and the page listens once', () => {
    theme.apply('system');
    set(DARK, true);
    assert.equal(shown(), 'dark');
    theme.apply('light');
    set(DARK, false);
    set(DARK, true);
    set(CONTRAST, true);
    assert.equal(shown(), 'light');
    theme.apply('system');
    assert.equal(shown(), 'high-contrast');
    assert.deepEqual(Object.values(listeners).map(l => l.length), [1, 1, 1]);
});

test('the mode of the last page load can be read back (UI test 2026-12-29, SI-15)', () => {
    assert.equal(theme.remembered(), null);
    theme.apply('high-contrast', true);
    assert.equal(theme.remembered(), 'high-contrast');
    theme.apply('dark');
    assert.equal(theme.remembered(), 'high-contrast', 'only a mode that was remembered');
    theme.forget();
    assert.equal(theme.remembered(), null);
    window.localStorage.getItem = () => { throw new Error('blocked'); };
    assert.equal(theme.remembered(), null, 'storage that cannot be read');
});

test('the stylesheet is not loaded again when the theme does not change', () => {
    theme.apply('dark');
    const before = hrefs.length;
    set(DARK, true);
    theme.apply('dark');
    assert.equal(hrefs.length, before);
});
