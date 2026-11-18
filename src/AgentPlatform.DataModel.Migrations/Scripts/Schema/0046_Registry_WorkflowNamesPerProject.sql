-- File: 0046_Registry_WorkflowNamesPerProject.sql
-- Workflow names become unique inside a project instead of across the tenant (owner decision,
-- 2026-11-15). With tenant-wide uniqueness even a generic "name not available" answer told a caller
-- that some workflow in a project they cannot see used the name; per-project uniqueness removes that
-- existence oracle. Project names stay unique per tenant (UQ_Projects_Tenant_Name is untouched).
--
-- WHAT CHANGES: the filtered unique index UQ_WorkflowDefinitions_TenantName (TenantId, Name)
-- WHERE DeletedAt IS NULL (created in 0027) is dropped and replaced by two filtered unique indexes:
--   UQ_WorkflowDefinitions_ProjectName   (TenantId, ProjectId, Name) WHERE DeletedAt IS NULL AND ProjectId IS NOT NULL
--   UQ_WorkflowDefinitions_NoProjectName (TenantId, Name)            WHERE DeletedAt IS NULL AND ProjectId IS NULL
-- Workflows without a project stay unique among themselves; a soft-deleted workflow still frees its name.
--
-- NO DATA CHANGE: going from tenant-wide to per-project uniqueness cannot create a duplicate, so no
-- row is touched. Filtered indexes need QUOTED_IDENTIFIER ON, which the migration runner and the
-- application connections use by default; it is set explicitly below as well.
--
-- IDEMPOTENT: every statement is guarded with IF EXISTS / IF NOT EXISTS, so running the script twice
-- is a no-op the second time.
--
-- REVERSE (documented, and proved by WorkflowNameIndexMigrationTests, which runs the lines below
-- marked "--DOWN> "). Reversal FAILS if two live workflows in different projects (or one in a project
-- and one with none) now share a name, because the tenant-wide index cannot hold them. Rename or
-- delete those first; the failure is the correct, loud outcome, and because the old index is created
-- BEFORE the new ones are dropped, a failed reversal leaves the new indexes in place (no unprotected gap).
--DOWN> SET QUOTED_IDENTIFIER ON;
--DOWN> GO
--DOWN> IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UQ_WorkflowDefinitions_TenantName' AND object_id = OBJECT_ID('registry.WorkflowDefinitions'))
--DOWN>     CREATE UNIQUE INDEX UQ_WorkflowDefinitions_TenantName ON registry.WorkflowDefinitions(TenantId, Name) WHERE DeletedAt IS NULL;
--DOWN> GO
--DOWN> IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UQ_WorkflowDefinitions_ProjectName' AND object_id = OBJECT_ID('registry.WorkflowDefinitions'))
--DOWN>     DROP INDEX UQ_WorkflowDefinitions_ProjectName ON registry.WorkflowDefinitions;
--DOWN> IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UQ_WorkflowDefinitions_NoProjectName' AND object_id = OBJECT_ID('registry.WorkflowDefinitions'))
--DOWN>     DROP INDEX UQ_WorkflowDefinitions_NoProjectName ON registry.WorkflowDefinitions;
--DOWN> GO

SET QUOTED_IDENTIFIER ON;
GO

-- Create the new indexes first so there is never a moment without name protection.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UQ_WorkflowDefinitions_ProjectName' AND object_id = OBJECT_ID('registry.WorkflowDefinitions'))
    CREATE UNIQUE INDEX UQ_WorkflowDefinitions_ProjectName
        ON registry.WorkflowDefinitions(TenantId, ProjectId, Name)
        WHERE DeletedAt IS NULL AND ProjectId IS NOT NULL;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UQ_WorkflowDefinitions_NoProjectName' AND object_id = OBJECT_ID('registry.WorkflowDefinitions'))
    CREATE UNIQUE INDEX UQ_WorkflowDefinitions_NoProjectName
        ON registry.WorkflowDefinitions(TenantId, Name)
        WHERE DeletedAt IS NULL AND ProjectId IS NULL;
GO

IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UQ_WorkflowDefinitions_TenantName' AND object_id = OBJECT_ID('registry.WorkflowDefinitions'))
    DROP INDEX UQ_WorkflowDefinitions_TenantName ON registry.WorkflowDefinitions;
GO
