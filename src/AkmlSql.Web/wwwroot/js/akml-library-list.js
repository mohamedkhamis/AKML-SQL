// UI test 2026-12-29 (LQ-24): Saved queries comes back to the place in the list. Opening a query leaves the page, and the list
// began at its top again. Kept in this module, which lives as long as the browser page.

let last = { place: null, top: 0 };

/**
 * Remember where the list inside `section` is scrolled to, under the name in its data-place (the folder shown), and go back
 * there when that is the place it was left at. Call once, after the list is drawn. Scroll events do not bubble, hence capture.
 */
export function keepScroll(section) {
    if (!section || section.dataset.akmlScrollKept === '1') return;
    section.dataset.akmlScrollKept = '1';
    const list = section.querySelector('.akml-library-rows');
    if (list && last.top > 0 && last.place === section.dataset.place) list.scrollTop = last.top;
    section.addEventListener('scroll', (e) => {
        if (e.target?.classList?.contains('akml-library-rows')) last = { place: section.dataset.place, top: e.target.scrollTop };
    }, true);
    // Another folder begins at its top, and so does the first one when it is chosen again.
    new MutationObserver(() => { last = { place: section.dataset.place, top: 0 }; })
        .observe(section, { attributes: true, attributeFilter: ['data-place'] });
}

/**
 * LQ-18: in a small window the page scrolls, and what was just chosen (a folder's queries, a query's text) may be below the
 * window. Scrolls no further than to show the first part of it, so the row that was pressed stays in sight when it can.
 */
export function bringIntoView(part) {
    const box = part?.closest?.('.akml-main');
    if (!box) return;
    const view = box.getBoundingClientRect(), its = part.getBoundingClientRect();
    const below = its.top + Math.min(its.height, view.height * 0.6) - view.bottom;
    if (below > 0) box.scrollTop += below;
    else if (its.top < view.top) box.scrollTop += its.top - view.top;
}

// Signing in and signing out load the page again with its address, so the next person who signs in in this window opens the folder of
// the one before. sessionStorage lives as long as the browser tab, across its reloads.
// History (whose history) has an address of its own, so that neither page forgets for the other whose it was.
const ownerKey = (page) => `akml.${page}.address`;

/** The page of the account `user` has this `address` (whose library, which folder). */
export function ownAddress(user, address, page = 'library') {
    try { sessionStorage.setItem(ownerKey(page), JSON.stringify({ user, address })); } catch { /* blocked or full */ }
}

// Only the address the page was loaded with can be left from the person before, and only the first time it is asked about. A link to the
// same place that is followed later is the click of whoever is signed in.
let answered = false;
function loadedWithIt() {
    if (answered) return false;
    const loaded = globalThis.performance?.getEntriesByType?.('navigation')[0]?.name;
    if (loaded !== undefined && loaded.split('#')[0] !== location.href.split('#')[0]) return false;
    return answered = true;
}

/** The account that came to `address` in this window before the page was loaded; null when none did, as for a link that was opened. */
export function addressOwner(address, page = 'library') {
    try {
        if (!loadedWithIt()) return null;
        const own = JSON.parse(sessionStorage.getItem(ownerKey(page)));
        return own?.address === address ? own.user ?? null : null;
    } catch { return null; }
}

/**
 * CB-4: the words in the search box were typed at this entry of the browser's history. Back comes to the same entry; a link to the same
 * folder makes a new one, and shows the folder. The words themselves are not kept here, only that there were some. What the router keeps
 * in the state stays.
 */
export function keepWordsHere() {
    try { if (!wordsWereHere()) history.replaceState({ ...history.state, akmlWords: true }, ''); } catch { /* too many in a short time */ }
}

export function wordsWereHere() { return globalThis.history?.state?.akmlWords === true; }
