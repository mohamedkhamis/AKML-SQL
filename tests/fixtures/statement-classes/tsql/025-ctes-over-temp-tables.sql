-- A CTE over scratch space only: SQL Server writes the table behind it, so removing duplicates from one's own temp table is
-- a read (GR-8).
WITH r AS (SELECT a, ROW_NUMBER() OVER (PARTITION BY a ORDER BY a) AS rn FROM #d) DELETE FROM r WHERE rn > 1;
WITH r AS (SELECT TOP (10) a FROM #d ORDER BY a) UPDATE r SET a = 1;
DECLARE @t TABLE (a int);
WITH r (x) AS (SELECT a FROM @t) DELETE r;
WITH q AS (SELECT a FROM #d), r AS (SELECT a, ROW_NUMBER() OVER (ORDER BY a) AS rn FROM q) DELETE FROM r WHERE rn > 1;
WITH r AS (SELECT d.a FROM #d AS d JOIN #e AS e ON e.a = d.a) UPDATE r SET a = 1;
WITH r AS (SELECT a FROM #d) DELETE x FROM r AS x JOIN dbo.Customers AS c ON c.id = x.a;
WITH r AS (SELECT a FROM #d) UPDATE r SET a = c.id FROM r JOIN dbo.Customers AS c ON c.id = r.a;
WITH [تكرار] AS (SELECT a FROM #d) DELETE FROM [تكرار];
-- A CTE that reaches a permanent table is not scratch space, whatever it is called and however far down the table is.
WITH r AS (SELECT note FROM dbo.Customers) DELETE FROM r;
WITH r AS (SELECT d.a, c.note FROM #d AS d JOIN dbo.Customers AS c ON c.id = d.a) UPDATE r SET note = 'x';
WITH r AS (SELECT c.note FROM #d AS d CROSS APPLY (SELECT note FROM dbo.Customers) AS c) UPDATE r SET note = 'x';
WITH q AS (SELECT note FROM dbo.Customers), r AS (SELECT note FROM q) DELETE FROM r;
WITH [#d] AS (SELECT note FROM dbo.Customers), r AS (SELECT note FROM [#d]) DELETE FROM r;
WITH [＃d] AS (SELECT note FROM dbo.Customers), r AS (SELECT note FROM [#d]) DELETE FROM r;
WITH r AS (SELECT note FROM q), q AS (SELECT a AS note FROM #d) DELETE FROM r;
WITH r AS (SELECT a FROM #d UNION ALL SELECT id FROM dbo.Customers) DELETE FROM r;
WITH r AS (SELECT a FROM #d) DELETE x FROM r AS y JOIN dbo.Customers AS x ON x.id = y.a;
-- Nor is a target SQL Server does not take for the CTE: another letter case, a two-part name, a table of FROM with that name
-- (it comes first, whatever its schema and also behind an alias), or the target of an INSERT or of an OUTPUT … INTO.
WITH r AS (SELECT a FROM #d) DELETE FROM R;
WITH r AS (SELECT a FROM #d) DELETE FROM dbo.r;
WITH r AS (SELECT a FROM #d) UPDATE r SET a = 1 FROM dbo.r;
WITH r AS (SELECT a FROM #d) UPDATE r SET a = 1 FROM dbo.Customers AS R;
WITH e AS (SELECT a FROM #d) UPDATE e SET a = 1 FROM dbo.Customers AS é;
WITH r AS (SELECT a FROM #d) UPDATE r SET a = 1 FROM dbo.r() JOIN dbo.Customers AS c ON c.id = 1;
WITH r AS (SELECT a FROM #d) INSERT INTO r (a) VALUES (1);
WITH r AS (SELECT a FROM #d) DELETE FROM #d OUTPUT deleted.a INTO r (a);
WITH r AS (SELECT a FROM #d) UPDATE r SET a = 1 FROM dbo.r AS x;
WITH r AS (SELECT a FROM #d) UPDATE r SET a = 1 FROM r AS x JOIN Shop.dbo.R AS y ON y.a = x.a;
WITH r AS (SELECT a FROM #d) DELETE r FROM dbo.r() AS x;
-- A CTE ends with its statement: a later one of the same block, loop or branch writes the table of that name.
BEGIN WITH p AS (SELECT a FROM #d) SELECT a FROM p; DELETE FROM p; END;
IF 1 = 1 BEGIN WITH r AS (SELECT a FROM #d) SELECT a FROM r; WITH r AS (SELECT note FROM dbo.Customers) DELETE FROM r; END;
WHILE 1 = 0 BEGIN WITH p AS (SELECT a FROM #d) SELECT a FROM p; UPDATE p SET a = 1; END;
BEGIN TRY WITH p AS (SELECT a FROM #d) DELETE FROM p; END TRY BEGIN CATCH DELETE FROM p; END CATCH;
