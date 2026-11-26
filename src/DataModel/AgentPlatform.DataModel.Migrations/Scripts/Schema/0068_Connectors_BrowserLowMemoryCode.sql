-- File: 0068_Connectors_BrowserLowMemoryCode.sql
-- build-browser-connection-wizard revision cycle 2: the Browser start-page probe reports a launch refused for the Runner's free-memory floor as BROWSER_LOW_MEMORY
-- (it used to be BROWSER_BUSY, which is now only a real capacity limit). Numbered 0068 (0066 and 0067 are taken; the script is idempotent and the file name is the only carrier).
--
-- WHAT THIS CHANGES (connectors.ConnectionTests only)
--   CK_ConnectionTests_ResultCode    also allows BROWSER_LOW_MEMORY (0066 allowed the codes up to BROWSER_UNAVAILABLE).
--
-- IDEMPOTENT: the constraint is replaced only while its stored definition does not yet name the new value.
-- REVERSE: set BROWSER_LOW_MEMORY rows to NULL ResultCode or delete them, then drop and re-add the constraint with the 0066 value list.

IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_ConnectionTests_ResultCode' AND parent_object_id = OBJECT_ID(N'connectors.ConnectionTests') AND definition NOT LIKE N'%BROWSER_LOW_MEMORY%')
BEGIN
    ALTER TABLE connectors.ConnectionTests DROP CONSTRAINT CK_ConnectionTests_ResultCode;
    ALTER TABLE connectors.ConnectionTests ADD CONSTRAINT CK_ConnectionTests_ResultCode CHECK (ResultCode IS NULL OR ResultCode IN (
        N'OK', N'HOST_NOT_ALLOWED', N'PRIVATE_ADDRESS', N'DNS_FAILED', N'CONNECT_FAILED', N'TLS_FAILED', N'TIMEOUT', N'HTTP_STATUS', N'REDIRECT_NOT_FOLLOWED',
        N'BROWSER_NAVIGATION_FAILED', N'BROWSER_BLOCKED', N'BROWSER_BUSY', N'BROWSER_UNAVAILABLE', N'BROWSER_LOW_MEMORY'));
END
GO
