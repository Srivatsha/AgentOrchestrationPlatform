-- File: 0006_Security.sql
-- The security schema (data-model-specification.md §4.5): the insert-only
-- Credential Broker audit log and the session-recording pointer index. Runs
-- after execution (both tables FK into execution.RunHistory).
--
-- Note: the UPDATE/DELETE deny grant on CredentialAuditLog required by §6 is
-- applied in 0011_SecurityGrants_AppRole.sql, once the application role exists.

-- Insert-only. No application role holds UPDATE/DELETE grants on this table (see §6).
CREATE TABLE security.CredentialAuditLog (
    AuditId      UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    RunId        UNIQUEIDENTIFIER NOT NULL REFERENCES execution.RunHistory(RunId),
    TargetType   NVARCHAR(50) NOT NULL,
    ScopeName    NVARCHAR(100) NOT NULL,
    Decision     NVARCHAR(10) NOT NULL REFERENCES ref.CredentialDecisionCodes(DecisionCode),
    Reason       NVARCHAR(200) NULL,
    IssuedAt     DATETIME2 NULL,
    ExpiresAt    DATETIME2 NULL,
    RevokedAt    DATETIME2 NULL,
    INDEX IX_CredentialAuditLog_Run (RunId)
);

-- Pointer only - the recording bytes live in the Object Store.
CREATE TABLE security.SessionRecordingIndex (
    SessionRecordingId  UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    RunId               UNIQUEIDENTIFIER NOT NULL REFERENCES execution.RunHistory(RunId),
    NodeId              NVARCHAR(100) NOT NULL,
    TargetType          NVARCHAR(50) NOT NULL,
    StoragePath         NVARCHAR(500) NOT NULL,
    StartedAt           DATETIME2 NOT NULL,
    EndedAt             DATETIME2 NULL,
    INDEX IX_SessionRecordingIndex_Run (RunId)
);
GO
