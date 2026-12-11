-- Dynamic SQL is administration: its text is not checked.
DECLARE @sql nvarchar(max) = N'SELECT 1';
EXEC (@sql);
EXEC ('SELECT 2');
EXEC sp_executesql @sql;
EXECUTE sys.sp_executesql N'SELECT 3';
DECLARE @proc sysname = N'dbo.usp_Report';
EXEC @proc;
