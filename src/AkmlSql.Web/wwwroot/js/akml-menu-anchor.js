// UI review 2026-12-03 (PS4, TM4): where a menu opened from the keyboard belongs. Enter or Space on a menu button is a
// click with no pointer position (clientX = clientY = 0), so a menu placed from the event opened in the window's top-left
// corner. The button keeps the focus through its own click, so its rectangle is the anchor: the menu opens under it, at
// its left edge, as it does under the pointer. ContextMenu (akml-ui.js placeMenu) still keeps the menu inside the window.

/**
 * Pure: the anchor for a menu under the box (left, bottom), with a small gap. Null when the box is not a real one.
 * @param {{left:number,bottom:number,width:number,height:number}|null|undefined} rect
 * @returns {number[]|null}
 */
export function anchorBelow(rect, gap = 4) {
    if (!rect || !(rect.width > 0) || !(rect.height > 0)) return null;
    return [Math.round(rect.left), Math.round(rect.bottom + gap)];
}

/** The anchor under a menu's own button (UI test 2026-12-29, ER-3), however it was pressed; null when it is not drawn. */
export function cornerOf(el) {
    return el && typeof el.getBoundingClientRect === 'function' ? anchorBelow(el.getBoundingClientRect()) : null;
}

/** The anchor under the focused element (the menu button just activated), or null when nothing is focused. */
export function focusedCorner(doc = (typeof document === 'undefined' ? null : document)) {
    const el = doc && doc.activeElement;
    if (!el || el === doc.body || typeof el.getBoundingClientRect !== 'function') return null;
    return anchorBelow(el.getBoundingClientRect());
}
