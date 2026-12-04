-- File: 0086_Agents_AgentsAsTools.sql
-- build-agents-as-tools, Part 1 (queue step 17.1b-1; ADR 0007 sections 3, 5 and 8 and amendment A2). A lead agent version may pin published agent versions it may call, like tools. This script
-- is DATA ONLY: the Kind of an agent version, the pins, the call record, and the depth-limit tenant setting. Nothing reads or writes these rows until the C# half lands.
--
-- OBJECTS (the names the C# builder codes against)
--   ref.AgentKinds                     (KindCode PK NVARCHAR(30), Label, IsAvailable, SortOrder). Seeded Reasoning (available), Deterministic and External (not available). Code keeps only the Reasoning
--                                      runtime plus a startup check that every IsAvailable = 1 row has a runtime (the HasRuntime pattern).
--   agents.AgentVersions.Kind          NVARCHAR(30) NOT NULL, named default 'Reasoning' (existing rows fill from it; DDL, no trigger fires), FK to ref.AgentKinds. Frozen once Published.
--   agents.AgentVersionDelegates       (AgentVersionId, DelegateAgentVersionId) PK, both FK to agents.AgentVersions; CK_AgentVersionDelegates_NoSelfPin; index IX_AgentVersionDelegates_Delegate
--                                      (DelegateAgentVersionId) for "who pins this version". Mirrors agents.AgentVersionTools: no TenantId column (the trigger compares the two agents' tenants).
--   ref.AgentCallStates                (StateCode PK NVARCHAR(20), Label, IsTerminal, IsAvailable, SortOrder). The contract task states (A2A-shaped): submitted, working, input-required, completed,
--                                      failed, canceled, refused (Swyft's own, for gate refusals). IsAvailable = 1 (used NOW) for working, completed, failed, refused; 0 for submitted, input-required, canceled.
--                                      IsTerminal = 1 for completed, failed, canceled, refused. A timed-out call is state failed with RefusalCode TIMED_OUT.
--   execution.RunAgentCalls            one row per agent call in a run, including one ROOT row for the step's top agent (ParentCallId NULL, Depth 0).
--       PK (RunId, NodeId, CallId); RunId FK execution.RunHistory ON DELETE CASCADE (rows go with the run, as execution.RunExecutionHosts); NodeId = the workflow node id (NVARCHAR(100), as
--       execution.NodeExecutionLog); CallId UNIQUEIDENTIFIER; (RunId, NodeId, ParentCallId) FK to (RunId, NodeId, CallId) of the parent row (NULL for the root; NO ACTION);
--       TenantId FK tenancy.Tenants; ProjectId FK projects.Projects (NULL if the run has no project); AgentId FK agents.Agents; AgentVersionId FK agents.AgentVersions; Kind FK ref.AgentKinds;
--       Depth INT 0..3 (0 = the step's own agent; 3 = hard maximum, ADR 0007 section 11.1; Depth = 0 exactly when ParentCallId IS NULL); State FK ref.AgentCallStates;
--       RefusalCode NVARCHAR(50) NULL (upper-case code such as DELEGATION_CYCLE, DELEGATION_DEPTH, NOT_PINNED, AGENT_INPUT_MISMATCH, BUDGET_EXHAUSTED, TIMED_OUT; free text is refused by the CHECK);
--       InputTokens / OutputTokens INT NOT NULL default 0; Cost DECIMAL(10,4) NOT NULL default 0 (US dollars, the same type as observability.CostLedger.CostUsd); StartedAt DATETIME2 NOT NULL;
--       EndedAt DATETIME2 NULL (set exactly when the state is terminal). Indexes: IX_RunAgentCalls_Run (RunId, NodeId) for the run page, IX_RunAgentCalls_Tenant_Agent (TenantId, AgentVersionId).
--       NEVER a column for a prompt, input, output or secret: the content stays in the step's recorded output (size-capped) and in DTF history.
--       PROJECTION: like execution.NodeExecutionLog this is a read projection of what the Runner did; DTF history of the activity remains the source of truth for replay.
--   agents.TenantAgentSettings.MaxDelegationDepth   INT NOT NULL, named default 3, CHECK BETWEEN 1 AND 3 (a tenant may lower the limit, the database refuses a value above the hard maximum 3).
--                                      That table has one optional row per tenant (0038); no row means the code default, which is 3. (Table: agents.TenantAgentSettings, column MaxDelegationDepth.)
--
-- HOW THE RUNNER WRITES RunAgentCalls
--   1. INSERT when a call starts, State = 'working', EndedAt NULL (a refusal before the callee runs is INSERTed once, directly as 'refused' with RefusalCode and EndedAt set).
--   2. UPDATE once to a terminal state (completed / failed / refused) setting State, RefusalCode, InputTokens, OutputTokens, Cost, EndedAt. A conditional update ("... WHERE State = 'working'")
--      is the guard; a working row may also be updated in place (running token totals) without leaving 'working'.
--   3. A terminal row is NEVER updated again: TR_RunAgentCalls_Guard refuses it (50563). The identity columns (run, node, call, parent, tenant, project, agent, version, kind, depth, StartedAt)
--      never change either. DELETE is allowed (cascade from the run; a retried activity attempt may clear its node's rows first and rewrite them). If an attempt does not clear them, it
--      must use the SAME CallId for the same call (derive it deterministically from the node and the call path) so the repeat INSERT is a primary-key conflict to treat as "already written".
--   4. app_role is denied nothing beyond the guard; the Platform API (platform_api_restrictions) is read-only on the table.
--
-- TRIGGERS (THROW 50560 to 50567, free numbers after 50555)
--   agents.TR_AgentVersions_PublishedImmutable   REPLACED (CREATE OR ALTER): the 0085 body verbatim, plus (a) Kind joins the "content cannot change while publishing" check (50322) and
--                                                (b) 50560: every pinned delegate version must be Published before the pinning version is. sp_settriggerorder First is applied again.
--   agents.TR_AgentVersionDelegates_Guard        50561 insert, update or delete on a Published version's delegates (frozen like tool pins); 50562 the two versions belong to agents of different tenants;
--                                                50564 the delegate version is not Published (a draft or missing version cannot be pinned). A self-pin is the CHECK constraint (error 547).
--   execution.TR_RunAgentCalls_Guard             50563 an UPDATE of a row whose state was already terminal, or of an identity column; 50565 a terminal state without EndedAt, or EndedAt on a non-terminal
--                                                state; 50566 the row's TenantId differs from the run's tenant; 50567 a delegated call is not exactly one level below its parent (Depth = parent Depth + 1).
--
-- GRANTS: app_role already holds the schema-wide grants on agents, ref and execution (0011, 0033). Nothing to add except DENYs on the new execution table (below), conditional on the principals existing.
-- NORMALISATION: delegates are a plain M:N (one row per pin). RunAgentCalls holds one row per call; AgentId and Kind repeat what AgentVersionId already implies, deliberately: the row is an evidence record
--   of what ran when it ran (the kind of a published version cannot change, so they cannot drift), and the run page reads without joining the catalog. TenantId repeats the run's tenant, trigger-checked.
-- Idempotent: OBJECT_ID / COL_LENGTH / index guards, name-guarded seeds, CREATE OR ALTER for triggers. One DDL step per batch.
-- REVERSE: restore the 0085 body of TR_AgentVersions_PublishedImmutable; DROP TABLE execution.RunAgentCalls, agents.AgentVersionDelegates, ref.AgentCallStates; ALTER TABLE agents.AgentVersions DROP
--   the default, FK and column Kind; DROP TABLE ref.AgentKinds; ALTER TABLE agents.TenantAgentSettings DROP the check, default and column MaxDelegationDepth.

SET QUOTED_IDENTIFIER ON;
GO

-- ===================================================================================================================
-- ref.AgentKinds
-- ===================================================================================================================
IF OBJECT_ID(N'ref.AgentKinds', N'U') IS NULL
BEGIN
    CREATE TABLE ref.AgentKinds (
        KindCode     NVARCHAR(30)  NOT NULL CONSTRAINT PK_AgentKinds PRIMARY KEY,
        Label        NVARCHAR(100) NOT NULL,
        Description  NVARCHAR(300) NOT NULL,
        IsAvailable  BIT           NOT NULL CONSTRAINT DF_AgentKinds_IsAvailable DEFAULT 0,
        SortOrder    INT           NOT NULL CONSTRAINT DF_AgentKinds_SortOrder DEFAULT 0
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM ref.AgentKinds WHERE KindCode = N'Reasoning')
    INSERT INTO ref.AgentKinds (KindCode, Label, Description, IsAvailable, SortOrder)
    VALUES (N'Reasoning', N'Reasoning agent', N'A language-model agent that reads, decides and may call pinned tools and other agents.', 1, 10);
IF NOT EXISTS (SELECT 1 FROM ref.AgentKinds WHERE KindCode = N'Deterministic')
    INSERT INTO ref.AgentKinds (KindCode, Label, Description, IsAvailable, SortOrder)
    VALUES (N'Deterministic', N'Rule agent', N'An agent that runs fixed rules with no language model. Not available yet (step 17.2).', 0, 20);
IF NOT EXISTS (SELECT 1 FROM ref.AgentKinds WHERE KindCode = N'External')
    INSERT INTO ref.AgentKinds (KindCode, Label, Description, IsAvailable, SortOrder)
    VALUES (N'External', N'Outside agent', N'An agent that runs outside the platform and is called over an agent-to-agent connection. Not available yet (step 17.2 and later).', 0, 30);
GO

-- ===================================================================================================================
-- agents.AgentVersions.Kind
-- ===================================================================================================================
IF COL_LENGTH(N'agents.AgentVersions', N'Kind') IS NULL
    ALTER TABLE agents.AgentVersions ADD Kind NVARCHAR(30) NOT NULL
        CONSTRAINT DF_AgentVersions_Kind DEFAULT N'Reasoning'
        CONSTRAINT FK_AgentVersions_Kind REFERENCES ref.AgentKinds (KindCode);
GO

-- ===================================================================================================================
-- agents.AgentVersionDelegates
-- ===================================================================================================================
IF OBJECT_ID(N'agents.AgentVersionDelegates', N'U') IS NULL
BEGIN
    CREATE TABLE agents.AgentVersionDelegates (
        AgentVersionId          UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_AgentVersionDelegates_Version REFERENCES agents.AgentVersions (AgentVersionId),
        DelegateAgentVersionId  UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_AgentVersionDelegates_Delegate REFERENCES agents.AgentVersions (AgentVersionId),
        CONSTRAINT PK_AgentVersionDelegates PRIMARY KEY (AgentVersionId, DelegateAgentVersionId),
        CONSTRAINT CK_AgentVersionDelegates_NoSelfPin CHECK (AgentVersionId <> DelegateAgentVersionId)
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AgentVersionDelegates_Delegate' AND object_id = OBJECT_ID(N'agents.AgentVersionDelegates'))
    CREATE INDEX IX_AgentVersionDelegates_Delegate ON agents.AgentVersionDelegates (DelegateAgentVersionId);
GO

-- The delegate pins of a Published agent version are frozen; a pin joins two agents of the same tenant; the delegate version must be Published.
CREATE OR ALTER TRIGGER agents.TR_AgentVersionDelegates_Guard
ON agents.AgentVersionDelegates
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (
        SELECT 1 FROM deleted d
        INNER JOIN agents.AgentVersions av ON av.AgentVersionId = d.AgentVersionId
        WHERE av.Status = 'Published')
        OR EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN agents.AgentVersions av ON av.AgentVersionId = i.AgentVersionId
        WHERE av.Status = 'Published')
        THROW 50561, 'agents.AgentVersionDelegates: the delegates of a Published agent version cannot change.', 1;

    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN agents.AgentVersions av ON av.AgentVersionId = i.AgentVersionId
        INNER JOIN agents.Agents a ON a.AgentId = av.AgentId
        INNER JOIN agents.AgentVersions dv ON dv.AgentVersionId = i.DelegateAgentVersionId
        INNER JOIN agents.Agents da ON da.AgentId = dv.AgentId
        WHERE a.TenantId <> da.TenantId)
        THROW 50562, 'agents.AgentVersionDelegates: an agent version from another tenant cannot be pinned.', 1;

    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN agents.AgentVersions dv ON dv.AgentVersionId = i.DelegateAgentVersionId
        WHERE dv.Status <> 'Published')
        THROW 50564, 'agents.AgentVersionDelegates: only a Published agent version can be pinned as a delegate.', 1;
END;
GO

-- ===================================================================================================================
-- agents.TR_AgentVersions_PublishedImmutable: the 0085 body verbatim, plus Kind in the content check and the delegate-Published check.
-- ===================================================================================================================
CREATE OR ALTER TRIGGER agents.TR_AgentVersions_PublishedImmutable
ON agents.AgentVersions
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (SELECT 1 FROM deleted d WHERE d.Status = 'Published')
        THROW 50321, 'agents.AgentVersions: a Published version is immutable.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN deleted d ON d.AgentVersionId = i.AgentVersionId
        WHERE i.Status = 'Published'
          AND (d.AgentId <> i.AgentId
            OR d.VersionNumber <> i.VersionNumber
            OR d.SystemInstructions COLLATE Latin1_General_BIN2 <> i.SystemInstructions COLLATE Latin1_General_BIN2 OR DATALENGTH(d.SystemInstructions) <> DATALENGTH(i.SystemInstructions)
            OR ISNULL(d.ModelAlias, N'') COLLATE Latin1_General_BIN2 <> ISNULL(i.ModelAlias, N'') COLLATE Latin1_General_BIN2 OR DATALENGTH(d.ModelAlias) <> DATALENGTH(i.ModelAlias)
            OR (d.ModelAlias IS NULL AND i.ModelAlias IS NOT NULL)
            OR (d.ModelAlias IS NOT NULL AND i.ModelAlias IS NULL)
            OR d.MaxIterations <> i.MaxIterations
            OR d.MaxContextTokens <> i.MaxContextTokens
            OR d.MaxToolCallsPerResponse <> i.MaxToolCallsPerResponse
            OR d.MaxToolCallsPerNode <> i.MaxToolCallsPerNode
            OR (d.InputSchemaJson IS NULL AND i.InputSchemaJson IS NOT NULL)
            OR (d.InputSchemaJson IS NOT NULL AND i.InputSchemaJson IS NULL)
            OR d.InputSchemaJson COLLATE Latin1_General_BIN2 <> i.InputSchemaJson COLLATE Latin1_General_BIN2 OR DATALENGTH(d.InputSchemaJson) <> DATALENGTH(i.InputSchemaJson)
            OR (d.OutputSchemaJson IS NULL AND i.OutputSchemaJson IS NOT NULL)
            OR (d.OutputSchemaJson IS NOT NULL AND i.OutputSchemaJson IS NULL)
            OR d.OutputSchemaJson COLLATE Latin1_General_BIN2 <> i.OutputSchemaJson COLLATE Latin1_General_BIN2 OR DATALENGTH(d.OutputSchemaJson) <> DATALENGTH(i.OutputSchemaJson)
            OR (d.ToolResultWindow IS NULL AND i.ToolResultWindow IS NOT NULL)
            OR (d.ToolResultWindow IS NOT NULL AND i.ToolResultWindow IS NULL)
            OR d.ToolResultWindow <> i.ToolResultWindow
            OR d.Kind COLLATE Latin1_General_BIN2 <> i.Kind COLLATE Latin1_General_BIN2 OR DATALENGTH(d.Kind) <> DATALENGTH(i.Kind)
            OR d.AuthoredBy <> i.AuthoredBy))
        THROW 50322, 'agents.AgentVersions: content cannot change while publishing.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN agents.AgentVersionTools avt ON avt.AgentVersionId = i.AgentVersionId
        INNER JOIN agents.ToolVersions tv ON tv.ToolVersionId = avt.ToolVersionId
        WHERE i.Status = 'Published' AND tv.Status <> 'Published')
        THROW 50323, 'agents.AgentVersions: every pinned tool version must be Published first.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN agents.AgentVersionDelegates avd ON avd.AgentVersionId = i.AgentVersionId
        INNER JOIN agents.AgentVersions dv ON dv.AgentVersionId = avd.DelegateAgentVersionId
        WHERE i.Status = 'Published' AND dv.Status <> 'Published')
        THROW 50560, 'agents.AgentVersions: every pinned delegate agent version must be Published first.', 1;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN agents.Agents a ON a.AgentId = i.AgentId
        WHERE i.Status = 'Published'
          AND i.PublishedBy = i.AuthoredBy
          AND NOT EXISTS (SELECT 1 FROM tenancy.TenantApprovalSettings s WHERE s.TenantId = a.TenantId AND s.RequireSecondPerson = 0)
          AND EXISTS (
                SELECT 1
                FROM agents.AgentVersionTools avt
                INNER JOIN agents.ToolVersions tv ON tv.ToolVersionId = avt.ToolVersionId
                WHERE avt.AgentVersionId = i.AgentVersionId
                  AND (tv.SideEffect = 'Write' OR tv.CredentialScopeName IS NOT NULL)))
        THROW 50324, 'agents.AgentVersions: the author cannot publish a version whose tools write or need a credential scope.', 1;
END;
GO

-- CREATE OR ALTER on a trigger that holds the First order drops the order: set it again, exactly as 0085 does.
EXEC sp_settriggerorder @triggername = N'agents.TR_AgentVersions_PublishedImmutable', @order = N'First', @stmttype = N'UPDATE';
GO

-- ===================================================================================================================
-- ref.AgentCallStates
-- ===================================================================================================================
IF OBJECT_ID(N'ref.AgentCallStates', N'U') IS NULL
BEGIN
    CREATE TABLE ref.AgentCallStates (
        StateCode    NVARCHAR(20)  NOT NULL CONSTRAINT PK_AgentCallStates PRIMARY KEY,
        Label        NVARCHAR(100) NOT NULL,
        IsTerminal   BIT           NOT NULL,
        IsAvailable  BIT           NOT NULL CONSTRAINT DF_AgentCallStates_IsAvailable DEFAULT 0, -- 1 = occurs in this build
        SortOrder    INT           NOT NULL CONSTRAINT DF_AgentCallStates_SortOrder DEFAULT 0
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM ref.AgentCallStates WHERE StateCode = N'submitted')
    INSERT INTO ref.AgentCallStates (StateCode, Label, IsTerminal, IsAvailable, SortOrder) VALUES (N'submitted', N'Submitted', 0, 0, 10);
IF NOT EXISTS (SELECT 1 FROM ref.AgentCallStates WHERE StateCode = N'working')
    INSERT INTO ref.AgentCallStates (StateCode, Label, IsTerminal, IsAvailable, SortOrder) VALUES (N'working', N'Working', 0, 1, 20);
IF NOT EXISTS (SELECT 1 FROM ref.AgentCallStates WHERE StateCode = N'input-required')
    INSERT INTO ref.AgentCallStates (StateCode, Label, IsTerminal, IsAvailable, SortOrder) VALUES (N'input-required', N'Waiting for input', 0, 0, 30);
IF NOT EXISTS (SELECT 1 FROM ref.AgentCallStates WHERE StateCode = N'completed')
    INSERT INTO ref.AgentCallStates (StateCode, Label, IsTerminal, IsAvailable, SortOrder) VALUES (N'completed', N'Completed', 1, 1, 40);
IF NOT EXISTS (SELECT 1 FROM ref.AgentCallStates WHERE StateCode = N'failed')
    INSERT INTO ref.AgentCallStates (StateCode, Label, IsTerminal, IsAvailable, SortOrder) VALUES (N'failed', N'Failed', 1, 1, 50);
IF NOT EXISTS (SELECT 1 FROM ref.AgentCallStates WHERE StateCode = N'canceled')
    INSERT INTO ref.AgentCallStates (StateCode, Label, IsTerminal, IsAvailable, SortOrder) VALUES (N'canceled', N'Canceled', 1, 0, 60);
IF NOT EXISTS (SELECT 1 FROM ref.AgentCallStates WHERE StateCode = N'refused')
    INSERT INTO ref.AgentCallStates (StateCode, Label, IsTerminal, IsAvailable, SortOrder) VALUES (N'refused', N'Refused', 1, 1, 70);
GO

-- ===================================================================================================================
-- execution.RunAgentCalls
-- ===================================================================================================================
IF OBJECT_ID(N'execution.RunAgentCalls', N'U') IS NULL
BEGIN
    CREATE TABLE execution.RunAgentCalls (
        RunId           UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_RunAgentCalls_Run REFERENCES execution.RunHistory (RunId) ON DELETE CASCADE,
        NodeId          NVARCHAR(100)    NOT NULL,
        CallId          UNIQUEIDENTIFIER NOT NULL,
        ParentCallId    UNIQUEIDENTIFIER NULL,
        TenantId        UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_RunAgentCalls_Tenant REFERENCES tenancy.Tenants (TenantId),
        ProjectId       UNIQUEIDENTIFIER NULL     CONSTRAINT FK_RunAgentCalls_Project REFERENCES projects.Projects (ProjectId),
        AgentId         UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_RunAgentCalls_Agent REFERENCES agents.Agents (AgentId),
        AgentVersionId  UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_RunAgentCalls_AgentVersion REFERENCES agents.AgentVersions (AgentVersionId),
        Kind            NVARCHAR(30)     NOT NULL CONSTRAINT FK_RunAgentCalls_Kind REFERENCES ref.AgentKinds (KindCode),
        Depth           INT              NOT NULL,
        State           NVARCHAR(20)     NOT NULL CONSTRAINT FK_RunAgentCalls_State REFERENCES ref.AgentCallStates (StateCode),
        RefusalCode     NVARCHAR(50)     NULL,
        InputTokens     INT              NOT NULL CONSTRAINT DF_RunAgentCalls_InputTokens DEFAULT 0,
        OutputTokens    INT              NOT NULL CONSTRAINT DF_RunAgentCalls_OutputTokens DEFAULT 0,
        Cost            DECIMAL(10,4)    NOT NULL CONSTRAINT DF_RunAgentCalls_Cost DEFAULT 0, -- US dollars, as observability.CostLedger.CostUsd
        StartedAt       DATETIME2        NOT NULL,
        EndedAt         DATETIME2        NULL,
        CONSTRAINT PK_RunAgentCalls PRIMARY KEY (RunId, NodeId, CallId),
        CONSTRAINT FK_RunAgentCalls_Parent FOREIGN KEY (RunId, NodeId, ParentCallId) REFERENCES execution.RunAgentCalls (RunId, NodeId, CallId),
        CONSTRAINT CK_RunAgentCalls_Depth CHECK (Depth BETWEEN 0 AND 3 AND ((Depth = 0 AND ParentCallId IS NULL) OR (Depth > 0 AND ParentCallId IS NOT NULL))),
        CONSTRAINT CK_RunAgentCalls_RefusalCode CHECK (RefusalCode IS NULL OR (LEN(RefusalCode) > 0 AND RefusalCode NOT LIKE N'%[^A-Z0-9_]%' COLLATE Latin1_General_BIN2)),
        CONSTRAINT CK_RunAgentCalls_Counts CHECK (InputTokens >= 0 AND OutputTokens >= 0 AND Cost >= 0),
        CONSTRAINT CK_RunAgentCalls_Times CHECK (EndedAt IS NULL OR EndedAt >= StartedAt)
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RunAgentCalls_Run' AND object_id = OBJECT_ID(N'execution.RunAgentCalls'))
    CREATE INDEX IX_RunAgentCalls_Run ON execution.RunAgentCalls (RunId, NodeId);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RunAgentCalls_Tenant_Agent' AND object_id = OBJECT_ID(N'execution.RunAgentCalls'))
    CREATE INDEX IX_RunAgentCalls_Tenant_Agent ON execution.RunAgentCalls (TenantId, AgentVersionId);
GO

-- Terminal-status guard: a row that reached a terminal state is final; identity columns never change; EndedAt is set exactly when the state is terminal; the tenant is the run's tenant;
-- a child is exactly one level below its parent.
CREATE OR ALTER TRIGGER execution.TR_RunAgentCalls_Guard
ON execution.RunAgentCalls
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (
        SELECT 1 FROM deleted d
        INNER JOIN ref.AgentCallStates s ON s.StateCode = d.State
        WHERE s.IsTerminal = 1)
        THROW 50563, 'execution.RunAgentCalls: a call that reached a terminal state cannot change.', 1;

    IF UPDATE(RunId) OR UPDATE(NodeId) OR UPDATE(CallId) OR UPDATE(ParentCallId) OR UPDATE(TenantId) OR UPDATE(ProjectId)
       OR UPDATE(AgentId) OR UPDATE(AgentVersionId) OR UPDATE(Kind) OR UPDATE(Depth) OR UPDATE(StartedAt)
        IF EXISTS (SELECT 1 FROM deleted)
            THROW 50563, 'execution.RunAgentCalls: only the state, refusal code, counts and end time of a call can change.', 1;

    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN ref.AgentCallStates s ON s.StateCode = i.State
        WHERE (s.IsTerminal = 1 AND i.EndedAt IS NULL) OR (s.IsTerminal = 0 AND i.EndedAt IS NOT NULL))
        THROW 50565, 'execution.RunAgentCalls: EndedAt must be set exactly when the state is terminal.', 1;

    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN execution.RunHistory r ON r.RunId = i.RunId
        WHERE r.TenantId <> i.TenantId)
        THROW 50566, 'execution.RunAgentCalls: the tenant must be the run''s tenant.', 1;

    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN execution.RunAgentCalls p ON p.RunId = i.RunId AND p.NodeId = i.NodeId AND p.CallId = i.ParentCallId
        WHERE i.Depth <> p.Depth + 1)
        THROW 50567, 'execution.RunAgentCalls: a delegated call is exactly one level below its parent.', 1;
END;
GO

IF DATABASE_PRINCIPAL_ID(N'platform_api_restrictions') IS NOT NULL
BEGIN
    DENY INSERT, UPDATE, DELETE ON execution.RunAgentCalls TO platform_api_restrictions;
END
GO

-- ===================================================================================================================
-- Tenant setting: delegation depth limit
-- ===================================================================================================================
IF COL_LENGTH(N'agents.TenantAgentSettings', N'MaxDelegationDepth') IS NULL
    ALTER TABLE agents.TenantAgentSettings ADD MaxDelegationDepth INT NOT NULL
        CONSTRAINT DF_TenantAgentSettings_MaxDelegationDepth DEFAULT 3;
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_TenantAgentSettings_MaxDelegationDepth' AND parent_object_id = OBJECT_ID(N'agents.TenantAgentSettings'))
    ALTER TABLE agents.TenantAgentSettings WITH CHECK ADD CONSTRAINT CK_TenantAgentSettings_MaxDelegationDepth CHECK (MaxDelegationDepth BETWEEN 1 AND 3);
GO
