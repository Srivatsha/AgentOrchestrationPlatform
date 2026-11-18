-- File: 0021_Studio_WorkflowLayoutsSecurityGrants.sql
-- 0020_Studio_ChatSecurityGrants.sql already grants app_role CRUD on the whole `studio` schema,
-- which covers studio.WorkflowLayouts automatically. This explicit table-level grant is repeated
-- (idempotent) so the new table's access does not silently depend on that earlier schema-wide grant
-- surviving a future tightening of it.
--
-- Ordering: DbUp applies scripts alphabetically, and "WorkflowLayoutsSchemaAndTable" sorts before
-- "WorkflowLayoutsSecurityGrants" ("Sc" < "Se"), so the table exists by the time this runs - the same
-- trick the 0020 pair relies on.

GRANT SELECT, INSERT, UPDATE, DELETE ON OBJECT::studio.WorkflowLayouts TO app_role;
GO
