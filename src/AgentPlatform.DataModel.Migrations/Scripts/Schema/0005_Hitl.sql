-- File: 0005_Hitl.sql
-- The hitl schema (data-model-specification.md §4.4): approval tasks raised by
-- a run, their notification fan-out, and SLA escalation. Runs after execution
-- (ApprovalTasks FKs into execution.RunHistory) and tenancy (ResolvedBy/
-- EscalatedTo FK into tenancy.Users).

CREATE TABLE hitl.ApprovalTasks (
    ApprovalTaskId  UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    RunId           UNIQUEIDENTIFIER NOT NULL REFERENCES execution.RunHistory(RunId),
    NodeId          NVARCHAR(100) NOT NULL,
    Status          NVARCHAR(20) NOT NULL REFERENCES ref.ApprovalStatusCodes(StatusCode),
    AssigneeRule    NVARCHAR(200) NOT NULL,
    SlaDeadline     DATETIME2 NOT NULL,
    ResolvedBy      UNIQUEIDENTIFIER NULL REFERENCES tenancy.Users(UserId),
    Decision        NVARCHAR(20) NULL CHECK (Decision IN ('Approved', 'Rejected')),
    Comment         NVARCHAR(1000) NULL,
    ResolvedAt      DATETIME2 NULL,
    CreatedAt       DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    INDEX IX_ApprovalTasks_Run (RunId),
    INDEX IX_ApprovalTasks_Pending (Status, SlaDeadline) WHERE Status = 'Pending'
);

-- 1:many off ApprovalTasks - a task can be notified, re-notified, and escalated.
CREATE TABLE hitl.NotificationLog (
    NotificationId   UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    ApprovalTaskId   UNIQUEIDENTIFIER NOT NULL REFERENCES hitl.ApprovalTasks(ApprovalTaskId),
    Channel          NVARCHAR(30) NOT NULL, -- 'Email' | 'Teams' | 'Slack'
    SentTo           NVARCHAR(256) NOT NULL,
    SentAt           DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    DeliveryStatus   NVARCHAR(20) NOT NULL,
    INDEX IX_NotificationLog_Task (ApprovalTaskId)
);

CREATE TABLE hitl.SlaEscalations (
    EscalationId    UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    ApprovalTaskId  UNIQUEIDENTIFIER NOT NULL REFERENCES hitl.ApprovalTasks(ApprovalTaskId),
    EscalatedTo     UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Users(UserId),
    EscalatedAt     DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    Reason          NVARCHAR(200) NOT NULL
);
GO
