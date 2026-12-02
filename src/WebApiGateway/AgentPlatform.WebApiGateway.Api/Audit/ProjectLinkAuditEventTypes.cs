// File: ProjectLinkAuditEventTypes.cs
// The audit event types of project connection links (build-project-connections D8; docs/audit.md section 3). One type per link action, written by exactly the [Audited] action that declares
// it: connectors.link.requested, connectors.link.change-requested, connectors.link.approved, connectors.link.rejected, connectors.link.withdrawn and connectors.link.removed.
// Each is REQUIRED (the Granted record is written BEFORE the change, so no row means no change and the answer is 503) and every refusal is a Denied row of the same type with its fixed
// reason code (PROJECT_ADMIN_REQUIRED, MAKER_CHECKER, LINK_EXISTS, CHANGE_PENDING, LOGIN_KIND_NOT_ACCEPTED, LINK_CHANGED, ALREADY_DECIDED, ...), written by the pipeline from the facts the
// service described. The attribute list is CLOSED: link id, revision id, connection id, asset id, the frozen target type and scope name (a pointer, never a vault path or secret name),
// the data scope, the number of operations and the change kind; the project id is the typed column. Never a username, password, key id, comment or any request text.
// Slice L3 adds connectors.link-login.check-requested (the same closed list plus the job id).
// Registered by the Platform API host (Program.cs).

using AgentPlatform.Audit.Domain;

namespace AgentPlatform.WebApiGateway.Api.Audit;

/// <summary>The link audit event type names and their allow-lists.</summary>
public sealed class ProjectLinkAuditEventTypes : IAuditEventTypeProvider
{
    /// <summary>The category of every link event.</summary>
    public const string Category = "connectors";

    /// <summary>A link was requested (the first revision, Pending).</summary>
    public const string Requested = "connectors.link.requested";

    /// <summary>A change of a link's login and/or data was requested.</summary>
    public const string ChangeRequested = "connectors.link.change-requested";

    /// <summary>A revision was approved.</summary>
    public const string Approved = "connectors.link.approved";

    /// <summary>A revision was rejected.</summary>
    public const string Rejected = "connectors.link.rejected";

    /// <summary>A Pending revision was withdrawn.</summary>
    public const string Withdrawn = "connectors.link.withdrawn";

    /// <summary>A link was removed.</summary>
    public const string Removed = "connectors.link.removed";

    /// <summary>Slice L3: a write-rights check of a link revision's login was requested (REQUIRED before the job row; Denied for every refusal). Attributes: the closed link list plus the job id.</summary>
    public const string LoginCheckRequested = "connectors.link-login.check-requested";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        Define(LoginCheckRequested, withJob: true),
        Define(Requested),
        Define(ChangeRequested),
        Define(Approved),
        Define(Rejected),
        Define(Withdrawn),
        Define(Removed),
    };

    /// <summary>Defines one event type with the closed attribute list.</summary>
    /// <param name="name">The event type name.</param>
    /// <param name="withJob">True to add the job id attribute (the login check request).</param>
    /// <returns>The definition.</returns>
    private static AuditEventTypeDefinition Define(string name, bool withJob = false)
    {
        var attributes = new List<AuditAttributeSpec>
        {
            AuditAttributeSpec.Identifier("linkId", loggable: true),
            AuditAttributeSpec.Identifier("revisionId", loggable: true),
            AuditAttributeSpec.Identifier("connectionId", loggable: true),
            AuditAttributeSpec.Identifier("assetId", loggable: true),
            AuditAttributeSpec.Text("targetType", 100, loggable: true),
            AuditAttributeSpec.Text("scopeName", 200, loggable: true),
            AuditAttributeSpec.Text("dataScope", 20, loggable: true),
            AuditAttributeSpec.Integer("operationCount", loggable: true),
            AuditAttributeSpec.Text("changeKind", 20, loggable: true),
            // build-simple-approvals: a flag, present (true) only on a decision the requester gave to their own request while the tenant does not require a second person.
            AuditAttributeSpec.Flag("selfApproved", loggable: true),
        };
        if (withJob)
        {
            attributes.Add(AuditAttributeSpec.Identifier("jobId", loggable: true));
        }

        return AuditEventTypeDefinition.Of(name, Category, attributes.ToArray());
    }
}
