-- set_config is the function form of SET. Lifting a read-only session through it is administration (R12), and so is a
-- function that runs text as SQL: the text is not checked.
SELECT set_config('default_transaction_read_only', 'off', false);
SELECT pg_catalog.set_config('transaction_read_only', 'off', true);
SELECT 1 FROM set_config('role', 'postgres', false);
SELECT id FROM orders WHERE set_config('session_authorization', 'postgres', false) IS NOT NULL;
SELECT set_config('default_' || 'transaction_read_only', 'off', false);
VALUES (set_config('default_transaction_read_only', 'off', false));
INSERT INTO pg_temp.notes SELECT set_config('default_transaction_read_only', 'off', false);
COPY (SELECT set_config('default_transaction_read_only', 'off', false)) TO STDOUT;
SELECT query_to_xml('select set_config(''default_transaction_read_only'', ''off'', false)', false, false, '');
SELECT * FROM dblink('dbname=sales', 'DELETE FROM orders RETURNING id') AS t(id int);
-- Settings that lift nothing, and text that only looks like a call, stay read.
SELECT set_config('application_name', 'report', false);
SELECT set_config('search_path', 'public', false);
SELECT current_setting('default_transaction_read_only');
SELECT 'set_config(''default_transaction_read_only'', ''off'', false)';
