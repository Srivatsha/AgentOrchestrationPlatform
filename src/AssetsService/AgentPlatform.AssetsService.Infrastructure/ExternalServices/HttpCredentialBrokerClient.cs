// File: HttpCredentialBrokerClient.cs
// The ONLY class in this component that talks to the real, separately-deployed
// AgentPlatform.CredentialBroker.Api over HTTP - see ICredentialBrokerClient.cs's own header for
// why this exists as an HTTP adapter rather than an in-process reference. Wire shapes below are a
// field-for-field match of the Broker's own CredentialRequestContract/CredentialLeaseContract
// (src/CredentialBroker/AgentPlatform.CredentialBroker.Api/Contracts/) - duplicated here deliberately (no shared
// kernel/contracts package exists yet across components) rather than referencing that project's
// assembly directly, since this service and the Credential Broker are two different deployables
// communicating only over the network, per the blueprint's execution-plane isolation decision.
// Mirrors AgentPlatform.AgentRuntime.Infrastructure.ExternalServices.HttpCredentialBrokerClient.cs
// almost exactly - this chunk never calls POST /credentials/revoke (see
// ICredentialBrokerClient.cs's header for why no revoke path exists on this chunk's own port).
//
// AUTHENTICATION (build-connector-credentials). The Credential Broker now authenticates every caller with a Runner-style service token (RS256, the Broker's
// own audience, a tenant claim, an account holding svc.credentials.lease). This class does not mint or hold a token and never will: it only RESOLVES a
// lease (there is no revoke here), and the one host that composes it with the Broker reachable today is none: the Platform API composes the Assets service
// with credentialBrokerReachable: false (UnreachableCredentialBrokerClient) and the Runner reads asset values through its own SqlAssetValueSource. A host
// that ever composes this adapter must put a DelegatingHandler on the registered HttpClient that adds the Broker-audience token (the integration test
// does this with a test handler). The Broker's response also carries the issued secret in "secret"; this adapter deliberately does not declare it, so the
// value is never read, held or logged here (the lease model has no field for it).
//
// RESILIENCE. The HttpClient this class is constructed with is registered (see
// AssetsServiceCollectionExtensions.cs) with Polly retry and circuit-breaker policies plus a
// request timeout, per team-member.md's explicit call-out: "a degraded downstream dependency must
// not cascade." Those policies live at the registration seam (the usual ASP.NET Core
// HttpClientFactory pattern), not inside this class itself.

namespace AgentPlatform.AssetsService.Infrastructure.ExternalServices;

using System.Net;
using System.Net.Http.Json;

using Microsoft.Extensions.Logging;

using AgentPlatform.AssetsService.Application.Interfaces;
using AgentPlatform.AssetsService.Application.Models;
using AgentPlatform.AssetsService.Domain.Exceptions;
using AgentPlatform.AssetsService.Domain.ValueObjects;

/// <summary>
/// Real HTTP adapter over the Credential Broker's <c>POST /credentials</c> endpoint.
/// Integration-verified against the actual <c>AgentPlatform.CredentialBroker.Api</c> process
/// running locally - see this project's test project header for how that real process is started
/// for verification.
/// </summary>
public sealed class HttpCredentialBrokerClient : ICredentialBrokerClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<HttpCredentialBrokerClient> _logger;

    /// <summary>Creates the adapter over an <see cref="HttpClient"/> pre-configured with the Broker's base address.</summary>
    /// <param name="httpClient">An HttpClient whose BaseAddress points at the running Credential Broker Api.</param>
    /// <param name="logger">Logs request failures - never logs the credential lease's own values beyond identifiers/timestamps.</param>
    public HttpCredentialBrokerClient(HttpClient httpClient, ILogger<HttpCredentialBrokerClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. POST the request as the Broker's own CredentialRequestContract wire shape.
    /// 2. On 403 Forbidden, the Broker denied the request by policy - parse the problem-details
    ///    body for the denial reason and throw CredentialCheckoutDeniedException; never fabricate
    ///    a lease down this path.
    /// 3. On any other non-success status, throw HttpRequestException - a transient infrastructure
    ///    failure, distinct from an explicit policy Deny.
    /// 4. On success, map the response body into this component's own CredentialLease model.
    /// </remarks>
    public async Task<CredentialLease> RequestAsync(CredentialLeaseRequest request, CancellationToken ct)
    {
        var wireRequest = new CredentialRequestWire(
            request.RunId,
            request.Scope.TargetType,
            request.Scope.ScopeName,
            request.RequestedTtl.HasValue ? (int)request.RequestedTtl.Value.TotalSeconds : null);

        var response = await _httpClient.PostAsJsonAsync("/credentials", wireRequest, ct).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            var problem = await response.Content.ReadFromJsonAsync<ProblemDetailsWire>(cancellationToken: ct).ConfigureAwait(false);
            var reasonText = problem?.Detail ?? "no reason provided";
            _logger.LogWarning("Credential Broker denied checkout for run {RunId}, scope {TargetType}/{ScopeName}: {Reason}", request.RunId, request.Scope.TargetType, request.Scope.ScopeName, reasonText);
            throw new CredentialCheckoutDeniedException(reasonText);
        }

        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<CredentialLeaseWire>(cancellationToken: ct).ConfigureAwait(false)
            ?? throw new HttpRequestException("Credential Broker issuance response body could not be parsed.");

        return new CredentialLease(
            body.LeaseId,
            body.RunId,
            new CredentialScope(body.TargetType, body.ScopeName),
            body.BackendLeaseId,
            body.IssuedAt,
            body.ExpiresAt);
    }

    /// <summary>Wire shape matching the Broker's own <c>CredentialRequestContract</c> exactly.</summary>
    private sealed record CredentialRequestWire(Guid RunId, string TargetType, string ScopeName, int? RequestedTtlSeconds);

    /// <summary>Wire shape matching the Broker's own <c>CredentialLeaseContract</c> exactly.</summary>
    private sealed record CredentialLeaseWire(Guid LeaseId, Guid RunId, string TargetType, string ScopeName, string BackendLeaseId, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt);

    /// <summary>Minimal shape of an ASP.NET Core ProblemDetails response body, for reading the Broker's 403 denial reason.</summary>
    private sealed record ProblemDetailsWire(string? Title, string? Detail, int? Status);
}
