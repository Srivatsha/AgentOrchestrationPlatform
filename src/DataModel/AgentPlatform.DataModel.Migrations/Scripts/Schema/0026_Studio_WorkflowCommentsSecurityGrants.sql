-- File: 0026_Studio_WorkflowCommentsSecurityGrants.sql
-- Explicit, idempotent table-level grant (see 0021 for why it repeats the schema-wide 0020 grant).
-- "WorkflowCommentsSchemaAndTable" sorts before "WorkflowCommentsSecurityGrants" ("Sc" < "Se").

GRANT SELECT, INSERT, UPDATE, DELETE ON OBJECT::studio.WorkflowComments TO app_role;
GO
