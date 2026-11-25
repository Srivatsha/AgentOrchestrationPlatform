// File: DefinitionPorts.cs
// The ports of the definition run path (build-connector-framework D6, D7): the HTTP engine the Runner calls, and the sink result shaping uses to
// store a large result as an artifact. The sink is a port so the Toolkit's Application layer stays unaware of the artifact store: the Runner
// implements it over IArtifactWriter. Neither port ever carries a URL query, a header or a response body into logs or errors.

using System.Text.Json;
using AgentPlatform.AgentToolkit.Application.Manifests;

namespace AgentPlatform.AgentToolkit.Application.Definitions;

/// <summary>One engine call. The Credential member is redacted in text and JSON, so printing a request never shows a value.</summary>
/// <param name="BaseUrl">The connection revision's base URL (the origin and path prefix every request URL must keep).</param>
/// <param name="Operation">The operation of the re-validated manifest.</param>
/// <param name="Headers">The manifest's static headers (never model output).</param>
/// <param name="FirstUrl">The first page URL built by <see cref="DefinitionRequestBuilder"/>.</param>
/// <param name="EffectiveCap">The effective record cap (enumeration stops at cap + 1).</param>
/// <param name="TimeoutSeconds">The call budget across all pages: the smaller of the manifest value and 30 s.</param>
/// <param name="MaxResponseBytes">The byte cap of one response body (default 8 MiB, at most 32 MiB).</param>
/// <param name="RequestsPerMinute">The manifest's rate limit per host, or null for the platform default.</param>
/// <param name="ScopeKey">The tenant (from the run's records) whose breaker and rate window this call uses, so one tenant's failing or busy upstream never trips another tenant's calls to the same host (S3). Null shares one window per host.</param>
/// <param name="Credential">The leased credential to put on the wire at send time (build-connector-credentials), or null for an unauthenticated call. Never part of FirstUrl: a query-placed key is added to the message URL at send time.</param>
/// <param name="HostGuard">build-connection-wizard: when a credential is attached, the decision context the engine uses to ask the binding policy again for EVERY page URL (the credential goes only to the approved connection's destination) and to bind the credential to the host for the connect-time assertion. Null with a credential means the host is still bound (from the URL) but not re-decided.</param>
public sealed record HttpEngineRequest(
    string BaseUrl, ManifestOperation Operation, IReadOnlyDictionary<string, string> Headers, string FirstUrl, int EffectiveCap, int TimeoutSeconds, int MaxResponseBytes, int? RequestsPerMinute, string? ScopeKey = null, ConnectorCredential? Credential = null, CredentialHostGuard? HostGuard = null);

/// <summary>The outcome of one engine call.</summary>
/// <param name="Records">Up to cap + 1 records (clones). Empty on failure.</param>
/// <param name="ErrorCode">A <see cref="DefinitionRunCodes"/> code, or null on success.</param>
/// <param name="ErrorMessage">Fixed model-safe text, or null.</param>
/// <param name="Pages">Pages fetched.</param>
/// <param name="BytesRead">Response bytes read in total.</param>
/// <param name="MoreAvailable">True when the upstream declared a further page that was not fetched because a page or record limit was reached (so the result is truncated).</param>
public sealed record HttpEngineResult(IReadOnlyList<JsonElement> Records, string? ErrorCode, string? ErrorMessage, int Pages, long BytesRead, bool MoreAvailable = false)
{
    /// <summary>True when no error occurred.</summary>
    public bool IsOk => ErrorCode is null;

    /// <summary>Builds a failure.</summary>
    /// <param name="code">The code.</param>
    /// <param name="message">Fixed text.</param>
    /// <param name="pages">Pages fetched before the failure.</param>
    /// <param name="bytes">Bytes read before the failure.</param>
    /// <returns>The failure result.</returns>
    public static HttpEngineResult Fail(string code, string message, int pages = 0, long bytes = 0) => new(Array.Empty<JsonElement>(), code, message, pages, bytes);
}

/// <summary>Calls the upstream over HTTP for a definition operation: SSRF-safe connect, no redirects, byte cap, paging, time budget.</summary>
public interface IHttpDefinitionEngine
{
    /// <summary>Runs the call.</summary>
    /// <param name="request">The call.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>The records, or a failure with a stable code.</returns>
    Task<HttpEngineResult> ExecuteAsync(HttpEngineRequest request, CancellationToken cancellationToken);
}

/// <summary>Where a result artifact belongs.</summary>
/// <param name="TenantId">The run's tenant (from the validated run context).</param>
/// <param name="RunId">The run.</param>
/// <param name="NodeId">The graph node id (the sink turns it into a Guid; it never reaches a path as text).</param>
/// <param name="ToolVersionId">The tool version that produced the result.</param>
public sealed record ArtifactSinkScope(Guid TenantId, Guid RunId, string NodeId, Guid ToolVersionId);

/// <summary>The sink's answer: an artifact id, or the code why there is none.</summary>
/// <param name="ArtifactId">The committed artifact, or null.</param>
/// <param name="UnavailableCode">The code when nothing was stored, or null.</param>
public sealed record ArtifactSinkResult(Guid? ArtifactId, string? UnavailableCode);

/// <summary>Stores binary evidence or a file as an artifact of the run (a screenshot, a trace zip, a download): the content type is one of the artifact store's five and the bytes must start like it (BE-C38). Never throws for a quota or backend failure: it returns the code.</summary>
public interface IBinaryArtifactSink
{
    /// <summary>Writes the bytes.</summary>
    /// <param name="scope">Where it belongs (tenant, run, node and tool version come from the validated run).</param>
    /// <param name="contentType">image/png, image/jpeg, application/zip or application/octet-stream.</param>
    /// <param name="content">The bytes (at most 16 MiB).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The artifact id, or the code why there is none.</returns>
    Task<ArtifactSinkResult> WriteBinaryAsync(ArtifactSinkScope scope, string contentType, byte[] content, CancellationToken cancellationToken);
}

/// <summary>Stores a large result as an artifact. Never throws for a quota or backend failure: it returns the code.</summary>
public interface IResultArtifactSink
{
    /// <summary>Writes the canonical document.</summary>
    /// <param name="scope">Where it belongs.</param>
    /// <param name="document">The canonical JSON document bytes.</param>
    /// <param name="recordCount">Records in it.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>The artifact id or the unavailable code.</returns>
    Task<ArtifactSinkResult> WriteAsync(ArtifactSinkScope scope, byte[] document, int recordCount, CancellationToken cancellationToken);
}
