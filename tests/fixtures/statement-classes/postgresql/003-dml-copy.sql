-- Data changes.
INSERT INTO orders (id) VALUES (1);
UPDATE orders SET id = 2 WHERE id = 1;
DELETE FROM orders WHERE id = 2;
MERGE INTO orders o USING (SELECT 1 AS id) s ON o.id = s.id WHEN NOT MATCHED THEN INSERT (id) VALUES (s.id);
TRUNCATE orders;
COPY orders FROM STDIN;
NOTIFY events, 'hello';
EXPLAIN ANALYZE DELETE FROM orders;
