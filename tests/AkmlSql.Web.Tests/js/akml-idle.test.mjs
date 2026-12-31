// What tells the engine that somebody is at the page (akml-idle.js, UI test 2026-12-29, SI-21). Run with:
//   node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"
//
// Most typing asks the engine nothing, so without this a person who writes SQL would be idle.
import { test, mock } from 'node:test';
import assert from 'node:assert/strict';
import { watchActivity, REPORT_EVERY_MS } from '../../../src/AkmlSql.Web/wwwroot/js/akml-idle.js';

function page() {
    const listeners = new Map();
    return {
        addEventListener(type, handler) { listeners.set(type, handler); },
        removeEventListener(type, handler) { if (listeners.get(type) === handler) listeners.delete(type); },
        input(type = 'keydown') { listeners.get(type)?.({}); },
        get count() { return listeners.size; },
    };
}

test('the first input is reported at once, the others together', () => {
    mock.timers.enable({ apis: ['setTimeout'] });
    const doc = page(), calls = [];
    const watch = watchActivity({ invokeMethodAsync: (name) => { calls.push(name); return Promise.resolve(); } }, doc);

    assert.equal(calls.length, 0, 'nobody did anything yet');
    doc.input();
    assert.deepEqual(calls, ['OnActivityAsync']);
    doc.input('pointerdown');
    doc.input('wheel');
    assert.equal(calls.length, 1);

    mock.timers.tick(REPORT_EVERY_MS);
    assert.equal(calls.length, 2, 'what came after the report is reported too, so the last input counts');
    mock.timers.tick(REPORT_EVERY_MS * 10);
    assert.equal(calls.length, 2, 'and then nothing, while nothing is touched');

    doc.input();
    assert.equal(calls.length, 3);

    watch.dispose();
    assert.equal(doc.count, 0);
    mock.timers.tick(REPORT_EVERY_MS * 2);
    assert.equal(calls.length, 3);
    mock.timers.reset();
});

test('a page that is going away is no error', async () => {
    const doc = page();
    const watch = watchActivity({ invokeMethodAsync: () => Promise.reject(new Error('disposed')) }, doc);
    doc.input();
    await Promise.resolve();
    watch.dispose();
});
