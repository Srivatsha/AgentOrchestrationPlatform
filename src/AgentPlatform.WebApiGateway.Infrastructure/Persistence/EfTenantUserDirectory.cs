// File: EfTenantUserDirectory.cs
// Tenant-scoped member lookup. The tenant filter is the TenantUsers membership row itself (the tenant id
// comes from the validated claims via the controller), so a user who is not a member of the caller's
// tenant is simply not returned. Projects UserId + DisplayName only - Email is never selected.

using AgentPlatform.WebApiGateway.Application.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence;

/// <summary><see cref="ITenantUserDirectory"/> over tenancy.TenantUsers + tenancy.Users.</summary>
public sealed class EfTenantUserDirectory : ITenantUserDirectory
{
    private const int MemberCap = 1000;

    private readonly WebApiGatewayDbContext _dbContext;

    private sealed class MemberRow { public Guid UserId { get; set; } public string DisplayName { get; set; } = ""; }

    /// <summary>Creates the directory.</summary>
    /// <param name="dbContext">The scoped EF Core context.</param>
    public EfTenantUserDirectory(WebApiGatewayDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TenantMemberDto>> ListMembersAsync(Guid tenantId, CancellationToken ct)
    {
        var rows = await _dbContext.Database.SqlQuery<MemberRow>(
            $@"SELECT TOP ({MemberCap}) u.UserId AS UserId, u.DisplayName AS DisplayName
               FROM tenancy.TenantUsers tu JOIN tenancy.Users u ON u.UserId = tu.UserId
               WHERE tu.TenantId = {tenantId} ORDER BY u.DisplayName").ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(r => new TenantMemberDto(r.UserId, r.DisplayName)).ToList();
    }
}
