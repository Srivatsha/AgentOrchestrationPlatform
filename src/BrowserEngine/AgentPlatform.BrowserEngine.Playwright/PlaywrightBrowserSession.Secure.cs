// File: PlaywrightBrowserSession.Secure.cs
// Secure text and uploads of PlaywrightBrowserSession (build-browser-engine part 2; BE-C19..BE-C22, BE-C31, BE-C33, BE-C43). The secure typing follows the normative order of
// threat model 7.3 on ONE element handle:
//   1. resolve the target to one strict element handle;
//   2. read the facts at this moment (top-level URL, the real origin of every frame from the element up to the main frame, the element's own origin, the element kind) and let the
//      pure SecureTextGuard decide; a refusal is audited (best effort) and nothing is typed;
//   3. stop and store the trace chunk (tracing stays off for the rest of the session), mark the element secure (masking and read-back refusal);
//   4. write the REQUIRED audit; a failure refuses the step and nothing is typed;
//   5. fill the SAME handle (a navigation after step 2 detaches it, so the value can never land on another document), then clear the holder, then check (without reading the value)
//      that the element is the active element and holds as many characters as were typed; a mismatch fails ACTION_FAILED and is audited.
// Frame origins are the BROWSER-reported frame URLs (a page script can overwrite self.origin, so it is only an additional AND check).
// The value is revealed only in step 5, held in one local string for the one call, never logged, never put in a result, an exception text or a span.
// Uploads attach files the runtime resolved from THIS run's artifacts: they are written to a random folder under the session profile, set on the file input after the
// REQUIRED audit, and the folder is deleted in finally (BE-C43).

using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Policy;
using AgentPlatform.BrowserEngine.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace AgentPlatform.BrowserEngine.Playwright;

internal sealed partial class PlaywrightBrowserSession
{
    /// <summary>The marker attribute a secure element carries so screenshots mask it and reads of it are refused.</summary>
    private const string SecureMarker = "data-ap-secure";

    /// <summary>Reads what the guard needs about an element; a constant script, no arguments.</summary>
    private const string ElementFactsScript =
        "el => ({ tag: el.tagName.toLowerCase(), type: (el instanceof HTMLInputElement) ? (el.type || '') : '', editable: el.isContentEditable === true, " +
        "disabled: el.disabled === true || el.readOnly === true, hidden: ((el instanceof HTMLInputElement) && el.type === 'hidden') || el.getClientRects().length === 0, origin: self.origin })";

    private readonly List<IElementHandle> _secureHandles = new();
    private bool _secureTyped;

    /// <summary>Types a secure value into one element (see the file header for the order).</summary>
    private async Task<BrowserCommandResult> SecureTypeAsync(SecureTypeCommand command, long refusalsBefore, CancellationToken ct)
    {
        var page = await CurrentPageAsync().ConfigureAwait(false);
        var handle = await Locate(page, command.Target).ElementHandleAsync(new LocatorElementHandleOptions { Timeout = command.TimeoutMs }).ConfigureAwait(false);
        if (handle is null)
        {
            return BrowserCommandResult.Fail(BrowserErrorCodes.ElementNotFound);
        }

        var owner = await handle.OwnerFrameAsync().ConfigureAwait(false);
        var checkedPage = owner?.Page ?? page;
        var facts = await ReadSecureFactsAsync(handle, owner, checkedPage.Url).ConfigureAwait(false);
        var hostAllowed = false;
        if (facts is not null && BrowserUrlNormaliser.TryNormaliseUrl(facts.TopUrl, out var topUrl) && topUrl.Host.Kind == HostKind.Name)
        {
            hostAllowed = await command.Context.HostAllowedAsync(topUrl.Host.Text, ct).ConfigureAwait(false); // asked at the moment of typing, fails closed on any doubt
        }

        var refusal = facts is null
            ? BrowserErrorCodes.SecureTextFrameNotAllowed
            : SecureTextGuard.Decide(facts, command.Field, _ => hostAllowed, command.Context.AllowPlainHttp, out _);
        var host = HostOf(checkedPage.Url);
        if (refusal is not null)
        {
            await TryRefusedAsync(command, refusal, host, ct).ConfigureAwait(false);
            command.Secret.Clear();
            return BrowserCommandResult.Fail(refusal);
        }

        await StopTraceChunkAsync().ConfigureAwait(false);
        await handle.EvaluateAsync("(el, name) => el.setAttribute(name, '1')", SecureMarker).ConfigureAwait(false);
        lock (_lock)
        {
            _secureHandles.Add(handle);
            _secureTyped = true;
        }

        try
        {
            await command.Context.BeforeTypingAsync(new SecureTextFacts(host, command.Field, FrameDepth(owner)), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Browser session {Session}: the secure text audit record could not be written ({FailureType}); nothing was typed.", _request.SessionLabel, ex.GetType().Name);
            command.Secret.Clear();
            return BrowserCommandResult.Fail(BrowserErrorCodes.AuditFailed);
        }

        var text = command.Secret.Reveal();
        var typedLength = text.Length;
        try
        {
            await handle.FillAsync(text, new ElementHandleFillOptions { Timeout = command.TimeoutMs }).ConfigureAwait(false);
        }
        finally
        {
            text = string.Empty;
            command.Secret.Clear();
        }

        if (!await FillLandedAsync(handle, typedLength).ConfigureAwait(false))
        {
            _logger.LogWarning("Browser session {Session}: the secure text did not land in the focused element as expected; the step fails.", _request.SessionLabel);
            await TryRefusedAsync(command, BrowserErrorCodes.ActionFailed, host, ct).ConfigureAwait(false);
            return BrowserCommandResult.Fail(BrowserErrorCodes.ActionFailed);
        }

        return await FinishActionAsync(checkedPage, command.Wait, command.TimeoutMs, refusalsBefore, new JsonObject { ["succeeded"] = true }).ConfigureAwait(false);
    }

    /// <summary>Checks, without reading the value, that the secure fill landed: the element is its document's active element and holds exactly as many characters as were typed.</summary>
    /// <param name="handle">The element that was filled.</param>
    /// <param name="typedLength">The number of characters typed.</param>
    /// <returns>False on a mismatch (a page that moved focus or rewrote the field); true when it matched or could not be checked because the document was replaced.</returns>
    private async Task<bool> FillLandedAsync(IElementHandle handle, int typedLength)
    {
        try
        {
            return await handle.EvaluateAsync<bool>("(el, n) => el === el.ownerDocument.activeElement && typeof el.value === 'string' && el.value.length === n", typedLength).ConfigureAwait(false);
        }
        catch (PlaywrightException)
        {
            return true; // the document was replaced after the fill (a navigation): nothing to compare
        }
    }

    /// <summary>Calls the best-effort refusal audit; a failure is logged by type and never changes the refusal.</summary>
    private async Task TryRefusedAsync(SecureTypeCommand command, string reason, string host, CancellationToken ct)
    {
        try
        {
            await command.Context.RefusedAsync(reason, string.IsNullOrEmpty(host) ? "none" : host, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Browser session {Session}: the secure text refusal audit failed ({FailureType}); the refusal stands.", _request.SessionLabel, ex.GetType().Name);
        }
    }

    /// <summary>Reads the page facts for the guard: the browser-reported origin of every frame up to the main frame, the element's own origin and its kind.</summary>
    /// <returns>The facts, or null when an origin could not be read (the caller refuses).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Each frame's origin comes from the URL the BROWSER reports for that frame (frame.Url, normalised); a page script cannot change it (it can overwrite self.origin, so that is never the source).
    /// 2. The element's origin comes from its owner frame's URL (or the page URL for a top-level element).
    /// 3. self.origin is read as an additional AND check: when it differs from the URL-derived origin the origin becomes "null" (refused).
    /// </remarks>
    private static async Task<SecureTextPageFacts?> ReadSecureFactsAsync(IElementHandle handle, IFrame? owner, string topUrl)
    {
        try
        {
            var origins = new List<string>();
            for (var frame = owner; frame is not null; frame = frame.ParentFrame)
            {
                origins.Add(await OriginOfFrameAsync(frame).ConfigureAwait(false));
            }

            var element = await handle.EvaluateAsync<JsonElement>(ElementFactsScript).ConfigureAwait(false);
            var urlOrigin = UrlOrigin(owner?.Url ?? topUrl);
            var selfOrigin = element.GetProperty("origin").GetString() ?? "null";
            var elementOrigin = string.Equals(urlOrigin, selfOrigin, StringComparison.Ordinal) ? urlOrigin : "null";
            return new SecureTextPageFacts(
                topUrl, origins, elementOrigin, element.GetProperty("tag").GetString() ?? string.Empty, (element.GetProperty("type").GetString() ?? string.Empty).ToLowerInvariant(),
                element.GetProperty("editable").GetBoolean(), element.GetProperty("disabled").GetBoolean(), element.GetProperty("hidden").GetBoolean());
        }
        catch (PlaywrightException)
        {
            return null;
        }
    }

    /// <summary>The origin text of a browser-reported URL, or "null" when it is not an http(s) URL with a name host (about:, blob:, data:, address literals).</summary>
    /// <param name="url">The URL the browser reported for a frame or page.</param>
    private static string UrlOrigin(string url) =>
        BrowserUrlNormaliser.TryNormaliseUrl(url, out var normalised) && normalised.Host.Kind == HostKind.Name ? SecureTextGuard.OriginOf(normalised) : "null";

    /// <summary>The origin of one frame: from the browser-reported frame URL, confirmed by self.origin (an additional check only).</summary>
    /// <remarks>
    /// Steps:
    /// 1. Derive the origin from frame.Url; "null" when it is not an http(s) name URL.
    /// 2. Evaluate self.origin in the frame; when it is not exactly the URL-derived origin (a spoof or a sandboxed document) the answer is "null".
    /// </remarks>
    private static async Task<string> OriginOfFrameAsync(IFrame frame)
    {
        var urlOrigin = UrlOrigin(frame.Url);
        if (urlOrigin == "null")
        {
            return "null";
        }

        try
        {
            var self = await frame.EvaluateAsync<string>("() => self.origin").ConfigureAwait(false);
            return string.Equals(self, urlOrigin, StringComparison.Ordinal) ? urlOrigin : "null";
        }
        catch (PlaywrightException)
        {
            return "null";
        }
    }

    /// <summary>How many frames deep an element's frame is (0 = the main document).</summary>
    private static int FrameDepth(IFrame? owner)
    {
        var depth = 0;
        for (var frame = owner?.ParentFrame; frame is not null; frame = frame.ParentFrame)
        {
            depth++;
        }

        return depth;
    }

    /// <summary>Tells whether the target is a secure element (a password input, one marked secure, one inside such, or one that received a secure value): its value is never read back (BE-C33).</summary>
    /// <remarks>
    /// Steps:
    /// 1. A constant script on the element: a password input, the marker on it or an ancestor.
    /// 2. The element compared with every handle that received a secure value (a page that stripped the marker is still caught).
    /// </remarks>
    private async Task<bool> IsSecureTargetAsync(ILocator locator, int timeoutMs)
    {
        if (await locator.EvaluateAsync<bool>("el => (el instanceof HTMLInputElement && el.type === 'password') || (el.closest && el.closest('[" + SecureMarker + "]') !== null)", null, new LocatorEvaluateOptions { Timeout = timeoutMs }).ConfigureAwait(false))
        {
            return true;
        }

        IElementHandle[] handles;
        lock (_lock)
        {
            handles = _secureHandles.ToArray();
        }

        foreach (var secure in handles)
        {
            try
            {
                if (await locator.EvaluateAsync<bool>("(el, other) => el === other || other.contains(el)", secure, new LocatorEvaluateOptions { Timeout = timeoutMs }).ConfigureAwait(false))
                {
                    return true;
                }
            }
            catch (PlaywrightException)
            {
                // the handle is detached (its document is gone); there is nothing to compare with
            }
        }

        return false;
    }

    /// <summary>Attaches files to a file input (BE-C43).</summary>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the strict file input (the target, or the page's single input of type file).
    /// 2. Write the REQUIRED audit with the page host; a failure refuses the step and nothing is set.
    /// 3. Write each file under a random folder in the session profile with its sanitised name, set the files, and delete the folder in finally.
    /// </remarks>
    private async Task<BrowserCommandResult> UploadAsync(UploadFilesCommand command, long refusalsBefore, CancellationToken ct)
    {
        var page = await CurrentPageAsync().ConfigureAwait(false);
        var locator = command.Target is null ? page.Locator("input[type=file]") : Locate(page, command.Target);
        var handle = await locator.ElementHandleAsync(new LocatorElementHandleOptions { Timeout = command.TimeoutMs }).ConfigureAwait(false);
        if (handle is null || !await handle.EvaluateAsync<bool>("el => el instanceof HTMLInputElement && el.type === 'file'").ConfigureAwait(false))
        {
            return BrowserCommandResult.Fail(BrowserErrorCodes.TargetKindNotSupported);
        }

        try
        {
            await command.BeforeUploadAsync(HostOf(page.Url), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Browser session {Session}: the upload audit record could not be written ({FailureType}); nothing was set.", _request.SessionLabel, ex.GetType().Name);
            return BrowserCommandResult.Fail(BrowserErrorCodes.AuditFailed);
        }

        var folder = Path.Combine(_request.ProfileDirectory, "uploads", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            var paths = new List<string>();
            var index = 0;
            foreach (var file in command.Files)
            {
                var path = Path.Combine(folder, (index++).ToString(System.Globalization.CultureInfo.InvariantCulture) + "-" + SafeFileName(file.Name));
                await File.WriteAllBytesAsync(path, file.Content, ct).ConfigureAwait(false);
                paths.Add(path);
            }

            await handle.SetInputFilesAsync(paths, new ElementHandleSetInputFilesOptions { Timeout = command.TimeoutMs }).ConfigureAwait(false);
        }
        finally
        {
            TryDeleteFolder(folder);
        }

        return await FinishActionAsync(page, command.Wait, command.TimeoutMs, refusalsBefore, new JsonObject { ["succeeded"] = true, ["fileCount"] = command.Files.Count }).ConfigureAwait(false);
    }

    /// <summary>Keeps letters, digits, dot, dash and underscore of a file name (at most 80 characters); never a path.</summary>
    internal static string SafeFileName(string name)
    {
        var cleaned = new string(Path.GetFileName(name).Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').ToArray()).Trim('.');
        return cleaned.Length == 0 ? "file" : cleaned.Length > 80 ? cleaned[^80..] : cleaned;
    }

    /// <summary>Deletes a folder, ignoring a failure (it is deleted with the profile at close anyway).</summary>
    private void TryDeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug("Browser session {Session}: an upload folder could not be deleted ({FailureType}).", _request.SessionLabel, ex.GetType().Name);
        }
    }
}
