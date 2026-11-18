-- File: 0018_Projects_ProjectMembersTenantId.sql
-- Escalation E2 (data-model-specification.md §4.1, corrected 2026-10-02 by Architect Luke Cage +
-- security reviewer Blade, during build-projects-service's post-completion review #1): the
-- original 0014_Projects_SchemaAndTables.sql FK'd projects.ProjectMembers.UserId straight to the
-- global tenancy.Users, so a caller holding projects.manage in tenant A could grant project
-- membership to a user who only exists in tenant B - harmless today, a live privilege-escalation
-- path the moment build-platform-dashboard/build-console-orchestrator-modules read ProjectMembers
-- as an authorization source.
--
-- THIS IS A NEW, ADDITIVE FOLLOW-UP SCRIPT, NOT AN EDIT OF 0014_Projects_SchemaAndTables.sql -
-- that script is already applied against the real database (confirmed below before making any
-- change), and build-projects-service's own Do-not list forbids modifying an already-shipped
-- script, same append-only discipline as everything else in this build. The end state this script
-- produces is byte-identical to the corrected CREATE TABLE in data-model-specification.md §4.1:
-- projects.ProjectMembers gains its own TenantId column, FK'd as a composite (TenantId, UserId)
-- against tenancy.TenantUsers(TenantId, UserId) - a user must actually belong to the tenant to be
-- added - replacing the old bare FK to tenancy.Users entirely.
--
-- NUMBERING: the highest script at the time this was written is 0017 (build-assets-service's own
-- two files) - this script takes 0018, the next free slot; no existing script is renumbered.
--
-- PAIRS WITH REVISION ITEM R5: this column closes "is this user in this tenant at all" at the
-- database level; "does this project also belong to that tenant" remains the application-layer
-- check EfProjectMemberStore.cs's own tenant-scoped MERGE statement makes (see that file).

-- Step 1: add the new column nullable first - required even though projects.ProjectMembers is
-- empty in every environment this has been run against so far, because this script must also be
-- correct if a future environment applies it against a table that already has rows (a NOT NULL
-- column cannot be added directly without either a DEFAULT or an existing-rows backfill).
ALTER TABLE projects.ProjectMembers ADD TenantId UNIQUEIDENTIFIER NULL;
GO

-- Step 2: backfill every existing row (if any) from its own owning project's TenantId - the
-- correct source of truth, since a membership row always names a real projects.Projects row via
-- its PRIMARY KEY (ProjectId, UserId) already in place.
UPDATE pm
SET pm.TenantId = p.TenantId
FROM projects.ProjectMembers pm
INNER JOIN projects.Projects p ON p.ProjectId = pm.ProjectId;
GO

-- Step 3: tighten to NOT NULL now that every row (zero or more) carries a real value.
ALTER TABLE projects.ProjectMembers ALTER COLUMN TenantId UNIQUEIDENTIFIER NOT NULL;
GO

-- Step 4: drop the old bare FK to tenancy.Users. SQL Server auto-generated this constraint's name
-- at CREATE TABLE time (0014_Projects_SchemaAndTables.sql never named it explicitly), and that
-- generated name is not guaranteed identical across environments/instances - so it is looked up
-- dynamically here by its actual parent/referenced table pairing, never hardcoded.
DECLARE @oldUserFkName SYSNAME;
SELECT @oldUserFkName = fk.name
FROM sys.foreign_keys fk
WHERE fk.parent_object_id = OBJECT_ID('projects.ProjectMembers')
  AND fk.referenced_object_id = OBJECT_ID('tenancy.Users');

IF @oldUserFkName IS NOT NULL
BEGIN
    DECLARE @dropSql NVARCHAR(400) = N'ALTER TABLE projects.ProjectMembers DROP CONSTRAINT ' + QUOTENAME(@oldUserFkName) + N';';
    EXEC sp_executesql @dropSql;
END
GO

-- Step 5: add the real composite FK - tenancy.TenantUsers' own PRIMARY KEY is (TenantId, UserId)
-- (0002_Tenancy.sql), so this constraint can only ever be satisfied by a user who is a genuine
-- member of the EXACT tenant being written into this row - closing escalation E2 for real, at the
-- database level, not just in application code. Named explicitly (unlike the FK it replaces) so a
-- future script can look it up deterministically if it ever needs to.
ALTER TABLE projects.ProjectMembers
    ADD CONSTRAINT FK_ProjectMembers_TenantUser FOREIGN KEY (TenantId, UserId)
    REFERENCES tenancy.TenantUsers(TenantId, UserId);
GO

-- Step 6: index backing both the new FK (SQL Server does not require a supporting index on the
-- child side of a FK, but one avoids a table scan on every check/cascade) and the real access
-- pattern this column exists for: ProjectMemberRecord now implements IHasTenant
-- (EfProjectMemberStore.cs / ProjectsDbContext.cs), so every LINQ query against this table carries
-- an automatic "WHERE TenantId = @ambient" from the Multi-Tenancy library's global query filter.
CREATE INDEX IX_ProjectMembers_TenantUser ON projects.ProjectMembers(TenantId, UserId);
GO
