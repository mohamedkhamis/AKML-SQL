-- Administration.
GRANT SELECT ON orders TO reporting;
REVOKE SELECT ON orders FROM reporting;
CREATE ROLE reporting;
ALTER ROLE reporting LOGIN;
GRANT reporting TO someone;
ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO reporting;
CREATE DATABASE scratch;
DROP DATABASE scratch;
ALTER SYSTEM SET work_mem = '64MB';
COPY orders TO '/tmp/orders.csv';
COPY orders FROM PROGRAM 'cat /tmp/orders.csv';
CREATE EXTENSION hstore;
CHECKPOINT;
LOAD 'auto_explain';
DROP ROLE reporting;
