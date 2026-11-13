// File: UsageController.cs
// GET /api/v1/usage: LLM tokens, cost and call counts grouped by project, user, model and day over a date
// range, for the caller's tenant only. Permission: usage.view (CanViewUsage). A tenant administrator sees the
// whole tenant; any other caller sees only the projects they own (Project Owner persona on the project): with
// no projectId filter the report covers exactly those projects, and a projectId the caller does not own is
// 403 (a project that is missing or in another tenant is 404). The range is bounded (at most 366 days) and
// every parameter is validated; the tenant and the caller come from the validated token.

using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Application.Interfaces;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>HTTP entry point for the LLM usage report.</summary>
[ApiController]
[Route("api/v1/usage")]
[Authorize(Policy = AuthorizationPolicyNames.CanViewUsage)]
public sealed class UsageController : LlmControllerBase
{
    /// <summary>The longest range a single query may cover, in days (inclusive).</summary>
    public const int MaxRangeDays = 366;

    private readonly IUsageQueryService _usage;
    private readonly IProjectReader _projects;
    private readonly IProjectAccessPolicy _access;

    /// <summary>Creates the controller.</summary>
    public UsageController(
        ITenantContextAccessor tenantContext,
        IUsageQueryService usage,
        IProjectReader projects,
        IProjectAccessPolicy access)
        : base(tenantContext)
    {
        _usage = usage;
        _projects = projects;
        _access = access;
    }

    /// <summary>Returns aggregated usage.</summary>
    /// <param name="from">First UTC day (yyyy-MM-dd). Defaults to 29 days before <paramref name="to"/>.</param>
    /// <param name="to">Last UTC day (yyyy-MM-dd), inclusive. Defaults to today (UTC).</param>
    /// <param name="projectId">Optional single project.</param>
    /// <param name="groupBy">Comma-separated subset of project, user, model, day. Defaults to "project,model".</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>200 <see cref="UsageHttpResponse"/>; 400 for a bad range or groupBy; 404 for a missing or foreign project; 403 for a project the caller does not own.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Validate the range (from not after to, at most 366 days) and the groupBy list against the allowlist.
    /// 2. A projectId must exist in the caller's tenant (404 otherwise).
    /// 3. A tenant administrator is unrestricted. Anyone else is limited to the projects they own: an explicit projectId
    ///    outside that set is 403, and with no projectId the report is restricted to the owned projects.
    /// 4. Run the tenant-scoped query and map the rows.
    /// </remarks>
    [HttpGet]
    public async Task<IActionResult> Get(
        [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null,
        [FromQuery] Guid? projectId = null,
        [FromQuery] string? groupBy = null,
        CancellationToken ct = default)
    {
        var toDate = to ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var fromDate = from ?? toDate.AddDays(-29);
        if (fromDate > toDate)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "'from' must not be after 'to'.");
        }

        if (toDate.DayNumber - fromDate.DayNumber + 1 > MaxRangeDays)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: $"The date range may cover at most {MaxRangeDays} days.");
        }

        if (!TryParseGroupBy(groupBy, out var grouping))
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "groupBy must be a comma-separated list of project, user, model, day.");
        }

        if (projectId is { } requestedProject && await _projects.FindAsync(requestedProject).ConfigureAwait(false) is null)
        {
            return NotFoundProblem();
        }

        IReadOnlyCollection<Guid>? allowed = null;
        if (!await _access.IsTenantAdministratorAsync(TenantId, UserId, ct).ConfigureAwait(false))
        {
            allowed = await _access.ListOwnedProjectIdsAsync(TenantId, UserId, ct).ConfigureAwait(false);
            if (projectId is { } p && !allowed.Contains(p))
            {
                // build-admin-users: a project the caller is not even a member of is the same 404 as a missing one;
                // a member who is not an owner keeps the existing 403.
                if (!await _access.CanAccessProjectAsync(TenantId, UserId, p, ct).ConfigureAwait(false))
                {
                    return NotFoundProblem();
                }

                return Problem(statusCode: StatusCodes.Status403Forbidden, title: "Usage of this project is visible to a tenant administrator or an owner of the project.");
            }
        }

        var result = await _usage.QueryAsync(new UsageQuery(TenantId, fromDate, toDate, projectId, allowed, grouping), ct).ConfigureAwait(false);

        return Ok(new UsageHttpResponse(
            fromDate.ToString("yyyy-MM-dd"),
            toDate.ToString("yyyy-MM-dd"),
            DescribeGrouping(grouping),
            result.Rows.Select(r => new UsageRowHttpResponse(
                r.ProjectId, r.ProjectName, r.UserId, r.UserDisplayName, r.Provider, r.Model,
                r.Day?.ToString("yyyy-MM-dd"), r.PromptTokens, r.CompletionTokens, r.CostUsd, r.CallCount)).ToList(),
            new UsageTotalsHttpResponse(result.TotalPromptTokens, result.TotalCompletionTokens, result.TotalCostUsd, result.TotalCallCount)));
    }

    /// <summary>Parses the groupBy list against the allowlist; blank means "project,model".</summary>
    private static bool TryParseGroupBy(string? value, out UsageGroupBy grouping)
    {
        grouping = UsageGroupBy.None;
        if (string.IsNullOrWhiteSpace(value))
        {
            grouping = UsageGroupBy.Project | UsageGroupBy.Model;
            return true;
        }

        foreach (var part in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "project": grouping |= UsageGroupBy.Project; break;
                case "user": grouping |= UsageGroupBy.User; break;
                case "model": grouping |= UsageGroupBy.Model; break;
                case "day": grouping |= UsageGroupBy.Day; break;
                default: return false;
            }
        }

        return true;
    }

    /// <summary>Lists the grouping dimensions in canonical order for the response.</summary>
    private static IReadOnlyList<string> DescribeGrouping(UsageGroupBy grouping)
    {
        var names = new List<string>();
        if (grouping.HasFlag(UsageGroupBy.Project)) { names.Add("project"); }
        if (grouping.HasFlag(UsageGroupBy.User)) { names.Add("user"); }
        if (grouping.HasFlag(UsageGroupBy.Model)) { names.Add("model"); }
        if (grouping.HasFlag(UsageGroupBy.Day)) { names.Add("day"); }
        return names;
    }
}
