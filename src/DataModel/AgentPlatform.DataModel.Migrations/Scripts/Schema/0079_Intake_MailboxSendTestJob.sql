-- File: 0079_Intake_MailboxSendTestJob.sql
-- build-send-email-step, revision cycle 2: the "Send a test email to me" job on a mailbox connection. Additive only: five nullable snapshot columns on intake.MailboxJobs, the Kind check widened
-- by one value (SendTest) and one new check that ties the snapshot to that kind. No trigger. 0078 is already applied and is NOT edited; this is a new file.
--
-- WHAT THIS ADDS
--   intake.MailboxJobs.SmtpServer, SmtpPort, SmtpSecurity, SendAsAddress   the connection's APPROVED SMTP details copied from the ACTIVE revision when the job is requested (as the IMAP details
--       are copied, EI-R01): the Runner connects, and the Broker decides on, THESE values and never on a request field.
--   intake.MailboxJobs.RecipientAddress   the signed-in user's own email address, read from tenancy.Users by the Platform API when the job is requested (never from the request body). It is
--       the only recipient of a SendTest job.
--   CK_MailboxJobs_Kind     Test, Discover or SendTest.
--   CK_MailboxJobs_SendTest SendTest rows carry all five values; every other kind carries none.
--
-- NORMALISATION: one row per job, as before; the snapshot belongs to the job (the connection's details may change after the request without changing what the job does).
-- Idempotent: column guards; the Kind check is replaced only when its stored definition does not yet name SendTest. Existing rows (Test, Discover) satisfy both checks unchanged.
-- REVERSE: DELETE FROM intake.MailboxJobs WHERE Kind = N'SendTest'; drop CK_MailboxJobs_SendTest; re-create CK_MailboxJobs_Kind with Test and Discover only; drop the five columns.

SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH(N'intake.MailboxJobs', N'SmtpServer') IS NULL
    ALTER TABLE intake.MailboxJobs ADD SmtpServer NVARCHAR(253) NULL;
GO

IF COL_LENGTH(N'intake.MailboxJobs', N'SmtpPort') IS NULL
    ALTER TABLE intake.MailboxJobs ADD SmtpPort INT NULL;
GO

IF COL_LENGTH(N'intake.MailboxJobs', N'SmtpSecurity') IS NULL
    ALTER TABLE intake.MailboxJobs ADD SmtpSecurity NVARCHAR(20) NULL;
GO

IF COL_LENGTH(N'intake.MailboxJobs', N'SendAsAddress') IS NULL
    ALTER TABLE intake.MailboxJobs ADD SendAsAddress NVARCHAR(320) NULL;
GO

IF COL_LENGTH(N'intake.MailboxJobs', N'RecipientAddress') IS NULL
    ALTER TABLE intake.MailboxJobs ADD RecipientAddress NVARCHAR(320) NULL;
GO

IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_MailboxJobs_Kind' AND parent_object_id = OBJECT_ID(N'intake.MailboxJobs') AND definition NOT LIKE N'%SendTest%')
    ALTER TABLE intake.MailboxJobs DROP CONSTRAINT CK_MailboxJobs_Kind;
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_MailboxJobs_Kind' AND parent_object_id = OBJECT_ID(N'intake.MailboxJobs'))
    ALTER TABLE intake.MailboxJobs ADD CONSTRAINT CK_MailboxJobs_Kind CHECK (Kind IN (N'Test', N'Discover', N'SendTest'));
GO

IF OBJECT_ID(N'intake.CK_MailboxJobs_SendTest', N'C') IS NULL
    ALTER TABLE intake.MailboxJobs ADD CONSTRAINT CK_MailboxJobs_SendTest CHECK (
        (Kind = N'SendTest' AND SmtpServer IS NOT NULL AND SmtpPort IS NOT NULL AND SmtpSecurity IS NOT NULL AND SendAsAddress IS NOT NULL AND RecipientAddress IS NOT NULL)
     OR (Kind <> N'SendTest' AND SmtpServer IS NULL AND SmtpPort IS NULL AND SmtpSecurity IS NULL AND SendAsAddress IS NULL AND RecipientAddress IS NULL));
GO
