// Spec 021 (web edition) -- M2 task T034. Theme bootstrap. Owns:
//   1. OS preference detection via prefers-color-scheme (FR-005).
//   2. The <link rel="stylesheet"> swap that loads the right theme CSS.
//   3. The matchMedia listeners that re-apply when the user changes their OS theme or turns a contrast theme on or off.
//
// The Blazor ThemeService.cs calls into this module on startup with the user override
// (null = follow system). The shim then applies the right CSS file and listens for OS
// changes to keep the page in sync.

const THEME_LINK_ID = 'akml-theme-css';
// Exported for the parity test: akml-theme-boot.js (a classic script) carries the same map.
export const THEMES = { light: 'css/themes/light.css', dark: 'css/themes/dark.css', 'high-contrast': 'css/themes/high-contrast.css' };

const OS_QUERIES = ['(prefers-color-scheme: dark)', '(prefers-contrast: more)', '(forced-colors: active)'];
let _listening = false;
let _currentMode = 'system';

/**
 * The theme to show for a mode. While a Windows contrast theme is on (forced colours) it is the high-contrast one, whatever the
 * user chose: the browser replaces the colours of Light and Dark anyway and removes the fill that marks a selected row, cell
 * or tab, while the high-contrast theme follows the palette the user picked in Windows (UI test 2026-12-29, VA-1).
 */
function resolve(mode) {
    if (contrastThemeOn()) return 'high-contrast';
    return mode === 'system' ? detectOsTheme() : mode;
}

/** Whether a Windows contrast theme is on, so a chosen theme is kept but not shown. */
export function contrastThemeOn() {
    return typeof window.matchMedia === 'function' && window.matchMedia('(forced-colors: active)').matches;
}

function detectOsTheme() {
    if (typeof window.matchMedia !== 'function') return 'light';
    if (window.matchMedia('(prefers-contrast: more)').matches) return 'high-contrast';
    if (window.matchMedia('(prefers-color-scheme: dark)').matches) return 'dark';
    return 'light';
}

function applyTheme(theme) {
    const href = THEMES[theme] ?? THEMES.light;
    let link = document.getElementById(THEME_LINK_ID);
    if (!link) {
        link = document.createElement('link');
        link.id = THEME_LINK_ID;
        link.rel = 'stylesheet';
        document.head.appendChild(link);
    }
    if (link.getAttribute('href') !== href) link.href = href;
    document.documentElement.dataset.akmlTheme = theme;
}

/**
 * Spec 041 (R54) — the mode is mirrored to localStorage so akml-theme-boot.js can set the theme before the
 * first paint (IndexedDB is asynchronous; the boot script cannot wait for it). Best effort: storage may be
 * unavailable (a private window, blocked site data).
 */
export const MIRROR_KEY = 'akml.theme';

function remember(mode) {
    try { window.localStorage.setItem(MIRROR_KEY, mode); } catch { /* storage unavailable */ }
}

/** The mirrored mode, or null: the sign-in page keeps the theme of the person who signed out (UI test 2026-12-29, SI-15). */
export function remembered() {
    try { return window.localStorage.getItem(MIRROR_KEY); } catch { return null; /* storage unavailable */ }
}

/** Forget the mirror (Restore defaults): the next first paint follows the system. */
export function forget() {
    try { window.localStorage.removeItem(MIRROR_KEY); } catch { /* storage unavailable */ }
}

/**
 * Apply a theme mode. Modes: "system" | "light" | "dark" | "high-contrast".
 * The page reacts to OS changes while it is open: "system" follows prefers-color-scheme and prefers-contrast,
 * and every mode follows a Windows contrast theme. With `rememberMode` the mode is mirrored for the next first paint.
 */
export function apply(mode, rememberMode = false) {
    _currentMode = mode ?? 'system';
    if (rememberMode) remember(_currentMode);

    applyTheme(effective());
    if (_listening || typeof window.matchMedia !== 'function') return;
    _listening = true;
    for (const query of OS_QUERIES) window.matchMedia(query).addEventListener('change', () => applyTheme(effective()));
}

/** Read the effective theme (resolved to a concrete file, not "system"). */
export function effective() {
    return resolve(_currentMode);
}
