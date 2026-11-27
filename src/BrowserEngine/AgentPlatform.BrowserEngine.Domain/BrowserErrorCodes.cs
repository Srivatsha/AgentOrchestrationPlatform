// File: BrowserErrorCodes.cs
// The stable codes of the Browser engine and their FIXED model-safe text (BE-C25). No code ever carries exception text, a URL beyond a host, a selector, typed
// text or page text. Only BROWSER_BUSY is retryable (BE-C17): a refused or failed browser action is never repeated by any layer, because a repeat could submit a
// form twice or re-type a password.

namespace AgentPlatform.BrowserEngine.Domain;

/// <summary>Codes returned by the Browser engine.</summary>
public static class BrowserErrorCodes
{
    /// <summary>The engine is not registered in this process (debug environment, missing browsers, or not composed).</summary>
    public const string EngineNotAvailable = "ENGINE_NOT_AVAILABLE";

    /// <summary>The operation is not one of the 24 that have a runtime.</summary>
    public const string OperationNotAvailable = "OPERATION_NOT_AVAILABLE";

    /// <summary>The pinned connection is missing, archived, foreign, has no active revision or its definition is not published: one answer for all of them.</summary>
    public const string ConnectionNotFound = "CONNECTION_NOT_FOUND";

    /// <summary>The active revision's credential pair differs from the tool version's.</summary>
    public const string ConnectionChanged = "CONNECTION_CHANGED";

    /// <summary>The tool's pin or the connection's settings are incomplete or invalid.</summary>
    public const string DefinitionInvalid = "DEFINITION_INVALID";

    /// <summary>The arguments do not fit the operation (lower-case, as the Runner's other tool refusals).</summary>
    public const string InvalidArguments = "invalid_arguments";

    /// <summary>A navigation target or a request was refused by the outbound policy.</summary>
    public const string OutboundBlocked = "OUTBOUND_BLOCKED";

    /// <summary>The session is unknown, closed, expired or belongs to another run, project, tenant or connection: one answer for all of them.</summary>
    public const string SessionLost = "BROWSER_SESSION_LOST";

    /// <summary>A capacity limit was reached before any browser was launched (retryable).</summary>
    public const string Busy = "BROWSER_BUSY";

    /// <summary>The Runner's free memory is under the configured floor, so no browser was launched (a platform fault, not a capacity limit; revision cycle 2).</summary>
    public const string LowMemory = "BROWSER_LOW_MEMORY";

    /// <summary>A limit was hit during a session; the session was closed.</summary>
    public const string ResourceLimit = "BROWSER_RESOURCE_LIMIT";

    /// <summary>The browser kind is not supported (edge, an unknown kind, or firefox while disabled).</summary>
    public const string BrowserNotSupported = "BROWSER_NOT_SUPPORTED";

    /// <summary>attachIfRunning was requested; attaching to a running browser is not supported.</summary>
    public const string AttachNotSupported = "BROWSER_ATTACH_NOT_SUPPORTED";

    /// <summary>The browser could not be started.</summary>
    public const string LaunchFailed = "BROWSER_LAUNCH_FAILED";

    /// <summary>An image, anchor or fuzzy target was given; only selector targets exist.</summary>
    public const string TargetKindNotSupported = "TARGET_KIND_NOT_SUPPORTED";

    /// <summary>The target matched no element within the time limit.</summary>
    public const string ElementNotFound = "ELEMENT_NOT_FOUND";

    /// <summary>The target matched more than one element (targets are strict).</summary>
    public const string TargetNotUnique = "TARGET_NOT_UNIQUE";

    /// <summary>The action did not finish within its time limit.</summary>
    public const string ActionTimeout = "ACTION_TIMEOUT";

    /// <summary>The navigation did not complete (network error, certificate error or a refused redirect).</summary>
    public const string NavigationFailed = "NAVIGATION_FAILED";

    /// <summary>The action failed for a reason the engine does not expose.</summary>
    public const string ActionFailed = "ACTION_FAILED";

    /// <summary>No dialog was open to handle.</summary>
    public const string DialogNotFound = "DIALOG_NOT_FOUND";

    /// <summary>A secure value or a password field's value cannot be read back (part 2).</summary>
    public const string ReadBackRefused = "READ_BACK_REFUSED";

    /// <summary>Secure text is not available in this release (part 2); nothing was typed.</summary>
    public const string SecureTextNotAvailable = "SECURE_TEXT_NOT_AVAILABLE";

    /// <summary>Uploads are not available in this release (part 2); nothing was sent.</summary>
    public const string UploadNotAvailable = "UPLOAD_NOT_AVAILABLE";

    /// <summary>The screenshot could not be taken or stored.</summary>
    public const string ScreenshotFailed = "SCREENSHOT_FAILED";

    /// <summary>The session's audit record could not be written (part 2).</summary>
    public const string AuditFailed = "BROWSER_AUDIT_FAILED";

    /// <summary>The page the secure value would be typed into is not on the browser connection's own approved origin (scheme, host and port of the Active revision's start URL), is not https, or could not be read (BE-C19, fixed protection D4).</summary>
    public const string SecureTextHostNotAllowed = "SECURE_TEXT_HOST_NOT_ALLOWED";

    /// <summary>The element is in a frame of another or an opaque origin (BE-C19).</summary>
    public const string SecureTextFrameNotAllowed = "SECURE_TEXT_FRAME_NOT_ALLOWED";

    /// <summary>The element is not a password input (password field) or a text-like input (username field) (BE-C20).</summary>
    public const string SecureTextTargetNotAllowed = "SECURE_TEXT_TARGET_NOT_ALLOWED";

    /// <summary>The Credential asset of the secure reference does not point at the tool's pinned credential pair (target type and scope of the connection's Active revision) (BE-C18).</summary>
    public const string SecureTextScopeMismatch = "SECURE_TEXT_SCOPE_MISMATCH";

    /// <summary>The fixed secure reference names a credential scope (the retired shape) instead of a Credential asset; nothing was typed (build-destination-simplification, deliverable 4).</summary>
    public const string SecureTextAssetRequired = "SECURE_TEXT_ASSET_REQUIRED";

    /// <summary>The Credential asset named by the secure reference was not found for the run's tenant and project (missing, another project's, or not a Credential asset: one answer).</summary>
    public const string SecureTextAssetNotFound = "SECURE_TEXT_ASSET_NOT_FOUND";

    /// <summary>The credential for a secure text step could not be checked out; nothing was typed.</summary>
    public const string CredentialUnavailable = "CREDENTIAL_UNAVAILABLE";

    /// <summary>The Credential Broker passed every policy check and says the project's login is not in the vault yet (build-project-connections R3-B5); nothing was typed. The Runner turns it into the plain step failure that names the login and the vault entry.</summary>
    public const string LoginNotInVault = "LOGIN_NOT_IN_VAULT";

    /// <summary>A file reference is not an artifact of this run (or does not exist): one answer for every case (BE-C43).</summary>
    public const string UploadNotFound = "UPLOAD_NOT_FOUND";

    /// <summary>A download is larger than 16 MiB; it was cancelled and deleted (BE-C36).</summary>
    public const string DownloadTooLarge = "DOWNLOAD_TOO_LARGE";

    /// <summary>Gets the fixed model-safe text of a code.</summary>
    /// <param name="code">The code.</param>
    /// <returns>The text; an unknown code gets the generic action-failed text.</returns>
    public static string MessageFor(string code) => code switch
    {
        EngineNotAvailable => "The browser engine is not available on this runner, so nothing was run.",
        OperationNotAvailable => "This browser operation is not available, so nothing was run.",
        ConnectionNotFound => "This tool's browser connection is not available, so nothing was run.",
        ConnectionChanged => "This tool's connection changed (a new revision or a different credential scope), so nothing was run and any open browser session was closed.",
        DefinitionInvalid => "This tool's browser connection settings are incomplete or invalid, so nothing was run.",
        InvalidArguments => "The arguments do not fit this browser operation, so nothing was run.",
        OutboundBlocked => "The browser was not allowed to reach that address.",
        SessionLost => "The browser session is not available. Open a new browser session; the earlier one is lost.",
        Busy => "The browser capacity is in use right now. Try again later.",
        LowMemory => "The Runner does not have enough free memory to start a browser. Free memory on the Runner or retry later.",
        ResourceLimit => "The browser session hit a resource limit and was closed.",
        BrowserNotSupported => "That browser kind is not supported.",
        AttachNotSupported => "Attaching to a browser that is already running is not supported.",
        LaunchFailed => "The browser could not be started.",
        TargetKindNotSupported => "Only selector targets are supported (CSS, text, role and name, or test id).",
        ElementNotFound => "No element matched the target in time.",
        TargetNotUnique => "The target matched more than one element; make the selector more specific.",
        ActionTimeout => "The browser action did not finish in time.",
        NavigationFailed => "The page could not be loaded.",
        DialogNotFound => "No dialog was open.",
        ReadBackRefused => "That value cannot be read back.",
        SecureTextNotAvailable => "Secure text is not available in this release, so nothing was typed.",
        UploadNotAvailable => "File upload is not available in this release, so nothing was sent.",
        ScreenshotFailed => "The screenshot could not be taken.",
        AuditFailed => "The browser session could not be recorded in the audit trail, so nothing was run.",
        SecureTextHostNotAllowed => "The secure value is typed only on the browser connection's own site (the origin of its start address, over https). This page is not that site, so nothing was typed.",
        SecureTextFrameNotAllowed => "The secure value is not typed into a frame from another origin. Nothing was typed.",
        SecureTextTargetNotAllowed => "The secure value is not typed into this kind of field. Nothing was typed.",
        SecureTextScopeMismatch => "This tool's Credential asset does not point at its connection's credential, so nothing was typed.",
        SecureTextAssetRequired => "This tool's secure text names a credential scope instead of a Credential asset. Pick a Credential asset in the tool and publish a new version; nothing was typed.",
        SecureTextAssetNotFound => "The Credential asset this tool types was not found for this run's project, so nothing was typed.",
        CredentialUnavailable => "The credential for this tool could not be checked out, so nothing was typed.",
        LoginNotInVault => "The login for this connection is not in the vault yet, so nothing was typed.",
        UploadNotFound => "A file to upload was not found among this run's stored files, so nothing was sent.",
        DownloadTooLarge => "A download was larger than the limit and was discarded.",
        ActionFailed => "The browser action failed.",
        _ => "The browser action failed for an unknown reason.",
    };

    /// <summary>Tells whether a retry of the same call can help. Only BROWSER_BUSY, which is returned before any browser was launched.</summary>
    /// <param name="code">The code.</param>
    /// <returns>True only for BROWSER_BUSY.</returns>
    public static bool IsRetryable(string code) => string.Equals(code, Busy, StringComparison.Ordinal);

    /// <summary>
    /// Tells whether a code ALONE means the platform could not provide a browser (as opposed to a page-level or capacity problem the model can react to). A platform fault ends the
    /// agent step as a node failure and is never handed back to the model. Page errors (element not found, navigation, timeouts), OUTBOUND_BLOCKED and BROWSER_BUSY are not faults.
    /// BROWSER_SESSION_LOST is deliberately NOT in this list: with no session for the call (no open_browser yet, a wrong id, an idle or earlier-closed session) it is model-recoverable;
    /// it is a fault only when it comes back from running a command on a live session, which BrowserToolOutcome.Fail decides.
    /// </summary>
    /// <param name="code">The code.</param>
    /// <returns>True for BROWSER_LOW_MEMORY, BROWSER_LAUNCH_FAILED, ENGINE_NOT_AVAILABLE and BROWSER_AUDIT_FAILED.</returns>
    public static bool IsPlatformFault(string? code) =>
        code is LowMemory or LaunchFailed or EngineNotAvailable or AuditFailed;
}
