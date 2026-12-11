-- A target that only looks like a temp table. SQL Server resolves the name to an alias of the statement or to a CTE
-- first, so the write lands on the permanent table: a data change.
UPDATE [#a] SET note = 'x' FROM dbo.Customers AS [#a] WHERE [#a].id = 1;
DELETE [#a] FROM dbo.Customers AS [#a] WHERE [#a].id = 1;
UPDATE [#A] SET note = 'x' FROM dbo.Customers AS [#a];
UPDATE [#d] SET note = 'x' FROM (SELECT id, note FROM dbo.Customers) AS [#d];
WITH [#c] AS (SELECT id FROM dbo.Customers WHERE id = 2) DELETE FROM [#c];
WITH [#c] AS (SELECT id, note FROM dbo.Customers) UPDATE [#c] SET note = 'x';
WITH [#c] AS (SELECT id FROM dbo.Customers) INSERT INTO [#c] (id) VALUES (3);
WITH [#c] AS (SELECT id, note FROM dbo.Customers) MERGE INTO [#c] AS t USING (SELECT 1 AS id) AS s ON t.id = s.id WHEN MATCHED THEN UPDATE SET note = 'x';
WITH [#c] AS (SELECT id, note FROM dbo.Customers) UPDATE [#x] SET note = 'x' FROM [#c] AS [#x];
-- A real temp table used by its own name stays scratch space, whatever it is joined to.
UPDATE #t SET id = c.id FROM #t JOIN dbo.Customers AS c ON c.id = #t.id;
DELETE FROM #t WHERE id IN (SELECT id FROM dbo.Customers AS c);
WITH picked AS (SELECT id FROM dbo.Customers) INSERT INTO #t (id) SELECT id FROM picked;
