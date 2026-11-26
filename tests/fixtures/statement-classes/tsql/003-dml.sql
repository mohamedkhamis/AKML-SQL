-- Data changes on permanent tables.
INSERT INTO dbo.Orders (id) VALUES (1);
UPDATE dbo.Orders SET id = 2 WHERE id = 1;
DELETE FROM dbo.Orders WHERE id = 2;
MERGE dbo.Orders AS t
USING (SELECT 1 AS id) AS s ON t.id = s.id
WHEN NOT MATCHED THEN INSERT (id) VALUES (s.id);
TRUNCATE TABLE dbo.Orders;
BULK INSERT dbo.Orders FROM 'C:\data\orders.csv';
SELECT NEXT VALUE FOR dbo.OrderNumbers;
WITH doomed AS (SELECT TOP 1 * FROM dbo.Orders) DELETE FROM doomed;
