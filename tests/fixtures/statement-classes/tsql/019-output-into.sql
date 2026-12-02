-- OUTPUT ... INTO writes to its own table (live QA cycle 2, H1): permanent is a data change, scratch stays read.
DECLARE @t TABLE (x int);
CREATE TABLE #s (x int);
INSERT @t (x) OUTPUT inserted.x INTO dbo.Log (x) VALUES (1);
UPDATE @t SET x = 2 OUTPUT inserted.x INTO dbo.Log (x);
DELETE #s OUTPUT deleted.x INTO dbo.Log (x);
MERGE #s AS t USING (SELECT 1 AS x) AS s ON t.x = s.x WHEN MATCHED THEN DELETE OUTPUT deleted.x INTO dbo.Log (x);
INSERT @t (x) OUTPUT inserted.x INTO #s (x) VALUES (3);
UPDATE dbo.T SET a = 1 OUTPUT inserted.a INTO @t (x);
