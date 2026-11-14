-- File: 0043_Llm_CompositeTenantProjectForeignKeys.sql
-- build-opentelemetry, folded-in follow-up from build-llm-provider-settings (security control F1/F2).
--
-- Problem: llm.ProjectProviderKeys carries both TenantId and ProjectId, but the existing foreign keys only prove that the
-- tenant exists and that the project exists; nothing in the database stops a row naming TENANT A and a project of TENANT B.
-- The key store always writes consistent pairs, but a defect or a direct write could attach one tenant's provider key to
-- another tenant's project (and the project-scope resolver would then serve it).
--
-- Change:
--   1. projects.Projects gets UNIQUE (ProjectId, TenantId) (the target a composite foreign key needs; ProjectId alone is the
--      primary key, so this adds no restriction on data).
--   2. llm.ProjectProviderKeys: FK_LlmProjectProviderKeys_Project becomes FOREIGN KEY (ProjectId, TenantId)
--      REFERENCES projects.Projects (ProjectId, TenantId). No cascade.
--   3. observability.CostLedger (F2, hardening): FK_CostLedger_Project becomes the same composite key (ProjectId is nullable,
--      so a ledger row with no project is not checked).
--
-- Safety: this script NEVER repairs or deletes data. Before replacing the llm key foreign key it counts rows whose project's
-- tenant differs from the row's tenant and THROWS (message carries the count only) if there are any; fix those rows by hand
-- and rerun. The CostLedger step does the same for mismatching ledger rows (a count and a THROW, never a skip: DbUp journals a
-- script that completes, so a silent skip would leave the composite key missing for good). Because the script runs in one
-- transaction, a THROW leaves every earlier step of it rolled back too. Every step is guarded, so running the script again is
-- a no-op. Grants are unchanged.

IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = 'UQ_Projects_Project_Tenant' AND parent_object_id = OBJECT_ID('projects.Projects'))
    ALTER TABLE projects.Projects ADD CONSTRAINT UQ_Projects_Project_Tenant UNIQUE (ProjectId, TenantId);
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.foreign_keys fk
    WHERE fk.name = 'FK_LlmProjectProviderKeys_Project' AND fk.parent_object_id = OBJECT_ID('llm.ProjectProviderKeys')
      AND (SELECT COUNT(*) FROM sys.foreign_key_columns c WHERE c.constraint_object_id = fk.object_id) = 2)
BEGIN
    DECLARE @mismatched INT = (
        SELECT COUNT(*) FROM llm.ProjectProviderKeys k
        JOIN projects.Projects p ON p.ProjectId = k.ProjectId
        WHERE p.TenantId <> k.TenantId);
    IF @mismatched > 0
    BEGIN
        DECLARE @message NVARCHAR(300) = CONCAT(N'0043: ', @mismatched, N' llm.ProjectProviderKeys row(s) name a project that belongs to a different tenant than the row. Correct or remove them by hand, then rerun the migration. Nothing was changed.');
        THROW 50043, @message, 1;
    END

    IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_LlmProjectProviderKeys_Project' AND parent_object_id = OBJECT_ID('llm.ProjectProviderKeys'))
        ALTER TABLE llm.ProjectProviderKeys DROP CONSTRAINT FK_LlmProjectProviderKeys_Project;

    ALTER TABLE llm.ProjectProviderKeys ADD CONSTRAINT FK_LlmProjectProviderKeys_Project
        FOREIGN KEY (ProjectId, TenantId) REFERENCES projects.Projects (ProjectId, TenantId);
END
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.foreign_keys fk
    WHERE fk.name = 'FK_CostLedger_Project' AND fk.parent_object_id = OBJECT_ID('observability.CostLedger')
      AND (SELECT COUNT(*) FROM sys.foreign_key_columns c WHERE c.constraint_object_id = fk.object_id) = 2)
BEGIN
    DECLARE @ledgerMismatched INT = (
        SELECT COUNT(*) FROM observability.CostLedger l
        JOIN projects.Projects p ON p.ProjectId = l.ProjectId
        WHERE p.TenantId <> l.TenantId);
    IF @ledgerMismatched > 0
    BEGIN
        DECLARE @ledgerMessage NVARCHAR(300) = CONCAT(N'0043: ', @ledgerMismatched, N' observability.CostLedger row(s) name a project that belongs to a different tenant than the row. Correct them by hand, then rerun the migration. Nothing was changed.');
        THROW 50044, @ledgerMessage, 1;
    END

    IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_CostLedger_Project' AND parent_object_id = OBJECT_ID('observability.CostLedger'))
        ALTER TABLE observability.CostLedger DROP CONSTRAINT FK_CostLedger_Project;

    ALTER TABLE observability.CostLedger ADD CONSTRAINT FK_CostLedger_Project
        FOREIGN KEY (ProjectId, TenantId) REFERENCES projects.Projects (ProjectId, TenantId);
END
GO
