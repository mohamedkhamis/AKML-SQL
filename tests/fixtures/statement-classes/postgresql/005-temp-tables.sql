-- Temporary objects are scratch space.
CREATE TEMP TABLE scratch (id int);
INSERT INTO scratch VALUES (1);
UPDATE scratch SET id = 2;
DELETE FROM scratch;
CREATE TEMPORARY TABLE scratch2 AS SELECT 1 AS id;
SELECT 1 AS id INTO TEMP scratch3;
INSERT INTO pg_temp.other VALUES (1);
TRUNCATE scratch;
INSERT INTO orders SELECT id FROM scratch;
