-- SELECT ... INTO a permanent table creates it: a schema change and a data change.
SELECT * INTO dbo.OrdersCopy FROM dbo.Orders;
SELECT * INTO #copy FROM dbo.Orders;
