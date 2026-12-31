// UI test 2026-12-29, CX-1: Surround selection and snippet bodies. What is not a placeholder comes out as it was written. Run with:
//   node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { applySnippetBody } from '../../../src/AkmlSql.Web/wwwroot/js/akml-editor.js';

const cm = await import('../../../src/AkmlSql.Web/wwwroot/lib/codemirror/akml-cm.js');

/** A view without a page: the state and its transactions are CodeMirror's own. */
function editor(doc, from = 0, to = doc.length) {
    const view = {
        dispatched: 0,
        state: cm.state.EditorState.create({ doc, selection: { anchor: from, head: to }, extensions: [cm.commands.history()] }),
        dispatch(tr) { this.dispatched++; this.state = (tr.state && tr.newDoc) ? tr.state : this.state.update(tr).state; },
        focus() { },
        get text() { return this.state.doc.toString(); },
        get caret() { return this.state.selection.main; },
        get selected() { return this.state.sliceDoc(this.caret.from, this.caret.to); },
        run(command) { return command({ state: this.state, dispatch: tr => this.dispatch(tr) }); },
    };
    return view;
}

function surround(doc, body, from = 0, to = doc.length) {
    const view = editor(doc, from, to);
    applySnippetBody(cm, view, body, from, to, view.state.sliceDoc(from, to));
    return view;
}

const BEGIN_END = 'BEGIN\n    $SELECTEDTEXT$\nEND;';
const TRY = 'BEGIN TRY\n    $SELECTEDTEXT$\nEND TRY\nBEGIN CATCH\n    $CURSOR$\nEND CATCH;';

for (const sql of [
    'SELECT * FROM t WHERE Price > $10;',
    "SELECT '{a}' AS x, $1.50 AS y;",
    "SELECT '${x}' AS t;",
    "SELECT '#{x}' AS t, '${1:one}' AS u, '${}' AS v;",
    "SELECT '$abc$' AS t;",
    "SELECT N'C:\\{temp\\}' AS p, '\\' AS q;",
    "SELECT '$SELECTEDTEXT$', '$CURSOR$', '$$' AS t;",
    "SELECT N'محمد عبد الله' AS الاسم;",
    'SELECT \uE000, \uE001;',
]) {
    test(`the selected text comes out as it was: ${sql}`, () => {
        const view = surround(sql, BEGIN_END);
        assert.equal(view.text, `BEGIN\n    ${sql}\nEND;`);
        assert.equal(view.dispatched, 1);
        view.run(cm.commands.undo);
        assert.equal(view.text, sql, 'one Undo takes the whole thing back');
        assert.equal(view.selected, sql, 'with the selection');
    });
}

test('several lines and tabs: the lines keep what they begin with', () => {
    const sql = 'SELECT a,\n\tb,\n\t\tc\n\nFROM t;\n';
    assert.equal(surround(sql, BEGIN_END).text, `BEGIN\n    ${sql}\nEND;`);
});

test('in an indented block every new line is indented as the block is, but not the lines of a string or a quoted name', () => {
    const sql = "SELECT 'one\ntwo' AS [a\nb]\nFROM t -- it's\n/* note\nx */ WHERE 1 = 1;";
    const doc = `IF 1 = 1\n    ${sql}`;
    assert.equal(surround(doc, BEGIN_END, 13).text,
        "IF 1 = 1\n    BEGIN\n        SELECT 'one\ntwo' AS [a\nb]\n    FROM t -- it's\n    /* note\n    x */ WHERE 1 = 1;\n    END;");
});

test('the text around the selection stays, and the selection may be a part of a line', () => {
    assert.equal(surround('SELECT $1 AS a;', '($SELECTEDTEXT$)', 7, 9).text, 'SELECT ($1) AS a;');
});

test('the selection can stand in the body more than once, and nothing selected leaves nothing', () => {
    assert.equal(surround('$1{', '$SELECTEDTEXT$/$selectedtext$').text, '$1{/$1{');
    assert.equal(surround('', BEGIN_END).text, 'BEGIN\n    \nEND;');
});

test('the caret goes to $CURSOR$, after what was selected too', () => {
    const view = surround("SELECT '${x}', $10;", TRY);
    assert.equal(view.text, "BEGIN TRY\n    SELECT '${x}', $10;\nEND TRY\nBEGIN CATCH\n    \nEND CATCH;");
    assert.ok(view.caret.empty);
    assert.equal(view.caret.from, view.text.indexOf('\nEND CATCH'));
    const right = surround('abc', '[$SELECTEDTEXT$$CURSOR$]');
    assert.equal(right.caret.from, 4);
    const left = surround('abc', '[$CURSOR$$SELECTEDTEXT$]');
    assert.deepEqual([left.caret.from, left.caret.to], [1, 1]);
});

test('without $CURSOR$ the caret is at the end, as in SSMS: the next key does not replace the block', () => {
    const view = surround('SELECT 1;', BEGIN_END);
    assert.deepEqual([view.caret.from, view.caret.to], [view.text.length, view.text.length]);
});

test('Tab goes through the names in the order of the body and ends at $CURSOR$', () => {
    const view = surround('SELECT {1};', 'IF $condition$ -- $CURSOR$\n{$condition$}\n    $SELECTEDTEXT$ $other$');
    assert.equal(view.text, 'IF condition -- \n{condition}\n    SELECT {1}; other');
    assert.equal(view.selected, 'condition');
    assert.equal(view.state.selection.ranges.length, 1);   // no allowMultipleSelections here: the page has it
    view.run(cm.autocomplete.nextSnippetField);
    assert.equal(view.selected, 'other');
    view.run(cm.autocomplete.nextSnippetField);
    assert.equal(view.caret.from, 'IF condition -- '.length);
    assert.equal(view.run(cm.autocomplete.nextSnippetField), false, 'the last stop ends it');
});

for (const body of [
    'WHERE Price > $10 AND Tax = $1.50',
    "SELECT '${x}', '#{x}', '${1:one}', '\\{a\\}', '{{{b}}}'",
    'AS $$ BEGIN RETURN $1; END; $$',
    'SELECT 100$ AS [a$b], $1$',
]) {
    test(`a body that is SQL comes out as written: ${body}`, () => {
        const view = editor('');
        applySnippetBody(cm, view, body, 0, 0);
        assert.equal(view.text, body);
        assert.equal(view.caret.from, body.length);
    });
}

test('braces in front of a stop do not move it', () => {
    const view = editor('');
    applySnippetBody(cm, view, "{{}} '{$name$}' $CURSOR$;", 0, 0);
    assert.equal(view.text, "{{}} '{name}' ;");
    assert.equal(view.selected, 'name');
});

test('a snippet accepted from the completion list replaces the typed word, and $SELECTEDTEXT$ is empty', () => {
    const view = editor('-- x\nbeg', 8, 8);
    applySnippetBody(cm, view, BEGIN_END, 5, 8);
    assert.equal(view.text, '-- x\nBEGIN\n    \nEND;');
});

test('typing right after an expansion is an Undo of its own', () => {
    const view = surround('SELECT 1;', TRY);
    view.dispatch(view.state.update({ changes: { from: view.caret.from, insert: 'x' }, userEvent: 'input.type' }));
    view.run(cm.commands.undo);
    assert.ok(view.text.startsWith('BEGIN TRY'));
});

test('without snippet support in the bundle the same text goes in', () => {
    const view = editor('SELECT $10;');
    applySnippetBody({ ...cm, autocomplete: {} }, view, TRY, 0, 11, 'SELECT $10;');
    assert.equal(view.text, 'BEGIN TRY\n    SELECT $10;\nEND TRY\nBEGIN CATCH\n    \nEND CATCH;');
});
