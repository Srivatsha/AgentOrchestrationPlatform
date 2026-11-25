// File: BrowserArgumentBinder.cs
// Turns the model's arguments plus the tool's FIXED parameters into one validated command (BE-C18, BE-C28, BE-C50; brief deliverable 4). It runs before any session is
// touched, so a refusal here means nothing was sent to a browser. Rules, each enforced here:
//   * the JSON is a bounded object (64 KiB, depth 8); the tool's fixed parameters are merged OVER the model's arguments (the model cannot override a fixed value);
//   * only the keys of the operation's schema are accepted (additionalProperties is false), plus the runtime-level optional "sessionId" which is removed first;
//   * "secureTextRef" is accepted ONLY from the tool's fixed parameters and only for type_into, as { credentialAsset, field } (a Credential asset name, build-destination-simplification
//     deliverable 4); one in the model's arguments is refused invalid_arguments before anything is merged (the model can neither supply nor override the asset, BE-C18); the retired
//     { credentialScope } shape is refused SECURE_TEXT_ASSET_REQUIRED; for every other operation it is refused invalid_arguments and no lease is ever resolved (BE-C28);
//   * targets are strictSelector only; fuzzySelector, anchor and image are refused TARGET_KIND_NOT_SUPPORTED (BE-C50); frames are written in the selector (BrowserTarget);
//   * open_browser: attachIfRunning is refused BROWSER_ATTACH_NOT_SUPPORTED, edge and firefox BROWSER_NOT_SUPPORTED, incognito is accepted and has no effect (every session is
//     already isolated, BE-C13, BE-C45);
//   * get_text with method ocr, type_into with inputMode hardware, click types down and up, and upload_file are refused (no runtime).
// Times are clamped to the session maximum. Nothing here parses a URL host (the runtime does, with the session's egress policy).

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Domain;

namespace AgentPlatform.BrowserEngine.Application.Execution;

/// <summary>What open_browser asks for.</summary>
/// <param name="Url">The first URL (not yet policy-checked).</param>
/// <param name="Kind">The browser kind.</param>
/// <param name="CloseOnFinish">Close the session when the node that opened it ends.</param>
/// <param name="TimeoutMs">The time budget of the first navigation.</param>
public sealed record OpenBrowserRequest(string Url, BrowserKind Kind, bool CloseOnFinish, int TimeoutMs);

/// <summary>What upload_file asks for (the references are not resolved yet).</summary>
/// <param name="Target">The file input, or null for the page's single file input.</param>
/// <param name="FileRefs">The artifact ids as text (1 to 10).</param>
/// <param name="TimeoutMs">The time budget.</param>
/// <param name="Wait">The page-load wait after the upload.</param>
public sealed record UploadRequest(BrowserTarget? Target, IReadOnlyList<string> FileRefs, int TimeoutMs, LoadWait Wait);

/// <summary>The result of binding: a command, an open request, a secure text request or an upload request, or a refusal code.</summary>
/// <param name="SessionId">The session handle the call named, or null (the run's only session is used).</param>
/// <param name="Command">The command to run on a session, or null.</param>
/// <param name="Open">The open request, or null.</param>
/// <param name="ErrorCode">The refusal code, or null when binding succeeded.</param>
public sealed record BoundBrowserCall(string? SessionId, BrowserCommand? Command, OpenBrowserRequest? Open, string? ErrorCode, SecureTextRequest? Secure = null, UploadRequest? Upload = null)
{
    /// <summary>True when binding succeeded.</summary>
    public bool IsOk => ErrorCode is null;

    /// <summary>Builds a refusal.</summary>
    /// <param name="code">The code.</param>
    /// <returns>The refusal.</returns>
    public static BoundBrowserCall Refuse(string code) => new(null, null, null, code);
}

/// <summary>Binds arguments to commands.</summary>
public static class BrowserArgumentBinder
{
    private const int MaxJsonBytes = 64 * 1024;
    private const int MaxTextLength = 10_000;
    private static readonly Regex AttributeName = new("^[A-Za-z_:][-A-Za-z0-9_:.]{0,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex KeyName = new("^[A-Za-z0-9]{1,20}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly string[] CommonElementKeys = { "target", "timeoutMs", "waitForPageLoad" };

    private static readonly Dictionary<string, string[]> AllowedKeys = new(StringComparer.Ordinal)
    {
        ["open_browser"] = new[] { "url", "browser", "incognito", "attachIfRunning", "closeOnFinish" },
        ["navigate_to_url"] = new[] { "url", "waitForPageLoad", "timeoutMs" },
        ["go_back"] = new[] { "waitForPageLoad", "timeoutMs" },
        ["go_forward"] = new[] { "waitForPageLoad", "timeoutMs" },
        ["refresh_page"] = new[] { "waitForPageLoad", "timeoutMs" },
        ["close_tab"] = new[] { "tabId" },
        ["get_page_url"] = Array.Empty<string>(),
        ["handle_dialog"] = new[] { "action", "promptText", "timeoutMs" },
        ["upload_file"] = new[] { "fileRefs", "timeoutMs", "target" },
        ["wait_for_page_load"] = new[] { "state", "timeoutMs" },
        ["click"] = new[] { "clickType", "mouseButton", "keyModifiers", "verifyOutcome" }.Concat(CommonElementKeys).ToArray(),
        ["type_into"] = new[] { "text", "secureTextRef", "clearField", "clickBeforeTyping", "inputMode" }.Concat(CommonElementKeys).ToArray(),
        ["set_text"] = new[] { "text" }.Concat(CommonElementKeys).ToArray(),
        ["hover"] = new[] { "durationMs" }.Concat(CommonElementKeys).ToArray(),
        ["set_checked"] = new[] { "checked" }.Concat(CommonElementKeys).ToArray(),
        ["select_item"] = new[] { "item", "index" }.Concat(CommonElementKeys).ToArray(),
        ["send_hotkey"] = new[] { "keys" }.Concat(CommonElementKeys).ToArray(),
        ["scroll"] = new[] { "direction", "amountPx" }.Concat(CommonElementKeys).ToArray(),
        ["get_text"] = new[] { "method", "ignoreHidden" }.Concat(CommonElementKeys).ToArray(),
        ["get_attribute"] = new[] { "attribute" }.Concat(CommonElementKeys).ToArray(),
        ["extract_table"] = new[] { "columns", "maxRows", "pagination" }.Concat(CommonElementKeys).ToArray(),
        ["element_exists"] = CommonElementKeys,
        ["wait_for_element"] = new[] { "state" }.Concat(CommonElementKeys).ToArray(),
        ["take_screenshot"] = new[] { "fullPage", "format" }.Concat(CommonElementKeys).ToArray(),
    };

    /// <summary>Binds one call.</summary>
    /// <param name="operationKey">The effective operation key of the pinned tool.</param>
    /// <param name="argumentsJson">The model's arguments.</param>
    /// <param name="fixedParametersJson">The tool's fixed parameter values, or null.</param>
    /// <param name="defaultTimeoutMs">The default time budget.</param>
    /// <param name="maxTimeoutMs">The largest time budget.</param>
    /// <returns>The bound call, or a refusal with a stable code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse an operation key with no runtime (OPERATION_NOT_AVAILABLE) and an unparsable, oversized or non-object argument text (invalid_arguments).
    /// 2. Merge the fixed parameters over the arguments; take out sessionId; refuse secureTextRef (see the file header) and any key the operation does not declare.
    /// 3. Bind per operation: read each declared value with its type and range; targets through the selector grammar; times clamped.
    /// </remarks>
    public static BoundBrowserCall Bind(string operationKey, string? argumentsJson, string? fixedParametersJson, int defaultTimeoutMs, int maxTimeoutMs)
    {
        if (!BrowserConstants.HasRuntime(operationKey))
        {
            return BoundBrowserCall.Refuse(BrowserErrorCodes.OperationNotAvailable);
        }

        if (!TryParseObject(argumentsJson, out var args) || !TryParseObject(fixedParametersJson, out var fixedValues, allowEmpty: true))
        {
            return BoundBrowserCall.Refuse(BrowserErrorCodes.InvalidArguments);
        }

        // BE-C18: a secure reference comes ONLY from the tool's fixed parameters; one in the model's arguments (for any operation) is refused before anything is merged.
        if (args!.ContainsKey("secureTextRef") || fixedValues!.ContainsKey("sessionId"))
        {
            return BoundBrowserCall.Refuse(BrowserErrorCodes.InvalidArguments);
        }

        foreach (var pair in fixedValues!)
        {
            args![pair.Key] = pair.Value?.DeepClone();
        }

        string? sessionId = null;
        if (args!.TryGetPropertyValue("sessionId", out var sessionNode))
        {
            if (sessionNode is not JsonValue sessionValue || !sessionValue.TryGetValue<string>(out sessionId) || sessionId.Length is < 1 or > 64)
            {
                return BoundBrowserCall.Refuse(BrowserErrorCodes.InvalidArguments);
            }

            args.Remove("sessionId");
        }

        (string Asset, string Field)? secureRef = null;
        if (args.TryGetPropertyValue("secureTextRef", out var secureNode))
        {
            // BE-C28: only type_into resolves a secure reference, and it carries no literal text beside it.
            if (operationKey != "type_into" || args.ContainsKey("text"))
            {
                return BoundBrowserCall.Refuse(BrowserErrorCodes.InvalidArguments);
            }

            var read = TryReadSecureRef(secureNode, out var parsedRef);
            if (read is not null)
            {
                return BoundBrowserCall.Refuse(read);
            }

            secureRef = parsedRef;
            args.Remove("secureTextRef");
        }

        var allowed = AllowedKeys[operationKey];
        if (args.Any(p => !allowed.Contains(p.Key, StringComparer.Ordinal)))
        {
            return BoundBrowserCall.Refuse(BrowserErrorCodes.InvalidArguments);
        }

        var reader = new ArgumentReader(args, defaultTimeoutMs, maxTimeoutMs) { SecureRef = secureRef };
        var bound = BindOperation(operationKey, reader);
        if (reader.Error is not null)
        {
            return BoundBrowserCall.Refuse(reader.Error);
        }

        return bound with { SessionId = sessionId };
    }

    /// <summary>Reads the fixed secure reference: an object with credentialAsset (a Credential asset name) and an optional field (username or password).</summary>
    /// <param name="node">The secureTextRef value.</param>
    /// <param name="secureRef">The asset name and field when the reference is well formed.</param>
    /// <returns>Null when well formed; SECURE_TEXT_ASSET_REQUIRED for the retired credentialScope shape (or no usable asset name); invalid_arguments for anything else.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Not an object: invalid_arguments. A credentialScope key (the retired shape of a stored tool): SECURE_TEXT_ASSET_REQUIRED, never mapped to an asset.
    /// 2. Only credentialAsset and field are accepted; credentialAsset must be a non-blank name of at most 200 characters without control characters.
    /// 3. field defaults to password and is username or password.
    /// </remarks>
    private static string? TryReadSecureRef(JsonNode? node, out (string Asset, string Field) secureRef)
    {
        secureRef = default;
        if (node is not JsonObject obj)
        {
            return BrowserErrorCodes.InvalidArguments;
        }

        if (obj.ContainsKey("credentialScope"))
        {
            return BrowserErrorCodes.SecureTextAssetRequired;
        }

        if (obj.Any(p => p.Key is not ("credentialAsset" or "field")))
        {
            return BrowserErrorCodes.InvalidArguments;
        }

        if (obj["credentialAsset"] is not JsonValue assetValue || !assetValue.TryGetValue<string>(out var asset) || string.IsNullOrWhiteSpace(asset) || asset.Length > 200 || asset.Any(char.IsControl))
        {
            return BrowserErrorCodes.SecureTextAssetRequired;
        }

        var field = "password";
        if (obj["field"] is { } fieldNode && !(fieldNode is JsonValue fieldValue && fieldValue.TryGetValue<string>(out field!) && field is "username" or "password"))
        {
            return BrowserErrorCodes.InvalidArguments;
        }

        secureRef = (asset, field);
        return null;
    }

    /// <summary>Binds the operation-specific values.</summary>
    private static BoundBrowserCall BindOperation(string operationKey, ArgumentReader r)
    {
        switch (operationKey)
        {
            case "open_browser":
                {
                    // url is optional (owner, 2026-11-25): empty means the connection's start page; a relative address is resolved against
                    // the start URL by the runtime (StartUrlResolver), and the result is checked by the navigation rules as before.
                    var url = r.OptionalString("url", 8192);
                    var browser = r.OptionalString("browser", 20) ?? "chrome";
                    r.OptionalBool("incognito");
                    if (r.OptionalBool("attachIfRunning") == true)
                    {
                        return r.Fail(BrowserErrorCodes.AttachNotSupported);
                    }

                    var closeOnFinish = r.OptionalBool("closeOnFinish") ?? false;
                    if (browser != "chrome")
                    {
                        return r.Fail(browser is "edge" or "firefox" ? BrowserErrorCodes.BrowserNotSupported : BrowserErrorCodes.InvalidArguments);
                    }

                    return r.Ok(null, new OpenBrowserRequest(url ?? string.Empty, BrowserKind.Chromium, closeOnFinish, r.DefaultTimeoutMs));
                }

            case "navigate_to_url":
                return r.Ok(new NavigateCommand(r.RequiredString("url", 8192) ?? string.Empty, r.Wait(), r.Timeout()));
            case "go_back":
            case "go_forward":
            case "refresh_page":
                return r.Ok(new HistoryCommand(operationKey, r.Wait(), r.Timeout()));
            case "close_tab":
                return r.Ok(new CloseTabCommand(r.OptionalString("tabId", 64)));
            case "get_page_url":
                return r.Ok(new GetPageUrlCommand());
            case "handle_dialog":
                {
                    var action = r.RequiredEnum("action", "accept", "dismiss");
                    return r.Ok(new HandleDialogCommand(action == "accept", r.OptionalString("promptText", MaxTextLength), r.Timeout()));
                }

            case "upload_file":
                return r.OkUpload(r.Target(required: false), r.StringList("fileRefs", 10, 64), r.Timeout(), r.Wait());
            case "wait_for_page_load":
                {
                    var state = r.OptionalEnum("state", "complete", "interactive", "complete");
                    return r.Ok(new WaitForPageLoadCommand(state == "interactive" ? LoadWait.Interactive : LoadWait.Complete, r.Timeout()));
                }

            case "click":
                {
                    var target = r.Target(required: true);
                    var clickType = r.OptionalEnum("clickType", "single", "single", "double", "down", "up");
                    if (clickType is "down" or "up")
                    {
                        return r.Fail(BrowserErrorCodes.InvalidArguments);
                    }

                    // "middle" is refused (INVALID_ARGUMENTS, the enum does not list it): on Linux a middle click pastes the PRIMARY selection into the focused field, a path around secure text.
                    var button = r.OptionalEnum("mouseButton", "left", "left", "right");
                    var modifiers = r.Modifiers();
                    var verify = r.OptionalBool("verifyOutcome") ?? false;
                    return r.Ok(new ClickCommand(target!, clickType == "double", button, modifiers, r.Timeout(), verify ? LoadWait.Complete : r.Wait()));
                }

            case "type_into":
                {
                    var target = r.Target(required: true);
                    if (r.OptionalEnum("inputMode", "simulate", "simulate", "hardware") == "hardware")
                    {
                        return r.Fail(BrowserErrorCodes.InvalidArguments);
                    }

                    if (r.SecureRef is { } secure)
                    {
                        return r.OkSecure(new SecureTextRequest(target!, secure.Asset, secure.Field, r.Timeout(), r.Wait()));
                    }

                    var text = r.RequiredString("text", MaxTextLength, allowEmpty: true);
                    return r.Ok(new TypeIntoCommand(target!, text ?? string.Empty, r.OptionalBool("clearField") ?? false, r.OptionalBool("clickBeforeTyping") ?? false, r.Timeout(), r.Wait()));
                }

            case "set_text":
                {
                    var target = r.Target(required: true);
                    return r.Ok(new SetTextCommand(target!, r.RequiredString("text", MaxTextLength, allowEmpty: true) ?? string.Empty, r.Timeout(), r.Wait()));
                }

            case "hover":
                {
                    var target = r.Target(required: true);
                    return r.Ok(new HoverCommand(target!, r.OptionalInt("durationMs", 0, 10_000) ?? 0, r.Timeout(), r.Wait()));
                }

            case "set_checked":
                {
                    var target = r.Target(required: true);
                    var desired = r.RequiredBool("checked");
                    return r.Ok(new SetCheckedCommand(target!, desired, r.Timeout(), r.Wait()));
                }

            case "select_item":
                {
                    var target = r.Target(required: true);
                    var item = r.OptionalString("item", 500);
                    var index = r.OptionalInt("index", 0, 10_000);
                    if ((item is null) == (index is null))
                    {
                        return r.Fail(BrowserErrorCodes.InvalidArguments);
                    }

                    return r.Ok(new SelectItemCommand(target!, item, index, r.Timeout(), r.Wait()));
                }

            case "send_hotkey":
                return r.Ok(new SendHotkeyCommand(r.Keys(), r.Target(required: false), r.Timeout(), r.Wait()));
            case "scroll":
                {
                    var direction = r.RequiredEnum("direction", "up", "down", "left", "right");
                    return r.Ok(new ScrollCommand(direction ?? "down", r.OptionalInt("amountPx", 1, 100_000) ?? 600, r.Target(required: false), r.Timeout(), r.Wait()));
                }

            case "get_text":
                {
                    var target = r.Target(required: true);
                    if (r.OptionalEnum("method", "dom", "dom", "ocr") == "ocr")
                    {
                        return r.Fail(BrowserErrorCodes.InvalidArguments);
                    }

                    return r.Ok(new GetTextCommand(target!, r.OptionalBool("ignoreHidden") ?? false, r.Timeout(), r.Wait()));
                }

            case "get_attribute":
                {
                    var target = r.Target(required: true);
                    var attribute = r.RequiredString("attribute", 64);
                    if (attribute is null || !AttributeName.IsMatch(attribute))
                    {
                        return r.Fail(BrowserErrorCodes.InvalidArguments);
                    }

                    return r.Ok(new GetAttributeCommand(target!, attribute, r.Timeout(), r.Wait()));
                }

            case "extract_table":
                return BindExtractTable(r);
            case "element_exists":
                return r.Ok(new ElementExistsCommand(r.Target(required: true)!, r.Timeout(), r.Wait()));
            case "wait_for_element":
                {
                    var target = r.Target(required: true);
                    var state = r.RequiredEnum("state", "appear", "disappear");
                    return r.Ok(new WaitForElementCommand(target!, state == "appear", r.Timeout(), r.Wait()));
                }

            case "take_screenshot":
                {
                    var target = r.Target(required: false);
                    var format = r.OptionalEnum("format", "png", "png", "jpeg");
                    return r.Ok(new TakeScreenshotCommand(target, r.OptionalBool("fullPage") ?? false, format == "jpeg", r.Timeout(), r.Wait()));
                }

            default:
                return r.Fail(BrowserErrorCodes.OperationNotAvailable);
        }
    }

    /// <summary>Binds extract_table: target, columns, maxRows (capped at 1,000), pagination by a next-button selector.</summary>
    private static BoundBrowserCall BindExtractTable(ArgumentReader r)
    {
        var target = r.Target(required: true);
        var columns = r.StringArray("columns", 100, 128);
        var maxRows = Math.Min(r.OptionalInt("maxRows", 1, 100_000) ?? BrowserLimits.MaxRecords, BrowserLimits.MaxRecords);
        BrowserTarget? next = null;
        var maxPages = BrowserLimits.MaxTablePages;
        if (r.Raw("pagination") is { } pagination)
        {
            if (pagination is not JsonObject pageObject || pageObject.Any(p => p.Key is not ("nextButton" or "maxPages")))
            {
                return r.Fail(BrowserErrorCodes.InvalidArguments);
            }

            var inner = new ArgumentReader(pageObject, r.DefaultTimeoutMs, r.MaxTimeoutMs);
            next = inner.Target(required: false, key: "nextButton");
            maxPages = Math.Min(inner.OptionalInt("maxPages", 1, 100_000) ?? BrowserLimits.MaxTablePages, BrowserLimits.MaxTablePages);
            if (inner.Error is not null)
            {
                return r.Fail(inner.Error);
            }
        }

        return r.Ok(new ExtractTableCommand(target!, columns, maxRows, next, maxPages, r.Timeout(), r.Wait()));
    }

    /// <summary>Parses a bounded JSON object; null or whitespace is an empty object when allowed.</summary>
    private static bool TryParseObject(string? json, out JsonObject? result, bool allowEmpty = true)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            result = new JsonObject();
            return allowEmpty;
        }

        if (System.Text.Encoding.UTF8.GetByteCount(json) > MaxJsonBytes)
        {
            return false;
        }

        try
        {
            result = JsonNode.Parse(json, null, new JsonDocumentOptions { MaxDepth = 8 }) as JsonObject;
            return result is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Reads typed values from the merged arguments and remembers the first problem.</summary>
    private sealed class ArgumentReader
    {
        private readonly JsonObject _args;

        /// <summary>Creates a reader.</summary>
        /// <param name="args">The merged arguments.</param>
        /// <param name="defaultTimeoutMs">The default time budget.</param>
        /// <param name="maxTimeoutMs">The largest time budget.</param>
        public ArgumentReader(JsonObject args, int defaultTimeoutMs, int maxTimeoutMs)
        {
            _args = args;
            DefaultTimeoutMs = defaultTimeoutMs;
            MaxTimeoutMs = maxTimeoutMs;
        }

        /// <summary>The first problem found, or null.</summary>
        public string? Error { get; private set; }

        /// <summary>The default time budget.</summary>
        public int DefaultTimeoutMs { get; }

        /// <summary>The largest time budget.</summary>
        public int MaxTimeoutMs { get; }

        /// <summary>Marks a refusal and returns a failed bound call.</summary>
        public BoundBrowserCall Fail(string code)
        {
            Error ??= code;
            return BoundBrowserCall.Refuse(code);
        }

        /// <summary>The fixed secure reference (Credential asset name and field) of a type_into step, or null.</summary>
        public (string Asset, string Field)? SecureRef { get; init; }

        /// <summary>Wraps a secure text request as a success.</summary>
        public BoundBrowserCall OkSecure(SecureTextRequest request) => Error is null ? new BoundBrowserCall(null, null, null, null, request) : BoundBrowserCall.Refuse(Error);

        /// <summary>Wraps an upload request as a success.</summary>
        public BoundBrowserCall OkUpload(BrowserTarget? target, IReadOnlyList<string> refs, int timeoutMs, LoadWait wait) => Error is null ? new BoundBrowserCall(null, null, null, null, null, new UploadRequest(target, refs, timeoutMs, wait)) : BoundBrowserCall.Refuse(Error);

        /// <summary>Wraps a command or open request as a success.</summary>
        public BoundBrowserCall Ok(BrowserCommand? command, OpenBrowserRequest? open = null) => Error is null ? new BoundBrowserCall(null, command, open, null) : BoundBrowserCall.Refuse(Error);

        /// <summary>Gets a raw node.</summary>
        public JsonNode? Raw(string key) => _args.TryGetPropertyValue(key, out var node) ? node : null;

        /// <summary>Reads a required string.</summary>
        public string? RequiredString(string key, int max, bool allowEmpty = false)
        {
            var value = OptionalString(key, max);
            if (value is null || (!allowEmpty && value.Length == 0))
            {
                Error ??= BrowserErrorCodes.InvalidArguments;
                return null;
            }

            return value;
        }

        /// <summary>Reads an optional string; a wrong type or length is a refusal.</summary>
        public string? OptionalString(string key, int max)
        {
            if (!_args.TryGetPropertyValue(key, out var node) || node is null)
            {
                return null;
            }

            if (node is not JsonValue value || !value.TryGetValue<string>(out var text) || text.Length > max)
            {
                Error ??= BrowserErrorCodes.InvalidArguments;
                return null;
            }

            return text;
        }

        /// <summary>Reads an optional boolean.</summary>
        public bool? OptionalBool(string key)
        {
            if (!_args.TryGetPropertyValue(key, out var node) || node is null)
            {
                return null;
            }

            if (node is JsonValue value && value.TryGetValue<bool>(out var flag))
            {
                return flag;
            }

            Error ??= BrowserErrorCodes.InvalidArguments;
            return null;
        }

        /// <summary>Reads a required boolean.</summary>
        public bool RequiredBool(string key)
        {
            var value = OptionalBool(key);
            if (value is null)
            {
                Error ??= BrowserErrorCodes.InvalidArguments;
                return false;
            }

            return value.Value;
        }

        /// <summary>Reads an optional integer in a range.</summary>
        public int? OptionalInt(string key, int min, int max)
        {
            if (!_args.TryGetPropertyValue(key, out var node) || node is null)
            {
                return null;
            }

            if (node is JsonValue value && value.TryGetValue<int>(out var number) && number >= min && number <= max)
            {
                return number;
            }

            Error ??= BrowserErrorCodes.InvalidArguments;
            return null;
        }

        /// <summary>Reads a required enum value.</summary>
        public string? RequiredEnum(string key, params string[] allowed)
        {
            var value = OptionalString(key, 32);
            if (value is null || !allowed.Contains(value, StringComparer.Ordinal))
            {
                Error ??= BrowserErrorCodes.InvalidArguments;
                return null;
            }

            return value;
        }

        /// <summary>Reads an optional enum value with a default.</summary>
        public string OptionalEnum(string key, string defaultValue, params string[] allowed)
        {
            var value = OptionalString(key, 32);
            if (value is null)
            {
                return defaultValue;
            }

            if (!allowed.Contains(value, StringComparer.Ordinal))
            {
                Error ??= BrowserErrorCodes.InvalidArguments;
                return defaultValue;
            }

            return value;
        }

        /// <summary>Reads the time budget, clamped.</summary>
        public int Timeout() => Math.Min(OptionalInt("timeoutMs", 0, 600_000) is { } t && t > 0 ? t : DefaultTimeoutMs, MaxTimeoutMs);

        /// <summary>Reads the wait-for-page-load setting (default complete).</summary>
        public LoadWait Wait() => OptionalEnum("waitForPageLoad", "complete", "none", "interactive", "complete") switch
        {
            "none" => LoadWait.None,
            "interactive" => LoadWait.Interactive,
            _ => LoadWait.Complete,
        };

        /// <summary>Reads the click key modifiers as Playwright key names.</summary>
        public IReadOnlyList<string> Modifiers()
        {
            var list = new List<string>();
            if (Raw("keyModifiers") is JsonArray array)
            {
                foreach (var item in array)
                {
                    var name = item is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
                    var mapped = name switch { "alt" => "Alt", "ctrl" => "Control", "shift" => "Shift", "meta" => "Meta", _ => null };
                    if (mapped is null || list.Contains(mapped))
                    {
                        Error ??= BrowserErrorCodes.InvalidArguments;
                        return list;
                    }

                    list.Add(mapped);
                }
            }
            else if (Raw("keyModifiers") is not null)
            {
                Error ??= BrowserErrorCodes.InvalidArguments;
            }

            return list;
        }

        /// <summary>Reads a required array of one to <paramref name="maxItems"/> short strings.</summary>
        public IReadOnlyList<string> StringList(string key, int maxItems, int maxLength)
        {
            var list = StringArray(key, maxItems, maxLength);
            if (list.Count == 0)
            {
                Error ??= BrowserErrorCodes.InvalidArguments;
            }

            return list;
        }

        /// <summary>Reads the hotkey keys (one to four), mapping ctrl, alt, shift and meta to Playwright names.</summary>
        public IReadOnlyList<string> Keys()
        {
            var list = new List<string>();
            if (Raw("keys") is not JsonArray array || array.Count is < 1 or > 4)
            {
                Error ??= BrowserErrorCodes.InvalidArguments;
                return list;
            }

            foreach (var item in array)
            {
                var name = item is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
                if (name is null || !KeyName.IsMatch(name))
                {
                    Error ??= BrowserErrorCodes.InvalidArguments;
                    return list;
                }

                list.Add(name.ToLowerInvariant() switch { "ctrl" => "Control", "control" => "Control", "alt" => "Alt", "shift" => "Shift", "meta" => "Meta", _ => name });
            }

            if (IsClipboardChord(list))
            {
                Error ??= BrowserErrorCodes.InvalidArguments; // S7: a hotkey never copies, cuts or pastes (the clipboard is a channel around the masking and the read-back refusal)
            }

            return list;
        }

        /// <summary>Tells whether a key list is a clipboard chord: Control or Meta with C, X, V or Insert, Shift with Insert or Delete.</summary>
        /// <param name="keys">The mapped key names.</param>
        /// <returns>True for copy, cut and paste chords.</returns>
        public static bool IsClipboardChord(IReadOnlyList<string> keys)
        {
            var names = keys.Select(k => k.ToLowerInvariant()).ToList();
            var commandKey = names.Any(n => n is "control" or "meta" or "controlormeta");
            var shift = names.Contains("shift");
            var plain = names.Where(n => n is not ("control" or "meta" or "controlormeta" or "shift" or "alt")).ToList();
            return (commandKey && plain.Any(n => n is "c" or "x" or "v" or "keyc" or "keyx" or "keyv" or "insert"))
                || (shift && plain.Any(n => n is "insert" or "delete"));
        }

        /// <summary>Reads an optional array of short strings.</summary>
        public IReadOnlyList<string> StringArray(string key, int maxItems, int maxLength)
        {
            var list = new List<string>();
            if (Raw(key) is null)
            {
                return list;
            }

            if (Raw(key) is not JsonArray array || array.Count > maxItems)
            {
                Error ??= BrowserErrorCodes.InvalidArguments;
                return list;
            }

            foreach (var item in array)
            {
                if (item is JsonValue v && v.TryGetValue<string>(out var s) && s.Length <= maxLength)
                {
                    list.Add(s);
                }
                else
                {
                    Error ??= BrowserErrorCodes.InvalidArguments;
                    return list;
                }
            }

            return list;
        }

        /// <summary>Reads a target object: exactly one of strictSelector (supported) or fuzzySelector, anchor, image (refused).</summary>
        public BrowserTarget? Target(bool required, string key = "target")
        {
            var node = Raw(key);
            if (node is null)
            {
                if (required)
                {
                    Error ??= BrowserErrorCodes.InvalidArguments;
                }

                return null;
            }

            if (node is not JsonObject obj || obj.Count != 1)
            {
                Error ??= BrowserErrorCodes.InvalidArguments;
                return null;
            }

            var kind = obj.First().Key;
            if (kind is "fuzzySelector" or "anchor" or "image")
            {
                Error ??= BrowserErrorCodes.TargetKindNotSupported;
                return null;
            }

            if (kind != "strictSelector" || obj["strictSelector"] is not JsonValue sv || !sv.TryGetValue<string>(out var selector) || !BrowserTargetParser.TryParse(selector, out var parsed))
            {
                Error ??= BrowserErrorCodes.InvalidArguments;
                return null;
            }

            return parsed;
        }
    }
}
