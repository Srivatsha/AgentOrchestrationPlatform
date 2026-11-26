-- File: 0067_Security_TenantCredentialScopeReplaced.sql
-- build-browser-connection-wizard, revision cycle 1 (Security finding SE-L01; threat note docs/architecture/threat-models/credential-logins.md, abuse case R5).
-- Numbered 0067 (0065 and 0066 are on the same unmerged branch; take the next free number at merge: the script is idempotent and the file name is the only carrier).
--
-- WHAT THIS ADDS
--   security.TenantCredentialScopes.LoginReplacedBy, LoginReplacedAt: who REPLACED the stored login of a registered scope and when. NULL until the login is replaced after its
--   first write (LoginWrittenBy and LoginWrittenAt stay "last write of any kind", so the first write alone leaves these two NULL). The Console shows "login replaced <when> by <name>"
--   on the connection and on the approval view, so a replaced login is visible to the next approver. Never a username, password, vault path or secret name.
--
-- GRANTS. 0065 denied UPDATE on the key and creation columns only, so the two new columns are updatable by app_role through the schema grant (as LoginWrittenBy and LoginWrittenAt are);
-- DELETE stays denied and runner_restrictions keeps its DENY INSERT, UPDATE, DELETE.
--
-- IDEMPOTENT: every statement is guarded, so the script is safe to run again.
-- REVERSE: ALTER TABLE security.TenantCredentialScopes DROP COLUMN LoginReplacedBy, LoginReplacedAt;

IF OBJECT_ID(N'security.TenantCredentialScopes', N'U') IS NOT NULL AND COL_LENGTH(N'security.TenantCredentialScopes', N'LoginReplacedAt') IS NULL
BEGIN
    ALTER TABLE security.TenantCredentialScopes ADD LoginReplacedBy UNIQUEIDENTIFIER NULL, LoginReplacedAt DATETIME2 NULL;
END
GO
