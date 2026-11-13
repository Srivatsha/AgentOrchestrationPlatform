-- File: 0038_Projects_MembershipBackfill.sql
-- build-admin-users, phase A (data migration). Owner decision 2026-11-12: project access follows
-- per-user membership in projects.ProjectMembers - a user may view, run, author or chat in a project
-- only when they are a member of it (or a tenant Admin). Before the server starts enforcing that,
-- every CURRENT tenant member must become a member of EVERY EXISTING project in their tenant, so
-- nothing breaks on the day the enforcement ships.
--
-- DML only (no schema change). Single set-based INSERT, safe on a tenant with zero projects or zero
-- users (it inserts nothing), and idempotent in effect: a second run finds every pair present and
-- inserts nothing. Existing membership rows are never updated or deleted, so a "Project Owner" row
-- stays exactly as it is.
--
-- Scope: for each tenancy.TenantUsers row, every projects.Projects row with the SAME TenantId - active
-- AND archived (an archived project can be restored, so its members must already be in place). The
-- TenantId written is the project's own, and the composite FK_ProjectMembers_TenantUser (0018) means
-- the pair can only exist for a genuine tenant member, so no cross-tenant row is possible.
--
-- RoleId of a NEW row: the user's highest tenant persona from tenancy.TenantUserRoles in the order
-- Admin > Author > Approver > Viewer. NEVER 'Project Owner': the LLM Gateway's SqlProjectAccessResolver
-- treats a member row carrying the Project Owner persona as owning that project (LLM key admin and
-- usage), and this backfill must not widen that. A user with no persona, or only Project Owner, gets
-- Viewer. Role ids are resolved by name (they are NEWID() defaults and differ between databases).
-- Ranking: the Viewer role is always appended at rank 5 as the fallback, so TOP (1) ... ORDER BY Rank
-- always yields exactly one role.
--
-- Indexes/constraints: none needed. The NOT EXISTS probe uses the PRIMARY KEY (ProjectId, UserId) and
-- the tenant-side joins use IX_Projects_Tenant and the TenantUsers/TenantUserRoles primary keys.
-- Security grants: none needed. This is a data change by the migration login to an existing table;
-- app_role already holds schema-wide rights on `projects` (0014_Projects_SecurityGrants.sql).
--
-- Ordering note: DevSeed scripts run AFTER all Schema scripts (a second journal), so on a freshly
-- created database the dev seed projects are created after this script and are not backfilled. On an
-- existing database (the real upgrade path) every project already exists and is covered.
--
-- NUMBERING: provisional; the parallel build-agent-tool-calling chunk may also take 0038 and the
-- Architect renumbers at merge. Self-contained, with no GO batches.

INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId)
SELECT p.ProjectId, tu.UserId, best.RoleId, SYSUTCDATETIME(), p.TenantId
FROM projects.Projects AS p
INNER JOIN tenancy.TenantUsers AS tu ON tu.TenantId = p.TenantId
CROSS APPLY (
    SELECT TOP (1) ranked.RoleId
    FROM (
        SELECT r.RoleId,
               CASE r.Name WHEN 'Admin' THEN 1 WHEN 'Author' THEN 2 WHEN 'Approver' THEN 3 ELSE 4 END AS Rnk
        FROM tenancy.TenantUserRoles AS tur
        INNER JOIN tenancy.Roles AS r ON r.RoleId = tur.RoleId
        WHERE tur.TenantId = tu.TenantId
          AND tur.UserId = tu.UserId
          AND r.Name IN ('Admin', 'Author', 'Approver', 'Viewer')
        UNION ALL
        SELECT v.RoleId, 5 AS Rnk
        FROM tenancy.Roles AS v
        WHERE v.Name = 'Viewer'
    ) AS ranked
    ORDER BY ranked.Rnk
) AS best
WHERE NOT EXISTS (
    SELECT 1
    FROM projects.ProjectMembers AS pm
    WHERE pm.ProjectId = p.ProjectId AND pm.UserId = tu.UserId
);
