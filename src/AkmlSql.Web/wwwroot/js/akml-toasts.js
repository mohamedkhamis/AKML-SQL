// UI test 2026-12-29: publishes, while there are messages, what the toast rules in shell.css need.
// CN-18, --akml-toast-space: their height, so that on a window too narrow to show them beside the Connect to database dialog
// they go above it. CN-5, --akml-toast-lift: how far up they go, so that they do not cover Discard and Apply under a grid.
// The row above a grid (+ Row) and the bar under History's preview (Copy ... Re-execute, Open) are such bars too: the message
// about an engine restart stays there (CN-10). So is the status bar, which has two lines on a narrow window (GR-14).
// CA-4, --akml-toast-shift: how far left they go, beside the open AI panel, so that one that stays does not cover the chat's Send.

let observer = null;
let timer = null;

const GAP = 8;
const ROOM = 120;   // a message and its Dismiss button stay reachable
const MESSAGE = 280;   // the narrowest place a message is still read in
const BARS = '.akml-status, .akml-results-applybar, .akml-results-legend, .akml-hist-meta-bar, .akml-chat-composer, .akml-chat-composer-footer';

/** How far the messages (a box) go up to leave the bars free, in a window this high; 0 when nothing is under them or there is no room. */
export function liftOver(stack, bars, windowHeight) {
    const height = stack.bottom - stack.top;
    let bottom = stack.bottom;
    const inWay = bars.filter(b => b.right > stack.left && b.left < stack.right).sort((a, b) => b.bottom - a.bottom);
    for (const bar of inWay) if (bar.top < bottom && bar.bottom > bottom - height - GAP) bottom = Math.min(bottom, bar.top - GAP);
    return bottom >= ROOM ? stack.bottom - bottom : 0;
}

/** How far the messages go left to lie beside the AI panel (a box, or null); 0 when it is hidden or leaves them no room. */
export function shiftBeside(panel, windowWidth) {
    if (!panel?.width || panel.left < MESSAGE) return 0;
    return windowWidth - panel.left;
}

// The part of each bar that is on the screen: with several results they scroll.
function visibleBars() {
    const bars = [];
    for (const bar of document.querySelectorAll(BARS)) {
        const r = bar.getBoundingClientRect();
        if (!r.width) continue;
        const clip = bar.closest('.akml-results-sets')?.getBoundingClientRect() ?? r;
        const top = Math.max(r.top, clip.top), bottom = Math.min(r.bottom, clip.bottom);
        if (bottom > top) bars.push({ left: r.left, right: r.right, top, bottom });
    }
    return bars;
}

const read = name => parseFloat(document.documentElement.style.getPropertyValue(name)) || 0;

function write(name, pixels) {
    if (pixels === read(name)) return;
    const style = document.documentElement.style;
    pixels ? style.setProperty(name, `${pixels}px`) : style.removeProperty(name);
}

function place(stack) {
    if (stack.matches(':hover')) return;   // it does not move from under the pointer
    // The panel is out of use under a dialog, and a message is not to lie on the dialog instead.
    const panel = document.querySelector('[aria-modal="true"]') ? null : document.querySelector('#akml-ws-ai');
    write('--akml-toast-shift', shiftBeside(panel?.getBoundingClientRect(), window.innerWidth));
    const lift = read('--akml-toast-lift');
    const r = stack.getBoundingClientRect();   // where it is now, beside the panel
    write('--akml-toast-lift', liftOver({ left: r.left, right: r.right, top: r.top + lift, bottom: r.bottom + lift }, visibleBars(), window.innerHeight));
}

export function watch(stack) {
    unwatch();
    if (!stack) return;
    const publish = () => document.documentElement.style.setProperty('--akml-toast-space', `${stack.offsetHeight}px`);
    publish();
    // The bar and the panel come, go and move with the grid, the splitters and the tabs; there is nothing to look at without a message.
    place(stack);
    timer = setInterval(() => place(stack), 200);
    if (typeof ResizeObserver === 'undefined') return;
    observer = new ResizeObserver(publish);
    observer.observe(stack);
}

export function unwatch() {
    observer?.disconnect();
    observer = null;
    clearInterval(timer);
    timer = null;
    document.documentElement.style.removeProperty('--akml-toast-space');
    document.documentElement.style.removeProperty('--akml-toast-lift');
    document.documentElement.style.removeProperty('--akml-toast-shift');
}
