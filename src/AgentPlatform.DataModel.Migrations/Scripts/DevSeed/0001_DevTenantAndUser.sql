-- File: 0001_DevTenantAndUser.sql
-- Local-development fixture data: one dev tenant, one dev user, tenant
-- membership, an Admin role assignment, and a quota row. This is what
-- build-walking-skeleton and every Tier 2 chunk's local dev loop runs against
-- per this chunk's Deliverables - not part of the Schema/ script set because
-- it is fixture data, not schema, and a real deployment would never run these
-- inserts (kept in a separate DbUp journal via Program.cs's --seed switch, so
-- a normal schema-only migration run never touches it).
--
-- Fixed GUIDs (rather than the tables' own NEWID() defaults) are used
-- deliberately so every chunk's local dev config/tests can reference this
-- dev tenant/user by a known, stable id instead of having to query for it
-- first.

INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion, CreatedAt)
VALUES ('11111111-1111-1111-1111-111111111111', 'Dev Tenant', 'us-dev', SYSUTCDATETIME());

INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName, CreatedAt)
VALUES ('22222222-2222-2222-2222-222222222222', 'dev@agentplatform.local', 'dev-idp|local-dev-user', 'Dev User', SYSUTCDATETIME());

INSERT INTO tenancy.TenantUsers (TenantId, UserId, JoinedAt)
VALUES ('11111111-1111-1111-1111-111111111111', '22222222-2222-2222-2222-222222222222', SYSUTCDATETIME());

-- Admin role's RoleId is whatever 0002_Tenancy.sql's seed insert generated
-- (tenancy.Roles.RoleId defaults to NEWID()), so it is looked up by name
-- rather than hardcoded here.
INSERT INTO tenancy.TenantUserRoles (TenantId, UserId, RoleId)
SELECT '11111111-1111-1111-1111-111111111111', '22222222-2222-2222-2222-222222222222', RoleId
FROM tenancy.Roles
WHERE Name = 'Admin';

INSERT INTO tenancy.TenantQuotas (TenantId, MaxActiveRuns, MaxTokensPerDay, MaxCredentialLeasesPerHour)
VALUES ('11111111-1111-1111-1111-111111111111', 50, 5000000, 500);
GO
