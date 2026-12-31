-- Three-part names reach another database (checked against a shared connection's list).
SELECT * FROM Sales.dbo.Orders;
UPDATE Sales.dbo.Orders SET id = id WHERE 1 = 0;
SELECT * FROM dbo.Orders o JOIN Archive.dbo.Orders a ON a.id = o.id;
