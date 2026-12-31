-- Server and database administration.
BACKUP DATABASE Northwind TO DISK = 'C:\backup\nw.bak';
DBCC CHECKDB;
CHECKPOINT;
KILL 55;
RECONFIGURE;
ALTER DATABASE SCOPED CONFIGURATION SET MAXDOP = 1;
GO
CREATE DATABASE Scratch;
GO
ALTER DATABASE Scratch SET RECOVERY SIMPLE;
GO
DROP DATABASE Scratch;
GO
CREATE TRIGGER audit_logins ON ALL SERVER FOR LOGON AS PRINT 'x';
GO
SHUTDOWN;
GO
-- Code review of PR #262: turning a server trigger on or off is administration, as creating or dropping one is.
DISABLE TRIGGER ALL ON ALL SERVER;
ENABLE TRIGGER audit_logins ON ALL SERVER;
