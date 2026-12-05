-- Security statements are administration.
GRANT SELECT ON dbo.Orders TO reporting_role;
DENY DELETE ON dbo.Orders TO reporting_role;
REVOKE SELECT ON dbo.Orders FROM reporting_role;
CREATE LOGIN [CONTOSO\app] FROM WINDOWS;
CREATE USER app_user FOR LOGIN [CONTOSO\app];
ALTER ROLE db_datareader ADD MEMBER app_user;
CREATE ROLE reporting_role;
ALTER AUTHORIZATION ON SCHEMA::dbo TO app_user;
EXECUTE AS USER = 'app_user';
REVERT;
DROP USER app_user;
CREATE CERTIFICATE cert1 WITH SUBJECT = 'x';
