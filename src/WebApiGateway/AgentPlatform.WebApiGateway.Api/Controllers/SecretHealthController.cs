// File: SecretHealthController.cs
// The Admin-only secret-health route (build-vault-secrets, VS-08 / VS-15):
//   GET /api/v1/admin/secret-health  200 { items: [ { name, state, reason } ] }
// It tells an operator which of this host's secrets need attention: a refreshed key set that was refused (the last good one is in use), a key past
// Secrets:Rotation:MaxAgeDays, or only one key where primary and secondary are expected. The answer is NAMES and fixed strings only: no value, no
// key id, no version label, no path. Needs personas.manage (tenant Admin) through the same policy as the other Admin routes; the policy is a USER
// policy, so a service principal is refused (403), and a caller without the permission gets 403 as on every other Admin route. It is read-only and
// has no tenant parameter: the secrets are the host's, not a tenant's. The view is this host's (the Platform API); the Runner's own secrets are not
// listed here.

namespace AgentPlatform.WebApiGateway.Api.Controllers;

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.Secrets.Application;
using AgentPlatform.WebApiGateway.Api.Auth;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

/// <summary>One secret's status in the secret-health response.</summary>
/// <param name="Name">The logical secret name (for example "artifacts/kek-ring").</param>
/// <param name="State">"Ok", "RotationNeeded" or "RefusedRefresh".</param>
/// <param name="Reason">A fixed string: None, KeyTooOld, SingleKeyOnly, InvalidRing, GenerationRegressed, UnannouncedActivation, DroppedKeyInUse, KeyMaterialChanged, UnlistedActivation, ActiveKeyRetired, RetiredKeyReturned or GenerationOutOfRange.</param>
public sealed record SecretHealthItemHttpDto(string Name, string State, string Reason);

/// <summary>The secret-health response envelope.</summary>
/// <param name="Items">One entry per secret, ordered by name.</param>
public sealed record SecretHealthHttpResponse(IReadOnlyList<SecretHealthItemHttpDto> Items);

/// <summary>Admin-only status of the platform's secrets.</summary>
[ApiController]
[Route("api/v1/admin/secret-health")]
[Authorize(Policy = AuthorizationPolicyNames.CanManagePersonas)]
public sealed class SecretHealthController : ControllerBase
{
    private readonly ISecretHealth _health;

    /// <summary>Creates the controller.</summary>
    /// <param name="health">The secret-health report of this host.</param>
    public SecretHealthController(ISecretHealth health)
    {
        _health = health;
    }

    /// <summary>Gets the status of every secret this host has read.</summary>
    /// <returns>200 with <c>{ items: [{ name, state, reason }] }</c> (empty when the secrets seam is inactive); 401 without a token; 403 for a non-Admin or a service principal.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The policy has already required a USER principal with personas.manage.
    /// 2. Map the report to strings (the state as its name); nothing else is added, so no value, id or path can appear.
    /// </remarks>
    [Audited(GatewayAuditEventTypes.SecretHealthViewed)]
    [HttpGet]
    public IActionResult Get() =>
        Ok(new SecretHealthHttpResponse(_health.GetHealth().Select(i => new SecretHealthItemHttpDto(i.Name, i.State.ToString(), i.Reason)).ToList()));
}
