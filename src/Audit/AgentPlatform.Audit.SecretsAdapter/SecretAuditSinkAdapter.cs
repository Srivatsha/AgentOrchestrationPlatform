// File: SecretAuditSinkAdapter.cs
// Adapts the secrets seam's ISecretAuditSink to the platform audit component (category "secrets"). The sink is fire-and-forget through the audit background
// sink, which buffers in memory (bounded, drop-oldest, counted) and flushes after the first successful database connection: a host reads its first secrets
// BEFORE the audit database is reachable (the secrets provider supplies the connection string), so these events cannot be written synchronously.
//
// Event types and what they carry (the secret NAME only; never a value, a vault path, a key id or a version label):
//   secrets.secret.first-read          this process read the secret for the first time
//   secrets.secret.version-changed     a refresh observed a new version
//   secrets.keyset.refresh-accepted    a refreshed key set passed the change policy
//   secrets.keyset.refresh-refused     a refreshed key set was refused (ReasonCode = the fixed refusal reason); outcome Denied
// A cached read writes NOTHING: that would be one row per use of a secret.
// The events are attributed to the process itself (PrincipalType Service, ClientId "system:<service>"), not to whichever request happened to trigger a
// read, because the platform, not the caller, read the secret.

using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.Secrets.Application;
using Microsoft.Extensions.DependencyInjection;

namespace AgentPlatform.Audit.SecretsAdapter;

/// <summary>The audit event types of the secrets component.</summary>
public sealed class SecretsAuditEventTypes : IAuditEventTypeProvider
{
    /// <summary>The category.</summary>
    public const string Category = "secrets";

    /// <summary>First read of a secret by this process.</summary>
    public const string FirstRead = "secrets.secret.first-read";

    /// <summary>A refresh observed a new version.</summary>
    public const string VersionChanged = "secrets.secret.version-changed";

    /// <summary>A key set refresh was accepted.</summary>
    public const string RefreshAccepted = "secrets.keyset.refresh-accepted";

    /// <summary>A key set refresh was refused.</summary>
    public const string RefreshRefused = "secrets.keyset.refresh-refused";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[] { FirstRead, VersionChanged, RefreshAccepted, RefreshRefused }
        .Select(type => AuditEventTypeDefinition.Of(type, Category, AuditAttributeSpec.Text("secretName", 200, loggable: true)))
        .ToArray();
}

/// <summary>The ISecretAuditSink implementation over the audit background sink.</summary>
public sealed class SecretAuditSinkAdapter : ISecretAuditSink
{
    private readonly IAuditBackgroundSink _sink;
    private readonly AuditCallerContextBuilder _builder;

    /// <summary>Creates the adapter.</summary>
    /// <param name="sink">The buffered audit sink.</param>
    /// <param name="builder">Builds the system context the events are attributed to.</param>
    public SecretAuditSinkAdapter(IAuditBackgroundSink sink, AuditCallerContextBuilder builder)
    {
        _sink = sink;
        _builder = builder;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Map the kind to its event type (a refusal is Denied with the fixed reason code; the rest are Granted).
    /// 2. Attribute the event to the system context of this process and queue it; the sink never blocks or throws.
    /// </remarks>
    public void Record(SecretAuditEvent auditEvent)
    {
        var type = auditEvent.Kind switch
        {
            SecretAuditKind.FirstRead => SecretsAuditEventTypes.FirstRead,
            SecretAuditKind.VersionChanged => SecretsAuditEventTypes.VersionChanged,
            SecretAuditKind.RefreshAccepted => SecretsAuditEventTypes.RefreshAccepted,
            _ => SecretsAuditEventTypes.RefreshRefused,
        };
        _sink.Enqueue(new AuditEvent
        {
            Category = SecretsAuditEventTypes.Category,
            EventType = type,
            Outcome = auditEvent.Kind == SecretAuditKind.RefreshRefused ? AuditOutcome.Denied : AuditOutcome.Granted,
            ReasonCode = auditEvent.ReasonCode,
            Caller = _builder.ForSystem(),
            Attributes = new Dictionary<string, object?> { ["secretName"] = auditEvent.SecretName },
        });
    }
}

/// <summary>Registers the secrets audit adapter.</summary>
public static class SecretsAuditExtensions
{
    /// <summary>Registers the event types and the sink the secrets seam picks up (AddPlatformAuditing must also be called).</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddSecretsAuditing(this IServiceCollection services)
    {
        services.AddAuditEventTypes(new SecretsAuditEventTypes());
        services.AddSingleton<ISecretAuditSink, SecretAuditSinkAdapter>();
        return services;
    }
}
