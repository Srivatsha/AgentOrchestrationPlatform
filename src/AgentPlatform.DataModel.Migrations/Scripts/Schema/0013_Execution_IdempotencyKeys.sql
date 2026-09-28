-- File: 0013_Execution_IdempotencyKeys.sql
-- One small, additive table added by build-web-api-gateway (Tier 2), scoped entirely within the
-- execution schema this component already owns per component-technical-specification.md §14
-- ("RunHistory ... Owned by: Web API / Run dispatch"). It does not change any existing table,
-- column, or FK from data-model-specification.md §4.3 - mirrored there with the same rationale
-- recorded here, per the "Do not add columns or tables not in the spec without updating
-- data-model-specification.md first" rule. This follows the same precedent
-- build-workflow-registry's own ledger entry already established for
-- registry.TenantPromotionPolicy/TriggerFireLog: a real, additive, fully-documented table filling
-- a genuine gap between an interface's stated requirement and the schema as originally written.
--
-- component-technical-specification.md §3's Design & build checklist requires "every write
-- endpoint accepts an Idempotency-Key header and de-duplicates on it," but no idempotency-key
-- table exists anywhere in the schema as originally specified. An in-memory de-duplication guard
-- cannot survive a process restart or a multi-instance deployment (two Gateway replicas behind a
-- load balancer would each keep their own, independent in-memory set) - exactly the failure mode
-- this requirement exists to rule out - so it is backed by a real, durable table instead.
--
-- Keyed by (TenantId, Endpoint, IdempotencyKey) rather than the caller-supplied key alone: the
-- header value is caller-chosen and only meaningful scoped to one tenant calling one endpoint -
-- two different tenants (or the same tenant calling two different write endpoints) coincidentally
-- reusing the same literal key string must never be treated as the same request. The composite
-- PRIMARY KEY is the concurrency guard itself (insert-first-then-act, never read-then-write, per
-- the same discipline registry.TriggerFireLog already applies to trigger-fire idempotency): a
-- second concurrent request for the same key hits a real PK violation, not a stale read.
--
-- ResponseStatusCode/ResponseBodyJson let a genuine retry of the same request receive the exact
-- same response the first attempt produced, rather than merely being blocked - the stronger,
-- HTTP-correct form of idempotency (RFC-style idempotency-key semantics), not just duplicate
-- suppression.

CREATE TABLE execution.IdempotencyKeys (
    TenantId            UNIQUEIDENTIFIER NOT NULL REFERENCES tenancy.Tenants(TenantId),
    Endpoint            NVARCHAR(200)    NOT NULL,
    IdempotencyKey      NVARCHAR(200)    NOT NULL,
    RequestBodyHash     BINARY(32)       NOT NULL,
    ResponseStatusCode  INT              NOT NULL,
    ResponseBodyJson    NVARCHAR(MAX)    NULL,
    CreatedAt           DATETIME2        NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT PK_IdempotencyKeys PRIMARY KEY (TenantId, Endpoint, IdempotencyKey)
);
GO
