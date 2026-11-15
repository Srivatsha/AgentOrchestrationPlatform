-- File: 0002_DevConnectorRegistry.sql
-- A placeholder connectors.ConnectorRegistry row for local development, per this chunk's Deliverables note that
-- Tier 2 chunks (Registry, Runner) have FK dependencies on connector rows from day one. Fixed GUID, same rationale
-- as 0001_DevTenantAndUser.sql.
-- Since 0044_Connectors_OperationsCatalog.sql the Planned connectors (BrowserAutomation, Mainframe3270, Slack) and
-- their capability rows come from the schema migration in every environment, so they are no longer inserted here.
-- HttpApi is a RUNTIME connector: the Agent Runner registers it (row and operations) at start, so no migration seeds
-- it. This dev seed keeps its registry row (Source 'Builtin', as the registrar writes it) so that a dev database
-- works before the first Runner start. Idempotent and keyed on ConnectorType: a database that already holds the row
-- (earlier seed, Runner registration) is left exactly as it is.

INSERT INTO connectors.ConnectorRegistry (ConnectorId, ConnectorType, DisplayName, Version, EngineType, Source)
SELECT v.ConnectorId, v.ConnectorType, v.DisplayName, v.Version, v.EngineType, v.Source
FROM (VALUES
    (CAST('33333333-3333-3333-3333-333333333331' AS UNIQUEIDENTIFIER), N'HttpApi', N'Generic HTTP/REST API', N'1.0.0', N'HttpApi', N'Builtin')
) AS v (ConnectorId, ConnectorType, DisplayName, Version, EngineType, Source)
WHERE NOT EXISTS (SELECT 1 FROM connectors.ConnectorRegistry r WHERE r.ConnectorType = v.ConnectorType);
GO
