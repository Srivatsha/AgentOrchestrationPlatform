-- File: 0030_RunOperations_SecurityGrants.sql
-- Explicit, idempotent table-level grant for the one new table (the schema-wide execution grant in
-- 0011 already covers it; repeated here so this chunk's grant does not depend on that script's scope).
-- "CancellationAndRerun" sorts before "SecurityGrants" ("C" < "S").

GRANT SELECT, INSERT, UPDATE, DELETE ON OBJECT::execution.RunCancellationRequests TO app_role;
GO
