// File: BrowserConnectionTypeRegistration.cs
// The Browser connection type of the connection wizard (build-browser-connection-wizard A1; decision B: capabilities, not per-connection tools): type key browser, group Services,
// icon key browser, engine Browser, provider playwright. The Details form asks the start URL, the browser lifetime (sessionMode), the evidence settings and whether downloads are
// accepted, plus an optional credential scope picker (a public site needs no login). It declares NO secret field: a login is a Credential asset (vault material) picked by name.
// The generated definition (BrowserDefinitionRules.Manifest) declares auth none and no operations; the wizard never asks an auth type and never generates per-portal tools, and
// Discover is skipped for Browser. The Test behaviour is browserOpen: the Runner opens the start page once in a fresh browser without any login.
// The card is "coming soon" (RequiresRegisteredEngine) until a Runner with the browser engine registers the Browser engine and the playwright provider in the connector catalog.
// BrowserDetailsInput (the typed save details) and BrowserDetailsChecker (shape rules, masked paths) live here too: the revision's base URL is the start URL and its parameters
// hold exactly sessionMode, acceptDownloads, screenshotOnFailure, screenshotPerStep and trace (never the deprecated outboundHosts).

using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentToolkit.Application.Manifests;

namespace AgentPlatform.AgentCatalog.Application.Connectors.Wizard;

/// <summary>The Browser connection's typed details on the wizard's save request (no secret member).</summary>
/// <param name="StartUrl">The page the browser opens first (an absolute http or https URL); becomes the revision's base URL.</param>
/// <param name="SessionMode">perRun (default) or perNode.</param>
/// <param name="ScreenshotOnFailure">Screenshot when a step fails (default true).</param>
/// <param name="ScreenshotPerStep">Screenshot after every step (default false).</param>
/// <param name="Trace">Record a trace (default false).</param>
/// <param name="AcceptDownloads">Accept file downloads (default false).</param>
public sealed record BrowserDetailsInput(string? StartUrl, string? SessionMode = null, bool? ScreenshotOnFailure = null, bool? ScreenshotPerStep = null, bool? Trace = null, bool? AcceptDownloads = null);

/// <summary>Registers the Browser connection type.</summary>
public sealed class BrowserConnectionTypeRegistration : IConnectionTypeRegistration
{
    /// <summary>The type key.</summary>
    public const string TypeKey = "browser";

    /// <inheritdoc/>
    public ConnectionTypeDescriptor Descriptor { get; } = new(
        TypeKey, "Browser (website)", ConnectionTypeCatalog.Services, "browser", BrowserDefinitionRules.EngineType, BrowserDefinitionRules.Provider,
        BuildForm(),
        new ConnectionTestBehavior("browserOpen", "The Runner opens the start page once in a fresh browser, without any login, and reports whether it loaded."),
        Array.Empty<ConnectionDiscoverOption>());

    /// <inheritdoc/>
    public bool RequiresRegisteredEngine => true;

    /// <summary>Builds the Details form: name, description, start URL, session mode, evidence, downloads and the optional login scope.</summary>
    private static ConnectionFormSchema BuildForm()
    {
        var fields = new List<ConnectionFormField>
        {
            new("name", "Name", "text", true, null, null, "A short name for this website connection, unique in your tenant."),
            new("description", "Description", "text", false, null, null, "What agents do on this site."),
            new("startUrl", "Start URL", "url", true, null, null, "The page the browser opens first. A login is typed only on this site."),
            new("sessionMode", "Browser per", "select", false, "perRun", new[] { "perRun", "perNode" }, "One browser for the whole run, or a fresh one for each step."),
            new("screenshotOnFailure", "Screenshot when a step fails", "boolean", false, "true", null, null),
            new("screenshotPerStep", "Screenshot after every step", "boolean", false, "false", null, null),
            new("trace", "Record a trace", "boolean", false, "false", null, null),
            new("acceptDownloads", "Accept downloads", "boolean", false, "false", null, null),
            new("scope", "Login", "credential-scope", false, null, null, "Optional: pick a saved login by name (target type Browser). A public site needs none."),
        };
        var properties = new List<string>
        {
            "\"name\":{\"type\":\"string\",\"minLength\":1,\"maxLength\":200}",
            "\"description\":{\"type\":\"string\",\"maxLength\":2000}",
            "\"startUrl\":{\"type\":\"string\",\"minLength\":1,\"maxLength\":2048}",
            "\"sessionMode\":{\"type\":\"string\",\"enum\":[\"perRun\",\"perNode\"]}",
            "\"screenshotOnFailure\":{\"type\":\"boolean\"}",
            "\"screenshotPerStep\":{\"type\":\"boolean\"}",
            "\"trace\":{\"type\":\"boolean\"}",
            "\"acceptDownloads\":{\"type\":\"boolean\"}",
            "\"scope\":{\"type\":\"string\",\"maxLength\":40}",
        };
        var schema = "{\"type\":\"object\",\"additionalProperties\":false,\"required\":[\"name\",\"startUrl\"],\"properties\":{" + string.Join(",", properties) + "}}";
        return new ConnectionFormSchema(fields, schema);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: the generated definition is the fixed Browser manifest (auth none, no operations, the closed connection-parameter schema); the Discover choices are ignored.</remarks>
    public string BuildManifest(ConnectionManifestInput input) => BrowserDefinitionRules.Manifest(input.DisplayName, string.IsNullOrWhiteSpace(input.Description) ? "A browser connection." : input.Description);
}

/// <summary>Turns <see cref="BrowserDetailsInput"/> into the revision's base URL and parameters.</summary>
public static class BrowserDetailsChecker
{
    /// <summary>Normalises the typed details.</summary>
    /// <param name="input">The details from the save request, or null.</param>
    /// <returns>The base URL (the trimmed start URL) and the parameters JSON text (exactly the five declared keys), or the problems with masked paths.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Details are required and the start URL must be present (the URL's scheme, host and fixed protections are checked afterwards by the shared base URL rule).
    /// 2. sessionMode defaults to perRun and must be perRun or perNode; the booleans default to true, false, false, false.
    /// 3. The parameters hold exactly sessionMode, acceptDownloads, screenshotOnFailure, screenshotPerStep and trace; BrowserDefinitionRules.ValidateParameters confirms the result.
    /// </remarks>
    public static (string? BaseUrl, string? ParametersJson, List<ValidationDetail> Problems) Check(BrowserDetailsInput? input)
    {
        var problems = new List<ValidationDetail>();
        if (input is null)
        {
            problems.Add(new ValidationDetail("DETAILS_REQUIRED", "$.browser", "The browser connection details are required."));
            return (null, null, problems);
        }

        var url = input.StartUrl?.Trim();
        if (string.IsNullOrEmpty(url) || url.Length > 2048)
        {
            problems.Add(new ValidationDetail("START_URL_REQUIRED", "$.browser.startUrl", "Enter the start URL (an http or https address, at most 2,048 characters)."));
        }

        var mode = string.IsNullOrWhiteSpace(input.SessionMode) ? "perRun" : input.SessionMode.Trim();
        if (mode is not ("perRun" or "perNode"))
        {
            problems.Add(new ValidationDetail("SESSION_MODE_INVALID", "$.browser.sessionMode", "The browser lifetime must be perRun or perNode."));
        }

        if (problems.Count > 0)
        {
            return (null, null, problems);
        }

        var parameters = new JsonObject
        {
            ["sessionMode"] = mode,
            ["acceptDownloads"] = input.AcceptDownloads ?? false,
            ["screenshotOnFailure"] = input.ScreenshotOnFailure ?? true,
            ["screenshotPerStep"] = input.ScreenshotPerStep ?? false,
            ["trace"] = input.Trace ?? false,
        }.ToJsonString();
        problems.AddRange(BrowserDefinitionRules.ValidateParameters(parameters).Select(e => new ValidationDetail(e.Code, e.Path, e.Message)));
        return problems.Count > 0 ? (null, null, problems) : (url, parameters, problems);
    }
}
