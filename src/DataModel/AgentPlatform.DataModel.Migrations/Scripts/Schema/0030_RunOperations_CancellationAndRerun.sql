-- File: 0030_RunOperations_CancellationAndRerun.sql
-- build-run-operations (Tier 5.5), component-technical-specification.md section 22. Additive only.
-- Numbering: master owns 0027 (workflow soft delete), 0028 (promotion review) and 0029 (allowed
-- credential scopes); this chunk starts at 0030.
--
--   1. execution.RunCancellationRequests - one row per run whose cancellation was requested. The row
--      is the durable "Cancellation requested" fact the Console shows on a Running or Paused run
--      (there is deliberately no ninth run status). The PRIMARY KEY on RunId is what makes a repeat
--      request a no-op.
--   2. execution.RunHistory.RerunOfRunId - links a re-run to the run it was started from.
--   3. ref.ApprovalStatusCodes 'Cancelled' - a task closed because its run was cancelled is neither
--      approved nor rejected.
--   4. tenancy.Permissions 'runs.cancel', granted to Admin, Project Owner and Author, so
--      build-identity-provider can move the CanCancelRun policy onto IPermissionChecker.

CREATE TABLE execution.RunCancellationRequests (
    RunId        UNIQUEIDENTIFIER NOT NULL
                 CONSTRAINT PK_RunCancellationRequests PRIMARY KEY
                 CONSTRAINT FK_RunCancellationRequests_RunHistory REFERENCES execution.RunHistory(RunId),
    RequestedBy  UNIQUEIDENTIFIER NOT NULL
                 CONSTRAINT FK_RunCancellationRequests_Users REFERENCES tenancy.Users(UserId),
    RequestedAt  DATETIME2        NOT NULL CONSTRAINT DF_RunCancellationRequests_RequestedAt DEFAULT SYSUTCDATETIME(),
    Reason       NVARCHAR(500)    NULL
);
GO

ALTER TABLE execution.RunHistory
    ADD RerunOfRunId UNIQUEIDENTIFIER NULL
        CONSTRAINT FK_RunHistory_RerunOfRunId REFERENCES execution.RunHistory(RunId);
GO

-- A plain (unfiltered) index on purpose: a filtered index would force every client that writes to
-- execution.RunHistory to run with QUOTED_IDENTIFIER ON, which sqlcmd and ODBC do not by default.
CREATE INDEX IX_RunHistory_RerunOfRunId ON execution.RunHistory (RerunOfRunId);
GO

INSERT INTO ref.ApprovalStatusCodes (StatusCode, Description)
SELECT 'Cancelled', 'Closed because its run was cancelled'
WHERE NOT EXISTS (SELECT 1 FROM ref.ApprovalStatusCodes WHERE StatusCode = 'Cancelled');
GO

INSERT INTO tenancy.Permissions (Code)
SELECT 'runs.cancel' WHERE NOT EXISTS (SELECT 1 FROM tenancy.Permissions WHERE Code = 'runs.cancel');
GO

INSERT INTO tenancy.RolePermissions (RoleId, PermissionId)
SELECT r.RoleId, p.PermissionId
FROM tenancy.Roles r
CROSS JOIN tenancy.Permissions p
WHERE p.Code = 'runs.cancel'
  AND r.Name IN ('Admin', 'Project Owner', 'Author')
  AND NOT EXISTS (SELECT 1 FROM tenancy.RolePermissions rp WHERE rp.RoleId = r.RoleId AND rp.PermissionId = p.PermissionId);
GO
