// File: CredentialEndpoints.cs
// The Api's only HTTP surface. IMPORTANT for the "no network-location shortcut" checklist
// item in component-technical-specification.md §11: every request that reaches these two
// endpoints has been authenticated as a registered, active SERVICE account holding the route's svc.* permission (BrokerAuthentication.cs;
// user tokens are refused, and the fallback policy denies anything undeclared), and then calls straight into ICredentialBroker - there is no
// middleware, header check, or "trusted caller" branch anywhere in this file (or anywhere else in this project) that skips
// or short-circuits policy evaluation. Network isolation (this service only being reachable
// from the execution-plane segment at all) is enforced at the deployment layer
// (infra/k8s/base/execution/credential-broker-deployment.yaml,
// infra/terraform/network-policy.tf) - a defense-in-depth perimeter around this service, never
// a substitute for the authentication and the authorization decision made on every single call.
//
// build-project-connections R3-B5: LoginNotInVault (the backend says the entry does not exist, decided only after every policy check) answers 403 with the fixed detail and code LOGIN_NOT_IN_VAULT.
// build-project-connections: a run lease may carry an optional OperationKey (1 to 200 characters) and the three link denials (ProjectNotLinked, OperationNotAllowed, LinkLoginInvalid) answer 403 with a
// fixed detail and the stable "code" extension PROJECT_NOT_LINKED, OPERATION_NOT_ALLOWED or LINK_LOGIN_INVALID; the response of a granted lease carries LinkId and LinkRevisionId when a link decided it.
//
// The tenant is NEVER read from a request body: it comes from the validated token (BrokerCallerResolver) and the policy evaluator confirms it is
// the run's own tenant. Failure bodies are fixed text: a refusal never carries a token, a vault name or an inner exception message.

namespace AgentPlatform.CredentialBroker.Api.Endpoints;

using System.Security.Claims;

using AgentPlatform.CredentialBroker.Api.Authentication;
using AgentPlatform.CredentialBroker.Api.Contracts;
using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Domain.Entities;
using AgentPlatform.CredentialBroker.Domain.Enums;
using AgentPlatform.CredentialBroker.Domain.Exceptions;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>Maps the Credential Broker's three HTTP endpoints (lease, probe lease, revoke).</summary>
public static class CredentialEndpoints
{
    /// <summary>The longest TargetType the audit and lease tables hold.</summary>
    private const int MaxTargetTypeLength = 50;

    /// <summary>The longest ScopeName the audit and lease tables hold.</summary>
    private const int MaxScopeNameLength = 100;

    /// <summary>The longest operation key a lease request may carry (the link operations table holds 200 characters).</summary>
    private const int MaxOperationKeyLength = 200;

    /// <summary>The fixed 403 detail for a connection test that is unknown, foreign, unclaimed, finished or without a credential scope.</summary>
    private const string ProbeNotAvailableDetail = "No such connection test for the authenticated tenant.";

    /// <summary>The fixed 403 detail for a host binding denial (unknown or foreign connection, scope mismatch, host not allowed, binding required): one text, no oracle.</summary>
    private const string HostBindingDetail = "The credential cannot be issued for that connection and host.";

    /// <summary>The fixed 403 detail for a run that is unknown OR belongs to another tenant (one text for both: no oracle for run existence).</summary>
    private const string RunNotAvailableDetail = "No such run for the authenticated tenant.";

    /// <summary>
    /// Registers <c>POST /credentials</c> (request a lease) and <c>POST /credentials/revoke</c>
    /// (close one out), each behind its own service-permission policy.
    /// </summary>
    /// <param name="app">The endpoint route builder from <c>Program.cs</c>.</param>
    /// <remarks>
    /// Steps:
    /// 1. POST /credentials (svc.credentials.lease) validates the body, takes the caller and tenant from the validated token, calls
    ///    ICredentialBroker.RequestAsync unconditionally, maps CredentialDeniedException to 403 and CredentialIssuanceFailedException to a generic 503
    ///    (never issuing a lease on either path), and returns the lease with its secret.
    /// 2. POST /credentials/revoke (svc.credentials.revoke) takes only the lease id; the Broker loads its own record. 204 on success (repeat
    ///    revokes too); 404 with one fixed body for an unknown or foreign lease.
    /// </remarks>
    public static void MapCredentialEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/credentials", async (CredentialRequestContract body, ClaimsPrincipal user, ICredentialBroker broker) =>
        {
            if (Validate(body) is { } invalid)
            {
                return invalid;
            }

            var request = new CredentialRequest(
                new RunId(body.RunId),
                new CredentialScope(body.TargetType, body.ScopeName),
                BrokerCallerResolver.From(user),
                body.RequestedTtlSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null,
                body.ConnectionId is { } connectionId && connectionId != Guid.Empty ? connectionId : null,
                body.OperationKey);

            try
            {
                var lease = await broker.RequestAsync(request).ConfigureAwait(false);
                return Results.Ok(ToContract(lease));
            }
            catch (CredentialDeniedException ex)
            {
                // build-project-connections D4, SE-P12: the three link reasons have a fixed detail and a stable "code" extension; they never name the pair, the link or the project.
                if (LinkProblemFor(ex.Reason) is { } linkProblem)
                {
                    return linkProblem;
                }

                var detail = ex.Reason switch
                {
                    CredentialDenyReason.RunNotFound or CredentialDenyReason.TenantMismatch => RunNotAvailableDetail,
                    // build-connection-wizard: host binding denials share fixed texts that never name the connection, the host or the scope.
                    CredentialDenyReason.HostNotAllowed or CredentialDenyReason.HostBindingRequired or CredentialDenyReason.ConnectionScopeMismatch => HostBindingDetail,
                    _ => ex.Message,
                };
                return Results.Problem(title: "Credential request denied", detail: detail, statusCode: StatusCodes.Status403Forbidden);
            }
            catch (CredentialIssuanceFailedException)
            {
                return Results.Problem(title: "Credential could not be issued", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }).RequireAuthorization(BrokerPolicies.Lease);

        // POST /credentials/probe (build-connector-credentials part 3; build-connection-wizard W31): the run-less lease of ONE claimed connection test OR ONE claimed relational job. The body is
        // exactly one of the two ids and nothing else (both or neither is a 400, audited); the tenant is the token's, and the target type, scope and destination come from the claimed row's revision.
        app.MapPost("/credentials/probe", async (ProbeRequestContract body, ClaimsPrincipal user, IProbeCredentialBroker broker) =>
        {
            try
            {
                var lease = await broker.RequestProbeAsync(new ProbeRequest(body.ConnectionTestId, BrokerCallerResolver.From(user), body.RelationalJobId, body.IntakeCycleId, body.MailboxJobId)).ConfigureAwait(false);
                return Results.Ok(new ProbeLeaseContract(
                    lease.LeaseId, body.ConnectionTestId, body.RelationalJobId, lease.Scope.TargetType, lease.Scope.ScopeName, lease.IssuedAt, lease.ExpiresAt, lease.Secret?.Reveal() ?? new Dictionary<string, string>(), lease.ApprovedHost, lease.ApprovedPort, lease.LinkId, lease.LinkRevisionId));
            }
            catch (ArgumentException)
            {
                // Both ids, neither, or an empty id: the service already wrote the denial audit record.
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["connectionTestId"] = new[] { "Exactly one of connectionTestId, relationalJobId, intakeCycleId and mailboxJobId is required." } });
            }
            catch (CredentialDeniedException ex)
            {
                // Fixed text per reason; the unknown, foreign, unclaimed and finished cases share ONE text (no oracle for another tenant's test ids).
                if (LinkProblemFor(ex.Reason) is { } linkProblem)
                {
                    return linkProblem;
                }

                var detail = ex.Reason switch
                {
                    CredentialDenyReason.ProbeLeaseOutstanding => "A probe credential is already outstanding for this connection test.",
                    CredentialDenyReason.ProbeCapExceeded or CredentialDenyReason.IntakeCapExceeded or CredentialDenyReason.QueryTestCapExceeded or CredentialDenyReason.LinkLoginCheckCapExceeded or CredentialDenyReason.QuotaExceeded => "The tenant's credential lease limit was reached.",
                    // build-connection-wizard W8: a host refusal has the one fixed text (it never names the host, the scope or the list state).
                    CredentialDenyReason.HostNotAllowed => "The probe credential cannot be issued for that connection test.",
                    _ => ProbeNotAvailableDetail,
                };
                return Results.Problem(title: "Probe credential request denied", detail: detail, statusCode: StatusCodes.Status403Forbidden);
            }
            catch (CredentialIssuanceFailedException)
            {
                return Results.Problem(title: "Credential could not be issued", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }).RequireAuthorization(BrokerPolicies.Probe);

        app.MapPost("/credentials/revoke", async (RevokeRequestContract body, ClaimsPrincipal user, ICredentialBroker broker) =>
        {
            var outcome = body.LeaseId == Guid.Empty
                ? RevokeOutcome.NotFound
                : await broker.RevokeAsync(new RevokeRequest(body.LeaseId, BrokerCallerResolver.From(user))).ConfigureAwait(false);

            return outcome == RevokeOutcome.Revoked
                ? Results.NoContent()
                : Results.Problem(title: "Lease not found", statusCode: StatusCodes.Status404NotFound);
        }).RequireAuthorization(BrokerPolicies.Revoke);
    }

    /// <summary>Checks the request body's own limits (not policy).</summary>
    /// <param name="body">The request body.</param>
    /// <returns>A 400 validation problem, or null when the body is acceptable.</returns>
    private static IResult? Validate(CredentialRequestContract body)
    {
        var errors = new Dictionary<string, string[]>();
        if (body.RunId == Guid.Empty)
        {
            errors["runId"] = new[] { "A run id is required." };
        }

        if (string.IsNullOrWhiteSpace(body.TargetType) || body.TargetType.Length > MaxTargetTypeLength)
        {
            errors["targetType"] = new[] { $"A target type of 1 to {MaxTargetTypeLength} characters is required." };
        }

        if (string.IsNullOrWhiteSpace(body.ScopeName) || body.ScopeName.Length > MaxScopeNameLength)
        {
            errors["scopeName"] = new[] { $"A scope name of 1 to {MaxScopeNameLength} characters is required." };
        }

        if (body.RequestedTtlSeconds is <= 0)
        {
            errors["requestedTtlSeconds"] = new[] { "A requested TTL must be positive." };
        }

        if (body.OperationKey is { } operationKey && (operationKey.Length is < 1 or > MaxOperationKeyLength || operationKey.Any(char.IsControl)))
        {
            errors["operationKey"] = new[] { $"An operation key of 1 to {MaxOperationKeyLength} characters is required when given." };
        }

        return errors.Count == 0 ? null : Results.ValidationProblem(errors);
    }

    /// <summary>Builds the 403 problem of a project link denial: a fixed detail and a stable <c>code</c> extension, never the pair, the link id or the project (SE-P12).</summary>
    /// <param name="reason">The deny reason.</param>
    /// <returns>The problem result, or null when the reason is not a link reason.</returns>
    private static IResult? LinkProblemFor(CredentialDenyReason reason)
    {
        var (code, detail) = reason switch
        {
            CredentialDenyReason.ProjectNotLinked => ("PROJECT_NOT_LINKED", "This project has no approved link to the connection."),
            CredentialDenyReason.OperationNotAllowed => ("OPERATION_NOT_ALLOWED", "This project's link to the connection does not allow that operation."),
            CredentialDenyReason.LinkLoginInvalid => ("LINK_LOGIN_INVALID", "This project's login for the connection cannot be used."),
            // build-send-email-step: fixed details; they never name the connection, the project or the address.
            CredentialDenyReason.SendNotAllowed => ("SEND_NOT_ALLOWED", "This project's link to the connection does not allow sending email."),
            CredentialDenyReason.ConnectionNotSendable => ("CONNECTION_NOT_SENDABLE", "This connection is not approved for sending email."),
            // R3-B5, SE-R05: fixed detail; it never names the login, the pair or the vault entry.
            CredentialDenyReason.LoginNotInVault => ("LOGIN_NOT_IN_VAULT", "The login for this connection is not in the vault yet."),
            _ => (null, null),
        };
        return code is null
            ? null
            : Results.Problem(title: "Credential request denied", detail: detail, statusCode: StatusCodes.Status403Forbidden, extensions: new Dictionary<string, object?> { ["code"] = code });
    }

    /// <summary>Maps a <see cref="CredentialLease"/> to its wire contract, including the one-time secret.</summary>
    /// <param name="lease">The lease to map - must already have <see cref="CredentialLease.RunId"/> associated (always true for a lease this endpoint itself just issued).</param>
    private static CredentialLeaseContract ToContract(CredentialLease lease) =>
        new(
            lease.LeaseId,
            lease.RunId!.Value.Value,
            lease.Scope.TargetType,
            lease.Scope.ScopeName,
            lease.IssuedAt,
            lease.ExpiresAt,
            lease.Secret?.Reveal() ?? new Dictionary<string, string>(),
            lease.ApprovedHost,
            lease.ApprovedPort,
            lease.LinkId,
            lease.LinkRevisionId);
}
