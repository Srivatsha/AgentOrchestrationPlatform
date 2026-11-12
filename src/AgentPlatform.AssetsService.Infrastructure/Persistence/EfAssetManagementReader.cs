// File: EfAssetManagementReader.cs
// The concrete IAssetManagementReader (added 2026-10-29, Tier 5). Read-only, relies on _db.Assets'
// ambient Multi-Tenancy global query filter exactly like AssetReaderService's typed getters do -
// no new tenant-scoping logic invented here.
// 2026-11-11 (build-asset-secrets): secret Text values are projected out in the query and returned as
// IsSecret + ValueWithheld with a null ValuePreview.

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
    /// <remarks>
    /// Steps:
    /// 1. Start from the tenant-filtered, no-tracking Assets set (the ambient tenant filter does the
    ///    tenant scoping); when a project id is supplied, narrow to that project only.
    /// 2. Project the rows newest-updated first, replacing a secret row's TextValue with NULL inside
    ///    the SQL itself, so a secret value is never selected or materialized.
    /// 3. Map each row to an AssetSummary: Text/Integer/Bool/Json get a string preview, a secret Text
    ///    gets a null preview with IsSecret and ValueWithheld set, and a Credential gets no preview
    ///    but its target type and scope name. UpdatedAt is returned as a UTC offset.
    /// </remarks>
    public async Task<IReadOnlyList<AssetSummary>> ListAssetsAsync(Guid? projectId = null)
    {
        var query = _db.Assets.AsNoTracking().AsQueryable();
        if (projectId.HasValue)
        {
            query = query.Where(a => a.ProjectId == projectId.Value);
        }

        // build-asset-secrets: the projection replaces a secret row's TextValue with NULL inside the SQL
        // itself (CASE WHEN IsSecret), so the secret value is never selected, never materialized, and
        // cannot leak through a later serializer or mapping change.
        var records = await query
            .OrderByDescending(a => a.UpdatedAt)
            .Select(a => new
            {
                a.Name,
                a.ProjectId,
                a.AssetTypeId,
                a.IsSecret,
                TextValue = a.IsSecret ? null : a.TextValue,
                a.IntegerValue,
                a.BoolValue,
                a.JsonValue,
                a.CredentialTargetType,
                a.CredentialScopeName,
                a.UpdatedAt,
            })
            .ToListAsync()
            .ConfigureAwait(false);

        return records.Select(a =>
        {
            var type = (AssetType)a.AssetTypeId;
            var withheld = a.IsSecret && type == AssetType.Text;
            string? preview = type switch
            {
                AssetType.Text => withheld ? null : a.TextValue,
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
                new DateTimeOffset(DateTime.SpecifyKind(a.UpdatedAt, DateTimeKind.Utc)),
                withheld,
                withheld);
        }).ToList();
    }
}
