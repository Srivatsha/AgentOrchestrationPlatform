-- File: 0033_Agents_SecurityGrants.sql
-- Schema-wide grant for the new `agents` schema (0011 granted only the schemas that existed then).
-- Published immutability does not depend on this grant: it is enforced by the triggers in
-- 0033_Agents_SchemaAndTables.sql, because one app_role cannot be granted UPDATE per row.
-- "SecurityGrants" sorts after "SchemaAndTables".

GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::agents TO app_role;
GO
