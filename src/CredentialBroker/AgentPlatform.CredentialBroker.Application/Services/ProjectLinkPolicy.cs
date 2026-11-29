// File: ProjectLinkPolicy.cs
// The Broker's decision of WHICH credential a project may use for a connection (build-project-connections D4 and D9). It is called by PolicyEvaluatorService (run leases that name a connection)
// and by ProbeCredentialBrokerService (email intake CYCLE leases) AFTER every existing check has passed, so the requested-pair checks, the binding rule and the quota stay exactly what the
// approvers saw; the link only chooses WHOSE vault entry fills the connection's login.
//   * the link is looked up fresh for (tenant, connection, run's project); a null project matches only the link with ProjectId IS NULL (SE-P13);
//   * no live link or no Approved revision: ProjectNotLinked;
//   * the revision's frozen pair must exist and be of the connection's credential target type: otherwise LinkLoginInvalid;
//   * a Selected revision needs the request's operation key to be one of its listed keys: otherwise OperationNotAllowed (the key is asserted by the Runner, SE-P14);
//   * SE-P07: a frozen pair equal to a Superseded or Discarded pair of the same connection that differs from the Active pair is LinkLoginInvalid;
//   * SE-P01: at issue time the frozen pair's provenance is re-checked with a fresh read (LinkPairProvenanceRule): LinkLoginInvalid when it no longer holds;
//   * Allow carries the frozen pair to issue, with the link and revision ids for the lease record and the audit.
// Fail closed: every branch that does not reach the final Allow is a denial; an exception from the reader propagates (the evaluator's caller treats it as a failure, never an Allow).
// Nothing here logs or returns a pair name, a login or a project in a denial text.

namespace AgentPlatform.CredentialBroker.Application.Services;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Domain.Enums;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialHosts.Domain;

using Microsoft.Extensions.Logging;

/// <summary>The decision of one link check: None means allowed.</summary>
/// <param name="Reason">The deny reason, or None.</param>
/// <param name="Text">The audit reason text (fixed wording, no pair, link or project name).</param>
/// <param name="Link">The link, revision and the pair to issue (the ids are set whenever a link was found).</param>
public sealed record ProjectLinkDecision(CredentialDenyReason Reason, string Text, ProjectLinkIssue Link)
{
    /// <summary>True when the link check passed.</summary>
    public bool Allowed => Reason == CredentialDenyReason.None;
}

/// <summary>Decides which link login a lease for a connection issues.</summary>
public sealed class ProjectLinkPolicy
{
    private readonly IProjectConnectionLinkReader _links;
    private readonly ILogger<ProjectLinkPolicy> _logger;

    /// <summary>Creates the policy.</summary>
    /// <param name="links">The fresh-read link port.</param>
    /// <param name="logger">Logs each decision (reason only, never a pair or a name).</param>
    public ProjectLinkPolicy(IProjectConnectionLinkReader links, ILogger<ProjectLinkPolicy> logger)
    {
        _links = links;
        _logger = logger;
    }

    /// <summary>Decides the link login for a lease.</summary>
    /// <param name="tenantId">The token's tenant.</param>
    /// <param name="connectionId">The connection the lease names.</param>
    /// <param name="projectId">The run's (or the intake's) project; null for workflows outside a project.</param>
    /// <param name="active">The connection's ACTIVE revision pair (already matched against the request by the caller).</param>
    /// <param name="operationKey">The operation key the caller asserts, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The decision.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the live link and its Approved revision fresh. None: ProjectNotLinked.
    /// 2. The revision must carry a frozen pair of the same target type as the connection's Active pair: else LinkLoginInvalid.
    /// 3. A Selected revision must list the request's operation key: else OperationNotAllowed.
    /// 4. Unless the frozen pair is the connection's own Active pair (case (a), which wins, SE-P16), read the pair facts: a pair the connection replaced is LinkLoginInvalid (SE-P07) and a pair whose
    ///    provenance fails LinkPairProvenanceRule is LinkLoginInvalid (SE-P01).
    /// 5. Allow, carrying the frozen pair to issue.
    /// </remarks>
    public async Task<ProjectLinkDecision> DecideAsync(Guid tenantId, Guid connectionId, Guid? projectId, CredentialScope active, string? operationKey, CancellationToken cancellationToken = default)
    {
        var link = await _links.FindApprovedAsync(tenantId, connectionId, projectId, cancellationToken).ConfigureAwait(false);
        if (link is null)
        {
            return Deny(CredentialDenyReason.ProjectNotLinked, "The project has no approved link to the connection.", new ProjectLinkIssue(null, null, null));
        }

        var ids = new ProjectLinkIssue(link.LinkId, link.RevisionId, null);
        if (link.TargetType is null || link.ScopeName is null || !link.AssetExists
            || !string.Equals(link.TargetType, active.TargetType, StringComparison.OrdinalIgnoreCase))
        {
            return Deny(CredentialDenyReason.LinkLoginInvalid, "The link's login cannot be used for the connection.", ids);
        }

        // build-send-email-step: sending is its own permission of the link, whatever its data scope: the email.send operation needs AllowSend and is never covered by a listed (Selected) operation.
        var isSend = string.Equals(operationKey, MailboxOperationKeys.Send, StringComparison.Ordinal);
        if (isSend && !link.AllowSend)
        {
            return Deny(CredentialDenyReason.SendNotAllowed, "The link does not allow sending email.", ids);
        }

        if (!isSend && string.Equals(link.DataScope, "Selected", StringComparison.Ordinal)
            && (string.IsNullOrEmpty(operationKey) || !link.OperationKeys.Contains(operationKey, StringComparer.Ordinal)))
        {
            return Deny(CredentialDenyReason.OperationNotAllowed, "The link does not allow the requested operation.", ids);
        }

        var isActivePair = string.Equals(link.TargetType, active.TargetType, StringComparison.OrdinalIgnoreCase)
            && string.Equals(link.ScopeName, active.ScopeName, StringComparison.OrdinalIgnoreCase);
        if (!isActivePair)
        {
            var facts = await _links.ReadPairFactsAsync(tenantId, connectionId, link.TargetType, link.ScopeName, cancellationToken).ConfigureAwait(false);
            if (facts.ReplacedOnConnection)
            {
                return Deny(CredentialDenyReason.LinkLoginInvalid, "The link's login was replaced on the connection.", ids);
            }

            if (!LinkPairProvenanceRule.IsAllowed(false, facts.Registered, facts.RegisteredProjectId, projectId, link.AssetProjectId))
            {
                return Deny(CredentialDenyReason.LinkLoginInvalid, "The link's login cannot be used by this project.", ids);
            }
        }

        _logger.LogInformation("Project link decision Allow for connection {ConnectionId} (link {LinkId}).", connectionId, link.LinkId);
        return new ProjectLinkDecision(CredentialDenyReason.None, "Project link approved.", new ProjectLinkIssue(link.LinkId, link.RevisionId, new CredentialScope(link.TargetType, link.ScopeName)));
    }

    /// <summary>Builds and logs a denial.</summary>
    /// <param name="reason">The reason.</param>
    /// <param name="text">The fixed audit text.</param>
    /// <param name="ids">The link and revision ids when a link was found.</param>
    /// <returns>The denial.</returns>
    private ProjectLinkDecision Deny(CredentialDenyReason reason, string text, ProjectLinkIssue ids)
    {
        _logger.LogWarning("Project link decision Deny ({Reason}).", reason);
        return new ProjectLinkDecision(reason, text, ids);
    }
}
