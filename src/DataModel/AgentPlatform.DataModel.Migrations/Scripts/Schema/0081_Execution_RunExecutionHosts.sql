-- File: 0081_Execution_RunExecutionHosts.sql
-- build-run-origin (owner 2026-11-29/30; ADR 0005 section 3.3): where a run executed. One row when a run starts and one after each wait resumes (approval, timer),
-- written by the Runner that picked the work up. Additive only: one new table.
--
-- WHAT THIS ADDS
--   execution.RunExecutionHosts   (RunId, Sequence) primary key. Sequence is 1 for the start, then 2, 3 ... for each resume, assigned by the orchestration in history order, so
--       a replayed or retried activity finds its row and writes nothing twice.
--       RunnerId      the Runner's stable ID (configuration AgentRunner:RunnerId, else generated once and persisted under the Runner data folder).
--       MachineName   the machine the Runner process runs on.
--       RunAsAccount  the OS account the Runner runs as (DOMAIN\user). Names only: never a password, token or key.
--       Reason        Start | Resume.
--       WaitKind      for a Resume, Approval | Timer; NULL for a Start (this is the "after" shown on the run details).
--       RecordedAt    when the Runner wrote the row.
--       TenantId      the run's tenant; reads always filter on it.
--   RunId has a foreign key to execution.RunHistory with ON DELETE CASCADE: the rows belong to the run and go with it. Runs started before this build have no rows, and the read model
--   then shows no host data for them.
--
-- GRANTS: app_role already holds the schema-wide execution grant (0011). The rows are append-only evidence, so app_role is denied UPDATE; the Platform API (platform_api_restrictions)
-- only reads them, so it is denied INSERT, UPDATE and DELETE. The Runner inserts.
-- NORMALISATION: one row per (run, recorded moment); every attribute depends on the whole key. TenantId repeats the run's tenant for tenant-scoped reads without a join.
-- Idempotent: table and index guards. DENY statements are conditional on the principals existing.
-- REVERSE: DROP TABLE execution.RunExecutionHosts.

SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'execution.RunExecutionHosts') IS NULL
BEGIN
    CREATE TABLE execution.RunExecutionHosts (
        RunId        UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_RunExecutionHosts_Run REFERENCES execution.RunHistory (RunId) ON DELETE CASCADE,
        Sequence     INT              NOT NULL,
        TenantId     UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_RunExecutionHosts_Tenant REFERENCES tenancy.Tenants (TenantId),
        RunnerId     NVARCHAR(64)     NOT NULL,
        MachineName  NVARCHAR(256)    NOT NULL,
        RunAsAccount NVARCHAR(512)    NOT NULL,
        Reason       NVARCHAR(10)     NOT NULL,
        WaitKind     NVARCHAR(10)     NULL,
        RecordedAt   DATETIME2        NOT NULL CONSTRAINT DF_RunExecutionHosts_RecordedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_RunExecutionHosts PRIMARY KEY (RunId, Sequence),
        CONSTRAINT CK_RunExecutionHosts_Sequence CHECK (Sequence >= 1),
        CONSTRAINT CK_RunExecutionHosts_Reason CHECK (
            (Reason = N'Start' AND WaitKind IS NULL) OR (Reason = N'Resume' AND WaitKind IS NOT NULL AND WaitKind IN (N'Approval', N'Timer')))
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RunExecutionHosts_Tenant_Run' AND object_id = OBJECT_ID(N'execution.RunExecutionHosts'))
    CREATE INDEX IX_RunExecutionHosts_Tenant_Run ON execution.RunExecutionHosts (TenantId, RunId);
GO

IF DATABASE_PRINCIPAL_ID(N'app_role') IS NOT NULL
BEGIN
    DENY UPDATE ON execution.RunExecutionHosts TO app_role;
END
GO

IF DATABASE_PRINCIPAL_ID(N'platform_api_restrictions') IS NOT NULL
BEGIN
    DENY INSERT, UPDATE, DELETE ON execution.RunExecutionHosts TO platform_api_restrictions;
END
GO
