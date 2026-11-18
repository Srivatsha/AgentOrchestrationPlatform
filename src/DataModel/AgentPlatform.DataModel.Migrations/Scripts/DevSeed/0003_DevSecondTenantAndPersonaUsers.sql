-- File: 0003_DevSecondTenantAndPersonaUsers.sql
-- Local-development fixture data for the tenant switcher (build-tenant-switcher): a second tenant
-- ("Acme Corp"), named users covering every persona, two users who belong to both tenants with
-- different personas in each, and a couple of projects per tenant so the project list visibly
-- differs after a switch. Dev seed only - never part of the Schema scripts.
--
-- Idempotent on its own: every insert is guarded by NOT EXISTS, so a re-run (or a database that
-- already has some of these rows) never fails or duplicates. Role ids are looked up by name
-- (tenancy.Roles.RoleId is a NEWID() default). Fixed GUIDs, same rationale as 0001.
--
-- Tenants:  Dev Tenant (0001)        11111111-1111-1111-1111-111111111111
--           Acme Corp (this file)    11111111-1111-1111-1111-111111111112
-- Users (display name / email -> persona in Dev Tenant | persona in Acme Corp):
--   Dev User (0001)                dev@agentplatform.local    Admin | (not a member)
--   Alice Admin                    alice.admin@agentplatform.local     Admin | Viewer
--   Priya Owner                    priya.owner@agentplatform.local     Project Owner | (not a member)
--   Aaron Author                   aaron.author@agentplatform.local    Author | Approver
--   Maya Approver                  maya.approver@agentplatform.local   Approver | (not a member)
--   Victor Viewer                  victor.viewer@agentplatform.local   Viewer | (not a member)
--   Olivia Owner (Acme)            olivia.owner@agentplatform.local    (not a member) | Project Owner
--   Grace Admin (Acme)             grace.admin@agentplatform.local     (not a member) | Admin

SET NOCOUNT ON;

-- Second tenant and its quota row.
IF NOT EXISTS (SELECT 1 FROM tenancy.Tenants WHERE TenantId = '11111111-1111-1111-1111-111111111112')
    INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion, CreatedAt)
    VALUES ('11111111-1111-1111-1111-111111111112', 'Acme Corp', 'us-dev', SYSUTCDATETIME());

IF NOT EXISTS (SELECT 1 FROM tenancy.TenantQuotas WHERE TenantId = '11111111-1111-1111-1111-111111111112')
    INSERT INTO tenancy.TenantQuotas (TenantId, MaxActiveRuns, MaxTokensPerDay, MaxCredentialLeasesPerHour)
    VALUES ('11111111-1111-1111-1111-111111111112', 50, 5000000, 500);

-- Users.
DECLARE @Users TABLE (UserId UNIQUEIDENTIFIER, Email NVARCHAR(256), Subject NVARCHAR(256), DisplayName NVARCHAR(200));
INSERT INTO @Users VALUES
    ('22222222-2222-2222-2222-222222222301', 'alice.admin@agentplatform.local',    'dev-idp|alice-admin',    'Alice Admin'),
    ('22222222-2222-2222-2222-222222222302', 'priya.owner@agentplatform.local',    'dev-idp|priya-owner',    'Priya Owner'),
    ('22222222-2222-2222-2222-222222222303', 'aaron.author@agentplatform.local',   'dev-idp|aaron-author',   'Aaron Author'),
    ('22222222-2222-2222-2222-222222222304', 'maya.approver@agentplatform.local',  'dev-idp|maya-approver',  'Maya Approver'),
    ('22222222-2222-2222-2222-222222222305', 'victor.viewer@agentplatform.local',  'dev-idp|victor-viewer',  'Victor Viewer'),
    ('22222222-2222-2222-2222-222222222306', 'olivia.owner@agentplatform.local',   'dev-idp|olivia-owner',   'Olivia Owner'),
    ('22222222-2222-2222-2222-222222222307', 'grace.admin@agentplatform.local',    'dev-idp|grace-admin',    'Grace Admin');

INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName, CreatedAt)
SELECT u.UserId, u.Email, u.Subject, u.DisplayName, SYSUTCDATETIME()
FROM @Users u
WHERE NOT EXISTS (SELECT 1 FROM tenancy.Users x WHERE x.UserId = u.UserId OR x.Email = u.Email OR x.IdentityProviderSubject = u.Subject);

-- Memberships with one persona each (tenant, user, role name).
DECLARE @Grants TABLE (TenantId UNIQUEIDENTIFIER, UserId UNIQUEIDENTIFIER, RoleName NVARCHAR(50));
INSERT INTO @Grants VALUES
    ('11111111-1111-1111-1111-111111111111', '22222222-2222-2222-2222-222222222301', 'Admin'),
    ('11111111-1111-1111-1111-111111111112', '22222222-2222-2222-2222-222222222301', 'Viewer'),
    ('11111111-1111-1111-1111-111111111111', '22222222-2222-2222-2222-222222222302', 'Project Owner'),
    ('11111111-1111-1111-1111-111111111111', '22222222-2222-2222-2222-222222222303', 'Author'),
    ('11111111-1111-1111-1111-111111111112', '22222222-2222-2222-2222-222222222303', 'Approver'),
    ('11111111-1111-1111-1111-111111111111', '22222222-2222-2222-2222-222222222304', 'Approver'),
    ('11111111-1111-1111-1111-111111111111', '22222222-2222-2222-2222-222222222305', 'Viewer'),
    ('11111111-1111-1111-1111-111111111112', '22222222-2222-2222-2222-222222222306', 'Project Owner'),
    ('11111111-1111-1111-1111-111111111112', '22222222-2222-2222-2222-222222222307', 'Admin');

INSERT INTO tenancy.TenantUsers (TenantId, UserId, JoinedAt)
SELECT DISTINCT g.TenantId, g.UserId, SYSUTCDATETIME()
FROM @Grants g
WHERE EXISTS (SELECT 1 FROM tenancy.Users u WHERE u.UserId = g.UserId)
  AND NOT EXISTS (SELECT 1 FROM tenancy.TenantUsers tu WHERE tu.TenantId = g.TenantId AND tu.UserId = g.UserId);

INSERT INTO tenancy.TenantUserRoles (TenantId, UserId, RoleId)
SELECT g.TenantId, g.UserId, r.RoleId
FROM @Grants g
JOIN tenancy.Roles r ON r.Name = g.RoleName
WHERE EXISTS (SELECT 1 FROM tenancy.TenantUsers tu WHERE tu.TenantId = g.TenantId AND tu.UserId = g.UserId)
  AND NOT EXISTS (SELECT 1 FROM tenancy.TenantUserRoles x WHERE x.TenantId = g.TenantId AND x.UserId = g.UserId AND x.RoleId = r.RoleId);

-- Projects (StatusId 1 = Active). Different names per tenant so a switch visibly changes the list.
DECLARE @Projects TABLE (ProjectId UNIQUEIDENTIFIER, TenantId UNIQUEIDENTIFIER, Name NVARCHAR(200), Description NVARCHAR(1000), CreatedBy UNIQUEIDENTIFIER);
INSERT INTO @Projects VALUES
    ('44444444-4444-4444-4444-444444444401', '11111111-1111-1111-1111-111111111111', 'Invoice Processing',  'Dev Tenant: automate invoice intake and approval.',  '22222222-2222-2222-2222-222222222222'),
    ('44444444-4444-4444-4444-444444444402', '11111111-1111-1111-1111-111111111111', 'Customer Onboarding', 'Dev Tenant: onboarding checks and welcome flow.',     '22222222-2222-2222-2222-222222222222'),
    ('44444444-4444-4444-4444-444444444411', '11111111-1111-1111-1111-111111111112', 'Claims Triage',       'Acme Corp: triage of incoming insurance claims.',    '22222222-2222-2222-2222-222222222307'),
    ('44444444-4444-4444-4444-444444444412', '11111111-1111-1111-1111-111111111112', 'Vendor Risk Review',  'Acme Corp: periodic vendor risk assessments.',       '22222222-2222-2222-2222-222222222307');

INSERT INTO projects.Projects (ProjectId, TenantId, Name, Description, StatusId, CreatedBy, CreatedAt)
SELECT p.ProjectId, p.TenantId, p.Name, p.Description, 1, p.CreatedBy, SYSUTCDATETIME()
FROM @Projects p
WHERE EXISTS (SELECT 1 FROM tenancy.Users u WHERE u.UserId = p.CreatedBy)
  AND NOT EXISTS (SELECT 1 FROM projects.Projects x WHERE x.ProjectId = p.ProjectId OR (x.TenantId = p.TenantId AND x.Name = p.Name));
GO
