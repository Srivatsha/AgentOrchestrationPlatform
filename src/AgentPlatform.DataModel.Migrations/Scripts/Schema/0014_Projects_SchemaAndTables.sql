-- File: 0014_Projects_SchemaAndTables.sql
-- New scope backing component-technical-specification.md §15 / data-model-specification.md §4.1
-- (the orchestrator-console expansion) - build-projects-service (Tier 4). Additive only: no
-- existing script, table, or trigger from any earlier Schema/ script is modified.
--
-- NUMBERING COORDINATION (recorded in .claude/build-status.md's pre-start review for this chunk):
-- all four Tier 4 chunks (projects/queues/assets/identity-access) add scripts to this one shared,
-- sequentially-numbered folder. Because queues.WorkQueues and assets.Assets both carry a ProjectId
-- FK into projects.Projects, this script - the one that creates that table - reserves the 0014
-- prefix and must sort before either of theirs (0015+). A second script,
-- 0014_Projects_SecurityGrants.sql, follows this one alphabetically ("SchemaAndTables" < "SecurityGrants")
-- and grants app_role access to the new schema this script creates - see that file's own header
-- for why it is a separate script rather than an edit of 0011_SecurityGrants_AppRole.sql.
--
-- CREATE SCHEMA must be the first statement in its batch in SQL Server, so this file opens with a
-- GO to end any implicit prior batch, then the schema creation in its own batch.

CREATE SCHEMA projects;
GO

-- Categorical value as data, never a magic string or ad hoc CHECK enum - the same ref.* pattern
-- every other categorical column in this schema already uses (data-model-specification.md §5.1's
-- 1NF/3NF rationale). Seeded with exactly the two values component-technical-specification.md §15
-- names: "Active" (every project is created in this state) and "Archived" (the one, one-way
-- transition IProjectService.ArchiveAsync performs - there is no reverse transition and no third
-- state).
CREATE TABLE ref.ProjectStatusCodes (
    StatusId    TINYINT PRIMARY KEY,
    Code        NVARCHAR(20) NOT NULL,
    Description NVARCHAR(100) NOT NULL,
    CONSTRAINT UQ_ProjectStatusCodes_Code UNIQUE (Code)
);
INSERT INTO ref.ProjectStatusCodes (StatusId, Code, Description) VALUES
    (1, 'Active',   'Project is active and visible in the default list'),
    (2, 'Archived', 'Project is archived; hidden from the default list, its resources remain queryable');

-- Owned by: Projects Service (component-technical-specification.md §15). IX_Projects_Tenant backs
-- IProjectReader.ListForTenantAsync's per-tenant scan; UQ_Projects_Tenant_Name backs both the
-- per-tenant name-uniqueness rule and IProjectStore.InsertAsync's conflict-detection path
-- (EfProjectStore.cs translates the violation into ProjectNameAlreadyExistsException).
CREATE TABLE projects.Projects (
    ProjectId    UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    TenantId     UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    Name         NVARCHAR(200) NOT NULL,
    Description  NVARCHAR(1000) NULL,
    StatusId     TINYINT NOT NULL REFERENCES ref.ProjectStatusCodes(StatusId),
    CreatedBy    UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    CreatedAt    DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_Projects_Tenant_Name UNIQUE (TenantId, Name),
    INDEX IX_Projects_Tenant (TenantId)
);

-- Owned by: Projects Service. Persona (RoleId) is the assignment's grant, per
-- component-technical-specification.md §18 - not a project-local role of its own (this chunk's own
-- Do-not list). Carries no TenantId column of its own - tenant isolation for this table is
-- enforced transitively by always resolving the owning Projects row first (see
-- EfProjectMemberStore.cs / ProjectsDbContext.cs). The primary key (ProjectId, UserId) is the
-- access path IProjectMembershipService.ListMembersAsync/AddMemberAsync/RemoveMemberAsync all use,
-- so no further index is added here - an index nobody's query plan uses is pure write-cost
-- (data-model-specification.md §8's checklist).
CREATE TABLE projects.ProjectMembers (
    ProjectId  UNIQUEIDENTIFIER NOT NULL REFERENCES projects.Projects(ProjectId),
    UserId     UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    RoleId     UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Roles(RoleId),
    AddedAt    DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (ProjectId, UserId)
);
GO

-- Additive: existing table (build-workflow-registry, 0003_Registry.sql), new nullable column.
-- Workflows with ProjectId = NULL remain valid and visible under "all projects" - this is not a
-- breaking change to any Tier 1/2/3 chunk, and no existing script is edited to make it, per this
-- chunk's own Do-not list ("do not modify build-data-model-migrations' original script files").
ALTER TABLE registry.WorkflowDefinitions ADD ProjectId UNIQUEIDENTIFIER NULL
    CONSTRAINT FK_WorkflowDefinitions_Project REFERENCES projects.Projects(ProjectId);
GO

-- An unindexed foreign key on a frequently-joined column is a deadlock/scan amplifier under load,
-- not just a performance nit (data-engineer-agent.md's Performance section) - console modules that
-- scope a workflow list by ProjectId (the entire point of this additive column) will filter on it
-- directly. DOCUMENTED PROJECTION NOTE: this index serves an anticipated query pattern from a
-- later chunk (build-console-orchestrator-modules), not one this chunk itself issues - flagged
-- here, not silently added, per data-model-specification.md §8's data-dictionary discipline.
CREATE INDEX IX_WorkflowDefinitions_Project ON registry.WorkflowDefinitions(ProjectId);
GO
