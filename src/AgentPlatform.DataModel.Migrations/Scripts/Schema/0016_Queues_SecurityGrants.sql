-- File: 0016_Queues_SecurityGrants.sql
-- 0011_SecurityGrants_AppRole.sql grants app_role CRUD per-schema explicitly, one
-- "GRANT ... ON SCHEMA::<name>" line at a time, for every schema that existed at the time that
-- script ran. It is never edited after the fact (build-data-model-migrations' Do-not list, and
-- this chunk's own), so the new `queues` schema this script's sibling
-- (0016_Queues_SchemaAndTables.sql) creates needs its own grant here - without it, app_role
-- (the role every Tier 2+ service's own DbContext is expected to eventually run as, per 0011's own
-- header) would have no access to queues.WorkQueues/queues.QueueItems at all.
--
-- Runs after 0016_Queues_SchemaAndTables.sql: DbUp applies scripts in alphabetical order, and
-- "SchemaAndTables" sorts before "SecurityGrants" - the `queues` schema this script grants against
-- must already exist, which it does by the time this one runs.

GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::queues TO app_role;
GO
