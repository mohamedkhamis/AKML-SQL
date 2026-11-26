-- Running procedures by name.
EXEC dbo.usp_Report @year = 2026;
EXECUTE sp_help 'dbo.Orders';
EXEC sp_who;
EXEC sp_rename 'dbo.T.old', 'new', 'COLUMN';
