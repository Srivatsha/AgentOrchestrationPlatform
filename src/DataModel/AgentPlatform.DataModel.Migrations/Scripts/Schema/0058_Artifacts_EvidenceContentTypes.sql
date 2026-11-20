-- File: 0055_Artifacts_EvidenceContentTypes.sql
-- build-browser-engine (Tier 10), part 2 (BE-C34, BE-C36, BE-C38). Widens the artifact content types so the Browser engine can store its evidence.
--
-- WHY: 0045 allowed exactly one content type, application/json (CK_Artifacts_ContentType). Browser screenshots (PNG, JPEG), Playwright traces (a zip) and downloaded
-- files (opaque bytes) are not JSON. Part 1 wrapped a screenshot in a JSON document as a stop-gap; part 2 stores the real bytes.
--
-- WHAT CHANGES: the CHECK is dropped and re-created allowing EXACTLY five values: application/json, image/png, image/jpeg, application/zip and
-- application/octet-stream. Nothing else: text/html, image/svg+xml, application/xhtml+xml and every other active type stay refused by SQL, so a stored artifact can never be
-- something a browser would render from our origin. Existing rows are application/json and satisfy the new check. The writer (ArtifactWriter) validates the type
-- and the magic bytes of the images and the zip before it stores anything; the download route serves every non-JSON artifact as an attachment with
-- X-Content-Type-Options: nosniff and Content-Security-Policy: sandbox. Traces (application/zip) are credential-bearing (request headers, cookies) and are served
-- to a tenant Admin only.
--
-- IDEMPOTENT: the drop is guarded by the constraint text, the add by the constraint name.
-- REVERSE: drop the constraint and re-create it as ContentType = N'application/json' (non-JSON rows must be deleted first).

IF OBJECT_ID(N'artifacts.CK_Artifacts_ContentType', N'C') IS NOT NULL
   AND OBJECT_DEFINITION(OBJECT_ID(N'artifacts.CK_Artifacts_ContentType', N'C')) NOT LIKE N'%image/png%'
    ALTER TABLE artifacts.Artifacts DROP CONSTRAINT CK_Artifacts_ContentType;
GO

IF OBJECT_ID(N'artifacts.CK_Artifacts_ContentType', N'C') IS NULL
    ALTER TABLE artifacts.Artifacts WITH CHECK ADD CONSTRAINT CK_Artifacts_ContentType CHECK (
        ContentType COLLATE Latin1_General_BIN IN (N'application/json', N'image/png', N'image/jpeg', N'application/zip', N'application/octet-stream')); -- binary: exact, lower-case
GO
