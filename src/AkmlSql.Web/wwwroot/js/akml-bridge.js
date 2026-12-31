// Spec 021 (web edition) -- M3 task T068. WebSocket shim consumed by
// AkmlSql.Web.Services.JsBridgeWebSocket. Exposes connect / send / receive / state
// against one binary-framed WebSocket. Each module instance owns at most one socket.

const _sockets = new Map();   // id -> { ws, queue, waiters }
let _nextId = 1;

function newId() {
    return String(_nextId++);
}

/**
 * Open a new WebSocket. Returns the socket id which the caller stores and uses for
 * subsequent send/receive/state/dispose calls.
 */
/**
 * The message for a connection this page's own Content-Security-Policy refused. The C# side
 * (EngineConnectDiagnosis) recognises the phrase "Content-Security-Policy", so keep it.
 */
function blockedByPolicyMessage(url) {
    return `The connection to ${url} was blocked by this page's Content-Security-Policy (connect-src), ` +
        'so it never left this computer. This AKML SQL Web install only allows engines on this computer.';
}

/** True when a securitypolicyviolation event is about a connection to `url`. */
function violationIsFor(event, url) {
    if (event.effectiveDirective !== 'connect-src' && event.violatedDirective !== 'connect-src') return false;
    const blocked = event.blockedURI || '';
    if (!blocked) return false;
    try {
        return url.startsWith(blocked) || blocked.startsWith(new URL(url).origin);
    } catch {
        return false;
    }
}

export function connect(url) {
    return new Promise((resolve, reject) => {
        const id = newId();

        // A connect-src refusal looks exactly like a network failure from inside the WebSocket
        // API: one bare `error` event. The only place the browser says why is the separate
        // securitypolicyviolation event, so listen for it while this socket is connecting.
        let blockedByPolicy = false;
        const onViolation = (event) => {
            if (violationIsFor(event, url)) blockedByPolicy = true;
        };
        document.addEventListener('securitypolicyviolation', onViolation);
        const stopWatchingPolicy = () => document.removeEventListener('securitypolicyviolation', onViolation);

        let ws;
        try {
            ws = new WebSocket(url);
        } catch (e) {
            // Some browsers refuse a CSP-blocked URL synchronously with a SecurityError.
            stopWatchingPolicy();
            reject(new Error(e && e.name === 'SecurityError'
                ? blockedByPolicyMessage(url)
                : `WebSocket connect failed (${url}): ${e && e.message ? e.message : e}`));
            return;
        }
        ws.binaryType = 'arraybuffer';

        const state = {
            ws,
            queue: [],          // queued inbound frames (Uint8Array)
            waiters: [],        // queued recv promises waiting on a frame
            closed: false,
        };
        _sockets.set(id, state);

        // The connect promise MUST settle exactly once, and it must settle on every path.
        //
        // This used to reject only from onerror, and only while readyState was still CONNECTING.
        // That condition is almost never true when it matters: for a refused connection the browser
        // has already advanced readyState to CLOSED by the time onerror fires, so the promise was
        // simply abandoned. The C# side then awaited it forever — the bridge sat on "Connecting…"
        // with no error, no state change and no retry, and the only way out was for the user to
        // reload or click Connect by hand. That is the whole of "it needs a manual connect every
        // time": open the page while the engine is not listening and the app never recovers.
        let settled = false;
        const settle = (fn, arg) => {
            if (settled) return;
            settled = true;
            stopWatchingPolicy();
            fn(arg);
        };

        // The violation event and the socket's error event are separate tasks with no guaranteed
        // order, so a failed connect waits one short beat for the violation before choosing its
        // message. `failing` stops onerror and onclose from each scheduling one.
        let failing = false;
        const fail = (message) => {
            if (settled || failing) return;
            failing = true;
            _sockets.delete(id);
            setTimeout(() => settle(reject, new Error(blockedByPolicy ? blockedByPolicyMessage(url) : message)), 50);
        };

        ws.onopen = () => settle(resolve, id);

        ws.onerror = () => {
            // Only a PRE-OPEN error is a failed connect. onerror also fires on an already-open
            // socket when the connection drops mid-session, and dropping the map entry there would
            // make send() throw "Unknown WebSocket id" instead of reporting through the normal
            // closed path that the reconnect logic already understands. Teardown for that case
            // belongs to onclose.
            if (settled) return;
            fail(`WebSocket connect failed (${url}).`);
        };
        ws.onmessage = (event) => {
            const frame = new Uint8Array(event.data);
            if (state.waiters.length > 0) {
                const waiter = state.waiters.shift();
                waiter(frame);
            } else {
                state.queue.push(frame);
            }
        };
        ws.onclose = (e) => {
            // A close BEFORE open is a failed connect. Browsers do not guarantee onerror fires
            // first (or at all) for every failure mode, so this is the backstop that makes the
            // promise settle on every path rather than most of them.
            if (!settled) {
                fail(`WebSocket closed before opening (${url}, code ${e.code}${e.reason ? ': ' + e.reason : ''}).`);
                return;
            }

            state.closed = true;
            // Drain any pending waiters with null (signals "closed").
            while (state.waiters.length > 0) {
                state.waiters.shift()(null);
            }
        };
    });
}

export function send(id, frame) {
    const state = _sockets.get(id);
    if (!state) throw new Error(`Unknown WebSocket id '${id}'.`);
    if (state.ws.readyState !== WebSocket.OPEN) throw new Error('WebSocket is not open.');
    // Convert .NET byte[] (which arrives as Uint8Array on the JS side) to ArrayBuffer
    // before send so the engine sees a clean binary frame.
    const buffer = frame.buffer.slice(frame.byteOffset, frame.byteOffset + frame.byteLength);
    state.ws.send(buffer);
}

export function receive(id) {
    const state = _sockets.get(id);
    if (!state) return Promise.resolve(null);
    if (state.queue.length > 0) {
        return Promise.resolve(state.queue.shift());
    }
    if (state.closed) {
        return Promise.resolve(null);
    }
    return new Promise((resolve) => {
        state.waiters.push(resolve);
    });
}

/** UI test 2026-12-29, LN-2: bytes given to send() that have not left the browser yet (a big request on a slow line). */
export function unsentBytes(id) {
    return _sockets.get(id)?.ws.bufferedAmount ?? 0;
}

export function getState(id) {
    const state = _sockets.get(id);
    if (!state) return 3;   // Closed
    return state.ws.readyState;
}

export function close(id) {
    const state = _sockets.get(id);
    if (!state) return;
    state.closed = true;
    try { state.ws.close(); } catch { /* swallow */ }
    while (state.waiters.length > 0) state.waiters.shift()(null);
    _sockets.delete(id);
}

// ── Spec 047 (ENG-001): the label this page sends with its handshake ─────────────────────────────────────────────
// The engine keeps one pairing per browser and lists them in Settings › Connections; every page used to call itself
// "Web edition", so 166 identical rows could not be told apart. Display only: the engine never trusts it for anything.

const LABEL_MAX = 80;

function familyFromBrands(brands) {
    const names = (Array.isArray(brands) ? brands : []).map(b => String(b?.brand ?? ''));
    if (names.some(n => /Microsoft Edge/i.test(n))) return 'Edge';
    if (names.some(n => /Opera/i.test(n))) return 'Opera';
    if (names.some(n => /Google Chrome/i.test(n))) return 'Chrome';
    if (names.some(n => /Chromium/i.test(n))) return 'Chrome';
    return null;
}

function familyFromUserAgent(ua) {
    if (/\bEdg(e|A|iOS)?\//.test(ua)) return 'Edge';
    if (/\bOPR\/|\bOpera\b/.test(ua)) return 'Opera';
    if (/\bFirefox\/|\bFxiOS\//.test(ua)) return 'Firefox';
    if (/\bChrome\/|\bCriOS\//.test(ua)) return 'Chrome';
    if (/\bSafari\//.test(ua) && /\bVersion\//.test(ua)) return 'Safari';
    return 'Browser';
}

function osFrom(platform, ua) {
    const text = `${platform ?? ''} ${ua ?? ''}`;
    if (/iPhone|iPad|iPod|\biOS\b/.test(text)) return 'iOS';
    if (/Android/i.test(text)) return 'Android';
    if (/Windows/i.test(text)) return 'Windows';
    if (/Mac ?OS|Macintosh|macOS/i.test(text)) return 'macOS';
    if (/Linux|X11|CrOS/i.test(text)) return 'Linux';
    return 'unknown OS';
}

/** Pure: "{family} on {os} · {origin}", at most 80 characters (a cut ends with "…"). */
export function browserLabel(nav, origin) {
    const ua = String(nav?.userAgent ?? '');
    const family = familyFromBrands(nav?.userAgentData?.brands) ?? familyFromUserAgent(ua);
    const os = osFrom(nav?.userAgentData?.platform, ua);
    let label = `${family} on ${os}`;
    if (origin) label += ` · ${origin}`;
    return label.length <= LABEL_MAX ? label : label.slice(0, LABEL_MAX - 1) + '…';
}

/** The label of the page this module runs in (what the C# bridge sends). */
export function pageBrowserLabel() {
    return browserLabel(globalThis.navigator, globalThis.location?.origin ?? '');
}
