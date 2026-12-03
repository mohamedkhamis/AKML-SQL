-- A temp table is scratch space only while its name can mean nothing but the temp table.
CREATE TEMP TABLE customers (id int) ON COMMIT DROP;
DELETE FROM customers;
CREATE TEMP TABLE orders (id int);
INSERT INTO orders VALUES (1);
DROP TABLE orders;
INSERT INTO orders VALUES (2);
CREATE TEMP TABLE invoices (id int);
ALTER TABLE invoices RENAME TO old_invoices;
DELETE FROM invoices;
-- pg_temp listed behind another schema lets a permanent table hide the temp one: administration.
SET search_path = public, pg_temp;
SELECT set_config('search_path', 'public, pg_temp', false);
SET search_path = pg_temp, public;
SET search_path = public;
-- A data change nested in a statement on scratch space is still a data change.
CREATE TEMP TABLE scratch (id int);
INSERT INTO scratch WITH gone AS (DELETE FROM payments RETURNING id) SELECT id FROM gone;
CREATE TEMP TABLE kept AS WITH gone AS (DELETE FROM payments RETURNING id) SELECT id FROM gone;
WITH gone AS (DELETE FROM payments RETURNING id) MERGE INTO scratch s USING gone g ON s.id = g.id WHEN NOT MATCHED THEN INSERT (id) VALUES (g.id);
COPY (DELETE FROM payments RETURNING id) TO STDOUT;
COPY (SELECT id FROM scratch) TO STDOUT;
-- Inside one transaction a table that is dropped at commit is still there.
BEGIN;
CREATE TEMP TABLE batch (id int) ON COMMIT DROP;
INSERT INTO batch VALUES (1);
COMMIT;
INSERT INTO batch VALUES (2);
BEGIN;
CREATE TEMP TABLE undone (id int);
ROLLBACK;
INSERT INTO undone VALUES (1);
-- EXPLAIN with ANALYZE switched off creates nothing.
EXPLAIN (ANALYZE false) CREATE TEMP TABLE ghosts AS SELECT 1 AS id;
DELETE FROM ghosts;
EXPLAIN (ANALYZE, ANALYZE false) CREATE TEMP TABLE shades AS SELECT 1 AS id;
DELETE FROM shades;
-- A statement prepared on scratch space is planned again once the name can mean something else.
CREATE TEMP TABLE pad (id int);
PREPARE fill AS INSERT INTO pad VALUES (1);
EXECUTE fill;
DROP TABLE pad;
EXECUTE fill;
