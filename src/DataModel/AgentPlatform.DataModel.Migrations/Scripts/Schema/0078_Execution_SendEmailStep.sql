-- File: 0078_Execution_SendEmailStep.sql
-- build-send-email-step (queue step 14, owner 2026-11-29): the "Send email" workflow step. Additive only: new columns with defaults, one new table, no trigger, no change to an existing constraint.
--
-- WHAT THIS ADDS
--   connectors.MailboxConnectionDetails (the revision's mailbox details, hashed and approved with the revision, so a change is a new Pending revision a second person approves):
--       SendEnabled     BIT NOT NULL DEFAULT 0   "This connection can send email".
--       SmtpServer      NVARCHAR(253) NULL       the SMTP server name; the SMTP host:port is the one destination the Broker issues the send login for.
--       SmtpPort        INT NULL                 587 (STARTTLS), 465 (TLS) or another port; 25 with no security is accepted only in Development (checked in code, which knows the environment).
--       SmtpSecurity    NVARCHAR(20) NULL        startTls, implicitTls or none.
--       SendAsAddress   NVARCHAR(320) NULL       the From address ("Send as").
--       CK_MailboxConnectionDetails_Send         SendEnabled = 1 needs all four values; SendEnabled = 0 needs none.
--   connectors.ProjectConnectionLinkRevisions.AllowSend BIT NOT NULL DEFAULT 0   the link's separate "Send email" permission next to reading. A change of it is a new Pending revision
--       (ChangeKind ChangeData or ChangeLoginAndData) approved through the existing link approval path; the column of an existing revision is immutable (DENY UPDATE, as DataScope).
--   execution.EmailSends     the send-once record of the step, keyed by (RunId, NodeId, VisitCount): the row is CLAIMED (Status Sending) before anything is sent and completed after, so an activity
--       re-run after a crash or a replay finds the row and returns the recorded outcome instead of sending again. NodeVisitCount is deterministic and unique per execution of a node
--       (it also separates For Each iterations). ResultJson holds the step output exactly as returned (never a login, a password or a token).
--
-- NORMALISATION: the SMTP destination is an attribute of the connection revision (one row per revision, like the IMAP server). AllowSend is an attribute of the link revision. EmailSends is
-- one row per send attempt of a node execution; LinkId and LinkRevisionId are foreign-key-free copies for the audit trail (the link may be removed later), like the Broker's lease record.
-- Idempotent: column and table guards. DENY statements are conditional on the principals existing.
-- REVERSE: DROP TABLE execution.EmailSends; ALTER TABLE connectors.ProjectConnectionLinkRevisions DROP COLUMN AllowSend (and its default); drop CK_MailboxConnectionDetails_Send and the five
--          MailboxConnectionDetails columns (and the SendEnabled default).

SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH(N'connectors.MailboxConnectionDetails', N'SendEnabled') IS NULL
    ALTER TABLE connectors.MailboxConnectionDetails ADD SendEnabled BIT NOT NULL CONSTRAINT DF_MailboxConnectionDetails_SendEnabled DEFAULT 0;
GO

IF COL_LENGTH(N'connectors.MailboxConnectionDetails', N'SmtpServer') IS NULL
    ALTER TABLE connectors.MailboxConnectionDetails ADD SmtpServer NVARCHAR(253) NULL;
GO

IF COL_LENGTH(N'connectors.MailboxConnectionDetails', N'SmtpPort') IS NULL
    ALTER TABLE connectors.MailboxConnectionDetails ADD SmtpPort INT NULL;
GO

IF COL_LENGTH(N'connectors.MailboxConnectionDetails', N'SmtpSecurity') IS NULL
    ALTER TABLE connectors.MailboxConnectionDetails ADD SmtpSecurity NVARCHAR(20) NULL;
GO

IF COL_LENGTH(N'connectors.MailboxConnectionDetails', N'SendAsAddress') IS NULL
    ALTER TABLE connectors.MailboxConnectionDetails ADD SendAsAddress NVARCHAR(320) NULL;
GO

IF OBJECT_ID(N'connectors.CK_MailboxConnectionDetails_Send', N'C') IS NULL
    ALTER TABLE connectors.MailboxConnectionDetails ADD CONSTRAINT CK_MailboxConnectionDetails_Send CHECK (
        (SendEnabled = 0 AND SmtpServer IS NULL AND SmtpPort IS NULL AND SmtpSecurity IS NULL AND SendAsAddress IS NULL)
     OR (SendEnabled = 1 AND SmtpServer IS NOT NULL AND LEN(SmtpServer) BETWEEN 1 AND 253 AND SmtpPort BETWEEN 1 AND 65535
         AND SmtpSecurity IN (N'startTls', N'implicitTls', N'none') AND SendAsAddress IS NOT NULL AND LEN(SendAsAddress) BETWEEN 3 AND 320));
GO

IF COL_LENGTH(N'connectors.ProjectConnectionLinkRevisions', N'AllowSend') IS NULL
    ALTER TABLE connectors.ProjectConnectionLinkRevisions ADD AllowSend BIT NOT NULL CONSTRAINT DF_ProjectConnectionLinkRevisions_AllowSend DEFAULT 0;
GO

IF OBJECT_ID(N'execution.EmailSends', N'U') IS NULL
BEGIN
    CREATE TABLE execution.EmailSends (
        SendId         UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_EmailSends PRIMARY KEY CONSTRAINT DF_EmailSends_Id DEFAULT NEWID(),
        TenantId       UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_EmailSends_Tenant REFERENCES tenancy.Tenants (TenantId),
        RunId          UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_EmailSends_Run REFERENCES execution.RunHistory (RunId),
        NodeId         NVARCHAR(100)    NOT NULL,
        VisitCount     INT              NOT NULL,
        ConnectionId   UNIQUEIDENTIFIER NOT NULL,
        LinkId         UNIQUEIDENTIFIER NULL,
        LinkRevisionId UNIQUEIDENTIFIER NULL,
        [Status]       NVARCHAR(20)     NOT NULL CONSTRAINT DF_EmailSends_Status DEFAULT N'Sending',
        MessageId      NVARCHAR(998)    NULL,
        RecipientCount INT              NULL,
        ErrorCode      NVARCHAR(60)     NULL,
        ResultJson     NVARCHAR(MAX)    NULL,
        StartedAt      DATETIME2        NOT NULL CONSTRAINT DF_EmailSends_StartedAt DEFAULT SYSUTCDATETIME(),
        CompletedAt    DATETIME2        NULL,
        CONSTRAINT UQ_EmailSends_Execution UNIQUE (RunId, NodeId, VisitCount),
        CONSTRAINT CK_EmailSends_Status CHECK (
            ([Status] = N'Sending' AND CompletedAt IS NULL)
         OR ([Status] = N'Sent'    AND CompletedAt IS NOT NULL AND MessageId IS NOT NULL AND ResultJson IS NOT NULL)
         OR ([Status] = N'Failed'  AND CompletedAt IS NOT NULL AND ErrorCode IS NOT NULL)),
        CONSTRAINT CK_EmailSends_Json CHECK (ResultJson IS NULL OR ISJSON(ResultJson) = 1)
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_EmailSends_Tenant_Run' AND object_id = OBJECT_ID(N'execution.EmailSends'))
    CREATE INDEX IX_EmailSends_Tenant_Run ON execution.EmailSends (TenantId, RunId);
GO

IF DATABASE_PRINCIPAL_ID(N'app_role') IS NOT NULL
BEGIN
    GRANT SELECT, INSERT, UPDATE ON OBJECT::execution.EmailSends TO app_role;
    DENY DELETE ON execution.EmailSends TO app_role;
    DENY UPDATE ON execution.EmailSends (SendId, TenantId, RunId, NodeId, VisitCount, ConnectionId, LinkId, LinkRevisionId, StartedAt) TO app_role;
    DENY UPDATE ON connectors.ProjectConnectionLinkRevisions (AllowSend) TO app_role;
END
GO

IF DATABASE_PRINCIPAL_ID(N'runner_restrictions') IS NOT NULL
BEGIN
    DENY INSERT, UPDATE, DELETE ON connectors.ProjectConnectionLinkRevisions TO runner_restrictions;
END
GO
