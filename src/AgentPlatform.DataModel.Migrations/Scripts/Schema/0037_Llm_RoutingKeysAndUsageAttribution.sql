-- File: 0037_Llm_RoutingKeysAndUsageAttribution.sql
-- build-llm-provider-settings (Tier 10), component-technical-specification.md section 9 (LLM Gateway).
-- Completes section 9: the tenant routing table moves out of appsettings (LlmRouting:*) into the
-- Gateway's own tables, provider API keys become per-project metadata rows, and every LLM call can be
-- attributed to a project and a user. The llm schema is owned by the LLM Gateway component.
--
-- Objects created
--   llm.Routes                 One logical route per tenant: an Alias (what an agent version pins,
--                              section 21) or a ComplexityHint (what a harness node names). Unique per
--                              (TenantId, RouteKind, RouteKey).
--   llm.RouteChainEntries      The ordered fallback chain of a route: (provider, real model id) with
--                              context window and USD prices per 1,000 input and output tokens.
--                              Ordinal 1 is tried first. Prices and window are NULL when unknown.
--   llm.TenantProviderKeys     Metadata for the tenant-wide default key of one provider.
--   llm.ProjectProviderKeys    Metadata for a project's own key of one provider (overrides the default).
--                              Two tables, not one with a nullable ProjectId, so uniqueness per scope
--                              needs no filtered index (clients run without QUOTED_IDENTIFIER ON).
--   llm.TenantSettings         Per-tenant switches. RequireProjectKeys (default 0) refuses calls from a
--                              project that has no key of its own.
--
-- SECURITY: no column in this schema ever holds a plaintext provider key. A key row is metadata plus one
-- of two storage forms, enforced by CK_*_StorageShape:
--   Vault      the secret lives in Vault at VaultPath; there is no ciphertext, nonce, tag or KEK id.
--   Encrypted  Ciphertext is AES-256-GCM output produced by the application (Nonce 12 bytes, Tag 16 bytes,
--              KekId names the key-encryption key). The application binds ProviderKeyId, TenantId,
--              ProjectId (or empty) and ProviderId as associated data, so a ciphertext copied to another
--              row, project or tenant fails to decrypt. Last4 is the only display aid.
--
-- Additive changes to existing tables (no backfill, nothing dropped except one superseded index)
--   observability.CostLedger   + ProjectId (FK projects.Projects), UserId (FK tenancy.Users),
--                                ProviderKeyRef (opaque key id, deliberately NO foreign key because keys
--                                can be deleted while their usage history must remain).
--                              DENORMALIZED PROJECTION as before (data-model-specification section 5.2):
--                              the source of truth for project and user is execution.RunHistory
--                              (StartedByUserId plus the workflow's project) and Studio chat; the ledger
--                              copies them so usage grouping needs no join per row.
--                              + IX_CostLedger_Tenant_Recorded_Usage, a covering index for the usage API's
--                              GROUP BY project, user, model and day within a date range. It is a strict
--                              superset of IX_CostLedger_Tenant_Recorded (TenantId, RecordedAt), which is
--                              dropped here so writes do not maintain two indexes with the same key.
--   execution.RunHistory       + StartedByUserId (FK tenancy.Users) and its index. A trigger-started run
--                              keeps its TriggerId and a NULL user.
--
-- Permissions (tenancy.Permissions and tenancy.RolePermissions, joined by role name and code):
--   llm.settings.manage and usage.view -> Admin and Project Owner. A Project Owner's limit to their own
--   projects is enforced in code, not here.
--
-- The dev tenant's routing rows are seeded by Scripts/DevSeed/0004_DevLlmRouting.sql, because the dev
-- tenant does not exist when schema scripts run on a fresh database.
-- Each statement is guarded so the script is safe to run again.

IF SCHEMA_ID('llm') IS NULL
    EXEC('CREATE SCHEMA llm');
GO

IF OBJECT_ID('llm.Routes') IS NULL
BEGIN
    CREATE TABLE llm.Routes (
        RouteId          UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_LlmRoutes PRIMARY KEY DEFAULT NEWID(),
        TenantId         UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_LlmRoutes_Tenant REFERENCES tenancy.Tenants(TenantId),
        RouteKey         NVARCHAR(100)    NOT NULL,
        RouteKind        NVARCHAR(20)     NOT NULL CONSTRAINT CK_LlmRoutes_Kind CHECK (RouteKind IN ('Alias', 'ComplexityHint')),
        UpdatedAt        DATETIME2        NOT NULL CONSTRAINT DF_LlmRoutes_UpdatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedByUserId  UNIQUEIDENTIFIER NULL CONSTRAINT FK_LlmRoutes_UpdatedBy REFERENCES tenancy.Users(UserId),
        CONSTRAINT UQ_LlmRoutes_Tenant_Kind_Key UNIQUE (TenantId, RouteKind, RouteKey)
    );
END
GO

IF OBJECT_ID('llm.RouteChainEntries') IS NULL
BEGIN
    CREATE TABLE llm.RouteChainEntries (
        RouteId               UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_LlmRouteChainEntries_Route REFERENCES llm.Routes(RouteId) ON DELETE CASCADE,
        Ordinal               INT              NOT NULL CONSTRAINT CK_LlmRouteChainEntries_Ordinal CHECK (Ordinal >= 1),
        ProviderId            NVARCHAR(50)     NOT NULL,
        ModelId               NVARCHAR(200)    NOT NULL,
        ContextWindowTokens   INT              NULL CONSTRAINT CK_LlmRouteChainEntries_Window CHECK (ContextWindowTokens IS NULL OR ContextWindowTokens > 0),
        InputPricePer1KUsd    DECIMAL(18,6)    NULL CONSTRAINT CK_LlmRouteChainEntries_InPrice CHECK (InputPricePer1KUsd IS NULL OR InputPricePer1KUsd >= 0),
        OutputPricePer1KUsd   DECIMAL(18,6)    NULL CONSTRAINT CK_LlmRouteChainEntries_OutPrice CHECK (OutputPricePer1KUsd IS NULL OR OutputPricePer1KUsd >= 0),
        Enabled               BIT              NOT NULL CONSTRAINT DF_LlmRouteChainEntries_Enabled DEFAULT 1,
        CONSTRAINT PK_LlmRouteChainEntries PRIMARY KEY (RouteId, Ordinal)
    );
END
GO

IF OBJECT_ID('llm.TenantProviderKeys') IS NULL
BEGIN
    CREATE TABLE llm.TenantProviderKeys (
        ProviderKeyId    UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_LlmTenantProviderKeys PRIMARY KEY DEFAULT NEWID(),
        TenantId         UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_LlmTenantProviderKeys_Tenant REFERENCES tenancy.Tenants(TenantId),
        ProviderId       NVARCHAR(50)     NOT NULL,
        Last4            NVARCHAR(4)      NOT NULL,
        StorageKind      NVARCHAR(20)     NOT NULL CONSTRAINT CK_LlmTenantProviderKeys_Kind CHECK (StorageKind IN ('Vault', 'Encrypted')),
        VaultPath        NVARCHAR(500)    NULL,
        Ciphertext       VARBINARY(MAX)   NULL,
        Nonce            VARBINARY(12)    NULL,
        Tag              VARBINARY(16)    NULL,
        KekId            NVARCHAR(50)     NULL,
        UpdatedAt        DATETIME2        NOT NULL CONSTRAINT DF_LlmTenantProviderKeys_UpdatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedByUserId  UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_LlmTenantProviderKeys_UpdatedBy REFERENCES tenancy.Users(UserId),
        CONSTRAINT UQ_LlmTenantProviderKeys_Tenant_Provider UNIQUE (TenantId, ProviderId),
        CONSTRAINT CK_LlmTenantProviderKeys_StorageShape CHECK (
            (StorageKind = 'Vault'     AND VaultPath IS NOT NULL AND Ciphertext IS NULL AND Nonce IS NULL AND Tag IS NULL AND KekId IS NULL)
         OR (StorageKind = 'Encrypted' AND Ciphertext IS NOT NULL AND Nonce IS NOT NULL AND Tag IS NOT NULL AND KekId IS NOT NULL AND VaultPath IS NULL))
    );
END
GO

IF OBJECT_ID('llm.ProjectProviderKeys') IS NULL
BEGIN
    CREATE TABLE llm.ProjectProviderKeys (
        ProviderKeyId    UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_LlmProjectProviderKeys PRIMARY KEY DEFAULT NEWID(),
        TenantId         UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_LlmProjectProviderKeys_Tenant REFERENCES tenancy.Tenants(TenantId),
        ProjectId        UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_LlmProjectProviderKeys_Project REFERENCES projects.Projects(ProjectId),
        ProviderId       NVARCHAR(50)     NOT NULL,
        Last4            NVARCHAR(4)      NOT NULL,
        StorageKind      NVARCHAR(20)     NOT NULL CONSTRAINT CK_LlmProjectProviderKeys_Kind CHECK (StorageKind IN ('Vault', 'Encrypted')),
        VaultPath        NVARCHAR(500)    NULL,
        Ciphertext       VARBINARY(MAX)   NULL,
        Nonce            VARBINARY(12)    NULL,
        Tag              VARBINARY(16)    NULL,
        KekId            NVARCHAR(50)     NULL,
        UpdatedAt        DATETIME2        NOT NULL CONSTRAINT DF_LlmProjectProviderKeys_UpdatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedByUserId  UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_LlmProjectProviderKeys_UpdatedBy REFERENCES tenancy.Users(UserId),
        CONSTRAINT UQ_LlmProjectProviderKeys_Tenant_Project_Provider UNIQUE (TenantId, ProjectId, ProviderId),
        CONSTRAINT CK_LlmProjectProviderKeys_StorageShape CHECK (
            (StorageKind = 'Vault'     AND VaultPath IS NOT NULL AND Ciphertext IS NULL AND Nonce IS NULL AND Tag IS NULL AND KekId IS NULL)
         OR (StorageKind = 'Encrypted' AND Ciphertext IS NOT NULL AND Nonce IS NOT NULL AND Tag IS NOT NULL AND KekId IS NOT NULL AND VaultPath IS NULL))
    );
    -- Serves "which keys does this project have" and the foreign key check when a project is removed.
    CREATE INDEX IX_LlmProjectProviderKeys_Project ON llm.ProjectProviderKeys (ProjectId);
END
GO

IF OBJECT_ID('llm.TenantSettings') IS NULL
BEGIN
    CREATE TABLE llm.TenantSettings (
        TenantId            UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_LlmTenantSettings PRIMARY KEY CONSTRAINT FK_LlmTenantSettings_Tenant REFERENCES tenancy.Tenants(TenantId),
        RequireProjectKeys  BIT              NOT NULL CONSTRAINT DF_LlmTenantSettings_Require DEFAULT 0,
        UpdatedAt           DATETIME2        NOT NULL CONSTRAINT DF_LlmTenantSettings_UpdatedAt DEFAULT SYSUTCDATETIME(),
        UpdatedByUserId     UNIQUEIDENTIFIER NULL CONSTRAINT FK_LlmTenantSettings_UpdatedBy REFERENCES tenancy.Users(UserId)
    );
END
GO

-- Usage attribution columns, one batch each.
IF COL_LENGTH('observability.CostLedger', 'ProjectId') IS NULL
    ALTER TABLE observability.CostLedger ADD ProjectId UNIQUEIDENTIFIER NULL CONSTRAINT FK_CostLedger_Project REFERENCES projects.Projects(ProjectId);
GO
IF COL_LENGTH('observability.CostLedger', 'UserId') IS NULL
    ALTER TABLE observability.CostLedger ADD UserId UNIQUEIDENTIFIER NULL CONSTRAINT FK_CostLedger_User REFERENCES tenancy.Users(UserId);
GO
IF COL_LENGTH('observability.CostLedger', 'ProviderKeyRef') IS NULL
    ALTER TABLE observability.CostLedger ADD ProviderKeyRef UNIQUEIDENTIFIER NULL;
GO
IF COL_LENGTH('execution.RunHistory', 'StartedByUserId') IS NULL
    ALTER TABLE execution.RunHistory ADD StartedByUserId UNIQUEIDENTIFIER NULL CONSTRAINT FK_RunHistory_StartedByUser REFERENCES tenancy.Users(UserId);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CostLedger_Tenant_Recorded_Usage' AND object_id = OBJECT_ID('observability.CostLedger'))
    CREATE INDEX IX_CostLedger_Tenant_Recorded_Usage ON observability.CostLedger (TenantId, RecordedAt)
        INCLUDE (ProjectId, UserId, Model, PromptTokens, CompletionTokens, CostUsd);
GO
IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CostLedger_Tenant_Recorded' AND object_id = OBJECT_ID('observability.CostLedger'))
    DROP INDEX IX_CostLedger_Tenant_Recorded ON observability.CostLedger;
GO

-- Foreign key without an index of its own, joined by usage and run queries.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_RunHistory_StartedByUser' AND object_id = OBJECT_ID('execution.RunHistory'))
    CREATE INDEX IX_RunHistory_StartedByUser ON execution.RunHistory (StartedByUserId);
GO

-- Permissions.
INSERT INTO tenancy.Permissions (Code)
SELECT v.Code FROM (VALUES ('llm.settings.manage'), ('usage.view')) AS v(Code)
WHERE NOT EXISTS (SELECT 1 FROM tenancy.Permissions p WHERE p.Code = v.Code);
GO

INSERT INTO tenancy.RolePermissions (RoleId, PermissionId)
SELECT r.RoleId, p.PermissionId
FROM tenancy.Roles r
CROSS JOIN tenancy.Permissions p
WHERE p.Code IN ('llm.settings.manage', 'usage.view')
  AND r.Name IN ('Admin', 'Project Owner')
  AND NOT EXISTS (SELECT 1 FROM tenancy.RolePermissions rp WHERE rp.RoleId = r.RoleId AND rp.PermissionId = p.PermissionId);
GO
