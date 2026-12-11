import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createCaretReporter } from '../../../src/AkmlSql.Web/wwwroot/js/akml-editor.js';

const cm = await import('../../../src/AkmlSql.Web/wwwroot/lib/codemirror/akml-cm.js');
const state = (head) => cm.state.EditorState.create({ doc: 'SELECT 1;', selection: { anchor: head } });
const settle = () => new Promise(resolve => setTimeout(resolve, 150));

test('disposing an editor cancels queued caret reports and refuses later reports', async () => {
    const calls = [];
    const reporter = createCaretReporter(pos => calls.push(pos));
    reporter.report(state(1));
    reporter.dispose();
    reporter.report(state(2));
    await settle();
    assert.deepEqual(calls, []);
});

test('caret reports coalesce to the most recent position while the editor is alive', async () => {
    const calls = [];
    const reporter = createCaretReporter(pos => calls.push(pos));
    reporter.report(state(1));
    reporter.report(state(4));
    await settle();
    assert.deepEqual(calls, [{ line: 1, column: 5 }]);
    reporter.dispose();
});
