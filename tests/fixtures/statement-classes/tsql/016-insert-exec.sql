-- INSERT ... EXEC needs a data change and running the procedure.
INSERT INTO dbo.Report (name) EXEC dbo.usp_Names;
CREATE TABLE #names (name sysname);
INSERT INTO #names (name) EXEC dbo.usp_Names;
INSERT INTO dbo.Report (name) EXEC ('SELECT name FROM sys.objects');
