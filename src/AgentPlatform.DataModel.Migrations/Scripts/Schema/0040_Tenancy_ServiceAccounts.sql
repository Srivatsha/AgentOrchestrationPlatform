-- File: 0040_Tenancy_ServiceAccounts.sql
-- build-platform-api-consolidation (Tier 10), component-technical-specification.md section 20 and section 18.
-- Service principals: registered machine callers and the service permission sets that decide what each may do.
-- Owner decision 2026-11-12: callers are told apart by principal kind (user or service) and segregated by
-- permission sets, and personas stay the only authorization authority for PEOPLE.
--
-- Objects created (all in schema tenancy, so app_role already covers them through the schema-wide grant in
-- 0011_SecurityGrants_AppRole.sql; no new grant script is needed)
--   tenancy.ServiceAccounts            One row per registered service caller. ClientId is what the validated
--                                      service token's client id / subject maps to (for example 'agent-runner').
--                                      Platform-level on purpose: a Runner serves every tenant, so there is no
--                                      TenantId column. The acting tenant travels per call and is checked against
--                                      the resource (spec section 20).
--   tenancy.ServicePermissions         The catalogue of service permission codes. SEPARATE from
--                                      tenancy.Permissions, and every code starts with 'svc.' (CK_ServicePermissions_Prefix).
--   tenancy.ServiceAccountPermissions  Which service account holds which service permission (composite PK).
--
-- Why a separate catalogue is the structural guarantee (not a convention)
--   * A user can never hold a service permission: user personas reference tenancy.Permissions
--     (tenancy.RolePermissions.PermissionId), and no foreign key reaches tenancy.ServicePermissions.
--   * A service account can never hold a persona: it is not a tenancy.Users row, so tenancy.TenantUserRoles
--     (UserId FK to tenancy.Users) cannot reference it.
--   * No code may exist in both catalogues. A CHECK cannot span tables, so this is guaranteed by the 'svc.' prefix
--     rule here plus the prefix rule in practice for tenancy.Permissions (none starts with 'svc.'), and it is
--     asserted by tests/AgentPlatform.IdentityAccess.Tests (ServiceAccountsMigrationTests).
--
-- Seed (least privilege; idempotent; in the Schema folder, not DevSeed, because production needs it too)
--   Fixed GUIDs so code and tests can reference the accounts:
--     agent-runner       3F0A7C10-0000-4000-8000-000000000001
--     trigger-scheduler  3F0A7C10-0000-4000-8000-000000000002
--   agent-runner:      svc.approval-tasks.create, svc.approval-tasks.cancel-for-run
--                      (the only Runner-to-API HTTP calls that exist today are POST /api/v1/approval-tasks and
--                      POST /api/v1/approval-tasks/cancel-for-run in HttpApprovalTaskServiceClient; no Runner call
--                      raises run events over HTTP, so svc.run-events.raise is NOT seeded. Add it with the call.)
--   trigger-scheduler: svc.runs.start-for-trigger
--
-- Approvals SQL login (task hub write path): NOTHING CHANGES IN THIS MIGRATION. The repository defines no SQL
-- logins; the only database principals created are app_role and app_user (0011), and services connect with a
-- role derived from app_role. This migration grants nothing to any login and creates no login. The requirement
-- in docs/network-isolation-design.md ("Run operations: the Approvals API paths", item 3) stays open for the
-- deployment work: the merged Platform API's login must be able to raise events on existing dt-schema instances
-- and nothing else in the task hub, plus the hitl tables and the tenancy/execution reads. The new tenancy tables
-- are readable by that login through the existing tenancy schema grant; service permissions are only ever
-- read, never written, by the host.
-- Each statement is guarded so the script is safe to run again.

IF OBJECT_ID('tenancy.ServiceAccounts') IS NULL
BEGIN
    CREATE TABLE tenancy.ServiceAccounts (
        ServiceAccountId UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_ServiceAccounts PRIMARY KEY,
        ClientId         NVARCHAR(128)    NOT NULL,
        DisplayName      NVARCHAR(200)    NOT NULL,
        IsActive         BIT              NOT NULL CONSTRAINT DF_ServiceAccounts_IsActive DEFAULT 1,
        CreatedAt        DATETIME2        NOT NULL CONSTRAINT DF_ServiceAccounts_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_ServiceAccounts_ClientId UNIQUE (ClientId)
    );
END
GO

IF OBJECT_ID('tenancy.ServicePermissions') IS NULL
BEGIN
    CREATE TABLE tenancy.ServicePermissions (
        PermissionCode NVARCHAR(100) NOT NULL CONSTRAINT PK_ServicePermissions PRIMARY KEY,
        Description    NVARCHAR(400) NOT NULL,
        CONSTRAINT CK_ServicePermissions_Prefix CHECK (PermissionCode LIKE 'svc.%')
    );
END
GO

IF OBJECT_ID('tenancy.ServiceAccountPermissions') IS NULL
BEGIN
    CREATE TABLE tenancy.ServiceAccountPermissions (
        ServiceAccountId UNIQUEIDENTIFIER NOT NULL
            CONSTRAINT FK_ServiceAccountPermissions_Account REFERENCES tenancy.ServiceAccounts(ServiceAccountId),
        PermissionCode   NVARCHAR(100)    NOT NULL
            CONSTRAINT FK_ServiceAccountPermissions_Permission REFERENCES tenancy.ServicePermissions(PermissionCode),
        CONSTRAINT PK_ServiceAccountPermissions PRIMARY KEY (ServiceAccountId, PermissionCode)
    );
    -- Reverse lookup (who holds a code); the PK already serves account -> codes, which is the hot path.
    CREATE INDEX IX_ServiceAccountPermissions_Permission ON tenancy.ServiceAccountPermissions (PermissionCode);
END
GO

INSERT INTO tenancy.ServicePermissions (PermissionCode, Description)
SELECT v.PermissionCode, v.Description
FROM (VALUES
    (N'svc.approval-tasks.create',       N'Create an approval task when a run reaches an approval node (Runner).'),
    (N'svc.approval-tasks.cancel-for-run', N'Close the pending approval tasks of a cancelled run (Runner).'),
    (N'svc.runs.start-for-trigger',      N'Start a run for a trigger''s own workflow only (trigger scheduler).')
) AS v(PermissionCode, Description)
WHERE NOT EXISTS (SELECT 1 FROM tenancy.ServicePermissions p WHERE p.PermissionCode = v.PermissionCode);
GO

INSERT INTO tenancy.ServiceAccounts (ServiceAccountId, ClientId, DisplayName)
SELECT v.Id, v.ClientId, v.DisplayName
FROM (VALUES
    (CONVERT(UNIQUEIDENTIFIER, '3F0A7C10-0000-4000-8000-000000000001'), N'agent-runner',      N'Agent Runner Worker'),
    (CONVERT(UNIQUEIDENTIFIER, '3F0A7C10-0000-4000-8000-000000000002'), N'trigger-scheduler', N'Trigger scheduler')
) AS v(Id, ClientId, DisplayName)
WHERE NOT EXISTS (SELECT 1 FROM tenancy.ServiceAccounts a WHERE a.ClientId = v.ClientId);
GO

INSERT INTO tenancy.ServiceAccountPermissions (ServiceAccountId, PermissionCode)
SELECT a.ServiceAccountId, v.PermissionCode
FROM (VALUES
    (N'agent-runner',      N'svc.approval-tasks.create'),
    (N'agent-runner',      N'svc.approval-tasks.cancel-for-run'),
    (N'trigger-scheduler', N'svc.runs.start-for-trigger')
) AS v(ClientId, PermissionCode)
JOIN tenancy.ServiceAccounts a ON a.ClientId = v.ClientId
WHERE NOT EXISTS (SELECT 1 FROM tenancy.ServiceAccountPermissions x
                  WHERE x.ServiceAccountId = a.ServiceAccountId AND x.PermissionCode = v.PermissionCode);
GO
