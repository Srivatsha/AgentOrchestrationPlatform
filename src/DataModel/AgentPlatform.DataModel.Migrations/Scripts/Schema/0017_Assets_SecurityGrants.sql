-- File: 0017_Assets_SecurityGrants.sql
-- 0011_SecurityGrants_AppRole.sql grants app_role CRUD per-schema explicitly, one
-- "GRANT ... ON SCHEMA::<name>" line at a time, for every schema that existed at the time that
-- script ran. It is never edited after the fact (build-data-model-migrations' Do-not list, and this
-- chunk's own), so the new `assets` schema this script's sibling (0017_Assets_SchemaAndTables.sql)
-- creates needs its own grant here - without it, app_role (the role every Tier 2+ service's own
-- DbContext is expected to eventually run as, per 0011's own header) would have no access to
-- assets.Assets at all. ref.AssetTypeCodes needs no new grant of its own: it lives in the
-- already-existing `ref` schema, which 0011 already granted access to in full.
--
-- Runs after 0017_Assets_SchemaAndTables.sql: DbUp applies scripts in alphabetical order, and
-- "SchemaAndTables" sorts before "SecurityGrants" - the `assets` schema this script grants against
-- must already exist, which it does by the time this one runs.

GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::assets TO app_role;
GO
