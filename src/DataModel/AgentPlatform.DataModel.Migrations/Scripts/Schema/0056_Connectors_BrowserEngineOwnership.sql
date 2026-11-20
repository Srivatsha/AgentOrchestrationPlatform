-- File: 0053_Connectors_BrowserEngineOwnership.sql
-- build-browser-engine (Tier 10), part 1. Hands the BrowserAutomation connector from the migration to its runtime.
--
-- WHY: 0044 seeded the 34 BrowserAutomation operations as PLANNED catalog data with Source = 'Migration'. The runtime registrar
-- (ConnectorCatalogRegistrationHostedService, EfConnectorCatalogStore.UpsertAsync) never rewrites a row it does not own: it skips a
-- registry row whose Source is not 'Builtin' and leaves every operation row with another Source alone. The Browser engine now has a
-- runtime, so the Runner registers the connector at start from the embedded manifest (BrowserAutomation.connector.json): exactly
-- the 24 operations of threat model section 7.6 become Available, the other 10 stay Planned (the manifest declares them Planned,
-- with the same schemas as 0044). That only works when the connector is owned by the runtime, which is what this script records.
--
-- WHAT CHANGES: the BrowserAutomation registry row and its 34 operation rows change Source from 'Migration' to 'Builtin'. Nothing
-- else: Status, schemas and SchemaVersion are untouched (the registrar converges them at the next Runner start, and bumps the
-- SchemaVersion only when a schema really differs). A Runner whose Browser engine is NOT registered (debug environment, browsers not
-- installed) never reports the connector type, so it never registers it and the 24 rows keep whatever Status they have; a fresh
-- database therefore still shows all 34 as Planned until a Runner that can run them starts.
--
-- NOT TOUCHED: Slack stays a migration-owned Planned connector. No tool version, connection or definition is changed.
--
-- IDEMPOTENT: both statements only touch rows still owned by 'Migration'.
--
-- REVERSE: UPDATE connectors.ConnectorOperations SET Source = N'Migration', Status = N'Planned' WHERE ConnectorType = N'BrowserAutomation';
--          UPDATE connectors.ConnectorRegistry SET Source = N'Migration' WHERE ConnectorType = N'BrowserAutomation';
--          (a tool version that names an Available operation would then be refused at run: that is the Planned rule.)

UPDATE connectors.ConnectorRegistry
SET Source = N'Builtin'
WHERE ConnectorType = N'BrowserAutomation' AND TenantId IS NULL AND Source = N'Migration';
GO

UPDATE connectors.ConnectorOperations
SET Source = N'Builtin'
WHERE ConnectorType = N'BrowserAutomation' AND Source = N'Migration';
GO
