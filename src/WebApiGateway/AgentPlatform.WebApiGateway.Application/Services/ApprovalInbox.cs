// File: ApprovalInbox.cs
// The concrete IApprovalInbox. The Approvals service (via IApprovalTaskService, with the caller's own
// token) decides which tasks the caller may see; this class enriches those ids with names and, for one
// task, the context a decision needs. Because the id list comes from the Approvals service, a task the
// caller may not resolve never reaches the enrichment step, and a task of another tenant is not found
// by the tenant-scoped enrichment either.

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Services;

/// <summary>Lists and reads approval tasks for the Console.</summary>
public sealed class ApprovalInbox : IApprovalInbox
{
    /// <summary>The longest JSON text returned for a run's input or the preceding output.</summary>
    public const int MaxDisplayLength = 8_000;

    private const int DetailVisibilityWindow = 200;

    private readonly IApprovalTaskService _approvals;
    private readonly IApprovalTaskListReader _reader;
    private readonly IRunTraceSource _traceSource;
    private readonly IRunPayloadRedactor _redactor;
    private readonly IRunSecretMaskerFactory _maskerFactory;

    /// <summary>Creates the inbox.</summary>
    /// <param name="approvals">The Approvals service, called as the caller.</param>
    /// <param name="reader">Enrichment over the tables this component joins.</param>
    /// <param name="traceSource">Engine history, for the preceding node's output.</param>
    /// <param name="redactor">Redacts the run input and preceding output before they are shortened (spec section 22, "Redaction").</param>
    /// <param name="maskerFactory">Builds the per-run secret masker (build-asset-secrets).</param>
    public ApprovalInbox(IApprovalTaskService approvals, IApprovalTaskListReader reader, IRunTraceSource traceSource, IRunPayloadRedactor redactor, IRunSecretMaskerFactory maskerFactory)
    {
        _maskerFactory = maskerFactory;
        _redactor = redactor;
        _approvals = approvals;
        _reader = reader;
        _traceSource = traceSource;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ApprovalTaskView>> ListAsync(TenantId tenantId, ApprovalListState state, int limit, CancellationToken cancellationToken = default, IReadOnlyCollection<Guid>? accessibleProjectIds = null)
    {
        // The Approvals service now applies the project-membership filter inside its own query (before the page is
        // cut), so the ids returned here are already the caller's page of visible tasks. The enrichment's project
        // filter below is defense in depth and drops nothing in normal operation, so a page is no longer cut short.
        var ids = await _approvals.ListVisibleTaskIdsAsync(state, limit, cancellationToken).ConfigureAwait(false);
        return ids.Count == 0 ? Array.Empty<ApprovalTaskView>() : await _reader.GetAsync(tenantId, ids, cancellationToken, accessibleProjectIds).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Ask the Approvals service for one page of ids (the project scope and assignee rules are applied in its query,
    ///    before the count and the page, so the total never counts a task the caller cannot see).
    /// 2. Enrich only that page's ids; rows the enrichment's project filter drops (defense in depth) also leave the total.
    /// </remarks>
    public async Task<ApprovalTaskViewPage> ListPageAsync(TenantId tenantId, ApprovalListState state, int page, int pageSize, CancellationToken cancellationToken = default, IReadOnlyCollection<Guid>? accessibleProjectIds = null, ApprovalListFilterSpec? filter = null)
    {
        var ids = await _approvals.ListVisibleTaskIdsPageAsync(state, page, pageSize, cancellationToken, filter).ConfigureAwait(false);
        var items = ids.Ids.Count == 0 ? Array.Empty<ApprovalTaskView>() : await _reader.GetAsync(tenantId, ids.Ids, cancellationToken, accessibleProjectIds).ConfigureAwait(false);
        // Defense in depth: if the enrichment's own project filter dropped rows of this page (normally none, because the
        // Approvals query already filtered), take them off the total too so it never counts a task the caller cannot see.
        var dropped = ids.Ids.Count - items.Count;
        return new ApprovalTaskViewPage(items, Math.Max(0, ids.TotalCount - dropped));
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Ask the Approvals service for the tasks the caller may see (pending and recently closed);
    ///    a task outside both is "not found", the same answer as another tenant's task.
    /// 2. Enrich it, then mask secret asset values (build-asset-secrets) in, and add, the run's input and the preceding node's output: redacted first, then
    ///    shortened for display, so shortening can never cut a secret in half and let part of it escape.
    /// </remarks>
    public async Task<ApprovalTaskDetailView> GetAsync(TenantId tenantId, Guid taskId, CancellationToken cancellationToken = default, IReadOnlyCollection<Guid>? accessibleProjectIds = null)
    {
        var pending = await _approvals.ListVisibleTaskIdsAsync(ApprovalListState.Pending, DetailVisibilityWindow, cancellationToken).ConfigureAwait(false);
        var visible = pending.Contains(taskId)
            || (await _approvals.ListVisibleTaskIdsAsync(ApprovalListState.Closed, DetailVisibilityWindow, cancellationToken).ConfigureAwait(false)).Contains(taskId);
        if (!visible)
        {
            throw new ApprovalTaskNotFoundException(taskId.ToString());
        }

        var view = (await _reader.GetAsync(tenantId, new[] { taskId }, cancellationToken, accessibleProjectIds).ConfigureAwait(false)).FirstOrDefault()
            ?? throw new ApprovalTaskNotFoundException(taskId.ToString());

        var input = await _reader.GetRunInputAsync(view.RunId, tenantId, cancellationToken).ConfigureAwait(false);
        var trace = await _traceSource.GetTraceAsync(new RunId(view.RunId), cancellationToken).ConfigureAwait(false);
        var preceding = RunHistoryParser.FindPreviousOutput(trace.HistoryJson, view.NodeId);

        var masker = await _maskerFactory.CreateAsync(trace.HistoryJson, tenantId, cancellationToken).ConfigureAwait(false);

        var truncated = false;
        return new ApprovalTaskDetailView(view, Shorten(MaskAndRedact(input, masker), ref truncated), Shorten(MaskAndRedact(preceding, masker), ref truncated), truncated);
    }

    /// <summary>Masks secret asset values, then redacts; null (withhold) when either stage fails.</summary>
    /// <param name="text">The text, or null.</param>
    /// <param name="masker">The run's secret masker.</param>
    private string? MaskAndRedact(string? text, IRunSecretMasker masker)
    {
        var masked = masker.Mask(text);
        return masked is null && !string.IsNullOrEmpty(text) ? null : _redactor.Redact(masked);
    }

    /// <summary>Cuts already-redacted text to the display limit and records whether it was cut.</summary>
    /// <param name="text">The redacted text.</param>
    /// <param name="truncated">Set to true when the text was cut.</param>
    private static string? Shorten(string? text, ref bool truncated)
    {
        if (text is { Length: > MaxDisplayLength })
        {
            truncated = true;
            return text[..MaxDisplayLength];
        }

        return text;
    }
}
