-- DROP TABLE dbo.Orders; DELETE FROM dbo.Orders  (in a comment: not a statement)
/* GRANT ALL TO everyone; EXEC('x') */
SELECT 'DELETE FROM dbo.Orders; DROP DATABASE Northwind' AS text;
PRINT N'EXEC sp_executesql OPENROWSET';
SELECT [DROP], [EXEC] FROM (SELECT 1 AS [DROP], 2 AS [EXEC]) AS t;
