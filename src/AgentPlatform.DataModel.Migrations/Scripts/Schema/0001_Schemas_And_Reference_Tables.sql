-- File: 0001_Schemas_And_Reference_Tables.sql
-- Creates all nine bounded-context schemas (data-model-specification.md §2) and
-- the ref.* lookup tables (§4.0) that every other schema's categorical columns
-- FK into. This script must run first: every later script assumes these schemas
-- and ref rows already exist. Split into its own file (rather than folded into
-- the first owning-schema script) because it is genuinely shared infrastructure
-- for all nine schemas, not owned by any single one of them.

CREATE SCHEMA ref;
GO
CREATE SCHEMA tenancy;
GO
CREATE SCHEMA registry;
GO
CREATE SCHEMA execution;
GO
CREATE SCHEMA hitl;
GO
CREATE SCHEMA security;
GO
CREATE SCHEMA knowledge;
GO
CREATE SCHEMA connectors;
GO
CREATE SCHEMA observability;
GO

-- Categorical values as data, not magic strings - see design principle in §1.
CREATE TABLE ref.RunStatusCodes (
    StatusCode   NVARCHAR(20) PRIMARY KEY,
    Description  NVARCHAR(100) NOT NULL,
    IsTerminal   BIT NOT NULL DEFAULT 0
);
INSERT INTO ref.RunStatusCodes (StatusCode, Description, IsTerminal) VALUES
    ('Queued',      'Accepted, waiting for dispatch',        0),
    ('Dispatched',  'Handed to the event bus',                0),
    ('Running',     'A Runner is actively executing it',      0),
    ('Paused',      'Suspended on a human-approval wait',     0),
    ('Retrying',    'Suspended after a transient failure',    0),
    ('Completed',   'Reached a terminal success node',        1),
    ('Failed',      'Reached a terminal failure state',       1),
    ('Cancelled',   'Terminated by an operator or rejection', 1);

CREATE TABLE ref.ApprovalStatusCodes (
    StatusCode  NVARCHAR(20) PRIMARY KEY,
    Description NVARCHAR(100) NOT NULL
);
INSERT INTO ref.ApprovalStatusCodes VALUES
    ('Pending',  'Awaiting a human decision'),
    ('Resolved', 'A decision has been recorded');

CREATE TABLE ref.WorkflowVersionStatusCodes (
    StatusCode  NVARCHAR(20) PRIMARY KEY,
    Description NVARCHAR(100) NOT NULL,
    IsImmutable BIT NOT NULL DEFAULT 0
);
INSERT INTO ref.WorkflowVersionStatusCodes VALUES
    ('Draft',     'Editable by its author',                       0),
    ('Promoted',  'Live in at least one environment; read-only',  1),
    ('Archived',  'Superseded, retained for history',              1);

CREATE TABLE ref.CredentialDecisionCodes (
    DecisionCode NVARCHAR(10) PRIMARY KEY
);
INSERT INTO ref.CredentialDecisionCodes VALUES ('Allow'), ('Deny');

CREATE TABLE ref.EnvironmentCodes (
    EnvironmentCode NVARCHAR(20) PRIMARY KEY
);
INSERT INTO ref.EnvironmentCodes VALUES ('Dev'), ('Staging'), ('Prod');
GO
