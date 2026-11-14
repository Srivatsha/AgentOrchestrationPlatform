// File: ServiceAccount.cs
// Application model of one row of tenancy.ServiceAccounts (migration 0040): a registered machine caller.

namespace AgentPlatform.IdentityAccess.Application.Models;

/// <summary>A registered service caller.</summary>
/// <param name="ServiceAccountId">The account id.</param>
/// <param name="ClientId">The client id a validated service token maps to (for example <c>agent-runner</c>).</param>
/// <param name="IsActive">Whether the account may act; an inactive account is refused everywhere.</param>
public sealed record ServiceAccount(Guid ServiceAccountId, string ClientId, bool IsActive);
