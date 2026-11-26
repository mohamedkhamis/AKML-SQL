-- Scratch space: #temp tables and table variables are read.
CREATE TABLE #t (id int);
INSERT INTO #t (id) VALUES (1);
UPDATE #t SET id = 2;
DELETE FROM #t WHERE id = 2;
SELECT name INTO #names FROM sys.objects;
DECLARE @v TABLE (id int);
INSERT INTO @v (id) SELECT id FROM #t;
TRUNCATE TABLE #t;
DROP TABLE #t, #names;
