-- File: 0008_Connectors.sql
-- The connectors schema (data-model-specification.md §4.7): the connector
-- registry and its normalized capability set. Has no FK dependency on tenancy/
-- registry/execution, but is sequenced after them by convention (schema map
-- order in §2) since several Tier 2 chunks (Registry, Runner) depend on this
-- table's seed data from day one per this chunk's own "Do not" list.

CREATE TABLE connectors.ConnectorRegistry (
    ConnectorId    UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    ConnectorType  NVARCHAR(100) NOT NULL,
    DisplayName    NVARCHAR(200) NOT NULL,
    Version        NVARCHAR(50) NOT NULL,
    CONSTRAINT UQ_ConnectorRegistry_Type UNIQUE (ConnectorType)
);

-- Normalized rather than a JSON/CSV column - makes "find every connector
-- supporting screenshot capture" a plain join instead of a string search.
CREATE TABLE connectors.ConnectorCapabilities (
    ConnectorId  UNIQUEIDENTIFIER NOT NULL REFERENCES connectors.ConnectorRegistry(ConnectorId),
    Capability   NVARCHAR(50) NOT NULL, -- 'Screenshot' | 'ScreenRecording' | 'FileUpload' | ...
    PRIMARY KEY (ConnectorId, Capability)
);
GO
