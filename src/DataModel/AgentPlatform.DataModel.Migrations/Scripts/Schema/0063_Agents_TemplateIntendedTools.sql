-- File: 0063_Agents_TemplateIntendedTools.sql
-- build-starter-agents (phase 2, revision 2): remembers which tools a template use intended for the agent.
-- An agent draft can pin only PUBLISHED tool versions, so a template use that creates its tools as Drafts leaves the draft with no tools. Nothing recorded the intent,
-- so an agent could be published with zero tools and then run with "I have no tools". This table is that record: one row per (agent, tool) the template use resolved
-- (reused or created, pinned or not). The agent publish path reads it and refuses to publish while an intended tool is neither pinned nor still Draft-only.
-- Additive and idempotent. Covered by the schema-wide agents grant to app_role (0033_Agents_SecurityGrants.sql).

IF OBJECT_ID('agents.AgentTemplateTools') IS NULL
BEGIN
    CREATE TABLE agents.AgentTemplateTools (
        AgentId   UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_AgentTemplateTools_Agent REFERENCES agents.Agents (AgentId),
        ToolId    UNIQUEIDENTIFIER NOT NULL CONSTRAINT FK_AgentTemplateTools_Tool REFERENCES agents.Tools (ToolId),
        CreatedAt DATETIME2        NOT NULL CONSTRAINT DF_AgentTemplateTools_CreatedAt DEFAULT SYSUTCDATETIME(),
        CONSTRAINT PK_AgentTemplateTools PRIMARY KEY (AgentId, ToolId)
    );
    CREATE INDEX IX_AgentTemplateTools_Tool ON agents.AgentTemplateTools (ToolId);
END
GO
