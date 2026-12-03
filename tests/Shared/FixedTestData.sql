-- File: FixedTestData.sql
-- The fixed test data of queue step 16 (owner 2026-11-28, answers 2026-11-29): three test tenants (Test Main, Test Settings, Test Isolation),
-- 25 test users (the cap, raised from 20 by the owner on 2026-11-29; users 20 to 25 are a second Main Project Owner, then Settings Project Owner, Settings Operator,
-- Settings No Access (member, no persona), Isolation Project Owner and Settings Maker Checker), and 5 service accounts, all in the TEST database only. This script is TEST-ONLY: it is run by
-- tests/Shared/FixedTestData.cs (EnsureAsync, LockAsync, SweepAsync) against the database named by AGENTPLATFORM_TEST_DATABASE, never by DbUp and never by the
-- dev seed, and it never touches AgentPlatformDev (TestDatabase.cs refuses that name before any connection is opened). The two seed tenants Dev Tenant
-- (11111111-...-111) and Acme Corp (11111111-...-112) already exist from the dev seed; this script only adds the Acme Admin user to Acme Corp.
--
-- Audit-immune: these are plain INSERT/MERGE statements into tenancy.* only. Audit rows are written by IAuditWriter in application code, and no table here
-- carries a trigger, so seeding writes nothing to the audit chain.
--
-- Layout: the text before the first "-- @@SECTION" line is the PREAMBLE (the desired fixed data as table variables). C# prepends it to the section it runs.
--   seed            idempotent: inserts what is missing (MERGE), never removes anything from the tenants a test may be using.
--   reset           strict: returns ONE mutable tenant (@TenantId, Test Settings or Test Isolation) to exactly its fixed state; run by LockAsync at acquire and release.
--   sweep-list      lists test-prefixed projects older than 1 hour in the three test tenants (the sweep deletes them one by one, see FixedTestData.cs).
-- Personas are looked up BY NAME (tenancy.Roles.Name), never by id; a missing persona (migration 0080 not applied) stops the script with an error.

SET NOCOUNT ON;

DECLARE @Tenants TABLE (TenantId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY, Name NVARCHAR(400) NOT NULL);
INSERT @Tenants VALUES
    ('33333333-3333-3333-3333-000000000001', N'Test Main'),
    ('33333333-3333-3333-3333-000000000002', N'Test Settings'),
    ('33333333-3333-3333-3333-000000000003', N'Test Isolation');

-- Every fixed user. Slug builds the email and the identity-provider subject. TenantId NULL = a member of no tenant (the Outsider).
DECLARE @Users TABLE (UserId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY, Slug NVARCHAR(100) NOT NULL, DisplayName NVARCHAR(400) NOT NULL, TenantId UNIQUEIDENTIFIER NULL);
INSERT @Users VALUES
    ('44444444-4444-4444-4444-000000000001', N'main-admin',          N'Test Main Admin',          '33333333-3333-3333-3333-000000000001'),
    ('44444444-4444-4444-4444-000000000002', N'main-project-owner',  N'Test Main Project Owner',  '33333333-3333-3333-3333-000000000001'),
    ('44444444-4444-4444-4444-000000000003', N'main-maker',          N'Test Main Maker',          '33333333-3333-3333-3333-000000000001'),
    ('44444444-4444-4444-4444-000000000004', N'main-maker-two',      N'Test Main Maker Two',      '33333333-3333-3333-3333-000000000001'),
    ('44444444-4444-4444-4444-000000000005', N'main-checker',        N'Test Main Checker',        '33333333-3333-3333-3333-000000000001'),
    ('44444444-4444-4444-4444-000000000006', N'main-checker-two',    N'Test Main Checker Two',    '33333333-3333-3333-3333-000000000001'),
    ('44444444-4444-4444-4444-000000000007', N'main-maker-checker',  N'Test Main Maker Checker',  '33333333-3333-3333-3333-000000000001'),
    ('44444444-4444-4444-4444-000000000008', N'main-admin-approver', N'Test Main Admin Approver', '33333333-3333-3333-3333-000000000001'),
    ('44444444-4444-4444-4444-000000000009', N'main-viewer',         N'Test Main Viewer',         '33333333-3333-3333-3333-000000000001'),
    ('44444444-4444-4444-4444-000000000010', N'main-no-access',      N'Test Main No Access',      '33333333-3333-3333-3333-000000000001'),
    ('44444444-4444-4444-4444-000000000011', N'main-operator',       N'Test Main Operator',       '33333333-3333-3333-3333-000000000001'),
    ('44444444-4444-4444-4444-000000000012', N'outsider',            N'Test Outsider',            NULL),
    ('44444444-4444-4444-4444-000000000013', N'settings-admin',      N'Test Settings Admin',      '33333333-3333-3333-3333-000000000002'),
    ('44444444-4444-4444-4444-000000000014', N'settings-author',     N'Test Settings Author',     '33333333-3333-3333-3333-000000000002'),
    ('44444444-4444-4444-4444-000000000015', N'settings-approver',   N'Test Settings Approver',   '33333333-3333-3333-3333-000000000002'),
    ('44444444-4444-4444-4444-000000000016', N'settings-viewer',     N'Test Settings Viewer',     '33333333-3333-3333-3333-000000000002'),
    ('44444444-4444-4444-4444-000000000017', N'isolation-admin',     N'Test Isolation Admin',     '33333333-3333-3333-3333-000000000003'),
    ('44444444-4444-4444-4444-000000000018', N'isolation-author',    N'Test Isolation Author',    '33333333-3333-3333-3333-000000000003'),
    ('44444444-4444-4444-4444-000000000019', N'acme-admin',          N'Test Acme Admin',          '11111111-1111-1111-1111-111111111112'),
    ('44444444-4444-4444-4444-000000000020', N'main-project-owner-two', N'Test Main Project Owner Two', '33333333-3333-3333-3333-000000000001'),
    ('44444444-4444-4444-4444-000000000021', N'settings-project-owner', N'Test Settings Project Owner', '33333333-3333-3333-3333-000000000002'),
    ('44444444-4444-4444-4444-000000000022', N'settings-operator',      N'Test Settings Operator',      '33333333-3333-3333-3333-000000000002'),
    ('44444444-4444-4444-4444-000000000023', N'settings-no-access',     N'Test Settings No Access',     '33333333-3333-3333-3333-000000000002'),
    ('44444444-4444-4444-4444-000000000024', N'isolation-project-owner', N'Test Isolation Project Owner', '33333333-3333-3333-3333-000000000003'),
    ('44444444-4444-4444-4444-000000000025', N'settings-maker-checker', N'Test Settings Maker Checker', '33333333-3333-3333-3333-000000000002');

-- The persona (tenancy.Roles.Name) each fixed user holds in its tenant. The No Access user and the Outsider hold none.
DECLARE @UserRoles TABLE (UserId UNIQUEIDENTIFIER NOT NULL, TenantId UNIQUEIDENTIFIER NOT NULL, Persona NVARCHAR(50) NOT NULL, PRIMARY KEY (TenantId, UserId, Persona));
INSERT @UserRoles
SELECT u.UserId, u.TenantId, v.Persona
FROM @Users u
JOIN (VALUES
    ('44444444-4444-4444-4444-000000000001', N'Admin'),
    ('44444444-4444-4444-4444-000000000002', N'Project Owner'),
    ('44444444-4444-4444-4444-000000000003', N'Author'),
    ('44444444-4444-4444-4444-000000000004', N'Author'),
    ('44444444-4444-4444-4444-000000000005', N'Approver'),
    ('44444444-4444-4444-4444-000000000006', N'Approver'),
    ('44444444-4444-4444-4444-000000000007', N'Author'),
    ('44444444-4444-4444-4444-000000000007', N'Approver'),
    ('44444444-4444-4444-4444-000000000008', N'Admin'),
    ('44444444-4444-4444-4444-000000000008', N'Approver'),
    ('44444444-4444-4444-4444-000000000009', N'Viewer'),
    ('44444444-4444-4444-4444-000000000011', N'Operator'),
    ('44444444-4444-4444-4444-000000000013', N'Admin'),
    ('44444444-4444-4444-4444-000000000014', N'Author'),
    ('44444444-4444-4444-4444-000000000015', N'Approver'),
    ('44444444-4444-4444-4444-000000000016', N'Viewer'),
    ('44444444-4444-4444-4444-000000000017', N'Admin'),
    ('44444444-4444-4444-4444-000000000018', N'Author'),
    ('44444444-4444-4444-4444-000000000019', N'Admin'),
    ('44444444-4444-4444-4444-000000000020', N'Project Owner'),
    ('44444444-4444-4444-4444-000000000021', N'Project Owner'),
    ('44444444-4444-4444-4444-000000000022', N'Operator'),
    ('44444444-4444-4444-4444-000000000024', N'Project Owner'),
    ('44444444-4444-4444-4444-000000000025', N'Author'),
    ('44444444-4444-4444-4444-000000000025', N'Approver')
) v(UserId, Persona) ON v.UserId = u.UserId;

-- The five fixed service accounts. The inactive one holds both lease and revoke so inactivity is the only reason it is refused.
DECLARE @Accounts TABLE (ServiceAccountId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY, ClientId NVARCHAR(256) NOT NULL, DisplayName NVARCHAR(400) NOT NULL, IsActive BIT NOT NULL);
INSERT @Accounts VALUES
    ('55555555-5555-5555-5555-000000000001', N'fixed-sa-no-permission', N'Fixed test account: no permission',     1),
    ('55555555-5555-5555-5555-000000000002', N'fixed-sa-inactive',      N'Fixed test account: inactive',          0),
    ('55555555-5555-5555-5555-000000000003', N'fixed-sa-lease-only',    N'Fixed test account: lease only',        1),
    ('55555555-5555-5555-5555-000000000004', N'fixed-sa-revoke-only',   N'Fixed test account: revoke only',       1),
    ('55555555-5555-5555-5555-000000000005', N'fixed-sa-lease-revoke',  N'Fixed test account: lease and revoke',  1);
DECLARE @AccountPermissions TABLE (ServiceAccountId UNIQUEIDENTIFIER NOT NULL, PermissionCode NVARCHAR(200) NOT NULL, PRIMARY KEY (ServiceAccountId, PermissionCode));
INSERT @AccountPermissions VALUES
    ('55555555-5555-5555-5555-000000000002', N'svc.credentials.lease'),
    ('55555555-5555-5555-5555-000000000002', N'svc.credentials.revoke'),
    ('55555555-5555-5555-5555-000000000003', N'svc.credentials.lease'),
    ('55555555-5555-5555-5555-000000000004', N'svc.credentials.revoke'),
    ('55555555-5555-5555-5555-000000000005', N'svc.credentials.lease'),
    ('55555555-5555-5555-5555-000000000005', N'svc.credentials.revoke');

-- @@SECTION seed
-- Steps:
-- 1. Take a transaction-scoped application lock so two test processes seeding at once do not collide on the unique indexes.
-- 2. Refuse to continue when a persona the data needs is missing.
-- 3. MERGE tenants, quota rows, users, memberships, persona grants, service accounts and their permission codes: insert what is missing only
--    (users get their display name restored; service accounts get their active flag and exact permission set restored, they are fixed shapes).
SET XACT_ABORT ON;
BEGIN TRAN;
DECLARE @lock INT;
EXEC @lock = sp_getapplock @Resource = N'AgentPlatform.FixedTestData.Seed', @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 120000;
IF @lock < 0 THROW 50001, 'FixedTestData: could not take the seed lock.', 1;

IF EXISTS (SELECT 1 FROM (SELECT DISTINCT Persona FROM @UserRoles) p WHERE NOT EXISTS (SELECT 1 FROM tenancy.Roles r WHERE r.Name = p.Persona))
    THROW 50002, 'FixedTestData: a persona is missing from tenancy.Roles (apply the migrations, Operator is migration 0080).', 1;
IF NOT EXISTS (SELECT 1 FROM tenancy.Tenants WHERE TenantId = '11111111-1111-1111-1111-111111111112')
    THROW 50003, 'FixedTestData: the Acme Corp seed tenant is missing from tenancy.Tenants.', 1;

MERGE tenancy.Tenants WITH (HOLDLOCK) AS t
USING @Tenants s ON t.TenantId = s.TenantId
WHEN NOT MATCHED THEN INSERT (TenantId, Name, DataResidencyRegion, CreatedAt) VALUES (s.TenantId, s.Name, N'us-dev', SYSUTCDATETIME());

MERGE tenancy.TenantQuotas WITH (HOLDLOCK) AS q
USING @Tenants s ON q.TenantId = s.TenantId
WHEN MATCHED AND s.TenantId = '33333333-3333-3333-3333-000000000001' AND q.MaxActiveRuns <> 100000 THEN UPDATE SET MaxActiveRuns = 100000
WHEN NOT MATCHED THEN INSERT (TenantId, MaxActiveRuns, MaxTokensPerDay, MaxCredentialLeasesPerHour, MaxQueueTriggerConcurrency)
    VALUES (s.TenantId, CASE WHEN s.TenantId = '33333333-3333-3333-3333-000000000001' THEN 100000 ELSE 50 END, 5000000, 500, 5);
-- Test Main's run quota is 100000, not 50: runs the Gateway starts in the test host never complete (no worker runs there), so they pile up in Test Main and a
-- limit of 50 would make every run-start test fail once enough leftovers exist. Quota and limit tests run in Test Settings (and Isolation) under their lock, and
-- the reset section below still restores those two tenants to 50 / 5000000 / 500 / 5.

MERGE tenancy.Users WITH (HOLDLOCK) AS t
USING @Users s ON t.UserId = s.UserId
WHEN NOT MATCHED THEN INSERT (UserId, Email, IdentityProviderSubject, DisplayName, CreatedAt)
    VALUES (s.UserId, N'fixed-' + s.Slug + N'@test.agentplatform.local', N'fixed-test-' + s.Slug, s.DisplayName, SYSUTCDATETIME())
WHEN MATCHED AND t.DisplayName <> s.DisplayName THEN UPDATE SET DisplayName = s.DisplayName;

MERGE tenancy.TenantUsers WITH (HOLDLOCK) AS t
USING (SELECT TenantId, UserId FROM @Users WHERE TenantId IS NOT NULL) s ON t.TenantId = s.TenantId AND t.UserId = s.UserId
WHEN NOT MATCHED THEN INSERT (TenantId, UserId, JoinedAt) VALUES (s.TenantId, s.UserId, SYSUTCDATETIME());

MERGE tenancy.TenantUserRoles WITH (HOLDLOCK) AS t
USING (SELECT ur.TenantId, ur.UserId, r.RoleId FROM @UserRoles ur JOIN tenancy.Roles r ON r.Name = ur.Persona) s
    ON t.TenantId = s.TenantId AND t.UserId = s.UserId AND t.RoleId = s.RoleId
WHEN NOT MATCHED THEN INSERT (TenantId, UserId, RoleId) VALUES (s.TenantId, s.UserId, s.RoleId);

MERGE tenancy.ServiceAccounts WITH (HOLDLOCK) AS t
USING @Accounts s ON t.ServiceAccountId = s.ServiceAccountId
WHEN NOT MATCHED THEN INSERT (ServiceAccountId, ClientId, DisplayName, IsActive, CreatedAt) VALUES (s.ServiceAccountId, s.ClientId, s.DisplayName, s.IsActive, SYSUTCDATETIME())
WHEN MATCHED AND (t.IsActive <> s.IsActive OR t.DisplayName <> s.DisplayName) THEN UPDATE SET IsActive = s.IsActive, DisplayName = s.DisplayName;

DELETE p FROM tenancy.ServiceAccountPermissions p
WHERE p.ServiceAccountId IN (SELECT ServiceAccountId FROM @Accounts)
  AND NOT EXISTS (SELECT 1 FROM @AccountPermissions a WHERE a.ServiceAccountId = p.ServiceAccountId AND a.PermissionCode = p.PermissionCode);
MERGE tenancy.ServiceAccountPermissions WITH (HOLDLOCK) AS t
USING @AccountPermissions s ON t.ServiceAccountId = s.ServiceAccountId AND t.PermissionCode = s.PermissionCode
WHEN NOT MATCHED THEN INSERT (ServiceAccountId, PermissionCode) VALUES (s.ServiceAccountId, s.PermissionCode);
COMMIT;

-- @@SECTION reset
-- Parameter: @TenantId (Test Settings or Test Isolation only; C# refuses any other tenant).
-- Steps:
-- 1. Remove the projects (and their memberships) of the tenant that a test left behind, each in its own transaction with TRY/CATCH: a project a guard trigger or a child
--    row refuses stays (and the sweep or dev-cleanup-test-data.ps1 deals with it later), so one stuck project cannot wedge every serialized test.
-- 2. Restore the quota row and the tenant name, remove the tenant's LLM tenant settings row, its tenant agent settings row (agents.TenantAgentSettings), its
--    provider keys, its LLM routes and its connection test requests (no row means the defaults).
-- 3. Restore the fixed users of this tenant (display name) and make their memberships and persona grants exactly the fixed set; remove any other persona grant
--    or membership in the tenant. Memberships are restored BEFORE the persona grants (a grant needs its membership: a test that deleted one would otherwise wedge the reset).
DELETE FROM llm.ProjectProviderKeys WHERE TenantId = @TenantId;
DELETE FROM llm.TenantProviderKeys WHERE TenantId = @TenantId;
DELETE e FROM llm.RouteChainEntries e JOIN llm.Routes r ON r.RouteId = e.RouteId WHERE r.TenantId = @TenantId;
DELETE FROM llm.Routes WHERE TenantId = @TenantId;
DELETE FROM connectors.ConnectionTests WHERE TenantId = @TenantId; -- the per-tenant limit is 10 test requests a minute, which back-to-back tests of a serialized tenant would otherwise reach
SET XACT_ABORT OFF;
-- Fast path first: one set-based delete of the projects no published tool or agent is scoped to (a test may have made thousands of them, and a transaction per project would take minutes).
DECLARE @ResetPinned TABLE (ProjectId UNIQUEIDENTIFIER NOT NULL PRIMARY KEY);
INSERT @ResetPinned SELECT DISTINCT ProjectId FROM agents.Tools WHERE ProjectId IS NOT NULL AND TenantId = @TenantId;
INSERT @ResetPinned SELECT DISTINCT a.ProjectId FROM agents.Agents a WHERE a.ProjectId IS NOT NULL AND a.TenantId = @TenantId AND NOT EXISTS (SELECT 1 FROM @ResetPinned x WHERE x.ProjectId = a.ProjectId);
BEGIN TRY
    BEGIN TRAN;
    DELETE pm FROM projects.ProjectMembers pm WHERE pm.TenantId = @TenantId AND pm.ProjectId NOT IN (SELECT ProjectId FROM @ResetPinned);
    DELETE p FROM projects.Projects p WHERE p.TenantId = @TenantId AND p.ProjectId NOT IN (SELECT ProjectId FROM @ResetPinned);
    COMMIT;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK;
END CATCH;
-- Then what is left, one project per transaction, so one project that something still refers to cannot keep the others from going.
DECLARE @ResetProjectId UNIQUEIDENTIFIER;
DECLARE ResetProjects CURSOR LOCAL FAST_FORWARD FOR SELECT ProjectId FROM projects.Projects WHERE TenantId = @TenantId;
OPEN ResetProjects;
FETCH NEXT FROM ResetProjects INTO @ResetProjectId;
WHILE @@FETCH_STATUS = 0
BEGIN
    -- A project that something immutable still refers to (a published tool or agent scoped to it, or another row the fast path refused) stays.
    BEGIN TRY
        BEGIN TRAN;
        DELETE pm FROM projects.ProjectMembers pm WHERE pm.ProjectId = @ResetProjectId;
        DELETE p FROM projects.Projects p WHERE p.ProjectId = @ResetProjectId;
        COMMIT;
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT > 0 ROLLBACK;
    END CATCH;
    FETCH NEXT FROM ResetProjects INTO @ResetProjectId;
END;
CLOSE ResetProjects;
DEALLOCATE ResetProjects;
SET XACT_ABORT ON;
BEGIN TRAN;

UPDATE t SET Name = s.Name FROM tenancy.Tenants t JOIN @Tenants s ON s.TenantId = t.TenantId WHERE t.TenantId = @TenantId AND t.Name <> s.Name;
MERGE tenancy.TenantQuotas WITH (HOLDLOCK) AS q
USING (SELECT @TenantId AS TenantId) s ON q.TenantId = s.TenantId
WHEN MATCHED THEN UPDATE SET MaxActiveRuns = 50, MaxTokensPerDay = 5000000, MaxCredentialLeasesPerHour = 500, MaxQueueTriggerConcurrency = 5
WHEN NOT MATCHED THEN INSERT (TenantId, MaxActiveRuns, MaxTokensPerDay, MaxCredentialLeasesPerHour, MaxQueueTriggerConcurrency) VALUES (s.TenantId, 50, 5000000, 500, 5);
DELETE FROM llm.TenantSettings WHERE TenantId = @TenantId;
DELETE FROM agents.TenantAgentSettings WHERE TenantId = @TenantId;
DELETE FROM tenancy.TenantApprovalSettings WHERE TenantId = @TenantId; -- build-simple-approvals: no row means "Require a second person" is ON (the default), so a test that left it off cannot leak into the next one

UPDATE t SET DisplayName = s.DisplayName FROM tenancy.Users t JOIN @Users s ON s.UserId = t.UserId WHERE s.TenantId = @TenantId AND t.DisplayName <> s.DisplayName;

DELETE t FROM tenancy.TenantUserRoles t
WHERE t.TenantId = @TenantId
  AND NOT EXISTS (SELECT 1 FROM @UserRoles ur JOIN tenancy.Roles r ON r.Name = ur.Persona
                  WHERE ur.TenantId = t.TenantId AND ur.UserId = t.UserId AND r.RoleId = t.RoleId);
DELETE t FROM tenancy.TenantUsers t
WHERE t.TenantId = @TenantId AND NOT EXISTS (SELECT 1 FROM @Users u WHERE u.TenantId = t.TenantId AND u.UserId = t.UserId);
INSERT tenancy.TenantUsers (TenantId, UserId, JoinedAt)
SELECT u.TenantId, u.UserId, SYSUTCDATETIME() FROM @Users u
WHERE u.TenantId = @TenantId AND NOT EXISTS (SELECT 1 FROM tenancy.TenantUsers t WHERE t.TenantId = u.TenantId AND t.UserId = u.UserId);

INSERT tenancy.TenantUserRoles (TenantId, UserId, RoleId)
SELECT ur.TenantId, ur.UserId, r.RoleId FROM @UserRoles ur JOIN tenancy.Roles r ON r.Name = ur.Persona
WHERE ur.TenantId = @TenantId
  AND NOT EXISTS (SELECT 1 FROM tenancy.TenantUserRoles t WHERE t.TenantId = ur.TenantId AND t.UserId = ur.UserId AND t.RoleId = r.RoleId);
COMMIT;

-- @@SECTION sweep-list
-- Lists the test-prefixed projects older than 1 hour in the three test tenants. The prefix is "tst-" (FixedTestData.UniqueName). The caller deletes each one in its own
-- transaction so one project a guard trigger or a child row refuses does not stop the rest.
SELECT p.ProjectId
FROM projects.Projects p
WHERE p.TenantId IN (SELECT TenantId FROM @Tenants)
  AND p.Name LIKE N'tst-%'
  AND p.CreatedAt < DATEADD(HOUR, -1, SYSUTCDATETIME());
