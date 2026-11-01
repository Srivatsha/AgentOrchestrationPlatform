-- File: 0020_Studio_ChatSecurityGrants.sql
-- 0011_SecurityGrants_AppRole.sql grants app_role CRUD per-schema explicitly, one
-- "GRANT ... ON SCHEMA::<name>" line at a time, for every schema that existed at the time that
-- script ran. It is never edited after the fact (build-data-model-migrations' Do-not list), so the
-- new `studio` schema this script's sibling (0020_Studio_ChatSchemaAndTables.sql) creates needs
-- its own grant here - without it, app_role (the role WebApiGatewayDbContext is expected to
-- eventually run as, per 0011's own header) would have no access to studio.ChatSessions/
-- ChatMessages/ChatSessionShares at all.
--
-- Runs after 0020_Studio_ChatSchemaAndTables.sql: DbUp applies scripts in alphabetical order, and
-- "ChatSchemaAndTables" sorts before "ChatSecurityGrants" - the `studio` schema this script grants
-- against must already exist, which it does by the time this one runs.

GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::studio TO app_role;
GO
