-- File: 004_payments_writer_login.sql. Demo lab: creates the SQL login and database user that may only INSERT and SELECT
-- ap.ApprovedPayments. Template: the tool replaces {{WRITER_LOGIN}} (validated: demolab_payments_writer or a test-suffixed name)
-- and {{WRITER_PASSWORD}} (env DEMOLAB_PAYMENTS_WRITER_PASSWORD, never committed; validated: 12+ chars, no quote characters).
-- Needs an admin (sysadmin) connection for the server-level login and SQL Server mixed-mode authentication to be usable.
-- Permissions: GRANT INSERT, SELECT on schema ap; DENY UPDATE and DELETE on schema ap; DENY everything on schema erp. The login is
-- in no database role, so it can reach nothing else in the database.
IF SUSER_ID(N'{{WRITER_LOGIN}}') IS NULL
    EXEC (N'CREATE LOGIN [{{WRITER_LOGIN}}] WITH PASSWORD = N''{{WRITER_PASSWORD}}'', CHECK_POLICY = OFF, DEFAULT_DATABASE = [master]');
ELSE
    EXEC (N'ALTER LOGIN [{{WRITER_LOGIN}}] WITH PASSWORD = N''{{WRITER_PASSWORD}}''');
GO

IF USER_ID(N'{{WRITER_LOGIN}}') IS NULL
    CREATE USER [{{WRITER_LOGIN}}] FOR LOGIN [{{WRITER_LOGIN}}];
GO

GRANT INSERT, SELECT ON SCHEMA::ap TO [{{WRITER_LOGIN}}];
DENY UPDATE, DELETE ON SCHEMA::ap TO [{{WRITER_LOGIN}}];
DENY SELECT, INSERT, UPDATE, DELETE, EXECUTE, ALTER ON SCHEMA::erp TO [{{WRITER_LOGIN}}];
GO
