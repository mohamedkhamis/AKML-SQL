-- A CTE that changes data is a data change, whatever the statement around it.
WITH gone AS (DELETE FROM orders WHERE id < 0 RETURNING id) SELECT count(*) FROM gone;
WITH moved AS (UPDATE orders SET id = id RETURNING id) INSERT INTO archive SELECT id FROM moved;
WITH x AS (SELECT 1) SELECT * FROM x;
