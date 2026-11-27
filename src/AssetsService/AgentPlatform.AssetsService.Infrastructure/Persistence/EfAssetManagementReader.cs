// File: EfAssetManagementReader.cs
// The concrete IAssetManagementReader (added 2026-10-29, Tier 5). Read-only, relies on _db.Assets'
// ambient Multi-Tenancy global query filter exactly like AssetReaderService's typed getters do -
// no new tenant-scoping logic invented here.
// 2026-11-11 (build-asset-secrets): secret Text values are projected out in the query and returned as
// IsSecret + ValueWithheld with a null ValuePreview.
// build-project-connections D5: a Credential summary also carries its kind (never a value).
// build-console-pagination: ListAssetsPageAsync applies the caller's project-access filter, counts, and cuts one page
// (OFFSET/FETCH) all in the database query.

namespace AgentPlatform.AssetsService.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

using AgentPlatform.AssetsService.Application.Interfaces;
using AgentPlatform.AssetsService.Application.Models;
using AgentPlatform.AssetsService.Domain.Enums;
using AgentPlatform.AssetsService.Infrastructure.Persistence.Records;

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

    /// <summary>The columns a summary needs, with a secret Text value already replaced by NULL in the SQL.</summary>
    private sealed record Row(
        string Name,
        Guid? ProjectId,
        int AssetTypeId,
        bool IsSecret,
        string? TextValue,
        long? IntegerValue,
        bool? BoolValue,
        string? JsonValue,
        string? CredentialTargetType,
        string? CredentialScopeName,
        DateTime UpdatedAt,
        string? CredentialKind,
        Guid AssetId);

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Start from the tenant-filtered, no-tracking Assets set (the ambient tenant filter does the
    ///    tenant scoping); when a project id is supplied, narrow to that project only.
    /// 2. Project the rows newest-updated first, replacing a secret row's TextValue with NULL inside
    ///    the SQL itself, so a secret value is never selected or materialized.
    /// 3. Map each row to an AssetSummary.
    /// </remarks>
    public async Task<IReadOnlyList<AssetSummary>> ListAssetsAsync(Guid? projectId = null)
    {
        var query = _db.Assets.AsNoTracking().AsQueryable();
        if (projectId.HasValue)
        {
            query = query.Where(a => a.ProjectId == projectId.Value);
        }

        var records = await ProjectRows(query.OrderByDescending(a => a.UpdatedAt)).ToListAsync().ConfigureAwait(false);
        return records.Select(ToSummary).ToList();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Start from the tenant-filtered Assets set, narrowed to the project filter when given, or to tenant-wide assets when sharedOnly.
    /// 2. Apply the caller's project-access filter in the query: unrestricted (null) keeps everything, otherwise an
    ///    asset stays when it has no project or its project is one the caller may reach. This happens BEFORE counting.
    /// 3. Count the filtered rows, then take the page with ORDER BY newest-updated, name and Skip/Take (OFFSET/FETCH).
    /// 4. Project (secret values become NULL in the SQL) and map to summaries.
    /// </remarks>
    public async Task<AssetSummaryPage> ListAssetsPageAsync(Guid? projectId, bool sharedOnly, IReadOnlyCollection<Guid>? accessibleProjectIds, int page, int pageSize)
    {
        var query = _db.Assets.AsNoTracking().AsQueryable();
        if (projectId.HasValue)
        {
            query = query.Where(a => a.ProjectId == projectId.Value);
        }
        else if (sharedOnly)
        {
            query = query.Where(a => a.ProjectId == null);
        }

        if (accessibleProjectIds is not null)
        {
            var allowed = accessibleProjectIds.ToList();
            query = query.Where(a => a.ProjectId == null || allowed.Contains(a.ProjectId.Value));
        }

        var size = Math.Clamp(pageSize, 1, 100);
        var skip = (int)Math.Min((long)(Math.Max(page, 1) - 1) * size, int.MaxValue);
        var total = await query.CountAsync().ConfigureAwait(false);
        var records = await ProjectRows(query.OrderByDescending(a => a.UpdatedAt).ThenBy(a => a.Name))
            .Skip(skip)
            .Take(size)
            .ToListAsync()
            .ConfigureAwait(false);
        return new AssetSummaryPage(records.Select(ToSummary).ToList(), total);
    }

    /// <summary>Projects asset rows to <see cref="Row"/>, replacing a secret row's TextValue with NULL inside the SQL
    /// (build-asset-secrets) so the value is never selected or materialized.</summary>
    /// <param name="ordered">The ordered asset query.</param>
    private static IQueryable<Row> ProjectRows(IOrderedQueryable<AssetRecord> ordered) =>
        ordered.Select(a => new Row(
            a.Name,
            a.ProjectId,
            a.AssetTypeId,
            a.IsSecret,
            a.IsSecret ? null : a.TextValue,
            a.IntegerValue,
            a.BoolValue,
            a.JsonValue,
            a.CredentialTargetType,
            a.CredentialScopeName,
            a.UpdatedAt,
            a.CredentialKind,
            a.AssetId));

    /// <summary>Maps one projected row to an <see cref="AssetSummary"/>: Text/Integer/Bool/Json get a string preview, a
    /// secret Text gets a null preview with IsSecret and ValueWithheld set, and a Credential gets no preview but its
    /// target type and scope name. UpdatedAt is returned as a UTC offset.</summary>
    /// <param name="a">The projected row.</param>
    private static AssetSummary ToSummary(Row a)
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
            withheld,
            type == AssetType.Credential ? a.CredentialKind : null,
            a.AssetId);
    }
}
