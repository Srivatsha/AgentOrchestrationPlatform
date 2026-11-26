-- File: 0065_Security_TenantCredentialScopes.sql
-- build-browser-connection-wizard part A3 (owner, 2026-11-25; threat note docs/architecture/threat-models/credential-logins.md).
-- Numbered 0065 (master's last was 0064 when this was written; take the next free number at merge: the script is idempotent and the file name is the only carrier).
--
-- WHAT THIS ADDS
--   security.TenantCredentialScopes: the credential scopes a TENANT registered by adding a login from the Console ("logins by name"). A row means "this tenant's
--   scope <ScopeName> of target type <TargetType> may be used by its connections and promoted workflows". "Scope allowed" is now the platform list
--   (registry.AllowedCredentialScopes, operator curated) OR the tenant's own row here, everywhere it is decided (save, activation, approval, picker, promotion).
--   Another tenant's row never counts. This supersedes decision C23 ("operator curated, no API adds one"); see docs/secrets.md, "Scope name rule".
--
--   TenantId, TargetType, ScopeName   the key. TargetType is one of Browser, Relational, Mailbox (the three logins by name). ScopeName obeys the Credential Broker's scope
--                                     rule: ASCII letters, digits and inner hyphens, 1 to 40 characters (the Broker lower-cases and compares the name as ONE secret
--                                     name segment, so a name that breaks the rule could never be served).
--   CreatedBy, CreatedAt              who reserved the scope and when (the scope is reserved BEFORE the secret is written, so two simultaneous adds cannot share a name).
--   LoginWrittenBy, LoginWrittenAt    who last stored (or replaced) the login in the vault and when. NULL until the first write succeeds. Never a username, password,
--                                     vault path or secret name: the platform database never holds a secret.
--
-- GRANTS. 0011 grants app_role the whole security schema. This table is a registry: the shared role may read and insert, and after insert ONLY LoginWrittenBy and
-- LoginWrittenAt may change (UPDATE is DENIED on every other column, as in 0049) and DELETE is DENIED (DENY overrides the schema grant), so a scope can never be
-- unregistered or re-keyed through the application. runner_restrictions (the Runner and the Broker) get DENY INSERT, UPDATE, DELETE: they only read.
--
-- IDEMPOTENT: every statement is guarded, so the script is safe to run again.
-- REVERSE: DROP TABLE security.TenantCredentialScopes;

IF OBJECT_ID(N'security.TenantCredentialScopes', N'U') IS NULL
BEGIN
    CREATE TABLE security.TenantCredentialScopes (
        TenantId        UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_TenantCredentialScopes_Tenant REFERENCES tenancy.Tenants(TenantId),
        TargetType      NVARCHAR(50)     NOT NULL,
        ScopeName       NVARCHAR(40)     NOT NULL,
        CreatedBy       UNIQUEIDENTIFIER NOT NULL,
        CreatedAt       DATETIME2        NOT NULL CONSTRAINT DF_TenantCredentialScopes_CreatedAt DEFAULT SYSUTCDATETIME(),
        LoginWrittenBy  UNIQUEIDENTIFIER NULL,
        LoginWrittenAt  DATETIME2        NULL,
        CONSTRAINT PK_TenantCredentialScopes PRIMARY KEY (TenantId, TargetType, ScopeName),
        CONSTRAINT CK_TenantCredentialScopes_Target CHECK (TargetType IN (N'Browser', N'Relational', N'Mailbox')),
        -- The Broker's scope rule: ASCII letters, digits and inner hyphens, 1 to 40 characters. The binary collation makes the character class literal.
        CONSTRAINT CK_TenantCredentialScopes_Scope CHECK (
            LEN(ScopeName) BETWEEN 1 AND 40
            AND ScopeName COLLATE Latin1_General_BIN2 NOT LIKE N'%[^A-Za-z0-9-]%'
            AND ScopeName NOT LIKE N'-%' AND ScopeName NOT LIKE N'%-')
    );
END
GO

IF DATABASE_PRINCIPAL_ID(N'app_role') IS NOT NULL
BEGIN
    DENY DELETE ON security.TenantCredentialScopes TO app_role;
    DENY UPDATE ON security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy, CreatedAt) TO app_role;
END
GO

IF DATABASE_PRINCIPAL_ID(N'runner_restrictions') IS NOT NULL
BEGIN
    DENY INSERT, UPDATE, DELETE ON security.TenantCredentialScopes TO runner_restrictions;
END
GO
