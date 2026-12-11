-- System procedures by what they do (live QA cycle 2, H2).
EXEC sp_help 'dbo.Orders';
EXEC sys.sp_who;
EXEC sp_addrolemember N'db_datawriter', N'reader';
EXEC sp_configure 'show advanced options', 1;
EXEC xp_cmdshell 'dir';
EXEC sp_MSforeachtable 'SELECT 1';
EXEC sys.sp_rename N'dbo.T.a', N'b', N'COLUMN';
EXEC sp_addextendedproperty N'MS_Description', N'x', N'SCHEMA', N'dbo';
EXEC dbo.sp_Report;
EXEC dbo.usp_Report;
-- Code review of PR #262: SQL Server runs the system procedure whatever schema or database names it, so every sp_* is classed
-- as one (dbo.sp_Report above needs administration too).
EXEC dbo.sp_configure 'xp_cmdshell', 1;
EXEC master.dbo.sp_addsrvrolemember N'me', N'sysadmin';
INSERT #t EXEC master.dbo.sp_configure;
EXEC dbo.sp_help 'dbo.Orders';
EXEC dbo.sp_rename N'dbo.T.a', N'b', N'COLUMN';
