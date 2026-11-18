-- File: 0010_Integrity_ImmutabilityTrigger.sql
-- Cross-cutting integrity rule from data-model-specification.md §6:
-- "Immutability of promoted versions" - registry.WorkflowVersions.GraphDocument
-- must not change once Status leaves 'Draft'. This is a database-level
-- backstop to the application-layer guard described in the component spec, so
-- a bug (or a direct SQL client bypassing the service layer entirely) can't
-- silently mutate a version that has already been promoted and is presumably
-- being relied on for reproducible replay.
--
-- Kept in its own file, after 0003_Registry.sql creates the base table, so the
-- plain-DDL scripts stay a verbatim, easy-to-diff copy of the spec's §4 DDL and
-- this integrity rule (which the spec describes in prose in §6, not as literal
-- DDL) is easy to find and review on its own.
--
-- INSTEAD OF UPDATE replaces the real UPDATE entirely, so the trigger body is
-- responsible for performing the write itself for every row that is allowed -
-- it is not just a validation check bolted onto an update SQL Server would
-- otherwise still perform.

CREATE TRIGGER registry.TR_WorkflowVersions_ImmutableGraphDocument
ON registry.WorkflowVersions
INSTEAD OF UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    -- Block the entire batch if any targeted row is non-Draft and its
    -- GraphDocument is actually changing. A Status-only transition (e.g.
    -- Draft -> Promoted, or Promoted -> Archived) on a non-Draft row is still
    -- allowed - only a GraphDocument change is being guarded here, per §6.
    IF EXISTS (
        SELECT 1
        FROM inserted i
        INNER JOIN deleted d ON d.WorkflowVersionId = i.WorkflowVersionId
        WHERE d.Status <> 'Draft'
          AND i.GraphDocument <> d.GraphDocument
    )
    BEGIN
        RAISERROR('registry.WorkflowVersions.GraphDocument cannot be modified once Status has left ''Draft''.', 16, 1);
        RETURN;
    END;

    -- No disallowed change found - perform the real update for every row.
    UPDATE wv
    SET wv.WorkflowId    = i.WorkflowId,
        wv.VersionNumber = i.VersionNumber,
        wv.GraphDocument = i.GraphDocument,
        wv.ContentHash   = i.ContentHash,
        wv.Status        = i.Status,
        wv.AuthorId      = i.AuthorId,
        wv.CreatedAt     = i.CreatedAt
    FROM registry.WorkflowVersions wv
    INNER JOIN inserted i ON i.WorkflowVersionId = wv.WorkflowVersionId;
END;
GO
