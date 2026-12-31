// Administration > Activity (Pages/Admin/AdminActivity.razor), UI test 2026-12-29: AD-25, AD-26, AD-39 and AD-41.

/**
 * One press of Enter does one thing: the repeats of a key that stays down save no second export, do not run through the pages
 * and do not open again the list the press closed, on whatever control the focus is by then. Idempotent per element.
 */
export function ignoreHeldEnter(rootEl) {
    if (!rootEl || rootEl.dataset.akmlHeldEnter === '1') return;
    rootEl.dataset.akmlHeldEnter = '1';
    rootEl.addEventListener('keydown', (e) => { if (e.key === 'Enter' && e.repeat) e.preventDefault(); }, true);
}

/**
 * Close the open <details> when the person goes on elsewhere: a press beside it, or the focus on a control outside. The press
 * itself still does what it was meant for (Apply filters). `page` has the CloseEvents method. Called when the list opens: in a
 * low window its end is scrolled into view first. The listeners are added once and leave when the element is gone.
 */
export function closeWhenLeft(detailsEl, page) {
    if (!detailsEl) return;
    detailsEl.lastElementChild?.scrollIntoView({ block: 'nearest' });
    if (detailsEl.dataset.akmlCloses === '1') return;
    detailsEl.dataset.akmlCloses = '1';
    const onAway = (e) => {
        if (!document.contains(detailsEl)) {
            document.removeEventListener('pointerdown', onAway, true);
            document.removeEventListener('focusin', onAway, true);
            return;
        }
        if (detailsEl.open && !detailsEl.contains(e.target)) page.invokeMethodAsync('CloseEvents').catch(() => { /* the page is going away */ });
    };
    document.addEventListener('pointerdown', onAway, true);
    document.addEventListener('focusin', onAway, true);
}

/**
 * A new page of the list was opened from below it: show its beginning, and give the focus to the same button there, so that
 * Enter goes on. Both at once: a smooth scroll over a hundred rows would still run when the focus arrives. Only the page area
 * is scrolled: scrollIntoView also moves the window where it can, and in a small one the menu went off the top.
 */
export function showFromTop(topEl, buttonSelector) {
    if (!topEl) return;
    const page = topEl.closest('.akml-main');
    if (page) page.scrollTop += topEl.getBoundingClientRect().top - page.getBoundingClientRect().top - (parseFloat(getComputedStyle(topEl).scrollMarginTop) || 0);
    topEl.querySelector(buttonSelector)?.focus({ preventScroll: true });
}

/** The date boxes with a date and no time (or a day that does not exist): the browser shows it, but gives them no value. */
const incomplete = (rootEl) => Array.from(rootEl?.querySelectorAll('input[type="datetime-local"]') ?? []).filter(box => box.validity.badInput);

/** The test ids of those boxes. */
export function incompleteDates(rootEl) {
    return incomplete(rootEl).map(box => box.dataset.testid);
}

/** Empty them: to the page they are empty already, so a render that clears the filters leaves them as they are. */
export function clearIncompleteDates(rootEl) {
    for (const box of incomplete(rootEl)) box.value = '';
}
