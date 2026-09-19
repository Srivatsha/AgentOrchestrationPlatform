-- File: 0002_DevConnectorRegistry.sql
-- A handful of connectors.ConnectorRegistry rows for local development, per
-- this chunk's Deliverables note that Tier 2 chunks (Registry, Runner) have
-- FK dependencies on connector rows from day one. Fixed GUIDs, same rationale
-- as 0001_DevTenantAndUser.sql.

INSERT INTO connectors.ConnectorRegistry (ConnectorId, ConnectorType, DisplayName, Version) VALUES
    ('33333333-3333-3333-3333-333333333331', 'HttpApi',           'Generic HTTP/REST API',      '1.0.0'),
    ('33333333-3333-3333-3333-333333333332', 'BrowserAutomation', 'Browser Automation',          '1.0.0'),
    ('33333333-3333-3333-3333-333333333333', 'Mainframe3270',     'Mainframe Terminal (3270)',   '1.0.0'),
    ('33333333-3333-3333-3333-333333333334', 'Slack',             'Slack Messaging',              '1.0.0');

INSERT INTO connectors.ConnectorCapabilities (ConnectorId, Capability) VALUES
    ('33333333-3333-3333-3333-333333333332', 'Screenshot'),
    ('33333333-3333-3333-3333-333333333332', 'ScreenRecording'),
    ('33333333-3333-3333-3333-333333333332', 'FileUpload'),
    ('33333333-3333-3333-3333-333333333333', 'ScreenRecording'),
    ('33333333-3333-3333-3333-333333333334', 'FileUpload');
GO
