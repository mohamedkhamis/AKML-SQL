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
