-- File: 0007_Knowledge.sql
-- The knowledge schema (data-model-specification.md §4.6): the knowledge
-- bundle registry (TenantId NULL = a shared/global bundle) and the run
-- artifact pointer index. Runs after tenancy and execution (FKs into both).

-- TenantId NULL = a shared/global bundle available to every tenant.
CREATE TABLE knowledge.KnowledgeBundles (
    BundleId      UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    TenantId      UNIQUEIDENTIFIER NULL REFERENCES tenancy.Tenants(TenantId),
    Name          NVARCHAR(200) NOT NULL,
    SourceUri     NVARCHAR(500) NOT NULL,
    Format        NVARCHAR(20) NOT NULL CHECK (Format IN ('OKF', 'VectorIndex')),
    Version       NVARCHAR(50) NOT NULL,
    RegisteredAt  DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME()
);

-- Pointer only - the artifact bytes live in the Object Store.
CREATE TABLE knowledge.RunArtifacts (
    ArtifactId    UNIQUEIDENTIFIER PRIMARY KEY DEFAULT NEWID(),
    RunId         UNIQUEIDENTIFIER NOT NULL REFERENCES execution.RunHistory(RunId),
    NodeId        NVARCHAR(100) NOT NULL,
    ArtifactType  NVARCHAR(30) NOT NULL CHECK (ArtifactType IN ('Screenshot', 'File', 'Transcript')),
    StoragePath   NVARCHAR(500) NOT NULL,
    CreatedAt     DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    INDEX IX_RunArtifacts_Run (RunId)
);
GO
