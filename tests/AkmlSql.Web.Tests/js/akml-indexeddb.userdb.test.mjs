// Unit tests for akml-indexeddb.js's per-user databases (spec 048 T033, research R19, contracts/web-ui.md §11). Run with:
//   node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"
//
// In Team mode each signed-in user's browser data lives in its own database, AkmlSqlWeb.u.{16 hex}; the stores that
// belong to the browser rather than the user (connections, pairing tokens, the wrap key, teamAuth) stay in AkmlSqlWeb.
// With no user database selected — always, while Team mode was never on — everything stays in AkmlSqlWeb (SC-010).
//
// The stand-in below keeps real object stores and records per database, so routing, deletion, the version change of one
// database and the 5 -> 6 upgrade can be checked on data.
import { test, beforeEach } from 'node:test';
import assert from 'node:assert/strict';
import {
    DB_VERSION, STORES, GLOBAL_STORES,
    get, set, add, del, list, listGlobal, clear,
    openDb, selectUserDatabase, selectedUserDatabase, deleteUserDatabase, _resetForTests,
} from '../../../src/AkmlSql.Web/wwwroot/js/akml-indexeddb.js';

const USER_DB = 'AkmlSqlWeb.u.0123456789abcdef';
const OTHER_DB = 'AkmlSqlWeb.u.fedcba9876543210';

let databases;   // name -> { version, stores: Map<storeName, Map<key, value>>, connections: [] }
let opens;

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
        close() { this.closed = true; },
        transaction(store) {
            if (conn.closed) throw new Error('InvalidStateError: the connection is closed');
            if (!db.stores.has(store)) throw new Error(`NotFoundError: no store ${store} in ${name}`);
            const records = db.stores.get(store);
            return {
                objectStore: () => ({
                    get: (key) => succeed(request(), records.has(key) ? records.get(key) : undefined),
                    put: (value, key) => { records.set(key, value); return succeed(request()); },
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
                if (version !== undefined && version > db.version) {
                    db.version = version;
                    req.onupgradeneeded?.({ target: req });
                }
                req.onsuccess?.({ target: req });
            });
            return req;
        },
        deleteDatabase(name) {
            const req = request();
            queueMicrotask(() => {
                const db = databases.get(name);
                if (db) for (const c of db.connections) if (!c.closed) c.onversionchange?.();
                databases.delete(name);
                req.onsuccess?.({ target: req });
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
