-- Reaching outside the server is administration.
SELECT * FROM OPENROWSET('SQLNCLI', 'Server=other;Trusted_Connection=yes;', 'SELECT 1');
SELECT * FROM OPENQUERY(LinkedSrv, 'SELECT 1');
SELECT * FROM OPENDATASOURCE('SQLNCLI', 'Data Source=other;Integrated Security=SSPI').master.dbo.sysobjects;
SELECT * FROM LinkedSrv.master.dbo.sysobjects;
SELECT * FROM OPENROWSET(BULK 'C:\data\file.txt', SINGLE_CLOB) AS f;
DECLARE @doc int;
SELECT * FROM OPENXML(@doc, '/root', 1);
