// File: AuditEventTypes.cs
// The event types owned by the audit component itself (category "audit"): AuditPurged (the governed purge writes it in its own transaction) and
// AuditRead (an Admin read of the audit log is itself audited). Every other component registers its own types in its own composition through an
// IAuditEventTypeProvider; this provider is registered by AddPlatformAuditing for every host.

using AgentPlatform.Audit.Domain;

namespace AgentPlatform.Audit.Application;

/// <summary>Names of the audit component's own event types.</summary>
public static class AuditEventTypes
{
    /// <summary>The category of the audit component's own events.</summary>
    public const string AuditCategory = "audit";

    /// <summary>The purge's own event.</summary>
    public const string AuditPurged = "audit.purged";

    /// <summary>An Admin read of the audit log.</summary>
    public const string AuditRead = "audit.read";
}

/// <summary>Registers the audit component's own event types.</summary>
public sealed class AuditCoreEventTypes : IAuditEventTypeProvider
{
    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        AuditEventTypeDefinition.Of(
            AuditEventTypes.AuditPurged,
            AuditEventTypes.AuditCategory,
            AuditAttributeSpec.Integer("purgedCount", loggable: true),
            AuditAttributeSpec.Text("fromUtc", 40, loggable: true),
            AuditAttributeSpec.Text("toUtc", 40, loggable: true),
            AuditAttributeSpec.Integer("anchorSequence", loggable: true),
            AuditAttributeSpec.Digest("anchorHash", loggable: true),
            AuditAttributeSpec.Integer("retentionDays", loggable: true)),
        AuditEventTypeDefinition.Of(
            AuditEventTypes.AuditRead,
            AuditEventTypes.AuditCategory,
            AuditAttributeSpec.Integer("returned", loggable: true),
            AuditAttributeSpec.Text("filterCategory", 40, loggable: true),
            AuditAttributeSpec.Text("filterEventType", 100, loggable: true)),
    };
}
