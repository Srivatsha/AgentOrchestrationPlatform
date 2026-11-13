// File: EfTenantUserAdminReader.cs
// The concrete ITenantUserAdminReader. Parameterized raw SQL through IdentityAccessDbContext (EF composes the
// values as DbParameters; nothing from a caller is concatenated into a statement). Every query is anchored on the
// explicit tenant's tenancy.TenantUsers / TenantUserRoles rows, so a user of another tenant never appears. The
// search text is escaped for LIKE (a '!' escape character) so '%' and '_' in it are literal.

namespace AgentPlatform.IdentityAccess.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Models;

/// <summary>EF Core-backed <see cref="ITenantUserAdminReader"/>.</summary>
public sealed class EfTenantUserAdminReader : ITenantUserAdminReader
{
    private const int MaxUsers = 500;
    private const int MaxSearchLength = 100;

    private readonly IdentityAccessDbContext _db;

    /// <summary>Creates the reader.</summary>
    /// <param name="db">The identity-access context.</param>
    public EfTenantUserAdminReader(IdentityAccessDbContext db)
    {
        _db = db;
    }

    /// <summary>Row shape of the user query.</summary>
    private sealed class UserRow
    {
        public Guid UserId { get; set; }

        public string DisplayName { get; set; } = string.Empty;

        public string Email { get; set; } = string.Empty;
    }

    /// <summary>Row shape of the persona-assignment query.</summary>
    private sealed class AssignmentRow
    {
        public Guid UserId { get; set; }

        public Guid RoleId { get; set; }

        public string RoleName { get; set; } = string.Empty;
    }

    /// <summary>Row shape of the holders query (user columns are null for a persona nobody holds).</summary>
    private sealed class HolderRow
    {
        public Guid RoleId { get; set; }

        public string RoleName { get; set; } = string.Empty;

        public Guid? UserId { get; set; }

        public string? DisplayName { get; set; }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Turn the search text into an escaped contains-pattern (or none).
    /// 2. Read the tenant's members, optionally matching display name or email, capped at 500.
    /// 3. Read the tenant's persona assignments and attach each user's personas.
    /// 4. Derive the status: Active with at least one persona, NoPersona otherwise.
    /// </remarks>
    public async Task<IReadOnlyList<TenantUserAdminView>> ListUsersAsync(Guid tenantId, string? search, CancellationToken cancellationToken = default)
    {
        var trimmed = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        if (trimmed is { Length: > MaxSearchLength })
        {
            trimmed = trimmed[..MaxSearchLength];
        }

        var hasSearch = trimmed is not null;
        var pattern = hasSearch ? "%" + EscapeLike(trimmed!) + "%" : "%";

        var users = await _db.Database.SqlQuery<UserRow>($@"
            SELECT TOP ({MaxUsers}) u.UserId, u.DisplayName, u.Email
            FROM tenancy.TenantUsers tu
            JOIN tenancy.Users u ON u.UserId = tu.UserId
            WHERE tu.TenantId = {tenantId}
              AND ({hasSearch} = 0 OR u.DisplayName LIKE {pattern} ESCAPE '!' OR u.Email LIKE {pattern} ESCAPE '!')
            ORDER BY u.DisplayName, u.UserId").ToListAsync(cancellationToken).ConfigureAwait(false);

        var assignments = await _db.Database.SqlQuery<AssignmentRow>($@"
            SELECT tur.UserId, r.RoleId, r.Name AS RoleName
            FROM tenancy.TenantUserRoles tur
            JOIN tenancy.Roles r ON r.RoleId = tur.RoleId
            WHERE tur.TenantId = {tenantId}").ToListAsync(cancellationToken).ConfigureAwait(false);

        var byUser = assignments
            .GroupBy(a => a.UserId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<PersonaRef>)g.OrderBy(a => a.RoleName).Select(a => new PersonaRef(a.RoleId, a.RoleName)).ToList());

        return users
            .Select(u =>
            {
                var personas = byUser.TryGetValue(u.UserId, out var held) ? held : Array.Empty<PersonaRef>();
                return new TenantUserAdminView(u.UserId, u.DisplayName, u.Email, personas, personas.Count > 0 ? "Active" : "NoPersona");
            })
            .ToList();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Left-join every persona to this tenant's assignments and then to the user.
    /// 2. Group the rows by persona, dropping the null user a persona nobody holds produces.
    /// </remarks>
    public async Task<IReadOnlyList<PersonaHolders>> ListPersonaHoldersAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var rows = await _db.Database.SqlQuery<HolderRow>($@"
            SELECT r.RoleId, r.Name AS RoleName, u.UserId, u.DisplayName
            FROM tenancy.Roles r
            LEFT JOIN tenancy.TenantUserRoles tur ON tur.RoleId = r.RoleId AND tur.TenantId = {tenantId}
            LEFT JOIN tenancy.TenantUsers tu ON tu.TenantId = tur.TenantId AND tu.UserId = tur.UserId
            LEFT JOIN tenancy.Users u ON u.UserId = tu.UserId
            ORDER BY r.Name, u.DisplayName").ToListAsync(cancellationToken).ConfigureAwait(false);

        return rows
            .GroupBy(r => (r.RoleId, r.RoleName))
            .OrderBy(g => g.Key.RoleName, StringComparer.Ordinal)
            .Select(g => new PersonaHolders(
                g.Key.RoleId,
                g.Key.RoleName,
                g.Where(r => r.UserId is not null).Select(r => new PersonaHolder(r.UserId!.Value, r.DisplayName ?? string.Empty)).ToList()))
            .ToList();
    }

    /// <summary>Escapes LIKE wildcards in caller text using '!' as the escape character.</summary>
    /// <param name="text">The raw search text.</param>
    /// <returns>Text in which '!', '%', '_' and '[' are literal.</returns>
    private static string EscapeLike(string text) =>
        text.Replace("!", "!!", StringComparison.Ordinal)
            .Replace("%", "!%", StringComparison.Ordinal)
            .Replace("_", "!_", StringComparison.Ordinal)
            .Replace("[", "![", StringComparison.Ordinal);
}
