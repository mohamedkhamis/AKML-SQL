// Spec 021 (web edition) -- M2 foundation. Tiny IndexedDB shim consumed by
// AkmlSql.Web.Services.JsIndexedDbAdapter. Exposes a flat record API
// (get / set / del / list / clear) against a single database with one object-store
// per logical bucket. Records are simple strings (the C# side serialises JSON).
//
// Versioning: the database version bumps when StoreNames.cs adds a new bucket. Adding
// a new store does NOT delete existing data -- IndexedDB upgrade transactions create
// new object-stores in place.
//
// Spec 048 (research R19, contracts/web-ui.md §11): in Team mode each signed-in user's data lives in a database of its own,
// AkmlSqlWeb.u.{16 hex}, chosen at start-up (selectUserDatabase) before the first store access. The stores that belong to
// the browser rather than the user (GLOBAL_STORES) always stay in AkmlSqlWeb. With no user database selected — always while
// Team mode was never turned on — every store is in AkmlSqlWeb, as before.
//
// Review R45: "Remove this browser's data" deletes that database, and the next open of a deleted name creates it again. So
// from the delete until its reload a page has no user stores at all (reads find nothing, writes are dropped; they never
// fall back to AkmlSqlWeb), and every other tab on that database is told to do the same and to reload: over a
// BroadcastChannel, and by the version change to no version that a delete sends to each open connection.

const DB_NAME = 'AkmlSqlWeb';
// Phase 4 (web connection manager) added the 'savedSqlConnections' bucket: 2 -> 3.
// Spec 041 (R36) added the 'workspaceLayout' bucket: 3 -> 4.
// Spec 043 (R8) added the 'editorTabs' bucket (query tabs): 4 -> 5.
// Spec 048 (R19) added the 'teamAuth' bucket (the Team sign-in per engine): 5 -> 6.
export const DB_VERSION = 6;

const USER_DB_PATTERN = /^AkmlSqlWeb\.u\.[0-9a-f]{16}$/;
const SIGNED_OUT_KEY = 'akml.team.signed-out';
const TEAM_ENDED_KEY = 'akml.team.ended';
const UNREMOVED_KEY = 'akml.team.unremoved';

export function isTabSignedOut() {
    try {
        return sessionStorage.getItem(SIGNED_OUT_KEY) === '1';
    } catch {
        // Without this tab's state, require sign-in before selecting a remembered account.
        return true;
    }
}

export function setTabSignedOut(signedOut) {
    if (signedOut) sessionStorage.setItem(SIGNED_OUT_KEY, '1');
    else sessionStorage.removeItem(SIGNED_OUT_KEY);
}

/**
 * UI test 2026-12-29, SI-22: Team mode ended under this tab; said once after the reload. Without tab storage it is not said.
 * @param {1|2} end TeamModeEnd: 1 = the page was signed in, 2 = it showed the sign-in page.
 */
export function markTeamModeEnded(end) {
    try { sessionStorage.setItem(TEAM_ENDED_KEY, String(end)); } catch { /* nowhere to keep it */ }
}

/** What markTeamModeEnded was called with in this tab since the last time this was asked; 0 when it was not. */
export function takeTeamModeEnded() {
    try {
        const ended = Number(sessionStorage.getItem(TEAM_ENDED_KEY));
        sessionStorage.removeItem(TEAM_ENDED_KEY);
        return ended === 1 || ended === 2 ? ended : 0;
    } catch {
        return 0;
    }
}

/**
 * UI test 2026-12-29, FS-1: the user databases that somebody asked to remove and that are not known to be gone, each with whose
 * it is. In localStorage, which has room while IndexedDB has none, so the next person at this computer is told too; the tab's own
 * storage is the second choice.
 */
function unremovedMarks() {
    for (const storage of ['localStorage', 'sessionStorage']) {
        try {
            const marks = JSON.parse(globalThis[storage].getItem(UNREMOVED_KEY));
            if (marks) return Object.fromEntries(Object.entries(marks).filter(([name]) => USER_DB_PATTERN.test(name)));
        } catch { /* not readable here */ }
    }
    return {};
}

function saveUnremovedMarks(marks) {
    const value = Object.keys(marks).length ? JSON.stringify(marks) : null;
    let kept = false;
    for (const storage of ['localStorage', 'sessionStorage']) {
        try {
            if (value === null || kept) {
                globalThis[storage].removeItem(UNREMOVED_KEY);
            } else {
                globalThis[storage].setItem(UNREMOVED_KEY, value);
                kept = true;
            }
        } catch { /* the other one, or nowhere to keep it */ }
    }
}

/** FS-1: this database is gone, or its owner signed in again and works in it: nothing says any more that it should go. */
export function forgetUnremoved(name) {
    const marks = unremovedMarks();
    if (!(name in marks)) return;
    delete marks[name];
    saveUnremovedMarks(marks);
}

/** The databases that this address has in this browser; null where the browser does not list them. */
async function databasesHere() {
    try { return new Set((await indexedDB.databases()).map((db) => db.name)); } catch { return null; }
}

/** FS-1: what somebody asked to remove and is still here, or may be where the browser does not say: [{ database, username }]. */
export async function unremovedData() {
    const marks = unremovedMarks();
    const names = Object.keys(marks);
    if (names.length === 0) return [];
    const here = await databasesHere();
    const left = names.filter((name) => here === null || here.has(name));
    if (left.length < names.length) saveUnremovedMarks(Object.fromEntries(left.map((name) => [name, marks[name]])));
    return left.map((name) => ({ database: name, username: marks[name] || null }));
}

/**
 * FS-1: tries again to remove one of these. True when it is gone, also when the first try got through meanwhile. When its owner
 * signed in again since the page read of it, what is there now is new work: nothing is removed, and the answer is false.
 */
export async function removeUnremoved(name) {
    const marks = unremovedMarks();
    if (name in marks) return await deleteUserDatabase(name, marks[name]);
    const here = await databasesHere();
    return here !== null && !here.has(name);
}

/**
 * FS-1: before the owner of a user database signs in again: what was to be removed goes first. False while another window holds it:
 * the next open of the database would wait behind the deletion, and the page with it. A browser that refuses to remove it keeps
 * nobody waiting, and without a removal nothing is touched.
 */
export async function finishRemoval(name) {
    checkUserDbName(name);
    const marks = unremovedMarks();
    return !(name in marks) || await removeDatabase(name, marks[name]) !== 'held';
}

export const STORES = [
    'profiles',
    'analysisSettings',
    'editorSession',
    'diagnostics',
    'themePreference',
    'schemaEntries',
    'aiKeys',
    // Spec 021 M3 -- browser-side bridge state.
    'connections',
    'pairingTokens',
    // Spec 021 M3/M6 -- non-extractable wrap key handle.
    'keyMaterial',
    // Spec 021 M5 -- snippets persisted browser-side.
    'snippets',
    // Spec 028 M6 -- AI privacy/feature settings + persisted chat (DB_VERSION 1->2).
    'aiFeatureSettings',
    'chatHistory',
    // Phase 4 (web connection manager) -- saved SQL-Server connections (DB_VERSION 2->3).
    // Non-secret metadata only (name/server/database/auth/login) — never a password.
    'savedSqlConnections',
    // Spec 041 (R36) -- the editor workspace layout, one record per field (DB_VERSION 3->4).
    'workspaceLayout',
    // Spec 043 (R8) -- query tabs: one record per tab ('tab:{id}') and the tab set ('set') (DB_VERSION 4->5).
    // 'editorSession' above stays: its single-document record is moved into tab 1 once, on the first load.
    'editorTabs',
    // Spec 048 (R19) -- the Team sign-in per engine ('engine:{id}') and the legacy-import choice (DB_VERSION 5->6).
    'teamAuth',
];

/** Spec 048: the stores that belong to the browser, not to a user; they always live in AkmlSqlWeb. */
export const GLOBAL_STORES = ['connections', 'pairingTokens', 'keyMaterial', 'teamAuth'];

// One open connection per database, and per database whether another tab upgraded it under this one (N26).
const _dbs = new Map();
// Spec 048: the signed-in user's database, or null for none.
let _userDb = null;
// Review R45: this page's user database was removed; its user stores stay shut until the page reloads (or selects again).
let _userStoresClosed = false;
// Review R45: where the tabs of this browser say that a user database was removed: { type: 'removed', name }.
// UI test 2026-12-29, CD-2: and that the remembered sign-in is another one now: { type: 'sign-in' }.
const REMOVED_CHANNEL = 'akml-user-database';
let _channel = null;
const _signInWatchers = new Set();
// Review R45: how long a delete waits, above all for another window that still has the database open.
const BLOCKED_WAIT_MS = 5000;

function checkUserDbName(name) {
    if (typeof name !== 'string' || !USER_DB_PATTERN.test(name)) {
        throw new Error('Not a user database name: ' + String(name));
    }
}

/**
 * Spec 048: route the user stores to the signed-in user's database (AkmlSqlWeb.u.{16 hex}); null or '' routes them back to
 * AkmlSqlWeb. Called once at start-up, before the first store access; an account change reloads the page.
 */
export function selectUserDatabase(name) {
    if (name === null || name === undefined || name === '') {
        _userDb = null;
        _userStoresClosed = false;
        return;
    }
    checkUserDbName(name);
    _userDb = name;
    _userStoresClosed = false;
    removedChannel();   // from now on this page hears when another tab removes this database
}

/** Spec 048: the selected user database, or null. */
export function selectedUserDatabase() {
    return _userDb;
}

/** Review R45: the channel the tabs of this browser share, opened on first use; null where the browser has none. */
function removedChannel() {
    if (_channel || typeof BroadcastChannel !== 'function') return _channel;
    try {
        _channel = new BroadcastChannel(REMOVED_CHANNEL);
        _channel.onmessage = (event) => {
            const message = event?.data;
            if (message?.type === 'removed' && typeof message.name === 'string') userDatabaseRemoved(message.name);
            else if (message?.type === 'sign-in') for (const look of [..._signInWatchers]) look();
        };
    } catch {
        _channel = null;   // no channel in this frame: the database's own version change still reaches the page
    }
    return _channel;
}

function announceRemoved(name) {
    try {
        removedChannel()?.postMessage({ type: 'removed', name });
    } catch {
        // The channel is gone: the other tabs still hear the version change of the delete.
    }
}

/** CD-2: tells the other tabs of this browser that somebody signed in or out here. They read the record themselves. */
export function announceSignIn() {
    try {
        removedChannel()?.postMessage({ type: 'sign-in' });
    } catch {
        // The channel is gone: a tab still looks when it is shown again.
    }
}

/**
 * CD-2: calls OnSignInsChangedAsync on `dotnet` when another tab signed in or out, and when this tab is shown again (a tab that
 * was asleep may have missed it), until the returned object is disposed.
 */
export function watchSignIns(dotnet) {
    const look = () => { dotnet.invokeMethodAsync('OnSignInsChangedAsync').catch(() => { /* the page is going away */ }); };
    const onVisible = () => { if (document.visibilityState === 'visible') look(); };
    _signInWatchers.add(look);
    document.addEventListener('visibilitychange', onVisible);
    removedChannel();
    return {
        dispose() {
            _signInWatchers.delete(look);
            document.removeEventListener('visibilitychange', onVisible);
        },
    };
}

/**
 * Review R45: another tab removed a user database. Let go of it, so the delete is not held up; when it is this page's own,
 * shut the user stores and start the page again: the next start finds no user for this browser and shows the sign-in page.
 */
function userDatabaseRemoved(name) {
    const entry = _dbs.get(name);
    _dbs.delete(name);
    entry?.promise?.then((db) => db.close(), () => { /* it never opened */ });
    if (_userDb !== name) return;
    _userDb = null;
    _userStoresClosed = true;
    try {
        setTabSignedOut(true);
        globalThis.location?.reload?.();
    } catch {
        // No page to reload: the stores stay shut.
    }
}

/**
 * Spec 048: deletes a user's database ("Remove this browser's data"). A deleted selected database is deselected and, review
 * R45, this page's user stores are shut until it reloads: a late write neither creates the database again nor lands in
 * AkmlSqlWeb. Other tabs on it are told first. A delete that another window holds up is done when that window lets go; the
 * wait ends after BLOCKED_WAIT_MS, so a sign-out never hangs on a window that does not answer.
 * UI test 2026-12-29, FS-1: true only when the browser said that the database is gone. Until then unremovedData names it, with
 * `username`, on the pages that follow.
 */
export async function deleteUserDatabase(name, username = null) {
    return await removeDatabase(name, username) === 'gone';
}

/** 'gone', 'held' (another window has it open, and the deletion waits for that) or 'refused'. */
async function removeDatabase(name, username) {
    checkUserDbName(name);
    saveUnremovedMarks({ ...unremovedMarks(), [name]: username ?? '' });
    if (_userDb === name) {
        _userDb = null;
        _userStoresClosed = true;
    }
    announceRemoved(name);
    const entry = _dbs.get(name);
    _dbs.delete(name);
    if (entry?.promise) {
        try { (await entry.promise).close(); } catch { /* it never opened */ }
    }
    return await new Promise((resolve) => {
        const settle = (outcome) => {
            clearTimeout(giveUp);
            if (outcome === 'gone') forgetUnremoved(name);
            resolve(outcome);
        };
        // Counted from here: a second try waits behind the first one, which the browser goes on with, and hears nothing (FS-1).
        const giveUp = setTimeout(settle, BLOCKED_WAIT_MS, 'held');
        const req = indexedDB.deleteDatabase(name);
        req.onsuccess = () => settle('gone');
        req.onerror = () => settle('refused');
        // Another window still has it open. The request stays queued and succeeds when that window closes its connection:
        // say it again and wait for that, but not for ever.
        req.onblocked = () => announceRemoved(name);
    });
}

/** The database a store is in; null for a user store while this page has none (review R45). */
function databaseFor(storeName) {
    if (GLOBAL_STORES.includes(storeName)) return DB_NAME;
    if (_userStoresClosed) return null;
    return _userDb || DB_NAME;
}

/** Open (once) a database of the app: AkmlSqlWeb by default. Exported for the node tests. */
export function openDb(name = DB_NAME) {
    let entry = _dbs.get(name);
    if (!entry) {
        entry = { promise: null, reopenWithoutVersion: false };
        _dbs.set(name, entry);
    }
    if (entry.promise) return entry.promise;
    const opened = new Promise((resolve, reject) => {
        // After another tab upgraded the database, reopen at the version it now has: asking for this
        // tab's lower DB_VERSION would fail with a VersionError (spec 041 N26).
        const req = entry.reopenWithoutVersion ? indexedDB.open(name) : indexedDB.open(name, DB_VERSION);
        req.onupgradeneeded = (event) => {
            const db = event.target.result;
            for (const name of STORES) {
                if (!db.objectStoreNames.contains(name)) {
                    db.createObjectStore(name);
                }
            }
        };
        req.onsuccess = () => {
            const db = req.result;
            // If a later version bump is requested while this connection is open in another tab, close
            // so that tab's upgrade isn't blocked (pairs with onblocked below), and forget this
            // connection: the next operation reopens instead of using a closed database.
            db.onversionchange = (event) => {
                db.close();
                if (entry.promise === opened) entry.promise = null;
                // Review R45: no new version means the database is being deleted. For this page's user database that is
                // "Remove this browser's data" in another tab, and reopening the name would create it again.
                if (event?.newVersion === null && name === _userDb) {
                    userDatabaseRemoved(name);
                    return;
                }
                entry.reopenWithoutVersion = true;
            };
            resolve(db);
        };
        req.onerror = () => {
            if (entry.promise === opened) entry.promise = null;
            reject(req.error);
        };
        // Spec 028 (M6): the v1->2 bump can be blocked by another tab still holding the old
        // connection. Without this the promise never settles and every IndexedDB-backed
        // operation hangs with no diagnostic. Surface it instead.
        req.onblocked = () => reject(Object.assign(new Error(
            'AkmlSqlWeb IndexedDB upgrade is blocked by another open AKML SQL tab. ' +
            'Close other tabs of this app and reload.'), { name: 'UpgradeBlocked' }));
    });
    entry.promise = opened;
    return opened;
}

/**
 * UI test 2026-12-29, CN-20: whether this browser lets the app store data at this address. Asked once, before anything starts:
 * null when the database opens (the first read then uses the same connection), otherwise why it does not. Never throws.
 */
export async function probe() {
    try {
        await openDb();
        return null;
    } catch (error) {
        return { name: String(error?.name || 'Error'), message: String(error?.message || error || '') };
    }
}

/** The object store of one operation; null for a user store after this page's database was removed (review R45). */
function tx(storeName, mode) {
    const database = databaseFor(storeName);
    if (database === null) return Promise.resolve(null);
    return openDb(database).then((db) => {
        const transaction = db.transaction(storeName, mode);
        return transaction.objectStore(storeName);
    });
}

export async function get(storeName, key) {
    const store = await tx(storeName, 'readonly');
    if (!store) return null;
    return await new Promise((resolve, reject) => {
        const req = store.get(key);
        req.onsuccess = () => resolve(req.result ?? null);
        req.onerror = () => reject(req.error);
    });
}

/** Replaces a record that still is `expected`; null for `replacement` deletes it, which a full browser can still do (FS-1). */
export async function compareExchange(storeName, key, expected, replacement) {
    const store = await tx(storeName, 'readwrite');
    if (!store) throw new Error('The database is closed.');
    return await written(store, (done, fail) => {
        const read = store.get(key);
        read.onsuccess = () => {
            const matched = (read.result ?? null) === expected;
            done(matched);
            if (!matched) return;
            try {
                if (replacement === null) store.delete(key);
                else store.put(replacement, key);
            } catch (error) {
                fail(error);   // thrown out of here it would reach nobody who waits for this
            }
        };
    });
}

/**
 * UI test 2026-12-29, CN-11: a write is stored once its transaction completes. With the disk full the browser can abort it after
 * the request itself succeeded, and that went unnoticed. The error starts with its name ("QuotaExceededError: …"): .NET sees
 * only the message.
 */
function written(store, write) {
    return new Promise((resolve, reject) => {
        const fail = (error) => reject(new Error(`${error?.name ?? 'AbortError'}: ${error?.message || 'The write was not stored.'}`));
        let result;
        const transaction = store.transaction;
        transaction.oncomplete = () => resolve(result);
        transaction.onabort = () => fail(transaction.error);
        try {
            write((value) => { result = value; }, fail);
        } catch (error) {
            fail(error);
        }
    });
}

export async function set(storeName, key, value) {
    const store = await tx(storeName, 'readwrite');
    if (!store) return;
    return await written(store, () => store.put(value, key));
}

/** A field of a stored record as `setUnlessChanged` compares it: line ends aside (the editor hands every text back with LF), and a
 *  field an older build did not write is as good as an empty one. */
const comparable = (value) => (typeof value === 'string' ? value.replace(/\r\n?/g, '\n') : value) || null;

/**
 * UI test 2026-12-29, CX-3: replace a record unless another window changed its `fields` since this window last read or wrote it
 * (`base`, as JSON; null: this window has written none yet). The look and the write are one transaction, so of two windows the
 * second always sees what the first one wrote. 'written'; 'changed' and 'gone' (deleted meanwhile) when nothing was. A record
 * that says the same as `value` already is no other's work. A shut store takes nothing, as for `set`.
 */
export async function setUnlessChanged(storeName, key, value, base, fields) {
    const store = await tx(storeName, 'readwrite');
    if (!store) return 'written';
    const known = base == null ? null : JSON.parse(base);
    const same = (stored, other) => fields.every(f => comparable(stored[f]) === comparable(other[f]));
    return await written(store, (answer) => {
        const read = store.get(key);
        read.onsuccess = () => {
            let stored = null;
            try { stored = read.result == null ? null : JSON.parse(read.result); } catch { stored = known; /* nobody can read it */ }
            if (stored === null && known !== null) { answer('gone'); return; }
            if (stored !== null && !(known !== null && same(stored, known)) && !same(stored, JSON.parse(value))) { answer('changed'); return; }
            answer('written');
            store.put(value, key);
        };
    });
}

/**
 * CX-3: delete a record unless another window changed its `fields` since `base` (null: this window never read or wrote it), in one
 * transaction. False when it stays. A shut store holds nothing to keep.
 */
export async function deleteUnlessChanged(storeName, key, base, fields) {
    const store = await tx(storeName, 'readwrite');
    if (!store) return true;
    const known = base == null ? null : JSON.parse(base);
    return await written(store, (answer) => {
        const read = store.get(key);
        read.onsuccess = () => {
            answer(true);
            if (read.result == null) return;
            let stored = null;
            try { stored = JSON.parse(read.result); } catch { /* nobody can read it */ }
            if (stored !== null && !(known !== null && fields.every(f => comparable(stored[f]) === comparable(known[f])))) { answer(false); return; }
            store.delete(key);
        };
    });
}

/**
 * CX-3: write a record only over the one that was read (`expected`, as stored; null: none), in one transaction. False, and nothing
 * written, when another window wrote it meanwhile. A shut store takes nothing, as for `set`; there is nobody to ask again.
 */
export async function setIfSame(storeName, key, expected, value) {
    const store = await tx(storeName, 'readwrite');
    if (!store) return true;
    return await written(store, (answer) => {
        const read = store.get(key);
        read.onsuccess = () => {
            const same = (read.result ?? null) === expected;
            answer(same);
            if (same) store.put(value, key);
        };
    });
}

/**
 * Spec 043 (review of US1): insert a record only when its key is free, in one IndexedDB request (`add`), so of two windows
 * writing the same key exactly one wins. True when written; false when the key exists (the transaction is kept, not aborted)
 * and when the store is shut (review R45).
 */
export async function add(storeName, key, value) {
    const store = await tx(storeName, 'readwrite');
    if (!store) return false;
    return await written(store, (done) => {
        const req = store.add(value, key);
        done(true);
        req.onerror = (e) => {
            if (req.error?.name !== 'ConstraintError') return;   // the transaction aborts with it
            e.preventDefault();   // a taken key is an answer, not a failure: keep the transaction
            done(false);
        };
    });
}

export async function del(storeName, key) {
    const store = await tx(storeName, 'readwrite');
    if (!store) return;
    return await new Promise((resolve, reject) => {
        const req = store.delete(key);
        req.onsuccess = () => resolve();
        req.onerror = () => reject(req.error);
    });
}

export async function list(storeName) {
    const store = await tx(storeName, 'readonly');
    if (!store) return [];
    return readList(store);
}

// Import reads the old database explicitly; routing for the current account never changes.
export async function listGlobal(storeName) {
    const database = await openDb(DB_NAME);
    const store = database.transaction(storeName, 'readonly').objectStore(storeName);
    return readList(store);
}

async function readList(store) {
    return await new Promise((resolve, reject) => {
        const results = [];
        const cursorReq = store.openCursor();
        cursorReq.onsuccess = (event) => {
            const cursor = event.target.result;
            if (cursor) {
                results.push({ key: String(cursor.key), value: String(cursor.value) });
                cursor.continue();
            } else {
                resolve(results);
            }
        };
        cursorReq.onerror = () => reject(cursorReq.error);
    });
}

export async function clear(storeName) {
    const store = await tx(storeName, 'readwrite');
    if (!store) return;
    return await new Promise((resolve, reject) => {
        const req = store.clear();
        req.onsuccess = () => resolve();
        req.onerror = () => reject(req.error);
    });
}

/**
 * Estimate quota usage. Used by the eviction logic (FR-027 / T110) and the diagnostics
 * page. Returns { usage, quota } in bytes, or nulls when the navigator does not support
 * storage estimation (Safari).
 */
export async function estimate() {
    if (!('storage' in navigator) || typeof navigator.storage.estimate !== 'function') {
        return { usage: null, quota: null };
    }
    const { usage, quota } = await navigator.storage.estimate();
    return { usage: usage ?? null, quota: quota ?? null };
}

/**
 * Spec 047 (WEB-003): ask the browser to keep this site's data (saved connections, pairings, settings) until the user
 * clears it, instead of evicting it when space runs low. True/false is the browser's answer; null when the API is missing.
 */
export async function persist() {
    try {
        if (typeof navigator === 'undefined' || typeof navigator.storage?.persist !== 'function') return null;
        return await navigator.storage.persist();
    } catch {
        return null;
    }
}

/** Spec 047 (WEB-003): whether the data is kept until cleared; null when the browser does not say. */
export async function persisted() {
    try {
        if (typeof navigator === 'undefined' || typeof navigator.storage?.persisted !== 'function') return null;
        return await navigator.storage.persisted();
    } catch {
        return null;
    }
}

/** Node tests only: forget the open connections, the reopen state, the selected user database and the channel. */
export function _resetForTests() {
    _dbs.clear();
    _userDb = null;
    _userStoresClosed = false;
    try { _channel?.close(); } catch { /* already closed */ }
    _channel = null;
    _signInWatchers.clear();
}
