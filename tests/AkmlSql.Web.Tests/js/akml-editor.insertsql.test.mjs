// UI test 2026-12-29 (AI-9): the SQL of an AI answer goes in at the caret on lines of its own. Run with:
//   node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { ownLines } from '../../../src/AkmlSql.Web/wwwroot/js/akml-editor.js';

test('after a statement the SQL starts on a new line', () => {
    assert.deepEqual(ownLines('SELECT * FROM dbo.Customers;', ''), { lead: '\n', trail: '' });
});

test('on an empty or indented line it goes in as it is', () => {
    assert.deepEqual(ownLines('', ''), { lead: '', trail: '' });
    assert.deepEqual(ownLines('    ', '  '), { lead: '', trail: '' });
});

test('in front of a statement, that statement moves to the next line', () => {
    assert.deepEqual(ownLines('', 'SELECT 1;'), { lead: '', trail: '\n' });
    assert.deepEqual(ownLines('SELECT 1; ', 'SELECT 2;'), { lead: '\n', trail: '\n' });
});
