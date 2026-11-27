// File: HttpCredentialBrokerClient.cs
// build-project-connections: a run lease request may carry an OperationKey; a granted lease carries LinkId and LinkRevisionId (and its TargetType/ScopeName are then the ISSUED pair, the project link's
// frozen pair); a 403 that carries the stable "code" extension (PROJECT_NOT_LINKED, OPERATION_NOT_ALLOWED, LINK_LOGIN_INVALID) puts it on the CredentialCheckoutDeniedException.
// The ONLY class in this component that talks to the real, separately-deployed
// AgentPlatform.CredentialBroker.Api over HTTP - see ICredentialBrokerClient.cs's own header
// for why this exists as an HTTP adapter rather than an in-process reference. Wire shapes below
// are a field-for-field match of the Broker's own CredentialRequestContract/
// CredentialLeaseContract/RevokeRequestContract (src/CredentialBroker/AgentPlatform.CredentialBroker.Api/Contracts/)
// - duplicated here deliberately (no shared kernel/contracts package exists yet across
// components) rather than referencing that project's assembly directly, since Agent Runtime and
// the Credential Broker are two different deployables communicating only over the network, per
// the blueprint's execution-plane isolation decision.

namespace AgentPlatform.AgentRuntime.Infrastructure.ExternalServices;

using System.Net;
using System.Net.Http.Json;

using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.Exceptions;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;

using Microsoft.Extensions.Logging;

/// <summary>
/// Real HTTP adapter over the Credential Broker's <c>POST /credentials</c> and
/// <c>POST /credentials/revoke</c> endpoints. Integration-verified against the actual
/// <c>AgentPlatform.CredentialBroker.Api</c> process running locally - see the test project's
/// header for how that real process is started for verification.
/// </summary>
public sealed class HttpCredentialBrokerClient : ICredentialBrokerClient, IProbeCredentialBrokerClient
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
    ///    body for the denial reason and throw CredentialCheckoutDeniedException; never open a
    ///    connection down this path.
    /// 3. On any other non-success status, throw HttpRequestException - a transient
    ///    infrastructure failure, distinct from an explicit policy Deny.
    /// 4. On success, map the response body into this component's own CredentialLease model.
    /// </remarks>
    public async Task<CredentialLease> RequestAsync(CredentialLeaseRequest request, CancellationToken ct)
    {
        var wireRequest = new CredentialRequestWire(
            request.RunId.Value,
            request.Scope.TargetType,
            request.Scope.ScopeName,
            request.RequestedTtl.HasValue ? (int)request.RequestedTtl.Value.TotalSeconds : null,
            request.ConnectionId,
            request.OperationKey);

        var response = await _httpClient.PostAsJsonAsync("/credentials", wireRequest, ct).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            var problem = await response.Content.ReadFromJsonAsync<ProblemDetailsWire>(cancellationToken: ct).ConfigureAwait(false);
            var reasonText = problem?.Detail ?? "no reason provided";
            _logger.LogWarning("Credential Broker denied checkout for run {RunId}, scope {TargetType}/{ScopeName}: {Reason}", request.RunId, request.Scope.TargetType, request.Scope.ScopeName, reasonText);
            throw new CredentialCheckoutDeniedException(reasonText, problem?.Code);
        }

        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<CredentialLeaseWire>(cancellationToken: ct).ConfigureAwait(false)
            ?? throw new HttpRequestException("Credential Broker issuance response body could not be parsed.");

        return new CredentialLease(
            body.LeaseId,
            new RunId(body.RunId),
            new Domain.ValueObjects.CredentialScope(body.TargetType, body.ScopeName),
            body.IssuedAt,
            body.ExpiresAt,
            body.Secret is { Count: > 0 } fields ? new LeasedSecret(fields) : null,
            body.ApprovedServer,
            body.ApprovedPort,
            body.LinkId,
            body.LinkRevisionId);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. POST the lease id back to the Broker as its own RevokeRequestContract wire shape (the lease id alone).
    /// 2. Log (do not throw past this method) on any failure - the Broker's own backend TTL is
    ///    the documented backstop, and ISessionProvider.CloseAsync's own cleanup (connection
    ///    close, capacity release) must still complete even if this call fails.
    /// </remarks>
    public async Task RevokeAsync(CredentialLease lease, CancellationToken ct)
    {
        // build-connector-credentials: a revoke names ONLY the lease id; the Broker loads its own record (scope, backend lease id, times) and checks the
        // caller owns it, so nothing else is sent (the old body's extra fields were forgeable and are now ignored by the Broker).
        var wireRequest = new RevokeRequestWire(lease.LeaseId);

        try
        {
            var response = await _httpClient.PostAsJsonAsync("/credentials/revoke", wireRequest, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Type only (never the exception text or object): a revoke failure must not fail the step, and nothing about the call may reach a log. The
            // Broker's reaper and the lease's own expiry are the backstop.
            _logger.LogWarning("Revoke call to Credential Broker failed for lease {LeaseId} (run {RunId}): {FailureType}; relying on the Broker's own TTL backstop.", lease.LeaseId, lease.RunId, ex.GetType().Name);
        }
    }

    /// <summary>Wire shape matching the Broker's own <c>CredentialRequestContract</c> exactly.</summary>
    /// <summary>
    /// Requests the run-less probe lease of a claimed connection test (build-connector-credentials part 3): POST /credentials/probe with the test id as the ONLY member.
    /// </summary>
    /// <param name="connectionTestId">The claimed test.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The lease, the credential held in a redacted LeasedSecret.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Post the test id. The tenant is NOT sent: the BrokerTokenHandler mints the Broker-audience token for the ambient ServiceCallScope tenant.
    /// 2. A 403 is a denial (one generic exception: the reason text is the Broker's fixed text, never a value); any other failure status throws HttpRequestException.
    /// 3. Move the secret fields into a LeasedSecret at once; the wire record never leaves this method.
    /// </remarks>
    public Task<ProbeCredentialLease> RequestProbeAsync(Guid connectionTestId, CancellationToken ct) =>
        PostProbeAsync(new ProbeRequestWire(connectionTestId, null, null, null), connectionTestId, "connection test", ct);

    /// <summary>Requests the run-less probe lease of a claimed relational job (W31): POST /credentials/probe with the job id as the ONLY member.</summary>
    /// <param name="relationalJobId">The claimed relational job.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The lease, the credential held in a redacted LeasedSecret.</returns>
    /// <remarks>Steps: the same as <see cref="RequestProbeAsync"/>, with relationalJobId in place of connectionTestId (the Broker accepts exactly one of the two).</remarks>
    public Task<ProbeCredentialLease> RequestRelationalProbeAsync(Guid relationalJobId, CancellationToken ct) =>
        PostProbeAsync(new ProbeRequestWire(null, relationalJobId, null, null), relationalJobId, "relational job", ct);

    /// <inheritdoc/>
    public Task<ProbeCredentialLease> RequestIntakeProbeAsync(Guid ownerId, bool isMailboxJob, CancellationToken ct) =>
        PostProbeAsync(isMailboxJob ? new ProbeRequestWire(null, null, null, ownerId) : new ProbeRequestWire(null, null, ownerId, null), ownerId, isMailboxJob ? "mailbox job" : "intake cycle", ct);

    /// <summary>Posts one probe request and maps the answer (shared by the test and the relational job path).</summary>
    private async Task<ProbeCredentialLease> PostProbeAsync(ProbeRequestWire wire, Guid ownerId, string ownerKind, CancellationToken ct)
    {
        var response = await _httpClient.PostAsJsonAsync("/credentials/probe", wire, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            var problem = await response.Content.ReadFromJsonAsync<ProblemDetailsWire>(cancellationToken: ct).ConfigureAwait(false);
            _logger.LogWarning("Credential Broker denied the probe credential for {OwnerKind} {OwnerId}.", ownerKind, ownerId);
            throw new CredentialCheckoutDeniedException(problem?.Detail ?? "no reason provided", problem?.Code);
        }

        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<ProbeLeaseWire>(cancellationToken: ct).ConfigureAwait(false)
            ?? throw new HttpRequestException("Credential Broker probe response body could not be parsed.");
        return new ProbeCredentialLease(body.LeaseId, body.ConnectionTestId ?? body.RelationalJobId ?? ownerId, body.IssuedAt, body.ExpiresAt, body.Secret is { Count: > 0 } fields ? new LeasedSecret(fields) : null, body.ApprovedServer, body.ApprovedPort, body.ScopeName, body.LinkId, body.LinkRevisionId);
    }

    /// <summary>Revokes a probe lease by id (POST /credentials/revoke, the same route as any lease); a failure is logged by type and never thrown.</summary>
    /// <param name="leaseId">The lease id.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task.</returns>
    public async Task RevokeProbeAsync(Guid leaseId, CancellationToken ct)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync("/credentials/revoke", new RevokeRequestWire(leaseId), ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning("Revoke call to Credential Broker failed for probe lease {LeaseId}: {FailureType}; relying on the Broker's short TTL and reaper.", leaseId, ex.GetType().Name);
        }
    }

    private sealed record ProbeRequestWire(Guid? ConnectionTestId, Guid? RelationalJobId, Guid? IntakeCycleId, Guid? MailboxJobId);

    private sealed record ProbeLeaseWire(Guid LeaseId, Guid? ConnectionTestId, Guid? RelationalJobId, string TargetType, string ScopeName, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt, Dictionary<string, string>? Secret, string? ApprovedServer = null, int? ApprovedPort = null, Guid? LinkId = null, Guid? LinkRevisionId = null)
    {
        // The generated ToString would print the secret dictionary; this prints the lease id only.
        private bool PrintMembers(System.Text.StringBuilder builder)
        {
            builder.Append("LeaseId = ").Append(LeaseId).Append(", Secret = [redacted]");
            return true;
        }
    }

    private sealed record CredentialRequestWire(Guid RunId, string TargetType, string ScopeName, int? RequestedTtlSeconds, Guid? ConnectionId = null, string? OperationKey = null);

    /// <summary>Wire shape matching the Broker's own <c>CredentialLeaseContract</c> exactly.</summary>
    private sealed record CredentialLeaseWire(Guid LeaseId, Guid RunId, string TargetType, string ScopeName, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt, Dictionary<string, string>? Secret, string? ApprovedServer = null, int? ApprovedPort = null, Guid? LinkId = null, Guid? LinkRevisionId = null)
    {
        // The generated ToString would print the secret dictionary; this prints the lease id only.
        private bool PrintMembers(System.Text.StringBuilder builder)
        {
            builder.Append("LeaseId = ").Append(LeaseId).Append(", Secret = [redacted]");
            return true;
        }
    }
    // The Broker's response carries "secret" (the credential value, delivered once, never stored by the Broker). It is moved into a redacted LeasedSecret
    // immediately and held in memory only for the one connector call (see LeasedSecret); this wire record never leaves this method.

    /// <summary>Wire shape matching the Broker's own <c>RevokeRequestContract</c> exactly.</summary>
    private sealed record RevokeRequestWire(Guid LeaseId);

    /// <summary>Minimal shape of an ASP.NET Core ProblemDetails response body, for reading the Broker's 403 denial reason.</summary>
    private sealed record ProblemDetailsWire(string? Title, string? Detail, int? Status, string? Code = null);
}
