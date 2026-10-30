-- File: 0017_Assets_SchemaAndTables.sql
-- New scope backing component-technical-specification.md §17 / data-model-specification.md §4.1
-- (the orchestrator-console expansion) - build-assets-service (Tier 4). Additive only: no existing
-- script, table, or trigger from any earlier Schema/ script is modified.
--
-- NUMBERING COORDINATION (recorded in .claude/build-status.md's pre-start review for this chunk,
-- re-verified fresh by listing this folder immediately before this file was created): the folder
-- ended at 0016_Queues_SecurityGrants.sql (build-queues-service, a concurrent Tier 4 sibling) at the
-- time this script was written. 0014 was already reserved by build-projects-service because
-- assets.Assets.ProjectId FKs projects.Projects and must sort after it. This script takes the next
-- free number, 0017. A second script, 0017_Assets_SecurityGrants.sql, follows this one
-- alphabetically ("SchemaAndTables" < "SecurityGrants") and grants app_role access to the new
-- schema this script creates - see that file's own header for why it is a separate script rather
-- than an edit of 0011_SecurityGrants_AppRole.sql.
--
-- CORRECTED 2026-10-02 (build-assets-service pre-start, Architect Moon Knight, recorded in
-- .claude/build-status.md and data-model-specification.md §4.1's own preamble note): the Credential
-- Broker's real CredentialScope value object is a required (TargetType, ScopeName) pair, not a
-- single name (AgentPlatform.CredentialBroker.Domain.ValueObjects.CredentialScope.cs) - a single
-- NVARCHAR column could not construct one. Two columns, not an encoded single string, so no parsing
-- convention needs inventing at this high-blast-radius seam. This table is also created fresh here,
-- with ProjectId inline from the start - never an ALTER TABLE, and never created by any other
-- chunk.
--
-- CREATE SCHEMA must be the first statement in its batch in SQL Server, so this file opens with a
-- GO to end any implicit prior batch, then the schema creation in its own batch.

CREATE SCHEMA assets;
GO

-- Categorical value as data, never a magic string or ad hoc CHECK enum - the same ref.* pattern
-- every other categorical column in this schema already uses (data-model-specification.md §5.1's
-- 1NF/3NF rationale). Seeded with exactly the five values component-technical-specification.md §17
-- names: "Text"/"Integer"/"Bool"/"Json" (stored directly) and "Credential" (a pointer only - see
-- the Assets table's own column comments below).
CREATE TABLE ref.AssetTypeCodes (
    AssetTypeId TINYINT PRIMARY KEY,
    Code        NVARCHAR(20) NOT NULL,
    Description NVARCHAR(100) NOT NULL,
    CONSTRAINT UQ_AssetTypeCodes_Code UNIQUE (Code)
);
INSERT INTO ref.AssetTypeCodes (AssetTypeId, Code, Description) VALUES
    (1, 'Text',       'A plain string value, stored directly'),
    (2, 'Integer',     'A 64-bit integer value, stored directly'),
    (3, 'Bool',        'A boolean value, stored directly'),
    (4, 'Json',        'An arbitrary JSON document value, stored directly'),
    (5, 'Credential',  'A pointer only - (TargetType, ScopeName) - resolved through the Credential Broker; never a secret');

-- Owned by: Assets Service (component-technical-specification.md §17). Exactly one of
-- TextValue/IntegerValue/BoolValue/JsonValue is non-null per AssetTypeId; CredentialTargetType/
-- CredentialScopeName are both non-null, together, only when AssetTypeId = Credential. This table
-- never gains a column capable of holding a raw secret - see that section's checklist and this
-- chunk's own Do-not list. UQ_Assets_Tenant_Project_Name backs IAssetReader's
-- project-overrides-tenant lookup (a project-level row and a tenant-level row may share the same
-- Name; two project-level rows for the same ProjectId+Name, or two tenant-level rows for the same
-- TenantId+Name, may not).
CREATE TABLE assets.Assets (
    AssetId                UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    TenantId               UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    ProjectId              UNIQUEIDENTIFIER NULL REFERENCES projects.Projects(ProjectId),
    Name                   NVARCHAR(200) NOT NULL,
    AssetTypeId            TINYINT NOT NULL REFERENCES ref.AssetTypeCodes(AssetTypeId),
    TextValue              NVARCHAR(MAX) NULL,
    IntegerValue           BIGINT NULL,
    BoolValue              BIT NULL,
    JsonValue              NVARCHAR(MAX) NULL,
    CredentialTargetType   NVARCHAR(100) NULL, -- CredentialScope.TargetType; set together with ScopeName or not at all
    CredentialScopeName    NVARCHAR(200) NULL, -- CredentialScope.ScopeName
    CreatedAt              DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    UpdatedAt              DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_Assets_Tenant_Project_Name UNIQUE (TenantId, ProjectId, Name)
);
GO
