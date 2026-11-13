// File: EfReleaseOverviewReader.cs
// EF Core implementation of IReleaseOverviewReader. Tenant isolation: the page of workflows comes
// from ActiveWorkflowDefinitions, which carries the global tenant filter and excludes soft-deleted
// rows; every child read (versions, promotion pointers, history) is keyed by that page's workflow
// ids only, so no other tenant's row can appear (see WorkflowRegistryDbContext.cs's header). The
// number of queries is fixed per page (workflows, drafts, pointers, live versions, history, names),
// never one per workflow.

using System.Globalization;
using Microsoft.EntityFrameworkCore;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Models;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;

/// <summary>EF Core-backed <see cref="IReleaseOverviewReader"/>.</summary>
public sealed class EfReleaseOverviewReader : IReleaseOverviewReader
{
    /// <summary>Promotion order for the codes the platform ships with. Used ONLY to order the codes
    /// read from <c>ref.EnvironmentCodes</c> (which has no sort column); a code not listed sorts after
    /// these, alphabetically. The set itself always comes from the table.</summary>
    private static readonly string[] KnownPromotionOrder = { "Dev", "Staging", "Prod" };

    private readonly WorkflowRegistryDbContext _db;

    /// <summary>Creates the reader.</summary>
    /// <param name="db">The tenant-scoped EF Core context.</param>
    public EfReleaseOverviewReader(WorkflowRegistryDbContext db)
    {
        _db = db;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Clamp the page size and decode the cursor (an offset) - a bad cursor throws ArgumentException.
    /// 2. Read the environment codes from ref.EnvironmentCodes and put them in promotion order.
    /// 3. Page the tenant's active workflows (optional project filter), ordered by name then id,
    ///    fetching one extra row to learn whether a next page exists.
    /// 4. For that page's workflow ids only, read each workflow's head version when it is still a Draft, the promotion
    ///    pointers, the live versions' numbers, and the history rows that set each live pointer.
    /// 5. Resolve author and promoter display names in one query.
    /// 6. Assemble one row per workflow with an entry per environment and the derived draft-ahead flag.
    /// </remarks>
    public async Task<ReleaseOverviewPage> GetPageAsync(Guid? projectId, int? pageSize, string? cursor, IReadOnlyCollection<Guid>? accessibleProjectIds = null)
    {
        var size = Math.Clamp(pageSize ?? IReleaseOverviewReader.DefaultPageSize, 1, IReleaseOverviewReader.MaxPageSize);
        var offset = DecodeCursor(cursor);

        var codes = await _db.Database
            .SqlQuery<string>($"SELECT EnvironmentCode AS Value FROM ref.EnvironmentCodes")
            .ToListAsync().ConfigureAwait(false);
        var environments = codes
            .OrderBy(c => KnownIndex(c)).ThenBy(c => c, StringComparer.Ordinal)
            .ToList();

        var query = _db.ActiveWorkflowDefinitions.AsNoTracking();

        // Project membership (build-admin-users): null means unrestricted (tenant Admin); otherwise only the caller's projects
        // (and workflows with no project), filtered in the query so paging stays correct.
        if (accessibleProjectIds is not null)
        {
            var accessible = accessibleProjectIds.ToList();
            query = query.Where(d => d.ProjectId == null || accessible.Contains(d.ProjectId.Value));
        }

        if (projectId.HasValue)
        {
            query = query.Where(d => d.ProjectId == projectId.Value);
        }

        var workflows = await query
            .OrderBy(d => d.Name).ThenBy(d => d.WorkflowId)
            .Skip(offset).Take(size + 1)
            .Select(d => new { d.WorkflowId, d.Name, d.ProjectId })
            .ToListAsync().ConfigureAwait(false);
        var hasMore = workflows.Count > size;
        var page = workflows.Take(size).ToList();
        var ids = page.Select(w => w.WorkflowId).ToList();

        // The head (newest version of any status) is the draft only while it is still in Draft status;
        // once the newest version has been promoted there are no unpromoted changes to show.
        var drafts = await _db.WorkflowVersions.AsNoTracking()
            .Where(v => ids.Contains(v.WorkflowId)
                && v.VersionNumber == _db.WorkflowVersions
                    .Where(x => x.WorkflowId == v.WorkflowId)
                    .Max(x => x.VersionNumber))
            .Where(v => v.Status == "Draft")
            .Select(v => new { v.WorkflowId, v.WorkflowVersionId, v.VersionNumber, v.CreatedAt, v.AuthorId })
            .ToListAsync().ConfigureAwait(false);

        var pointers = await _db.WorkflowPromotions.AsNoTracking()
            .Where(p => ids.Contains(p.WorkflowId))
            .ToListAsync().ConfigureAwait(false);
        var liveVersionIds = pointers.Select(p => p.PromotedVersionId).Distinct().ToList();

        var liveNumbers = await _db.WorkflowVersions.AsNoTracking()
            .Where(v => liveVersionIds.Contains(v.WorkflowVersionId))
            .Select(v => new { v.WorkflowVersionId, v.VersionNumber })
            .ToDictionaryAsync(v => v.WorkflowVersionId, v => v.VersionNumber).ConfigureAwait(false);

        var history = await _db.PromotionHistory.AsNoTracking()
            .Where(h => ids.Contains(h.WorkflowId) && liveVersionIds.Contains(h.ToVersionId))
            .Select(h => new { h.WorkflowId, h.Environment, h.ToVersionId, h.PerformedBy, h.PerformedAt })
            .ToListAsync().ConfigureAwait(false);

        var userIds = drafts.Select(d => d.AuthorId).Concat(history.Select(h => h.PerformedBy)).Distinct().ToList();
        var names = userIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await _db.UserDisplayNames.AsNoTracking()
                .Where(u => userIds.Contains(u.UserId))
                .ToDictionaryAsync(u => u.UserId, u => u.DisplayName).ConfigureAwait(false);

        var items = page.Select(w =>
        {
            var draftRow = drafts.FirstOrDefault(d => d.WorkflowId == w.WorkflowId);
            var draft = draftRow is null
                ? null
                : new ReleaseDraftInfo(draftRow.WorkflowVersionId, draftRow.VersionNumber, draftRow.CreatedAt, draftRow.AuthorId, names.GetValueOrDefault(draftRow.AuthorId));

            var live = environments.Select(env =>
            {
                var pointer = pointers.FirstOrDefault(p => p.WorkflowId == w.WorkflowId && p.Environment == env);
                if (pointer is null)
                {
                    return new ReleaseEnvironmentLive(env, null, null, null, null, null, draft is not null);
                }

                var number = liveNumbers.GetValueOrDefault(pointer.PromotedVersionId);
                var setBy = history
                    .Where(h => h.WorkflowId == w.WorkflowId && h.Environment == env && h.ToVersionId == pointer.PromotedVersionId)
                    .OrderByDescending(h => h.PerformedAt)
                    .FirstOrDefault();
                return new ReleaseEnvironmentLive(
                    env,
                    pointer.PromotedVersionId,
                    number,
                    pointer.PromotedAt,
                    setBy?.PerformedBy,
                    setBy is null ? null : names.GetValueOrDefault(setBy.PerformedBy),
                    draft is not null && draft.VersionNumber > number);
            }).ToList();

            return new ReleaseWorkflowRow(w.WorkflowId, w.Name, w.ProjectId, draft, live);
        }).ToList();

        var next = hasMore ? (offset + size).ToString(CultureInfo.InvariantCulture) : null;
        return new ReleaseOverviewPage(environments, items, next);
    }

    /// <summary>Index of a code in the shipped promotion order, or past the end for an unknown code.</summary>
    /// <param name="code">The environment code.</param>
    private static int KnownIndex(string code)
    {
        var index = Array.IndexOf(KnownPromotionOrder, code);
        return index < 0 ? KnownPromotionOrder.Length : index;
    }

    /// <summary>Decodes an offset cursor; null or empty means the first page.</summary>
    /// <param name="cursor">The cursor text from the caller.</param>
    /// <exception cref="ArgumentException">The cursor is not a non-negative integer.</exception>
    private static int DecodeCursor(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor))
        {
            return 0;
        }

        if (!int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var offset))
        {
            throw new ArgumentException("The cursor is not valid.", nameof(cursor));
        }

        return offset;
    }
}
