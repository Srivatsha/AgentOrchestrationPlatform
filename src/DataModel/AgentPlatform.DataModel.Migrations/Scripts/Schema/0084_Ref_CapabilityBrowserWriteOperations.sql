-- File: 0084_Ref_CapabilityBrowserWriteOperations.sql
-- build-capabilities-17a, owner decision 2026-12-02: seed the remaining browser write operations into the capability list.
-- 0083 (already applied to OwnerTest, not edited) seeded browser with open_browser, navigate_to_url, click, type_into, get_text and extract_table. The Browser engine
-- also runs six more operations that change the page, all Available and classed Write in the BrowserAutomation manifest. This script adds them as data, so an agent
-- version can declare them; each is a write, so a version that allows one needs a second person to publish.
--
-- WHAT THIS ADDS (ref.CapabilityOperations, CapabilityKey browser, IsWrite 1, IsEnabled 1)
--   set_text       Set text            sort 70
--   select_item    Choose from a list  sort 80
--   set_checked    Tick or clear       sort 90
--   send_hotkey    Press keys          sort 100
--   upload_file    Upload a file       sort 110
--   handle_dialog  Answer a dialog     sort 120
--
-- No code change: the browser capability already has its adapter, and every key exists and is Available in connectors.ConnectorOperations (0044, Browser engine manifest).
-- Idempotent: one guarded insert per row, so a re-run adds nothing and never overwrites a value an owner has since changed.
-- REVERSE: DELETE FROM ref.CapabilityOperations WHERE CapabilityKey = N'browser' AND OperationKey IN (N'set_text', N'select_item', N'set_checked', N'send_hotkey', N'upload_file', N'handle_dialog')
--          (only when no agent version declares them; published declarations reference the keys).

SET QUOTED_IDENTIFIER ON;
GO

IF NOT EXISTS (SELECT 1 FROM ref.CapabilityOperations WHERE CapabilityKey = N'browser' AND OperationKey = N'set_text')
    INSERT INTO ref.CapabilityOperations (CapabilityKey, OperationKey, DisplayName, Description, IsWrite, SortOrder, IsEnabled)
    VALUES (N'browser', N'set_text', N'Set text', N'Replace the value of a field in one step.', 1, 70, 1);

IF NOT EXISTS (SELECT 1 FROM ref.CapabilityOperations WHERE CapabilityKey = N'browser' AND OperationKey = N'select_item')
    INSERT INTO ref.CapabilityOperations (CapabilityKey, OperationKey, DisplayName, Description, IsWrite, SortOrder, IsEnabled)
    VALUES (N'browser', N'select_item', N'Choose from a list', N'Choose an entry in a drop-down or list.', 1, 80, 1);

IF NOT EXISTS (SELECT 1 FROM ref.CapabilityOperations WHERE CapabilityKey = N'browser' AND OperationKey = N'set_checked')
    INSERT INTO ref.CapabilityOperations (CapabilityKey, OperationKey, DisplayName, Description, IsWrite, SortOrder, IsEnabled)
    VALUES (N'browser', N'set_checked', N'Tick or clear', N'Tick or clear a check box or radio button.', 1, 90, 1);

IF NOT EXISTS (SELECT 1 FROM ref.CapabilityOperations WHERE CapabilityKey = N'browser' AND OperationKey = N'send_hotkey')
    INSERT INTO ref.CapabilityOperations (CapabilityKey, OperationKey, DisplayName, Description, IsWrite, SortOrder, IsEnabled)
    VALUES (N'browser', N'send_hotkey', N'Press keys', N'Press a key combination on the page.', 1, 100, 1);

IF NOT EXISTS (SELECT 1 FROM ref.CapabilityOperations WHERE CapabilityKey = N'browser' AND OperationKey = N'upload_file')
    INSERT INTO ref.CapabilityOperations (CapabilityKey, OperationKey, DisplayName, Description, IsWrite, SortOrder, IsEnabled)
    VALUES (N'browser', N'upload_file', N'Upload a file', N'Answer a file picker with a file held by the platform.', 1, 110, 1);

IF NOT EXISTS (SELECT 1 FROM ref.CapabilityOperations WHERE CapabilityKey = N'browser' AND OperationKey = N'handle_dialog')
    INSERT INTO ref.CapabilityOperations (CapabilityKey, OperationKey, DisplayName, Description, IsWrite, SortOrder, IsEnabled)
    VALUES (N'browser', N'handle_dialog', N'Answer a dialog', N'Accept or dismiss an alert, confirm or prompt the page raises.', 1, 120, 1);
GO
