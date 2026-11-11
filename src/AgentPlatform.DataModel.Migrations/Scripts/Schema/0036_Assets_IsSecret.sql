-- File: 0036_Assets_IsSecret.sql
-- build-asset-secrets (Tier 8.5). Text assets gain a "secret" option: a secret value is write-only,
-- never shown back by the Assets API or by run step details. IsSecret is the flag.
--
-- Additive only. Every existing row takes the default 0 (not secret); nothing is dropped or loosened.
-- Only a Text asset (ref.AssetTypeCodes AssetTypeId 1) can be secret: Integer, Bool and Json are
-- configuration values and Credential assets are pointers to the Credential Broker, never secrets.
-- CK_Assets_IsSecretOnlyForText repeats that rule in SQL so nothing that bypasses the service can
-- store a secret of another type.
--
-- Each statement is guarded so the script is safe to run again; the check constraint sits in its own
-- batch because it names the column the previous batch adds.

IF COL_LENGTH('assets.Assets', 'IsSecret') IS NULL
BEGIN
    ALTER TABLE assets.Assets ADD IsSecret BIT NOT NULL CONSTRAINT DF_Assets_IsSecret DEFAULT 0;
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = 'CK_Assets_IsSecretOnlyForText' AND parent_object_id = OBJECT_ID('assets.Assets'))
BEGIN
    ALTER TABLE assets.Assets ADD CONSTRAINT CK_Assets_IsSecretOnlyForText CHECK (IsSecret = 0 OR AssetTypeId = 1);
END
GO

-- Serves the Gateway's step-details lookup: which asset names in one tenant are currently secret.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Assets_Tenant_IsSecret' AND object_id = OBJECT_ID('assets.Assets'))
BEGIN
    CREATE INDEX IX_Assets_Tenant_IsSecret ON assets.Assets (TenantId, IsSecret) INCLUDE (Name);
END
GO
