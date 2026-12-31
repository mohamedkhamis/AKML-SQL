-- Running procedures by name. sp_rename renames an object: a schema change (live QA cycle 2, H2).
EXEC dbo.usp_Report @year = 2026;
EXECUTE sp_help 'dbo.Orders';
EXEC sp_who;
EXEC sp_rename 'dbo.T.old', 'new', 'COLUMN';
