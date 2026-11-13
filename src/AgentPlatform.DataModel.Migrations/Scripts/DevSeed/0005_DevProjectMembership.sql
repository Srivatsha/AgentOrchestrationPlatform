-- File: 0005_DevProjectMembership.sql
-- build-admin-users: dev seed companion to Schema/0039_Projects_MembershipBackfill.sql. DevSeed scripts run AFTER
-- all Schema scripts, so the projects created by DevSeed/0003 on a freshly built database appear after the 0039
-- backfill ran and would have no members (and, now that project access follows membership, nobody but an Admin
-- could see them). This script applies the same rule to them: every tenant member becomes a member of every
-- project in their tenant, with the user's highest tenant persona (Admin > Author > Approver > Viewer, Viewer as
-- the fallback). ONE deliberate difference: a project's CreatedBy user is made the Project Owner member, exactly as
-- project creation does at runtime (so the dev data shows the owner-only member management paths). Idempotent:
-- existing member rows are never changed, a re-run inserts nothing. Role ids are resolved by name.

SET NOCOUNT ON;

INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId)
SELECT p.ProjectId, tu.UserId,
       CASE WHEN tu.UserId = p.CreatedBy THEN (SELECT TOP (1) RoleId FROM tenancy.Roles WHERE Name = 'Project Owner') ELSE best.RoleId END,
       SYSUTCDATETIME(), p.TenantId
FROM projects.Projects AS p
INNER JOIN tenancy.TenantUsers AS tu ON tu.TenantId = p.TenantId
CROSS APPLY (
    SELECT TOP (1) ranked.RoleId
    FROM (
        SELECT r.RoleId,
               CASE r.Name WHEN 'Admin' THEN 1 WHEN 'Author' THEN 2 WHEN 'Approver' THEN 3 ELSE 4 END AS Rnk
        FROM tenancy.TenantUserRoles AS tur
        INNER JOIN tenancy.Roles AS r ON r.RoleId = tur.RoleId
        WHERE tur.TenantId = tu.TenantId AND tur.UserId = tu.UserId
          AND r.Name IN ('Admin', 'Author', 'Approver', 'Viewer')
        UNION ALL
        SELECT v.RoleId, 5 AS Rnk FROM tenancy.Roles AS v WHERE v.Name = 'Viewer'
    ) AS ranked
    ORDER BY ranked.Rnk
) AS best
WHERE NOT EXISTS (SELECT 1 FROM projects.ProjectMembers AS pm WHERE pm.ProjectId = p.ProjectId AND pm.UserId = tu.UserId);
