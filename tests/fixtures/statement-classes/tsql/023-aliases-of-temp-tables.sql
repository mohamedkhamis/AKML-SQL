-- An alias of a real temp table or table variable is scratch space: SQL Server resolves the target of an UPDATE or DELETE
-- to the alias in the statement's own FROM first.
UPDATE w SET w.n = o.c FROM #work AS w JOIN (SELECT CustomerID, COUNT(*) AS c FROM dbo.Orders GROUP BY CustomerID) AS o ON o.CustomerID = w.CustomerID;
DELETE w FROM #work AS w;
DELETE FROM w FROM dbo.Customers AS c INNER JOIN #work AS w ON w.CustomerID = c.CustomerID;
UPDATE w SET n = 1 FROM (#work AS w CROSS JOIN dbo.Customers AS c);
UPDATE w SET n = 1 FROM dbo.Customers AS c, tempdb..#work AS w CROSS APPLY (SELECT TOP (1) id FROM dbo.Orders) AS o;
DECLARE @t TABLE (n int);
UPDATE v SET n = 2 FROM @t AS v;
UPDATE [#b] SET n = 1 FROM #work AS [#b];
WITH picked AS (SELECT CustomerID FROM dbo.Customers) DELETE w FROM #work AS w JOIN picked AS p ON p.CustomerID = w.CustomerID;
-- The alias of a permanent table, of a CTE or of a derived table is not.
UPDATE c SET note = 'x' FROM dbo.Customers AS c JOIN #work AS w ON w.CustomerID = c.CustomerID;
WITH [#work] AS (SELECT id, note FROM dbo.Customers) UPDATE w SET note = 'x' FROM [#work] AS w;
UPDATE d SET note = 'x' FROM (SELECT note FROM dbo.Customers) AS d CROSS JOIN #work AS w;
-- Nor is a name that is no alias of the FROM: a two-part name, one in another letter case (a case-sensitive database has a
-- table of that name), an alias of a subquery only, the target of an INSERT, a TRUNCATE or an OUTPUT … INTO.
UPDATE dbo.w SET n = 1 FROM #work AS w;
UPDATE W SET n = 1 FROM #work AS w;
UPDATE w SET n = 1 FROM (SELECT w.n FROM #work AS w) AS d;
UPDATE w SET n = 1 WHERE EXISTS (SELECT 1 FROM #work AS w);
INSERT INTO w (n) SELECT w.n FROM #work AS w;
DELETE w OUTPUT deleted.n INTO w (n) FROM #work AS w;
INSERT INTO #work (n) SELECT d.n FROM (DELETE c OUTPUT deleted.n FROM dbo.Customers AS c) AS d;
