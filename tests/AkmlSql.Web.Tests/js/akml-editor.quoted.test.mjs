// UI test 2026-12-29, CX-5: a SQL Server name begun with a double quote. "dbo.Customers" chosen for `"Cust|` was written behind the
// quote (`FROM "dbo.Customers`), one name with a dot in it and no end. Run with:  node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { fitsInName, openNameAt, openQuoteAt, quotedInsert } from '../../../src/AkmlSql.Web/wwwroot/js/akml-editor.js';

const doc = (text) => ({ length: text.length, sliceString: (a, b) => text.slice(a, b) });

/** Applies the insert as the editor does. `|` is the caret; the word CodeMirror matched is the run of [@#\w] before it. */
function pick(marked, insert) {
    const caret = marked.indexOf('|');
    const text = marked.replace('|', '');
    let from = caret;
    while (from > 0 && /[@#\w]/.test(text[from - 1])) from--;
    const quoteAt = openQuoteAt(text.slice(0, caret));
    assert.ok(quoteAt >= 0, 'the name is open');
    const change = quotedInsert(doc(text), insert, quoteAt, from, caret);
    return text.slice(0, change.from) + change.insert + text.slice(change.to);
}

test('a name with its schema, or in brackets, takes the place of the quotes', () => {
    assert.equal(pick('SELECT * FROM "Cust|', 'dbo.Customers'), 'SELECT * FROM dbo.Customers');
    assert.equal(pick('SELECT * FROM "Cust|"', 'dbo.Customers'), 'SELECT * FROM dbo.Customers');
    assert.equal(pick('SELECT * FROM "Order De|', 'dbo.[Order Details]'), 'SELECT * FROM dbo.[Order Details]');
    assert.equal(pick('SELECT * FROM dbo."Ord|" o', '[Order Details]'), 'SELECT * FROM dbo.[Order Details] o');
    assert.equal(pick('SELECT * FROM "|"', 'dbo.Customers'), 'SELECT * FROM dbo.Customers');
});

test('a plain name stays in the quotes, which are closed once', () => {
    assert.equal(pick('SELECT * FROM dbo."Cust|', 'Customers'), 'SELECT * FROM dbo."Customers"');
    assert.equal(pick('SELECT * FROM dbo."Cust|"', 'Customers'), 'SELECT * FROM dbo."Customers"');
    assert.equal(pick('SELECT "a b", c."Cou|', 'Country'), 'SELECT "a b", c."Country"');
});

test('what is no name goes in as it is', () => {
    assert.equal(pick('SELECT "co|', 'COUNT()'), 'SELECT "COUNT()');
});

test('only a quote that begins the name being typed is one', () => {
    for (const line of ['Cust', '"dbo".Cust', '"dbo"', 'SELECT "a""b" Cust', "SELECT 'say \"Cust", "SELECT '\"' + Cust", '[a"b].Cust', '-- say "Cust',
        '/* " */ Cust', '"a, Cust', '"a = b']) {
        assert.equal(openQuoteAt(line), -1, line);
    }
    assert.equal(openQuoteAt('"dbo"."Cust'), 6);
    assert.equal(openQuoteAt("SELECT 'it''s' AS a, \"Cust"), 21);
    assert.equal(openQuoteAt('/* x */ "Größe 1'), 8);
    assert.equal(openQuoteAt(undefined), -1);
});

test('CX-6: the bracket that begins the name being typed is found the same way', () => {
    for (const line of ['Cust', '[dbo].Cust', '[dbo]', 'SELECT [a]]b] Cust', "SELECT '[Cust", '"a[b".Cust', '-- say [Cust', '/* [ */ Cust', '[a, Cust', 'LIKE "[Cust']) {
        assert.equal(openNameAt(line, '['), -1, line);
    }
    assert.equal(openNameAt('SELECT * FROM [Order De', '['), 14);
    assert.equal(openNameAt('[dbo].[Ord', '['), 6);
    assert.equal(openNameAt('[', '['), 0);
    assert.equal(openNameAt(undefined, '['), -1);
});

test('CX-6: only names and data types are offered in brackets and quotes', () => {
    const fits = (type, detail, label = 'x') => fitsInName({ type, detail, label });
    assert.deepEqual(['class', 'view', 'property', 'procedure', 'namespace', 'text'].filter(t => !fits(t)), []);
    assert.deepEqual([fits('keyword', 'Data Type'), fits('function', 'dbo')], [true, true]);
    assert.deepEqual([fits('keyword', 'Keyword'), fits('function', 'Built-in Function'), fits('snippet'), fits('variable'),
        fits('text', undefined, '▶ Add columns from SELECT')], [false, false, false, false, false]);
});
