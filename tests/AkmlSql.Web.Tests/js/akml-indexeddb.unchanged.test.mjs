// UI test 2026-12-29, CX-3: setUnlessChanged of akml-indexeddb.js. Two windows show the same query tab; the one that stores last
// must see what the other one stored. Run with:  node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"
import { test, beforeEach } from 'node:test';
import assert from 'node:assert/strict';
import { setUnlessChanged, deleteUnlessChanged, setIfSame, get, _resetForTests } from '../../../src/AkmlSql.Web/wwwroot/js/akml-indexeddb.js';

let records, transactions, full;

// One database whose readwrite transactions run one after the other, as a browser's do.
beforeEach(() => {
    _resetForTests();
    records = new Map();
    transactions = [];
    full = false;
    let last = Promise.resolve();
    const db = {
        objectStoreNames: { contains: () => true },
        close() { },
        transaction(_, mode) {
            const queue = [];
            const transaction = { mode, error: null, puts: 0, oncomplete: null, onabort: null };
            transactions.push(transaction);
            last = last.then(async () => {
                await null;
                while (queue.length) queue.shift()();
                if (full && transaction.puts) { transaction.error = { name: 'QuotaExceededError', message: 'full' }; transaction.onabort?.(); }
                else transaction.oncomplete?.();
            });
            return {
                objectStore: () => ({
                    transaction,
                    get(key) { const req = {}; queue.push(() => { req.result = records.get(key); req.onsuccess?.(); }); return req; },
                    put(value, key) { transaction.puts++; if (!full) records.set(key, value); return {}; },
                    delete(key) { records.delete(key); return {}; },
                }),
            };
        },
    };
    globalThis.indexedDB = { open() { const req = {}; queueMicrotask(() => { req.result = db; req.onsuccess?.({ target: req }); }); return req; } };
});

const FIELDS = ['DocumentText', 'DocumentName', 'IsModified'];
const tab = (text, more = {}) => JSON.stringify({ DocumentText: text, DocumentName: 'SQLQuery1', IsModified: true, ...more });
const write = (value, base) => setUnlessChanged('editorTabs', 'tab:a', value, base, FIELDS);

test('a record this window knows is replaced, whatever else in it changed', async () => {
    records.set('tab:a', tab('one', { CursorOffset: 9, EngineSessionId: 'other', SavedAt: 'later' }));
    assert.equal(await write(tab('two'), tab('one')), 'written');
    assert.equal(await get('editorTabs', 'tab:a'), tab('two'));
    assert.equal(transactions.filter(t => t.mode === 'readwrite').length, 1, 'the look and the write are one transaction');
});

test('a record another window changed stays: its text, its name or its mark', async () => {
    for (const other of [tab('theirs'), tab('one', { DocumentName: 'Report' }), tab('one', { IsModified: false })]) {
        records.set('tab:a', other);
        assert.equal(await write(tab('mine'), tab('one')), 'changed');
        assert.equal(records.get('tab:a'), other);
    }
});

test('of two windows that write at the same time exactly one is told', async () => {
    records.set('tab:a', tab('one'));
    const answers = await Promise.all([write(tab('first'), tab('one')), write(tab('second'), tab('one'))]);
    assert.deepEqual(answers, ['written', 'changed']);
    assert.equal(records.get('tab:a'), tab('first'));
});

test('the first write needs no record, and a deleted one is not written back', async () => {
    assert.equal(await write(tab('one'), null), 'written');
    records.clear();
    assert.equal(await write(tab('two'), tab('one')), 'gone');
    assert.equal(records.size, 0);
});

test('no false alarm: line ends, a field an older build did not write, the same text typed twice, an unreadable record', async () => {
    records.set('tab:a', tab('one\r\ntwo\rthree'));
    assert.equal(await write(tab('one\ntwo\nthree!'), tab('one\ntwo\nthree')), 'written');
    records.set('tab:a', JSON.stringify({ DocumentText: 'old' }));
    assert.equal(await write(tab('new'), JSON.stringify({ DocumentText: 'old', DocumentName: null, IsModified: false })), 'written');
    records.set('tab:a', tab('same'));
    assert.equal(await write(tab('same'), tab('one')), 'written');
    records.set('tab:a', '{broken');
    assert.equal(await write(tab('two'), tab('one')), 'written');
});

test('a full disk is an error, and what another window wrote is still seen on it', async () => {
    records.set('tab:a', tab('one'));
    full = true;
    await assert.rejects(write(tab('two'), tab('one')), /QuotaExceededError/);
    records.set('tab:a', tab('theirs'));
    assert.equal(await write(tab('two'), tab('one')), 'changed');
});

// Review of CX-3: a tab closed in one window took the text typed in it in another one with it.
const remove = (base) => deleteUnlessChanged('editorTabs', 'tab:a', base, FIELDS);

test('a tab is deleted as this window knows it, and one another window changed stays', async () => {
    records.set('tab:a', tab('one', { CursorOffset: 9 }));
    assert.equal(await remove(tab('one')), true);
    assert.equal(records.size, 0);
    assert.equal(await remove(tab('one')), true, 'already deleted');

    records.set('tab:a', tab('theirs'));
    assert.equal(await remove(tab('one')), false);
    assert.equal(await remove(null), false, 'this window never read or wrote it');
    assert.equal(records.get('tab:a'), tab('theirs'));

    records.set('tab:a', '{broken');
    assert.equal(await remove(tab('one')), true, 'nobody can read it');
});

test('a close and a save of the same moment: the later one sees the earlier one', async () => {
    records.set('tab:a', tab('one'));
    assert.deepEqual(await Promise.all([write(tab('two'), tab('one')), remove(tab('one'))]), ['written', false]);
    assert.equal(records.get('tab:a'), tab('two'));
    assert.deepEqual(await Promise.all([remove(tab('two')), write(tab('three'), tab('two'))]), [true, 'gone']);
    assert.equal(records.size, 0);
});

test('the tab set is written only over the one that was read', async () => {
    const swap = (expected, value) => setIfSame('editorTabs', 'set', expected, value);
    assert.equal(await swap(null, 'a'), true);
    assert.deepEqual(await Promise.all([swap('a', 'b'), swap('a', 'c')]), [true, false]);
    assert.equal(records.get('set'), 'b');
    assert.equal(await swap(null, 'd'), false);
    full = true;
    await assert.rejects(swap('b', 'e'), /QuotaExceededError/);
});
