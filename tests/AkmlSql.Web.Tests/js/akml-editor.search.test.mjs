// Unit tests for the words of the Find and replace panel (PR #262 review, TH11) in akml-editor.js. Run with:
//   node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"
//
// Ctrl+F opens CodeMirror's own search panel, whose buttons read 'next', 'previous', 'all', 'match case', 'regexp',
// 'by word', 'replace all' in lowercase. The app writes its controls in sentence case, so the editor hands CodeMirror its
// own words through EditorState.phrases. The keys are CodeMirror's source strings: a key the bundle does not ask for
// translates nothing, so every key is checked against the bundle that ships.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { SEARCH_PHRASES, searchPhrases } from '../../../src/AkmlSql.Web/wwwroot/js/akml-editor.js';

const cm = await import('../../../src/AkmlSql.Web/wwwroot/lib/codemirror/akml-cm.js');
const bundle = readFileSync(new URL('../../../src/AkmlSql.Web/wwwroot/lib/codemirror/akml-cm.js', import.meta.url), 'utf8');

test('the search panel speaks in sentence case', () => {
    const state = cm.state.EditorState.create({ doc: '', extensions: [searchPhrases(cm)] });
    assert.equal(state.phrase('next'), 'Next');
    assert.equal(state.phrase('previous'), 'Previous');
    assert.equal(state.phrase('all'), 'Select all');
    assert.equal(state.phrase('match case'), 'Match case');
    assert.equal(state.phrase('regexp'), 'Regular expression');
    assert.equal(state.phrase('by word'), 'Whole word');
    assert.equal(state.phrase('replace'), 'Replace');
    assert.equal(state.phrase('replace all'), 'Replace all');
    assert.equal(state.phrase('close'), 'Close');
});

test('words that are already right are left alone', () => {
    const state = cm.state.EditorState.create({ doc: '', extensions: [searchPhrases(cm)] });
    assert.equal(state.phrase('Find'), 'Find');
    assert.equal(state.phrase('Replace'), 'Replace');
    assert.equal(state.phrase('Go to line'), 'Go to line');
});

test('every word starts with a capital and no other word of it does', () => {
    for (const [key, value] of Object.entries(SEARCH_PHRASES)) {
        assert.match(value, /^[A-Z][a-z]*( [a-z]+)*$/, `${key} → ${value}`);
    }
});

test('every key is a phrase the shipped CodeMirror bundle asks for', () => {
    for (const key of Object.keys(SEARCH_PHRASES)) {
        assert.ok(bundle.includes(`"${key}")`), `the bundle no longer asks for the phrase "${key}"`);
    }
});
