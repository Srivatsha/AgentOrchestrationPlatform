// File: EfAssetManagementReader.cs
// The concrete IAssetManagementReader (added 2026-10-29, Tier 5). Read-only, relies on _db.Assets'
// ambient Multi-Tenancy global query filter exactly like AssetReaderService's typed getters do -
// no new tenant-scoping logic invented here.

namespace AgentPlatform.AssetsService.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

using AgentPlatform.AssetsService.Application.Interfaces;
using AgentPlatform.AssetsService.Application.Models;
using AgentPlatform.AssetsService.Domain.Enums;

/// <summary>EF Core-backed <see cref="IAssetManagementReader"/>.</summary>
public sealed class EfAssetManagementReader : IAssetManagementReader
{
    private readonly AssetsDbContext _db;

    /// <summary>Creates the reader.</summary>
    /// <param name="db">The tenant-scoped EF Core context.</param>
    public EfAssetManagementReader(AssetsDbContext db)
    {
        _db = db;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AssetSummary>> ListAssetsAsync(Guid? projectId = null)
    {
        var query = _db.Assets.AsNoTracking().AsQueryable();
        if (projectId.HasValue)
        {
            query = query.Where(a => a.ProjectId == projectId.Value);
        }

        var records = await query
            .OrderByDescending(a => a.UpdatedAt)
            .ToListAsync()
            .ConfigureAwait(false);

        return records.Select(a =>
        {
            var type = (AssetType)a.AssetTypeId;
            string? preview = type switch
            {
                AssetType.Text => a.TextValue,
                AssetType.Integer => a.IntegerValue?.ToString(),
                AssetType.Bool => a.BoolValue?.ToString(),
                AssetType.Json => a.JsonValue,
                AssetType.Credential => null, // never a value, by construction - see this file's header.
                _ => null,
            };

            return new AssetSummary(
                a.Name,
                a.ProjectId,
                type.ToString(),
                preview,
                type == AssetType.Credential ? a.CredentialTargetType : null,
                type == AssetType.Credential ? a.CredentialScopeName : null,
                new DateTimeOffset(DateTime.SpecifyKind(a.UpdatedAt, DateTimeKind.Utc)));
        }).ToList();
    }
}
