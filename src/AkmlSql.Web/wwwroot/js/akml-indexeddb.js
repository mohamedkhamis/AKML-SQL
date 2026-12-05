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
const REMOVED_CHANNEL = 'akml-user-database';
let _channel = null;
// Review R45: how long a delete waits for another window that still has the database open.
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
 */
export async function deleteUserDatabase(name) {
    checkUserDbName(name);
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
    await new Promise((resolve, reject) => {
        let giveUp = null;
        const settle = (finish, value) => {
            if (giveUp !== null) clearTimeout(giveUp);
            finish(value);
        };
        const req = indexedDB.deleteDatabase(name);
        req.onsuccess = () => settle(resolve);
        req.onerror = () => settle(reject, req.error);
        // Another window still has it open. The request stays queued and succeeds when that window closes its connection:
        // say it again and wait for that, but not for ever.
        req.onblocked = () => {
            announceRemoved(name);
            giveUp ??= setTimeout(resolve, BLOCKED_WAIT_MS);
        };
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
        req.onblocked = () => reject(new Error(
            'AkmlSqlWeb IndexedDB upgrade is blocked by another open AKML SQL tab. ' +
            'Close other tabs of this app and reload.'));
    });
    entry.promise = opened;
    return opened;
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

export async function compareExchange(storeName, key, expected, replacement) {
    const store = await tx(storeName, 'readwrite');
    if (!store) throw new Error('The database is closed.');
    return new Promise((resolve, reject) => {
        let matched = false;
        const transaction = store.transaction;
        transaction.oncomplete = () => resolve(matched);
        transaction.onabort = () => reject(transaction.error || new Error('The update was aborted.'));
        const read = store.get(key);
        read.onsuccess = () => {
            matched = (read.result ?? null) === expected;
            if (matched) store.put(replacement, key);
        };
    });
}

export async function set(storeName, key, value) {
    const store = await tx(storeName, 'readwrite');
    if (!store) return;
    return await new Promise((resolve, reject) => {
        const req = store.put(value, key);
        req.onsuccess = () => resolve();
        req.onerror = () => reject(req.error);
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
    return await new Promise((resolve, reject) => {
        const req = store.add(value, key);
        req.onsuccess = () => resolve(true);
        req.onerror = (e) => {
            if (req.error && req.error.name === 'ConstraintError') {
                e.preventDefault();   // a taken key is an answer, not a failure: keep the transaction
                resolve(false);
            } else {
                reject(req.error);
            }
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
}
