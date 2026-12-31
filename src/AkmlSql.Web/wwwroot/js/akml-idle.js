// UI test 2026-12-29, SI-21 — tells the page that somebody is there: a key, a press of the pointer or the wheel. Typing SQL mostly
// asks the engine nothing, and the engine signs a session out that does nothing for longer than the policy allows.

/** At most one report in this time. Input after a report is reported when the time is over, so the last input counts too. */
export const REPORT_EVERY_MS = 30000;

const INPUTS = ['keydown', 'pointerdown', 'wheel'];

/** Calls OnActivityAsync on `dotnet` for input anywhere in the page; dispose() ends it. */
export function watchActivity(dotnet, doc = document) {
    let timer = 0;
    let more = false;
    const report = () => {
        more = false;
        dotnet.invokeMethodAsync('OnActivityAsync').catch(() => { /* the page is going away */ });
        timer = setTimeout(() => { timer = 0; if (more) report(); }, REPORT_EVERY_MS);
    };
    const input = () => { if (timer) more = true; else report(); };
    for (const type of INPUTS) doc.addEventListener(type, input, { capture: true, passive: true });
    return {
        dispose() {
            clearTimeout(timer);
            for (const type of INPUTS) doc.removeEventListener(type, input, { capture: true });
        },
    };
}
