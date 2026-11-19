-- File: 003_readonly_login.sql. Demo lab ERP: creates the read-only SQL login and database user `demolab_reader` (or a test-suffixed name; token {{READER_LOGIN}}).
-- Template: the tool replaces {{READER_PASSWORD}} at run time from env DEMOLAB_READER_PASSWORD (never committed;
-- the tool validates it contains no quote characters). Requires SQL Server mixed-mode authentication for the login to
-- be usable. Runs in the lab database; the login part touches server scope and needs an admin (sysadmin) connection.
IF SUSER_ID(N'{{READER_LOGIN}}') IS NULL
    EXEC (N'CREATE LOGIN [{{READER_LOGIN}}] WITH PASSWORD = N''{{READER_PASSWORD}}'', CHECK_POLICY = OFF, DEFAULT_DATABASE = [master]');
ELSE
    EXEC (N'ALTER LOGIN [{{READER_LOGIN}}] WITH PASSWORD = N''{{READER_PASSWORD}}''');
GO

IF USER_ID(N'{{READER_LOGIN}}') IS NULL
    CREATE USER [{{READER_LOGIN}}] FOR LOGIN [{{READER_LOGIN}}];
GO

ALTER ROLE db_datareader ADD MEMBER [{{READER_LOGIN}}];
ALTER ROLE db_denydatawriter ADD MEMBER [{{READER_LOGIN}}];
DENY INSERT, UPDATE, DELETE, ALTER ON SCHEMA::erp TO [{{READER_LOGIN}}];
GO
