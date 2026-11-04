-- File: 0027_Registry_WorkflowSoftDelete.sql
-- Lets a workflow be deleted from the UI without losing history. Additive except for the name
-- constraint, which keeps the same name and the same guarantee for every live workflow.
--
-- WHY SOFT DELETE: execution.RunHistory, registry.PromotionHistory and studio.* all reference a
-- workflow or its versions, and run and promotion history is the audit trail of what actually ran
-- and who approved it. A hard delete would have to either refuse (any workflow that ever ran) or
-- destroy that record. DeletedAt/DeletedBy also record who deleted it and when.
--
-- WHY THE UNIQUE CONSTRAINT BECOMES A FILTERED INDEX: a deleted workflow is gone as far as anyone
-- can see, so its name must be reusable. Otherwise "name already exists" would point at something
-- nobody can find. SaveChanges still surfaces a violation as a unique-key error (2601 rather than
-- 2627), and the Registry's translation to a 409 already handles both.

ALTER TABLE registry.WorkflowDefinitions ADD
    DeletedAt DATETIME2 NULL,
    DeletedBy UNIQUEIDENTIFIER NULL CONSTRAINT FK_WorkflowDefinitions_DeletedBy REFERENCES tenancy.Users(UserId);
GO

ALTER TABLE registry.WorkflowDefinitions DROP CONSTRAINT UQ_WorkflowDefinitions_TenantName;
GO

CREATE UNIQUE INDEX UQ_WorkflowDefinitions_TenantName
    ON registry.WorkflowDefinitions(TenantId, Name)
    WHERE DeletedAt IS NULL;
GO
