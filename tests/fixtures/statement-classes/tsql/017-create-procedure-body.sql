-- A definition is a schema change; its body does not run here, so it is not checked.
CREATE PROCEDURE dbo.usp_Purge
AS
BEGIN
    DELETE FROM dbo.Orders;
    EXEC ('DROP TABLE dbo.Orders');
END;
GO
CREATE OR ALTER FUNCTION dbo.fn_One() RETURNS int AS BEGIN RETURN 1; END;
GO
CREATE TRIGGER dbo.tr_Orders ON dbo.Orders AFTER INSERT AS DELETE FROM dbo.Audit;
GO
ALTER PROCEDURE dbo.usp_Purge AS SELECT 1;
GO
DROP PROCEDURE dbo.usp_Purge;
