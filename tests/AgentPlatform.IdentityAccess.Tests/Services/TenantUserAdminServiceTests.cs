// File: TenantUserAdminServiceTests.cs
// Unit tests for TenantUserAdminService.ListUsersAsync after build-console-pagination: the personas.manage gate runs first
// (a denied caller never reaches the reader), and an allowed caller's page request is passed straight to the reader's PAGED
// call (page 2 of size 25 over 150 users returns exactly 25 rows and the total) - there is no full-list read to fall back
// on. The SQL itself (count plus OFFSET/FETCH, search before the count) is proven against the real database by
// PagingHttpTests in the Gateway test project.

namespace AgentPlatform.IdentityAccess.Tests.Services;

using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.IdentityAccess.Application.Services;
using AgentPlatform.IdentityAccess.Domain.Exceptions;
using AgentPlatform.IdentityAccess.Tests.Fakes;

using Xunit;

/// <summary>Paging behaviour of <see cref="TenantUserAdminService"/>; see this file's header.</summary>
public sealed class TenantUserAdminServiceTests
{
    private readonly FakeReader _reader = new();
    private readonly FakePermissionChecker _permissionChecker = new();
    private readonly Guid _tenantId = Guid.NewGuid();

    /// <summary>Records every page request and slices a scripted user list the way the SQL would.</summary>
    private sealed class FakeReader : ITenantUserAdminReader
    {
        /// <summary>The users the reader holds.</summary>
        public List<TenantUserAdminView> Users { get; } = new();

        /// <summary>Every (search, page, pageSize) request received.</summary>
        public List<(string? Search, int Page, int PageSize)> Requests { get; } = new();

        /// <inheritdoc />
        public Task<PagedResult<TenantUserAdminView>> ListUsersAsync(Guid tenantId, string? search, int page, int pageSize, CancellationToken cancellationToken = default)
        {
            Requests.Add((search, page, pageSize));
            var matching = Users.Where(u => search is null || u.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
            return Task.FromResult(new PagedResult<TenantUserAdminView>(matching.Skip((page - 1) * pageSize).Take(pageSize).ToList(), matching.Count));
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<PersonaHolders>> ListPersonaHoldersAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PersonaHolders>>(Array.Empty<PersonaHolders>());
    }

    /// <summary>Builds the service over the fakes.</summary>
    private TenantUserAdminService CreateSut() => new(
        _reader,
        _permissionChecker,
        new FixedCallerContextAccessor(Guid.NewGuid()),
        NullLogger<TenantUserAdminService>.Instance);

    /// <summary>Adds <paramref name="count"/> users to the fake reader.</summary>
    /// <param name="count">How many.</param>
    private void Seed(int count)
    {
        for (var i = 0; i < count; i++)
        {
            _reader.Users.Add(new TenantUserAdminView(Guid.NewGuid(), $"User {i:000}", $"u{i}@example.com", Array.Empty<PersonaRef>(), "NoPersona"));
        }
    }

    /// <summary>Page 2 of size 25 over 150 users is 25 rows of a 150 total, and the reader got exactly that one page request.</summary>
    [Fact]
    public async Task ListUsersAsync_Page2Size25_Of150_AsksTheReaderForOnePage()
    {
        _permissionChecker.GrantAll = true;
        Seed(150);

        var page = await CreateSut().ListUsersAsync(_tenantId, null, 2, 25);

        Assert.Equal(25, page.Items.Count);
        Assert.Equal(150, page.TotalCount);
        Assert.Equal("User 025", page.Items[0].DisplayName);
        Assert.Equal(new[] { ((string?)null, 2, 25) }, _reader.Requests.ToArray());
    }

    /// <summary>The search is part of the reader request, so the total counts only matching users.</summary>
    [Fact]
    public async Task ListUsersAsync_Search_IsForwarded_AndTotalCountsOnlyMatches()
    {
        _permissionChecker.GrantAll = true;
        Seed(150);

        var page = await CreateSut().ListUsersAsync(_tenantId, "User 14", 1, 25);

        Assert.Equal(10, page.TotalCount);
        Assert.Equal(10, page.Items.Count);
    }

    /// <summary>A caller without personas.manage is refused and the reader is never called.</summary>
    [Fact]
    public async Task ListUsersAsync_CallerWithoutPermission_IsRefused_AndReaderNeverCalled()
    {
        _permissionChecker.GrantAll = false;
        Seed(150);

        await Assert.ThrowsAsync<PersonaAuthorizationException>(() => CreateSut().ListUsersAsync(_tenantId, null, 1, 25));

        Assert.Empty(_reader.Requests);
    }
}
