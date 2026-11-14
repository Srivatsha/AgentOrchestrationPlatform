-- File: 0002_DevConnectorRegistry.sql
-- A handful of connectors.ConnectorRegistry rows for local development, per
-- this chunk's Deliverables note that Tier 2 chunks (Registry, Runner) have
-- FK dependencies on connector rows from day one. Fixed GUIDs, same rationale
-- as 0001_DevTenantAndUser.sql.
-- Since 0044_Connectors_OperationsCatalog.sql the same four registry rows are inserted by the schema migration
-- (so every environment has them); this seed is therefore idempotent and keyed on ConnectorType.

INSERT INTO connectors.ConnectorRegistry (ConnectorId, ConnectorType, DisplayName, Version)
SELECT v.ConnectorId, v.ConnectorType, v.DisplayName, v.Version
FROM (VALUES
    (CAST('33333333-3333-3333-3333-333333333331' AS UNIQUEIDENTIFIER), 'HttpApi',           'Generic HTTP/REST API',      '1.0.0'),
    (CAST('33333333-3333-3333-3333-333333333332' AS UNIQUEIDENTIFIER), 'BrowserAutomation', 'Browser Automation',          '1.0.0'),
    (CAST('33333333-3333-3333-3333-333333333333' AS UNIQUEIDENTIFIER), 'Mainframe3270',     'Mainframe Terminal (3270)',   '1.0.0'),
    (CAST('33333333-3333-3333-3333-333333333334' AS UNIQUEIDENTIFIER), 'Slack',             'Slack Messaging',              '1.0.0')
) AS v (ConnectorId, ConnectorType, DisplayName, Version)
WHERE NOT EXISTS (SELECT 1 FROM connectors.ConnectorRegistry r WHERE r.ConnectorType = v.ConnectorType);

INSERT INTO connectors.ConnectorCapabilities (ConnectorId, Capability)
SELECT r.ConnectorId, v.Capability
FROM (VALUES
    ('BrowserAutomation', 'Screenshot'),
    ('BrowserAutomation', 'ScreenRecording'),
    ('BrowserAutomation', 'FileUpload'),
    ('Mainframe3270',     'ScreenRecording'),
    ('Slack',             'FileUpload')
) AS v (ConnectorType, Capability)
INNER JOIN connectors.ConnectorRegistry r ON r.ConnectorType = v.ConnectorType
WHERE NOT EXISTS (SELECT 1 FROM connectors.ConnectorCapabilities c WHERE c.ConnectorId = r.ConnectorId AND c.Capability = v.Capability);
GO
