// File: CredentialEndpoints.cs
// The Api's only HTTP surface. IMPORTANT for the "no network-location shortcut" checklist
// item in component-technical-specification.md §11: every request that reaches these two
// endpoints calls straight into ICredentialBroker - there is no middleware, header check, or
// "trusted caller" branch anywhere in this file (or anywhere else in this project) that skips
// or short-circuits policy evaluation. Network isolation (this service only being reachable
// from the execution-plane segment at all) is enforced at the deployment layer
// (infra/k8s/base/execution/credential-broker-deployment.yaml,
// infra/terraform/network-policy.tf) - a defense-in-depth perimeter around this service, never
// a substitute for the authorization decision IPolicyEvaluator makes on every single call.

namespace AgentPlatform.CredentialBroker.Api.Endpoints;

using AgentPlatform.CredentialBroker.Api.Contracts;
using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Domain.Entities;
using AgentPlatform.CredentialBroker.Domain.Exceptions;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>Maps the Credential Broker's two HTTP endpoints.</summary>
public static class CredentialEndpoints
{
    /// <summary>
    /// Registers <c>POST /credentials</c> (request a lease) and <c>POST /credentials/revoke</c>
    /// (close one out).
    /// </summary>
    /// <param name="app">The endpoint route builder from <c>Program.cs</c>.</param>
    /// <remarks>
    /// Steps:
    /// 1. POST /credentials maps the wire contract to CredentialRequest, calls
    ///    ICredentialBroker.RequestAsync unconditionally, and maps CredentialDeniedException to
    ///    403 Forbidden (never issuing a lease on that path, regardless of who's calling).
    /// 2. POST /credentials/revoke reconstructs the exact CredentialLease the earlier response
    ///    described, associates its RunId, and calls ICredentialBroker.RevokeAsync.
    /// </remarks>
    public static void MapCredentialEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/credentials", async (CredentialRequestContract body, ICredentialBroker broker) =>
        {
            var request = new CredentialRequest(
                new RunId(body.RunId),
                new CredentialScope(body.TargetType, body.ScopeName),
                body.RequestedTtlSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null);

            try
            {
                var lease = await broker.RequestAsync(request).ConfigureAwait(false);
                return Results.Ok(ToContract(lease));
            }
            catch (CredentialDeniedException ex)
            {
                return Results.Problem(title: "Credential request denied", detail: ex.Message, statusCode: StatusCodes.Status403Forbidden);
            }
        });

        app.MapPost("/credentials/revoke", async (RevokeRequestContract body, ICredentialBroker broker) =>
        {
            var lease = new CredentialLease(
                leaseId: body.LeaseId,
                scope: new CredentialScope(body.TargetType, body.ScopeName),
                backendLeaseId: body.BackendLeaseId,
                issuedAt: body.IssuedAt,
                expiresAt: body.ExpiresAt);
            lease.AssociateRun(new RunId(body.RunId));

            await broker.RevokeAsync(lease).ConfigureAwait(false);
            return Results.NoContent();
        });
    }

    /// <summary>Maps a <see cref="CredentialLease"/> to its wire contract.</summary>
    /// <param name="lease">The lease to map - must already have <see cref="CredentialLease.RunId"/> associated (always true for a lease this endpoint itself just issued).</param>
    private static CredentialLeaseContract ToContract(CredentialLease lease) =>
        new(lease.LeaseId, lease.RunId!.Value.Value, lease.Scope.TargetType, lease.Scope.ScopeName, lease.BackendLeaseId, lease.IssuedAt, lease.ExpiresAt);
}
