-- Code review of PR #262: a SELECT that acts on the server rather than on data is administration, as KILL is in T-SQL:
-- other sessions, configuration, the server's files, replication. A read-only transaction stops none of them.
SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE usename = 'app';
SELECT pg_catalog.pg_cancel_backend(4242);
SELECT pg_reload_conf();
SELECT pg_read_file('/etc/passwd');
SELECT convert_from(pg_read_binary_file('postgresql.conf'), 'UTF8');
SELECT * FROM pg_ls_dir('.');
SELECT lo_export(16409, '/tmp/out.bin');
SELECT pg_stat_reset();
SELECT pg_drop_replication_slot('sub1');
-- Functions that change data although a SELECT calls them: a sequence, a large object.
SELECT nextval('orders_id_seq');
SELECT setval('orders_id_seq', 1, false);
SELECT lo_unlink(16409);
-- Reading what the server reports stays read.
SELECT pid, state FROM pg_stat_activity;
SELECT currval('orders_id_seq');
SELECT pg_backend_pid(), pg_postmaster_start_time();
-- Code review of PR #262 (second round): a logical slot's peek reads every table's decoded changes, as get does; pg_notify
-- is NOTIFY in function form.
SELECT * FROM pg_logical_slot_peek_changes('slot', NULL, NULL);
SELECT * FROM pg_logical_slot_peek_binary_changes('slot', NULL, NULL);
SELECT pg_notify('chan', 'x');
NOTIFY chan, 'x';
