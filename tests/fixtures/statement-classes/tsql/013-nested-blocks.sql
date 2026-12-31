-- Blocks are looked into: each statement inside is classed.
IF EXISTS (SELECT 1 FROM dbo.Orders)
BEGIN
    UPDATE dbo.Orders SET id = id;
    WHILE 1 = 0
        DELETE FROM dbo.Orders;
END
ELSE
    PRINT 'none';
BEGIN TRY
    BEGIN TRANSACTION;
    INSERT INTO dbo.Orders (id) VALUES (1);
    COMMIT;
END TRY
BEGIN CATCH
    EXEC dbo.usp_LogError;
    ROLLBACK;
END CATCH;
IF (SELECT COUNT(*) FROM OPENQUERY(LinkedSrv, 'SELECT 1')) > 0 PRINT 'remote';
