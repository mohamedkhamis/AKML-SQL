-- Statements that would lift a read-only session are administration (R12).
SET default_transaction_read_only = off;
SET transaction_read_only = off;
SET SESSION CHARACTERISTICS AS TRANSACTION READ WRITE;
SET SESSION AUTHORIZATION someone;
SET ROLE admin;
RESET ALL;
BEGIN READ WRITE;
START TRANSACTION READ WRITE;
SET TRANSACTION READ WRITE;
BEGIN READ ONLY;
SET application_name = 'read write';
