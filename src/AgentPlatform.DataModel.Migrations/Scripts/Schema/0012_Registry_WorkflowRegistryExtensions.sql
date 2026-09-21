-- File: 0012_Registry_WorkflowRegistryExtensions.sql
-- Two small, additive tables added by build-workflow-registry (Tier 2), both scoped entirely
-- within the registry schema this component already owns exclusively. Neither changes an
-- existing table, column, or FK from data-model-specification.md §4.2 - both are mirrored there
-- with the same rationale recorded here, per the "Do not add columns or tables not in the spec
-- without updating data-model-specification.md first" rule.
--
-- registry.TenantPromotionPolicy: component-technical-specification.md §4's IPromotionService
-- requires maker-checker separation "configurable per tenant policy," but no per-tenant policy
-- table exists anywhere in the schema as originally specified. This is the minimal, additive fix
-- - one row per tenant, defaulting (by the application's own read logic, not a DB default this
-- table doesn't need since a missing row means "use the secure default") to maker-checker
-- required. No schema outside registry.* is touched; tenancy.Tenants' own shape is unchanged.
--
-- registry.TriggerFireLog: the idempotency ledger behind this chunk's Definition of Done
-- ("Trigger evaluation is idempotent - a scheduler restart re-firing a cron trigger must not
-- double-start a run"). An in-memory guard cannot survive the exact restart this requirement is
-- about, so it is backed by a real, durable, unique-constrained table: a row is inserted for
-- (TriggerId, FireKey) atomically before a run is started, and the primary key itself is the
-- concurrency guard (an insert that violates it means this occurrence already fired) - the
-- "conditional update, never read-then-write" discipline applied to inserts instead of updates.

CREATE TABLE registry.TenantPromotionPolicy (
    TenantId               UNIQUEIDENTIFIER PRIMARY KEY REFERENCES tenancy.Tenants(TenantId),
    RequireMakerChecker    BIT NOT NULL DEFAULT 1,
    UpdatedAt              DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);

CREATE TABLE registry.TriggerFireLog (
    TriggerId  UNIQUEIDENTIFIER NOT NULL REFERENCES registry.Triggers(TriggerId),
    FireKey    NVARCHAR(100) NOT NULL,
    FiredAt    DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY (TriggerId, FireKey)
);
GO
