// Unit tests for akml-indexeddb.js's per-user databases (spec 048 T033, research R19, contracts/web-ui.md §11). Run with:
//   node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"
//
// In Team mode each signed-in user's browser data lives in its own database, AkmlSqlWeb.u.{16 hex}; the stores that
// belong to the browser rather than the user (connections, pairing tokens, the wrap key, teamAuth) stay in AkmlSqlWeb.
// With no user database selected — always, while Team mode was never on — everything stays in AkmlSqlWeb (SC-010).
//
// The stand-in below keeps real object stores and records per database, so routing, deletion, the version change of one
// database and the 5 -> 6 upgrade can be checked on data.
//
// Review R45: "Remove this browser's data" with a second tab open. A deleted database is created again by the next open of
// its name, so the page that removes it and every other tab on it must stop writing until they reload. The stand-in
// therefore deletes as a browser does: open connections hear a version change to no version, a connection that stays
// open blocks the request, and opening a name that does not exist creates it. Every test sets BroadcastChannel: Node has
// a real one, which would keep the test process alive.
import { test, beforeEach } from 'node:test';
import assert from 'node:assert/strict';
import {
    DB_VERSION, STORES, GLOBAL_STORES,
    get, set, add, del, list, listGlobal, clear, isTabSignedOut, markTeamModeEnded, takeTeamModeEnded,
    openDb, selectUserDatabase, selectedUserDatabase, deleteUserDatabase, announceSignIn, watchSignIns, _resetForTests,
    compareExchange, unremovedData, forgetUnremoved, removeUnremoved, finishRemoval,
} from '../../../src/AkmlSql.Web/wwwroot/js/akml-indexeddb.js';

const USER_DB = 'AkmlSqlWeb.u.0123456789abcdef';
const OTHER_DB = 'AkmlSqlWeb.u.fedcba9876543210';

test('unreadable tab storage requires sign-in', () => {
    setGlobal('sessionStorage', { getItem() { throw new Error('storage unavailable'); } });
    assert.equal(isTabSignedOut(), true);
});

// UI test 2026-12-29, SI-22
test('that Team mode ended is taken once, and never throws without tab storage', () => {
    const kept = new Map();
    setGlobal('sessionStorage', { getItem: k => kept.get(k) ?? null, setItem: (k, v) => kept.set(k, v), removeItem: k => kept.delete(k) });
    assert.equal(takeTeamModeEnded(), 0);
    for (const end of [1, 2]) {
        markTeamModeEnded(end);
        assert.equal(takeTeamModeEnded(), end);
        assert.equal(takeTeamModeEnded(), 0);
    }

    setGlobal('sessionStorage', { getItem() { throw new Error('no'); }, setItem() { throw new Error('no'); } });
    markTeamModeEnded(1);
    assert.equal(takeTeamModeEnded(), 0);
});

let databases;   // name -> { version, stores: Map<storeName, Map<key, value>>, connections: [] }
let opens;
let blockedDeletes;   // delete requests waiting for the last open connection
let posted;           // what was said on the BroadcastChannel
let reloads;          // location.reload() calls, of any tab
let full = false;     // the disk is full: a request succeeds and its transaction is aborted
let refuses = false;  // the disk is full, and a write is refused at once

// Node's BroadcastChannel is a read-only-looking global: replace it for a test.
function setGlobal(name, value) {
    Object.defineProperty(globalThis, name, { value, configurable: true, writable: true });
}

// BroadcastChannels of one browser: a message reaches every other channel of the same name, later, never the sender.
function fakeBroadcast() {
    const channels = new Set();
    return class FakeChannel {
        constructor(name) {
            this.name = name;
            this.onmessage = null;
            channels.add(this);
        }
        postMessage(data) {
            posted.push(data);
            for (const other of channels) {
                if (other === this || other.name !== this.name) continue;
                queueMicrotask(() => other.onmessage?.({ data }));
            }
        }
        close() { channels.delete(this); }
    };
}

let tabs = 0;
// Another tab of the same browser: its own module state (connections, selection) over the same databases and channel.
async function openTab() {
    return import(`../../../src/AkmlSql.Web/wwwroot/js/akml-indexeddb.js?tab=${++tabs}`);
}

function storageArea() {
    const items = new Map();
    return { getItem: key => items.get(key) ?? null, setItem: (key, value) => items.set(key, value), removeItem: key => items.delete(key) };
}

// Lets every queued callback of the stand-ins run.
function settled() {
    return new Promise((resolve) => setImmediate(resolve));
}

function settleDeletes(name) {
    for (const pending of blockedDeletes.filter((d) => d.name === name && d.stillOpen() === 0)) {
        blockedDeletes.splice(blockedDeletes.indexOf(pending), 1);
        queueMicrotask(pending.finish);
    }
}

function request() {
    return { result: undefined, error: null, onsuccess: null, onerror: null, onupgradeneeded: null, onblocked: null };
}

function succeed(req, result) {
    queueMicrotask(() => { req.result = result; req.onsuccess?.({ target: req }); });
    return req;
}

function connection(name) {
    const db = databases.get(name);
    const conn = {
        name,
        closed: false,
        onversionchange: null,
        objectStoreNames: { contains: (store) => db.stores.has(store) },
        createObjectStore(store) { db.stores.set(store, new Map()); },
        close() { this.closed = true; settleDeletes(name); },
        transaction(store) {
            if (conn.closed) throw new Error('InvalidStateError: the connection is closed');
            if (!db.stores.has(store)) throw new Error(`NotFoundError: no store ${store} in ${name}`);
            const records = db.stores.get(store);
            // A readwrite transaction ends after its requests: completed, or aborted when the disk is full (CN-11).
            const transaction = { error: null, oncomplete: null, onabort: null };
            setImmediate(() => {
                if (!full) { transaction.oncomplete?.(); return; }
                transaction.error = { name: 'QuotaExceededError', message: '' };
                transaction.onabort?.();
            });
            return {
                objectStore: () => ({
                    transaction,
                    get: (key) => succeed(request(), records.has(key) ? records.get(key) : undefined),
                    put: (value, key) => {
                        if (refuses) throw new DOMException('Quota.', 'QuotaExceededError');
                        records.set(key, value);
                        return succeed(request());
                    },
                    add: (value, key) => {
                        const req = request();
                        if (records.has(key)) {
                            queueMicrotask(() => {
                                req.error = { name: 'ConstraintError' };
                                req.onerror?.({ preventDefault() {} });
                            });
                            return req;
                        }
                        records.set(key, value);
                        return succeed(req);
                    },
                    delete: (key) => { records.delete(key); return succeed(request()); },
                    clear: () => { records.clear(); return succeed(request()); },
                    openCursor: () => {
                        const req = request();
                        const entries = [...records.entries()];
                        let i = 0;
                        const step = () => queueMicrotask(() => {
                            const entry = entries[i++];
                            const cursor = entry ? { key: entry[0], value: entry[1], continue: step } : null;
                            req.onsuccess?.({ target: { result: cursor } });
                        });
                        step();
                        return req;
                    },
                }),
            };
        },
    };
    db.connections.push(conn);
    return conn;
}

beforeEach(() => {
    _resetForTests();
    databases = new Map();
    opens = [];
    blockedDeletes = [];
    posted = [];
    reloads = 0;
    full = refuses = false;
    setGlobal('localStorage', storageArea());
    const tabStorage = new Map();
    setGlobal('sessionStorage', {
        getItem: key => tabStorage.get(key) ?? null,
        setItem: (key, value) => tabStorage.set(key, value),
        removeItem: key => tabStorage.delete(key),
    });
    setGlobal('BroadcastChannel', fakeBroadcast());
    setGlobal('location', { reload() { reloads++; } });
    globalThis.indexedDB = {
        open(name, version) {
            opens.push({ name, version });
            const req = request();
            queueMicrotask(() => {
                let db = databases.get(name);
                const isNew = !db;
                if (isNew) { db = { version: 0, stores: new Map(), connections: [] }; databases.set(name, db); }
                if (version !== undefined && version < db.version) {
                    req.error = new Error('VersionError');
                    req.onerror?.();
                    return;
                }
                const conn = connection(name);
                req.result = conn;
                // No version asks for the one the database has; a name that does not exist is created at version 1.
                const wanted = version ?? (isNew ? 1 : db.version);
                if (wanted > db.version) {
                    db.version = wanted;
                    req.onupgradeneeded?.({ target: req });
                }
                req.onsuccess?.({ target: req });
            });
            return req;
        },
        databases: async () => [...databases].map(([name, db]) => ({ name, version: db.version })),
        deleteDatabase(name) {
            const req = request();
            queueMicrotask(() => {
                const db = databases.get(name);
                const open = () => (db ? db.connections.filter((c) => !c.closed) : []);
                for (const c of open()) c.onversionchange?.({ oldVersion: db.version, newVersion: null });
                const finish = () => { databases.delete(name); req.onsuccess?.({ target: req }); };
                if (open().length === 0) { finish(); return; }
                // A connection stayed open: the request waits for it, and says so once.
                blockedDeletes.push({ name, stillOpen: () => open().length, finish });
                req.onblocked?.({ target: req });
            });
            return req;
        },
    };
});

function records(dbName, store) {
    return databases.get(dbName)?.stores.get(store) ?? new Map();
}

test('version 6 adds the teamAuth store, which is global with the browser stores', () => {
    assert.equal(DB_VERSION, 6);
    assert.ok(STORES.includes('teamAuth'));
    assert.deepEqual([...GLOBAL_STORES].sort(), ['connections', 'keyMaterial', 'pairingTokens', 'teamAuth']);
    for (const store of GLOBAL_STORES) assert.ok(STORES.includes(store), `${store} is a store`);
});

test('with no user database selected every store is in AkmlSqlWeb', async () => {
    assert.equal(selectedUserDatabase(), null);

    await set('profiles', 'p1', 'style');
    await set('connections', 'engine:1', 'engine');
    await set('teamAuth', 'engine:1', '{}');

    assert.equal(records('AkmlSqlWeb', 'profiles').get('p1'), 'style');
    assert.equal(records('AkmlSqlWeb', 'connections').get('engine:1'), 'engine');
    assert.equal(records('AkmlSqlWeb', 'teamAuth').get('engine:1'), '{}');
    assert.deepEqual([...databases.keys()], ['AkmlSqlWeb']);
});

test('a selected user database takes the user stores while the browser stores stay global', async () => {
    selectUserDatabase(USER_DB);
    assert.equal(selectedUserDatabase(), USER_DB);

    await set('profiles', 'p1', 'mine');
    await set('editorTabs', 'set', 'tabs');
    await set('aiKeys', 'k', 'wrapped');
    await set('connections', 'engine:1', 'engine');
    await set('pairingTokens', 't', 'token');
    await set('keyMaterial', 'wrap', 'key');
    await set('teamAuth', 'engine:1', 'auth');

    for (const store of ['profiles', 'editorTabs', 'aiKeys']) {
        assert.equal(records(USER_DB, store).size, 1, `${store} is in the user database`);
        assert.equal(records('AkmlSqlWeb', store).size, 0, `${store} is not in AkmlSqlWeb`);
    }
    for (const store of GLOBAL_STORES) {
        assert.equal(records('AkmlSqlWeb', store).size, 1, `${store} stays in AkmlSqlWeb`);
        assert.equal(records(USER_DB, store).size, 0, `${store} is not in the user database`);
    }

    assert.equal(await get('profiles', 'p1'), 'mine');
    assert.equal(await get('teamAuth', 'engine:1'), 'auth');
    assert.equal(await add('profiles', 'p1', 'again'), false);
    assert.equal(await add('profiles', 'p2', 'second'), true);
    assert.deepEqual((await list('profiles')).map((r) => r.key).sort(), ['p1', 'p2']);
    await del('profiles', 'p1');
    assert.equal(await get('profiles', 'p1'), null);
    await clear('profiles');
    assert.deepEqual(await list('profiles'), []);
    assert.equal(await get('connections', 'engine:1'), 'engine', 'clearing a user store leaves the global ones');
});

test('a user database is opened at the current version with every store', async () => {
    selectUserDatabase(USER_DB);
    await get('profiles', 'missing');

    const open = opens.find((o) => o.name === USER_DB);
    assert.deepEqual(open, { name: USER_DB, version: DB_VERSION });
    for (const store of STORES) assert.ok(databases.get(USER_DB).stores.has(store), `${store} exists`);
});

test('legacy reads use the global store without switching the active account or changing either copy', async () => {
    await set('profiles', 'p', 'legacy');
    selectUserDatabase(USER_DB);
    await set('profiles', 'p', 'mine');

    assert.deepEqual(await listGlobal('profiles'), [{ key: 'p', value: 'legacy' }]);
    assert.equal(selectedUserDatabase(), USER_DB);
    assert.equal(await get('profiles', 'p'), 'mine');
    await set('profiles', 'after', 'still mine');
    assert.deepEqual([...records('AkmlSqlWeb', 'profiles')], [['p', 'legacy']]);
    assert.equal(records(USER_DB, 'profiles').get('after'), 'still mine');
});

for (const bad of ['AkmlSqlWeb', 'AkmlSqlWeb.u.', 'AkmlSqlWeb.u.0123456789ABCDEF', 'AkmlSqlWeb.u.0123456789abcde',
    'AkmlSqlWeb.u.0123456789abcdef0', 'other.u.0123456789abcdef', '../AkmlSqlWeb.u.0123456789abcdef', 42]) {
    test(`an invalid name is refused: ${String(bad)}`, async () => {
        assert.throws(() => selectUserDatabase(bad));
        await assert.rejects(() => deleteUserDatabase(bad));
        assert.equal(selectedUserDatabase(), null);
    });
}

test('no name deselects the user database', async () => {
    selectUserDatabase(USER_DB);
    selectUserDatabase(null);

    assert.equal(selectedUserDatabase(), null);
    await set('profiles', 'p', 'v');
    assert.equal(records('AkmlSqlWeb', 'profiles').get('p'), 'v');
});

test('deleteUserDatabase removes it and leaves AkmlSqlWeb', async () => {
    selectUserDatabase(USER_DB);
    await set('profiles', 'p1', 'mine');
    await set('connections', 'engine:1', 'engine');

    await deleteUserDatabase(USER_DB);

    assert.equal(databases.has(USER_DB), false);
    assert.equal(selectedUserDatabase(), null, 'the deleted database is no longer selected');
    assert.equal(records('AkmlSqlWeb', 'connections').get('engine:1'), 'engine');
});

test('deleting another users database keeps the selection', async () => {
    selectUserDatabase(OTHER_DB);
    await set('profiles', 'p', 'theirs');
    selectUserDatabase(USER_DB);

    await deleteUserDatabase(OTHER_DB);

    assert.equal(databases.has(OTHER_DB), false);
    assert.equal(selectedUserDatabase(), USER_DB);
});

test('a version change on one database reopens only that one', async () => {
    selectUserDatabase(USER_DB);
    await get('profiles', 'x');          // opens the user database
    await get('connections', 'x');       // opens AkmlSqlWeb
    const userConn = databases.get(USER_DB).connections[0];
    const globalConn = databases.get('AkmlSqlWeb').connections[0];
    const before = opens.length;

    userConn.onversionchange();
    assert.equal(userConn.closed, true);
    assert.equal(globalConn.closed, false);

    await get('profiles', 'x');
    await get('connections', 'x');
    const reopened = opens.slice(before);
    assert.deepEqual(reopened, [{ name: USER_DB, version: undefined }], 'only the user database reopens, without a version');
    assert.equal(await openDb('AkmlSqlWeb'), globalConn, 'AkmlSqlWeb keeps its connection');
});

test('a version 5 database opens at version 6 with every record intact and teamAuth added', async () => {
    // A browser that last ran the version before this feature: every version 5 store holds a record.
    const v5 = STORES.filter((s) => s !== 'teamAuth');
    databases.set('AkmlSqlWeb', {
        version: 5,
        stores: new Map(v5.map((s) => [s, new Map([[`${s}-key`, `${s}-value`]])])),
        connections: [],
    });

    const db = await openDb();

    assert.equal(databases.get('AkmlSqlWeb').version, 6);
    assert.ok(db.objectStoreNames.contains('teamAuth'));
    for (const store of v5) {
        assert.equal(await get(store, `${store}-key`), `${store}-value`, `${store} kept its record`);
    }
    assert.deepEqual(await list('teamAuth'), []);
});

// --- Review R45: nothing is written back after "Remove this browser's data" ---------------------------------------

test('after its database is removed a page writes no user store anywhere until it reloads', async () => {
    selectUserDatabase(USER_DB);
    await set('diagnostics', 'ring', 'before');
    await set('connections', 'engine:1', 'engine');

    await deleteUserDatabase(USER_DB);
    // What a page still does before its reload: the editor's last flushes and a save still in its debounce.
    await set('diagnostics', 'ring', 'late');
    await set('editorTabs', 'tab:1', 'SELECT secret');
    assert.equal(await add('editorTabs', 'set', 'late'), false, 'nothing was written');
    await del('profiles', 'p1');
    await clear('schemaEntries');

    assert.equal(databases.has(USER_DB), false, 'the removed database is not created again');
    for (const store of ['diagnostics', 'editorTabs', 'profiles', 'schemaEntries']) {
        assert.equal(records('AkmlSqlWeb', store).size, 0, `${store} did not land in the shared database`);
    }
    assert.equal(await get('diagnostics', 'ring'), null);
    assert.deepEqual(await list('editorTabs'), []);

    await set('teamAuth', 'engine:1', 'signed out');
    assert.equal(records('AkmlSqlWeb', 'teamAuth').get('engine:1'), 'signed out', 'the browser stores still work');
    assert.equal(await get('connections', 'engine:1'), 'engine');
    assert.equal(reloads, 0, 'the page that removes its data is reloaded by the app, after the sign-out');
});

test('selecting a database, as the next page start does, opens the user stores again', async () => {
    selectUserDatabase(USER_DB);
    await set('profiles', 'p', 'old');
    await deleteUserDatabase(USER_DB);

    selectUserDatabase(OTHER_DB);
    await set('profiles', 'p', 'new');

    assert.equal(records(OTHER_DB, 'profiles').get('p'), 'new');
    assert.equal(databases.has(USER_DB), false);
});

test('another tab on the removed database lets go of it, writes nothing more and reloads', async () => {
    const other = await openTab();
    other.selectUserDatabase(USER_DB);
    await other.set('diagnostics', 'ring', 'theirs');        // that tab has the database open
    selectUserDatabase(USER_DB);
    await set('profiles', 'p1', 'mine');

    await deleteUserDatabase(USER_DB);
    await settled();
    // What that tab does on its way to the sign-in page: its diagnostics flush and a tab record still in its debounce.
    await other.set('diagnostics', 'ring', 'late');
    await other.set('editorTabs', 'tab:1', 'SELECT secret');
    await settled();

    assert.equal(databases.has(USER_DB), false, 'the removed database is not created again');
    assert.equal(records('AkmlSqlWeb', 'diagnostics').size, 0);
    assert.equal(records('AkmlSqlWeb', 'editorTabs').size, 0);
    assert.equal(other.selectedUserDatabase(), null);
    assert.deepEqual(posted[0], { type: 'removed', name: USER_DB });
    assert.equal(other.isTabSignedOut(), true);
    assert.equal(reloads, 1, 'that tab starts again, without the removed database');
});

test('a tab that has not opened the removed database yet hears of it too', async () => {
    const other = await openTab();
    other.selectUserDatabase(USER_DB);
    selectUserDatabase(USER_DB);
    await set('profiles', 'p1', 'mine');

    await deleteUserDatabase(USER_DB);
    await settled();
    await other.set('diagnostics', 'ring', 'late');

    assert.equal(databases.has(USER_DB), false);
    assert.equal(records('AkmlSqlWeb', 'diagnostics').size, 0);
    assert.equal(reloads, 1);
});

test('without a BroadcastChannel a tab hears of the removal from the database itself', async () => {
    setGlobal('BroadcastChannel', undefined);
    const other = await openTab();
    other.selectUserDatabase(USER_DB);
    await other.set('diagnostics', 'ring', 'theirs');
    selectUserDatabase(USER_DB);
    await set('profiles', 'p1', 'mine');

    await deleteUserDatabase(USER_DB);
    await settled();
    await other.set('diagnostics', 'ring', 'late');

    assert.equal(databases.has(USER_DB), false);
    assert.equal(records('AkmlSqlWeb', 'diagnostics').size, 0);
    assert.equal(reloads, 1);
});

test('a tab of another account keeps its database and does not reload', async () => {
    const other = await openTab();
    other.selectUserDatabase(OTHER_DB);
    await other.set('profiles', 'p', 'theirs');
    selectUserDatabase(USER_DB);
    await set('profiles', 'p', 'mine');

    await deleteUserDatabase(USER_DB);
    await settled();
    await other.set('profiles', 'q', 'still theirs');

    assert.equal(records(OTHER_DB, 'profiles').get('q'), 'still theirs');
    assert.equal(other.selectedUserDatabase(), OTHER_DB);
    assert.equal(reloads, 0);
});

test('a delete that another window holds up is done only when that window lets go', async () => {
    selectUserDatabase(USER_DB);
    await set('profiles', 'p1', 'mine');
    const holder = connection(USER_DB);                      // a window that does not answer the version change
    let done = false;

    const removal = deleteUserDatabase(USER_DB).then(() => { done = true; });
    await settled();
    assert.equal(done, false, 'held up is not removed');
    assert.equal(databases.has(USER_DB), true);
    assert.deepEqual(posted, [{ type: 'removed', name: USER_DB }, { type: 'removed', name: USER_DB }], 'said again when held up');

    holder.close();
    await removal;
    assert.equal(databases.has(USER_DB), false);
});

test('a delete held up for good stops waiting after five seconds, and the page still writes nothing', async (t) => {
    t.mock.timers.enable({ apis: ['setTimeout'] });
    selectUserDatabase(USER_DB);
    await set('profiles', 'p1', 'mine');
    connection(USER_DB);                                     // never closes
    let done = false;

    const removal = deleteUserDatabase(USER_DB).then(() => { done = true; });
    await settled();
    t.mock.timers.tick(4999);
    await settled();
    assert.equal(done, false);
    t.mock.timers.tick(1);
    await removal;

    await set('diagnostics', 'ring', 'late');
    assert.equal(records(USER_DB, 'diagnostics').size, 0);
    assert.equal(selectedUserDatabase(), null);
});

// UI test 2026-12-29, CD-2
test('another tab hears of a sign-in, also one without a user database, and looks when it is shown again', async () => {
    const listeners = new Map();
    setGlobal('document', {
        visibilityState: 'hidden',
        addEventListener: (type, f) => listeners.set(type, f),
        removeEventListener: (type, f) => { if (listeners.get(type) === f) listeners.delete(type); },
    });
    let looks = 0;
    const page = { invokeMethodAsync(name) { assert.equal(name, 'OnSignInsChangedAsync'); looks++; return looks === 2 ? Promise.reject(new Error('gone')) : Promise.resolve(); } };
    const other = await openTab();
    const watch = watchSignIns(page);

    announceSignIn();                   // its own is no news
    await settled();
    assert.equal(looks, 0);
    other.announceSignIn();
    await settled();
    assert.equal(looks, 1);
    other.selectUserDatabase(OTHER_DB);
    await other.deleteUserDatabase(OTHER_DB);
    await settled();
    assert.equal(looks, 1, 'a removed database is another message');

    listeners.get('visibilitychange')();
    assert.equal(looks, 1, 'hidden');
    document.visibilityState = 'visible';
    listeners.get('visibilitychange')();
    await settled();
    assert.equal(looks, 2);

    watch.dispose();
    other.announceSignIn();
    await settled();
    assert.equal(looks, 2);
    assert.equal(listeners.size, 0);
    other._resetForTests();
});

// UI test 2026-12-29, CN-11: the request of a write succeeds and the browser aborts its transaction, because the disk is full.
test('a write whose transaction is aborted fails, and says that the storage is full', async () => {
    full = true;
    await assert.rejects(set('editorTabs', 'a', '1'), /^Error: QuotaExceededError: /);
    await assert.rejects(add('editorTabs', 'b', '1'), /^Error: QuotaExceededError: /);
    full = false;
    await set('editorTabs', 'a', '2');
    assert.equal(await get('editorTabs', 'a'), '2');
});

// UI test 2026-12-29, FS-1: the remembered sign-in is written with compareExchange, and .NET sees only the message of an error.
test('a compare-and-exchange that a full disk stops fails with the name of the error, whether it is refused at once or aborted', async () => {
    await set('teamAuth', 'engine:1', 'old');
    refuses = true;
    await assert.rejects(compareExchange('teamAuth', 'engine:1', 'old', 'new'), /^Error: QuotaExceededError: /);
    refuses = false;
    full = true;
    await assert.rejects(compareExchange('teamAuth', 'engine:1', 'old', 'new'), /^Error: QuotaExceededError: /);
});

test('a full disk still lets a record go, and only the one that was read', async () => {
    await set('teamAuth', 'engine:1', 'old');
    refuses = true;
    assert.equal(await compareExchange('teamAuth', 'engine:1', 'another', null), false);
    assert.equal(await get('teamAuth', 'engine:1'), 'old');
    assert.equal(await compareExchange('teamAuth', 'engine:1', 'old', null), true);
    assert.equal(await get('teamAuth', 'engine:1'), null);
});

// FS-1: "removed" is only said of a database that the browser says is gone; until then the pages that follow name it.
test('a removed database leaves nothing to tell', async () => {
    selectUserDatabase(USER_DB);
    await set('profiles', 'p1', 'mine');

    assert.equal(await deleteUserDatabase(USER_DB, 'dev'), true);
    assert.deepEqual(await unremovedData(), []);
});

test('a database that another window keeps is named until it is gone', async (t) => {
    t.mock.timers.enable({ apis: ['setTimeout'] });
    selectUserDatabase(USER_DB);
    await set('profiles', 'p1', 'mine');
    const holder = connection(USER_DB);

    const removal = deleteUserDatabase(USER_DB, 'dev');
    await settled();
    t.mock.timers.tick(5000);
    assert.equal(await removal, false);

    const next = await openTab();   // the page after the reload, or another person's tab tomorrow
    assert.deepEqual(await next.unremovedData(), [{ database: USER_DB, username: 'dev' }]);
    holder.close();                 // the waiting delete goes through
    await settled();
    assert.deepEqual(await next.unremovedData(), []);
    assert.equal(await next.removeUnremoved(USER_DB), true, 'gone meanwhile is gone');
});

test('a second try behind one that still waits gives up too', async (t) => {
    t.mock.timers.enable({ apis: ['setTimeout'] });
    await openDb(USER_DB);
    connection(USER_DB);
    globalThis.indexedDB.deleteDatabase = () => request();   // a browser says nothing about a request that waits for another one
    const removal = deleteUserDatabase(USER_DB, 'dev');
    await settled();
    t.mock.timers.tick(5000);
    assert.equal(await removal, false);
});

test('a database that its owner uses again is no longer to be removed', async (t) => {
    t.mock.timers.enable({ apis: ['setTimeout'] });
    await openDb(USER_DB);
    await openDb(OTHER_DB);
    connection(USER_DB);
    connection(OTHER_DB);
    const removals = [deleteUserDatabase(USER_DB, 'dev'), deleteUserDatabase(OTHER_DB)];
    await settled();
    t.mock.timers.tick(5000);
    assert.deepEqual(await Promise.all(removals), [false, false]);

    forgetUnremoved(USER_DB);
    assert.deepEqual(await unremovedData(), [{ database: OTHER_DB, username: null }]);
    assert.equal(await removeUnremoved(USER_DB), false, 'new work is not removed');
    assert.equal(databases.has(USER_DB), true);
});

// The next page of the owner would open the database behind the deletion that waits, and say for ever that it connects.
test('a removal that another window holds up is still to be finished when the owner signs in again', async (t) => {
    t.mock.timers.enable({ apis: ['setTimeout'] });
    selectUserDatabase(USER_DB);
    await set('profiles', 'p1', 'mine');
    const holder = connection(USER_DB);
    const removal = deleteUserDatabase(USER_DB, 'dev');
    await settled();
    t.mock.timers.tick(5000);
    await removal;

    const next = await openTab();
    const answer = next.finishRemoval(USER_DB);
    await settled();
    t.mock.timers.tick(5000);
    assert.equal(await answer, false);
    assert.deepEqual(await next.unremovedData(), [{ database: USER_DB, username: 'dev' }], 'the sign-in page goes on naming it');
    assert.equal(opens.length, 1, 'nothing opens it behind the deletion');

    holder.close();
    await settled();
    assert.equal(await next.finishRemoval(USER_DB), true);
    assert.equal(databases.has(USER_DB), false);
});

test('nothing is removed at the sign-in of somebody who asked for no removal', async () => {
    selectUserDatabase(USER_DB);
    await set('profiles', 'p1', 'mine');

    assert.equal(await finishRemoval(USER_DB), true);
    assert.equal(await get('profiles', 'p1'), 'mine');
    await assert.rejects(() => finishRemoval('AkmlSqlWeb'));
});

test('a browser that refuses to remove a database does not keep its owner out', async () => {
    await openDb(USER_DB);
    globalThis.indexedDB.deleteDatabase = () => {
        const req = request();
        queueMicrotask(() => req.onerror?.({ target: req }));
        return req;
    };
    assert.equal(await deleteUserDatabase(USER_DB, 'dev'), false);
    assert.equal(await finishRemoval(USER_DB), true);
});

test('a removal is remembered for this tab where the browser keeps nothing longer, and said where databases are not listed', async (t) => {
    t.mock.timers.enable({ apis: ['setTimeout'] });
    setGlobal('localStorage', { getItem() { throw new Error('no'); }, setItem() { throw new Error('no'); }, removeItem() { throw new Error('no'); } });
    delete globalThis.indexedDB.databases;
    await openDb(USER_DB);
    connection(USER_DB);
    const removal = deleteUserDatabase(USER_DB, 'dev');
    await settled();
    t.mock.timers.tick(5000);
    assert.equal(await removal, false);
    assert.deepEqual(await unremovedData(), [{ database: USER_DB, username: 'dev' }]);
});
