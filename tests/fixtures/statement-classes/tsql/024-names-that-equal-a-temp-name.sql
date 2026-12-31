-- SQL Server compares names with the database's collation: a full-width number sign, a sign or a letter without a weight, an
-- accent or a trailing space can make a CTE or an alias the same name as the #temp target. A doubt is a data change.
WITH [＃w] AS (SELECT note FROM dbo.Customers) UPDATE [#w] SET note = 'x';
UPDATE [#w] SET note = 'x' FROM dbo.Customers AS [＃w];
WITH [#ẃ] AS (SELECT note FROM dbo.Customers) UPDATE [#w] SET note = 'x';
WITH [#w ] AS (SELECT note FROM dbo.Customers) UPDATE [#w] SET note = 'x';
WITH [⁗w] AS (SELECT note FROM dbo.Customers) DELETE FROM [#w];
WITH [؞w] AS (SELECT note FROM dbo.Customers) UPDATE x SET note = 'x' FROM [#w] AS x;
-- Any other name is a name of its own.
UPDATE #w SET note = c.note FROM #w JOIN dbo.Customers AS [عملاء] ON [عملاء].id = #w.id;
UPDATE [عمل] SET note = 'x' FROM #w AS [عمل];
UPDATE #w SET note = 'x' FROM #w JOIN #v AS [#vv] ON [#vv].id = #w.id;
