-- OUTPUT ... INTO writes a second table, and a nested data change runs whatever the outer target is.
DECLARE @t TABLE (id int);
INSERT INTO @t (id) OUTPUT inserted.id, 'x' INTO dbo.Audit (id, note) VALUES (99);
UPDATE #t SET id = 2 OUTPUT deleted.id INTO dbo.Audit (id);
DELETE FROM #t OUTPUT deleted.id INTO Audit (id);
MERGE INTO #t AS t USING (SELECT 1 AS id) AS s ON t.id = s.id WHEN MATCHED THEN UPDATE SET id = 2 OUTPUT inserted.id INTO dbo.Audit (id);
INSERT INTO #t (id) SELECT d.id FROM (DELETE FROM dbo.Customers OUTPUT deleted.id) AS d;
-- Scratch space on both sides is still read.
INSERT INTO @t (id) OUTPUT inserted.id INTO #gone (id) VALUES (1);
DELETE FROM #t OUTPUT deleted.id INTO @t (id);
UPDATE #t SET id = 3 OUTPUT inserted.id;
INSERT INTO #t (id) SELECT d.id FROM (DELETE FROM #gone OUTPUT deleted.id) AS d;
-- WAITFOR around RECEIVE takes messages off a Service Broker queue: administration, as RECEIVE alone is.
WAITFOR DELAY '00:00:01';
WAITFOR (RECEIVE TOP (1) * FROM dbo.InboxQueue), TIMEOUT 1000;
