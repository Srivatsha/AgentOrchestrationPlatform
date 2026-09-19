-- File: 0002_Tenancy.sql
-- The tenancy schema (data-model-specification.md §4.1): tenants, global user
-- identities, per-tenant membership/role assignment, and quotas. Runs second
-- because registry/execution/security/knowledge/observability all FK into
-- tenancy.Tenants and/or tenancy.Users.

CREATE TABLE tenancy.Tenants (
    TenantId             UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    Name                 NVARCHAR(200) NOT NULL,
    DataResidencyRegion  NVARCHAR(50)  NOT NULL,
    CreatedAt            DATETIME2     NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_Tenants_Name UNIQUE (Name)
);

-- Users are global identities; membership is per-tenant (many-to-many).
CREATE TABLE tenancy.Users (
    UserId                   UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    Email                    NVARCHAR(256) NOT NULL,
    IdentityProviderSubject  NVARCHAR(256) NOT NULL,
    DisplayName              NVARCHAR(200) NOT NULL,
    CreatedAt                DATETIME2     NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_Users_Email UNIQUE (Email),
    CONSTRAINT UQ_Users_IdpSubject UNIQUE (IdentityProviderSubject)
);

CREATE TABLE tenancy.TenantUsers (
    TenantId  UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    UserId    UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    JoinedAt  DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (TenantId, UserId)
);

-- Seed rows: Viewer, Author, Approver, Admin (per data-model-specification.md §4.1 comment).
CREATE TABLE tenancy.Roles (
    RoleId  UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    Name    NVARCHAR(50) NOT NULL,
    CONSTRAINT UQ_Roles_Name UNIQUE (Name)
);
INSERT INTO tenancy.Roles (Name) VALUES ('Viewer'), ('Author'), ('Approver'), ('Admin');

-- A user's role is scoped per tenant: Admin in tenant A can be Viewer in tenant B.
CREATE TABLE tenancy.TenantUserRoles (
    TenantId  UNIQUEIDENTIFIER NOT NULL,
    UserId    UNIQUEIDENTIFIER NOT NULL,
    RoleId    UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Roles(RoleId),
    PRIMARY KEY (TenantId, UserId, RoleId),
    FOREIGN KEY (TenantId, UserId) REFERENCES tenancy.TenantUsers(TenantId, UserId)
);

CREATE TABLE tenancy.TenantQuotas (
    TenantId                    UNIQUEIDENTIFIER PRIMARY KEY REFERENCES tenancy.Tenants(TenantId),
    MaxActiveRuns               INT     NOT NULL DEFAULT 50,
    MaxTokensPerDay             BIGINT  NOT NULL DEFAULT 5000000,
    MaxCredentialLeasesPerHour  INT     NOT NULL DEFAULT 500
);
GO
