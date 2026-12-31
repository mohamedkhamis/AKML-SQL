// Unit tests for how the editor decides what to replace and when to open the completion popup, per database kind
// (spec 042 T108, FR-061, FR-065). Run with: node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"
//
// SQL Server words may start with '@' or '#'; PostgreSQL has neither, writes quoted names with double quotes, and
// casts with '::'. The popup must not open on '@', '#' or '[' in PostgreSQL mode.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
    isPostgresKind,
    wordBefore,
    completionValidFor,
    postKeywordTrigger,
    typedTriggerCharacters,
    documentationLink,
    quotedReplaceSpan,
    completionWanted,
    caretInLiteral,
    literalAtCaret,
    dialectExtension,
} from '../../../src/AkmlSql.Web/wwwroot/js/akml-editor.js';

test('only the postgresql kind is PostgreSQL, whatever its case', () => {
    assert.equal(isPostgresKind('postgresql'), true);
    assert.equal(isPostgresKind(' PostgreSQL '), true);
    assert.equal(isPostgresKind('sqlserver'), false);
    assert.equal(isPostgresKind(undefined), false);
    assert.equal(isPostgresKind(null), false);
});

test('SQL Server words keep their @ and # sigils', () => {
    assert.deepEqual(wordBefore('sqlserver', 'SELECT @Cust'), { from: 7, text: '@Cust' });
    assert.deepEqual(wordBefore('sqlserver', 'INSERT #tmp'), { from: 7, text: '#tmp' });
    assert.deepEqual(wordBefore(undefined, 'SELECT @@ROW'), { from: 7, text: '@@ROW' }, 'no connection is SQL Server');
    assert.equal(wordBefore('sqlserver', 'SELECT '), null);
});

test('a PostgreSQL word is letters, digits, underscore and dollar', () => {
    assert.deepEqual(wordBefore('postgresql', 'SELECT * FROM cust_id$2'), { from: 14, text: 'cust_id$2' });
    assert.equal(wordBefore('postgresql', 'SELECT * FROM '), null);
    assert.equal(wordBefore('postgresql', ''), null);
    assert.equal(wordBefore('postgresql', undefined), null);
});

test('@ and # do not start a PostgreSQL word', () => {
    assert.equal(wordBefore('postgresql', 'SELECT @'), null);
    assert.equal(wordBefore('postgresql', 'SELECT #'), null);
    assert.equal(wordBefore('postgresql', 'SELECT ['), null);
    assert.deepEqual(wordBefore('postgresql', 'SELECT @Cust'), { from: 8, text: 'Cust' }, 'only the letters count, the @ is left alone');
});

test('a quoted name being typed is replaced from its opening quote, spaces included', () => {
    assert.deepEqual(wordBefore('postgresql', 'SELECT * FROM "Audit L'), { from: 14, text: '"Audit L' });
    assert.deepEqual(wordBefore('postgresql', 'SELECT * FROM "Aud'), { from: 14, text: '"Aud' });
    assert.deepEqual(wordBefore('postgresql', 'SELECT * FROM "'), { from: 14, text: '"' });
});

test('a closed quoted name is not a word being typed, and the next quoted name is', () => {
    assert.equal(wordBefore('postgresql', 'SELECT * FROM "Audit Log" '), null);
    assert.deepEqual(wordBefore('postgresql', 'SELECT * FROM "Audit Log" JOIN "Or'), { from: 31, text: '"Or' });
    assert.deepEqual(wordBefore('postgresql', 'SELECT "a""b" , cust'), { from: 16, text: 'cust' }, 'a doubled quote inside a name keeps the count even');
});

test('the popup stays open while the quoted name is open and closes once it is closed', () => {
    const valid = completionValidFor('postgresql');
    assert.equal(valid.test('"Audit L'), true);
    assert.equal(valid.test('"Audit Log"'), false);
    assert.equal(valid.test('abc_1$'), true);
    assert.equal(valid.test('a b'), false);
    assert.equal(completionValidFor('sqlserver').test('abc'), true);
    assert.equal(completionValidFor('sqlserver').test('a b'), false);
});

test('PostgreSQL opens the popup after its clause words', () => {
    const trigger = postKeywordTrigger('postgresql');
    for (const line of [
        'SELECT a FROM ', 'SELECT a FROM t WHERE ', 'SELECT a FROM t JOIN u ON ', 'INSERT INTO t VALUES (1) ON CONFLICT ',
        'INSERT INTO t VALUES (1) RETURNING ', 'DELETE FROM t USING ', 'SELECT * FROM t LIMIT ', 'SELECT * FROM t ORDER BY ',
        'SELECT a FROM t GROUP BY ', 'UPDATE t SET ', 'SELECT * FROM t UNION ALL ', 'CREATE TABLE t (id int REFERENCES ',
        'DO UPDATE SET x = 1 WHERE ', 'CALL ', 'TRUNCATE ', 'SELECT a AS ',
    ]) assert.equal(trigger.test(line), true, line);
});

test('PostgreSQL opens the popup after a cast', () => {
    const trigger = postKeywordTrigger('postgresql');
    assert.equal(trigger.test('SELECT created::'), true);
    assert.equal(trigger.test('SELECT created:: '), true);
    assert.equal(trigger.test('SELECT created:'), false, 'one colon is not a cast');
    assert.equal(postKeywordTrigger('sqlserver').test('SELECT created::'), false);
});

test('nothing else opens it', () => {
    const trigger = postKeywordTrigger('postgresql');
    assert.equal(trigger.test('SELECT 1 '), false);
    assert.equal(trigger.test('SELECT a FROM t x '), false);
    assert.equal(trigger.test('-- '), false);
});

test('SQL Server keeps its own words, EXEC included', () => {
    const trigger = postKeywordTrigger('sqlserver');
    assert.equal(trigger.test('EXEC '), true);
    assert.equal(trigger.test('SELECT * FROM '), true);
    assert.equal(trigger.test('INSERT INTO t VALUES (1) RETURNING '), false);
});

test('typing a colon can open the popup in PostgreSQL only', () => {
    assert.equal(typedTriggerCharacters('postgresql').test(':'), true);
    assert.equal(typedTriggerCharacters('sqlserver').test(':'), false);
    for (const kind of ['postgresql', 'sqlserver']) {
        assert.equal(typedTriggerCharacters(kind).test(' '), true);
        assert.equal(typedTriggerCharacters(kind).test('.'), true);
    }
});

test('typing @, # or [ never opens the PostgreSQL popup by itself', () => {
    const chars = typedTriggerCharacters('postgresql');
    for (const c of ['@', '#', '[']) assert.equal(chars.test(c), false, c);
});

test('only a page of the official PostgreSQL manual is linked from a hover', () => {
    const ok = { label: 'Documentation', value: 'https://www.postgresql.org/docs/18/functions-aggregate.html' };
    assert.equal(documentationLink(ok), ok.value);
    assert.equal(documentationLink({ label: 'Documentation', value: 'https://www.postgresql.org/docs/18/sql-createtable.html' }) !== null, true);
    // A nested section is an anchor on its page (the hover on :: or a $$ string).
    const anchored = { label: 'Documentation', value: 'https://www.postgresql.org/docs/18/sql-expressions.html#SQL-SYNTAX-TYPE-CASTS' };
    assert.equal(documentationLink(anchored), anchored.value);
    for (const bad of [
        { label: 'Documentation', value: 'http://www.postgresql.org/docs/18/x.html' },
        { label: 'Documentation', value: 'https://evil.example/docs/18/x.html' },
        { label: 'Documentation', value: 'https://www.postgresql.org.evil.example/docs/18/x.html' },
        { label: 'Documentation', value: 'javascript:alert(1)' },
        { label: 'Documentation', value: 'https://www.postgresql.org/docs/18/../x.html' },
        { label: 'Documentation', value: 'https://www.postgresql.org/docs/18/x.html#a"onmouseover' },
        { label: 'Documentation', value: 'https://www.postgresql.org/docs/18/x.html#' },
        { label: 'Other', value: 'https://www.postgresql.org/docs/18/x.html' },
        { label: 'Documentation', value: undefined },
        null,
        undefined,
    ]) assert.equal(documentationLink(bad), null, JSON.stringify(bad));
});

test('accepting a quoted name over an opened quote takes the quote the editor closed for the user', () => {
    // `SELECT * FROM "Aud|"` : the caret is before the closing quote the editor added
    const doc = 'SELECT * FROM "Aud"';
    assert.deepEqual(quotedReplaceSpan(doc, 14, 18, '"Audit Log"'), { from: 14, to: 19 });
});

test('no closing quote after the caret leaves the span alone', () => {
    assert.deepEqual(quotedReplaceSpan('SELECT * FROM "Aud', 14, 18, '"Audit Log"'), { from: 14, to: 18 });
});

test('a plain insert, or a replaced word that did not open with a quote, is never widened', () => {
    assert.deepEqual(quotedReplaceSpan('SELECT * FROM Aud"', 14, 17, 'customers'), { from: 14, to: 17 });
    assert.deepEqual(quotedReplaceSpan('SELECT * FROM aud"', 14, 17, '"Audit Log"'), { from: 14, to: 17 }, 'the typed word has no opening quote');
    assert.deepEqual(quotedReplaceSpan(undefined, 0, 0, '"x"'), { from: 0, to: 0 });
    assert.deepEqual(quotedReplaceSpan('"a"', 0, 2, undefined), { from: 0, to: 2 });
});

// UI scan 2026-11-03, T1: a popup the editor opened itself (after `WHERE `, `AND `, a dot) is an explicit CodeMirror
// session, and CodeMirror hands that explicit flag to every re-query while the user keeps typing. The source must not
// read it as "answer anyway": after `)` it listed the table's columns with the first one selected, and Enter, meant to
// start the next line, inserted `(o.CustomerID = 1)OrderID`.
test('a typed word, a clause word or a dot wants a completion, whatever the explicit flag says', () => {
    assert.equal(completionWanted('sqlserver', 'select * from dbo.Cus', { hasWord: true, explicit: false, explicitAt: -1, pos: 21 }), true);
    assert.equal(completionWanted('sqlserver', 'select * from ', { hasWord: false, explicit: false, explicitAt: -1, pos: 14 }), true);
    assert.equal(completionWanted('sqlserver', 'where c.', { hasWord: false, explicit: true, explicitAt: 0, pos: 8 }), true);
    assert.equal(completionWanted('postgresql', 'select n.amount::', { hasWord: false, explicit: true, explicitAt: 0, pos: 17 }), true);
});

test('an inherited explicit flag does not open the list after a closing parenthesis', () => {
    const line = 'select count(*) from dbo.Orders o where (o.CustomerID = 1)';
    assert.equal(completionWanted('sqlserver', line, { hasWord: false, explicit: true, explicitAt: 40, pos: line.length }), false);
    const pg = 'select * from akml n where n.flag = true and (n.amount > 1)';
    assert.equal(completionWanted('postgresql', pg, { hasWord: false, explicit: true, explicitAt: 45, pos: pg.length }), false);
});

test('an inherited explicit flag does not open the list after a space that follows a plain identifier', () => {
    const line = 'select * from dbo.Customers c where c.Country ';
    assert.equal(completionWanted('sqlserver', line, { hasWord: false, explicit: true, explicitAt: 36, pos: line.length }), false);
});

test('an explicit request made at this very position is answered (Ctrl+Space after a parenthesis)', () => {
    const line = 'select count(*) from dbo.Orders o where (o.CustomerID = 1)';
    assert.equal(completionWanted('sqlserver', line, { hasWord: false, explicit: true, explicitAt: line.length, pos: line.length }), true);
});

test('a semicolon ends the statement for every kind of request', () => {
    assert.equal(completionWanted('sqlserver', 'select 1;', { hasWord: false, explicit: true, explicitAt: 9, pos: 9 }), false);
    assert.equal(completionWanted('postgresql', 'select 1;', { hasWord: false, explicit: false, explicitAt: -1, pos: 9 }), false);
});

// PR #262 review (IT5): a literal is unterminated the whole time it is typed (the editor does not close a single quote), so
// "inside a string" has to be read from the editor's own syntax tree: the engine's lexer does not see an unclosed literal as
// one. `SELECT 'abc fro` offered FROM, and Tab rewrote the literal to `SELECT 'abc FROM`.
const cm = await import('../../../src/AkmlSql.Web/wwwroot/lib/codemirror/akml-cm.js');

/** Whether the caret, where the '|' is in `marked`, is inside a string literal or a comment, read as the editor reads it. */
function inLiteral(marked, kind) {
    const pos = marked.indexOf('|');
    assert.ok(pos >= 0, `no caret marker in ${marked}`);
    const doc = marked.slice(0, pos) + marked.slice(pos + 1);
    const state = cm.state.EditorState.create({ doc, selection: { anchor: pos }, extensions: [dialectExtension(cm, kind)] });
    return literalAtCaret(cm, state, pos);
}

test('the caret in a string literal that is not closed yet is inside it', () => {
    for (const marked of [
        "SELECT 'abc fro|",
        "SELECT 'copied from |",
        "SELECT '|",
        "SELECT N'abc fro|",
        "SELECT 'it''s fro|",
        "SELECT * FROM dbo.Customers WHERE Country = 'Ger|",
        "SELECT 'abc\nfrom |",
    ]) assert.equal(inLiteral(marked, 'sqlserver'), true, marked);
    assert.equal(inLiteral("SELECT E'abc fro|", 'postgresql'), true);
    assert.equal(inLiteral("SELECT 'abc fro|", 'postgresql'), true);
});

test('the caret between the quotes of a closed literal is inside it, and after its closing quote it is not', () => {
    assert.equal(inLiteral("SELECT 'abc fro|' FROM t", 'sqlserver'), true);
    assert.equal(inLiteral("SELECT 'abc|def'", 'sqlserver'), true);
    assert.equal(inLiteral("SELECT 'abc'|", 'sqlserver'), false);
    assert.equal(inLiteral("SELECT 'abc' fro|", 'sqlserver'), false);
    assert.equal(inLiteral("SELECT ''|", 'sqlserver'), false);
    assert.equal(inLiteral("SELECT |'abc'", 'sqlserver'), false, 'before the opening quote');
    assert.equal(inLiteral("SELECT 'a' + 'b' + c|", 'sqlserver'), false);
});

test('the caret in a comment is inside it; after a closed block comment it is not', () => {
    assert.equal(inLiteral('SELECT 1 -- select fro|', 'sqlserver'), true);
    assert.equal(inLiteral('SELECT /* sel fro|', 'sqlserver'), true);
    assert.equal(inLiteral('SELECT /* sel fro| */ 1', 'sqlserver'), true);
    assert.equal(inLiteral('SELECT /* a */ fro|', 'sqlserver'), false);
    assert.equal(inLiteral('SELECT /* a */|', 'sqlserver'), false);
    assert.equal(inLiteral('SELECT 1 -- note\nfro|', 'sqlserver'), false, 'the next line is code again');
});

test('quoted names and a dollar-quoted body are not literals to keep the list out of', () => {
    // A name is completed inside its quotes or brackets, and the body between $$ and $$ is SQL (a function, a DO block).
    assert.equal(inLiteral('SELECT * FROM "Aud|', 'postgresql'), false);
    assert.equal(inLiteral('SELECT * FROM [Order De|', 'sqlserver'), false);
    assert.equal(inLiteral('DO $$ select * from |', 'postgresql'), false);
    assert.equal(inLiteral('CREATE FUNCTION f() RETURNS int AS $body$ select cou|', 'postgresql'), false);
});

test('plain code is not a literal, and without a syntax tree nothing is ruled out', () => {
    assert.equal(inLiteral('SELECT 1 fro|', 'sqlserver'), false);
    assert.equal(inLiteral('|', 'sqlserver'), false);
    const bare = cm.state.EditorState.create({ doc: "SELECT 'abc fro", selection: { anchor: 15 } });
    assert.equal(literalAtCaret(cm, bare, 15), false, 'no language, no tree: the text rules decide as before');
    assert.equal(literalAtCaret(null, bare, 15), false);
});

test('caretInLiteral judges one node from its name, its ends and the caret offset', () => {
    const node = (name, text) => ({ name, start: text.slice(0, 4), end: text.slice(-2), length: text.length });
    assert.equal(caretInLiteral(node('String', "'abc fro"), 8), true, 'not closed: its end is still inside');
    assert.equal(caretInLiteral(node('String', "'abc'"), 5), false, 'closed: its end is outside');
    assert.equal(caretInLiteral(node('String', "'abc'"), 3), true);
    assert.equal(caretInLiteral(node('String', "'abc'"), 0), false);
    assert.equal(caretInLiteral(node('String', "'"), 1), true, 'only the opening quote so far');
    assert.equal(caretInLiteral(node('String', "E'abc"), 1), false, 'between the prefix letter and the quote');
    assert.equal(caretInLiteral(node('String', "E'abc"), 5), true);
    assert.equal(caretInLiteral(node('String', '$$ select '), 10), false);
    assert.equal(caretInLiteral(node('LineComment', '-- x'), 4), true);
    assert.equal(caretInLiteral(node('BlockComment', '/* x */'), 7), false);
    assert.equal(caretInLiteral(node('BlockComment', '/*'), 2), true);
    assert.equal(caretInLiteral(node('BlockComment', '/*/'), 3), true, "'/*/' is an opened comment, not a closed one");
    assert.equal(caretInLiteral(node('Identifier', 'fro'), 3), false);
    assert.equal(caretInLiteral(null, 3), false);
});

test('inside a literal nothing wants a completion: not a typed word, a clause word, nor Ctrl+Space', () => {
    assert.equal(completionWanted('sqlserver', "SELECT 'abc fro", { hasWord: true, explicit: false, explicitAt: -1, pos: 15, inLiteral: true }), false);
    assert.equal(completionWanted('sqlserver', "SELECT 'copied from ", { hasWord: false, explicit: false, explicitAt: -1, pos: 20, inLiteral: true }), false);
    assert.equal(completionWanted('sqlserver', "SELECT 'abc fro", { hasWord: true, explicit: true, explicitAt: 15, pos: 15, inLiteral: true }), false);
    assert.equal(completionWanted('postgresql', "SELECT 'a.", { hasWord: false, explicit: false, explicitAt: -1, pos: 10, inLiteral: true }), false);
    // Outside one everything is as it was.
    assert.equal(completionWanted('sqlserver', "SELECT 'abc' fro", { hasWord: true, explicit: false, explicitAt: -1, pos: 16, inLiteral: false }), true);
    assert.equal(completionWanted('sqlserver', 'select * from ', { hasWord: false, explicit: false, explicitAt: -1, pos: 14 }), true);
});
