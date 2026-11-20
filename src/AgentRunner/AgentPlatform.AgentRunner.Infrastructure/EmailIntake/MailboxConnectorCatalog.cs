// File: MailboxConnectorCatalog.cs
// How the Runner REPORTS the Mailbox engine to the connector catalog (build-email-intake deliverable 1), so the Platform API's registered-engine source turns the wizard's
// Mailbox card from "coming soon" into available, and back again when the Runner stops serving it:
//   * MailboxAwareConnectorRegistry: a decorator over the process's IConnectorRegistry that also reports the connector type "Mailbox" (the startup registration refuses a
//     type the registry does not report). Mailbox has no IToolConnector: CreateConnector("Mailbox") throws KeyNotFoundException like any unregistered type, so no tool
//     dispatch can ever reach a mailbox.
//   * MailboxConnectorDefinitionSource: a decorator over IConnectorDefinitionSource that appends the Mailbox definition. Its operations are the PROVIDERS: "imap" is
//     Available only when EmailIntake:Enabled, "graph" only when EmailIntake:Enabled AND EmailIntake:Graph:Enabled; otherwise Planned. Both are internal engine entries
//     (a tool author can never pick them: OPERATION_NOT_AVAILABLE) and neither has a runtime (ConnectorOperationRule.HasRuntime is false for Mailbox), so no tool on them
//     can be promoted or run. Declaring both operations on every start lets the existing registration converge the catalog in both directions (enable and disable).
// The definition is built from fixed text here (not an embedded Toolkit manifest) because its statuses depend on the Runner's options; it is parsed by the same
// ConnectorManifestParser as every shipped manifest.

using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Entities;
using AgentPlatform.AgentToolkit.Infrastructure.Manifests;
using AgentPlatform.EmailIntake.Application;

namespace AgentPlatform.AgentRunner.Infrastructure.EmailIntake;

/// <summary>Reports the Mailbox connector type in addition to the inner registry's types.</summary>
public sealed class MailboxAwareConnectorRegistry : IConnectorRegistry
{
    /// <summary>The connector type (and engine) name.</summary>
    public const string ConnectorType = "Mailbox";

    private readonly IConnectorRegistry _inner;

    /// <summary>Creates the decorator.</summary>
    /// <param name="inner">The registry of constructible connectors.</param>
    public MailboxAwareConnectorRegistry(IConnectorRegistry inner) => _inner = inner;

    /// <inheritdoc/>
    /// <remarks>Mailbox is not an IToolConnector, so it is never created here: the call throws KeyNotFoundException like an unregistered type.</remarks>
    public IToolConnector CreateConnector(string connectorType) =>
        string.Equals(connectorType, ConnectorType, StringComparison.Ordinal)
            ? throw new KeyNotFoundException($"No connector instance exists for type '{connectorType}': a mailbox is read by an intake, never called as a tool.")
            : _inner.CreateConnector(connectorType);

    /// <inheritdoc/>
    public IReadOnlyCollection<string> GetRegisteredConnectorTypes() =>
        _inner.GetRegisteredConnectorTypes().Append(ConnectorType).Distinct(StringComparer.Ordinal).ToArray();
}

/// <summary>Appends the Mailbox definition (its operations are its providers) to the shipped definitions.</summary>
public sealed class MailboxConnectorDefinitionSource : IConnectorDefinitionSource
{
    private readonly IConnectorDefinitionSource _inner;
    private readonly Lazy<ConnectorDefinition> _mailbox;

    /// <summary>Creates the decorator.</summary>
    /// <param name="inner">The shipped definitions.</param>
    /// <param name="options">The email intake options (Enabled and Graph.Enabled decide the operation statuses).</param>
    public MailboxConnectorDefinitionSource(IConnectorDefinitionSource inner, EmailIntakeOptions options)
    {
        _inner = inner;
        _mailbox = new Lazy<ConnectorDefinition>(() => ConnectorManifestParser.Parse(BuildManifest(options.Enabled, options.Enabled && options.Graph.Enabled), "Mailbox (Runner)"));
    }

    /// <inheritdoc/>
    /// <remarks>Steps: the inner definitions, then the Mailbox definition unless a shipped manifest already declares the type.</remarks>
    public IReadOnlyList<ConnectorDefinition> GetDefinitions()
    {
        var inner = _inner.GetDefinitions();
        return inner.Any(d => string.Equals(d.ConnectorType, MailboxAwareConnectorRegistry.ConnectorType, StringComparison.Ordinal))
            ? inner
            : inner.Append(_mailbox.Value).ToList();
    }

    /// <summary>Builds the Mailbox manifest text.</summary>
    /// <param name="imapAvailable">Whether imap is Available (EmailIntake:Enabled).</param>
    /// <param name="graphAvailable">Whether graph is Available (EmailIntake:Enabled and EmailIntake:Graph:Enabled).</param>
    /// <returns>The manifest JSON.</returns>
    /// <remarks>Steps: the fixed header (connector type and engine Mailbox, version 1.0.0, no platform features) and two internal Read operations, imap and graph, with the given statuses.</remarks>
    public static string BuildManifest(bool imapAvailable, bool graphAvailable)
    {
        static object Operation(string key, string displayName, string description, bool available, int sortOrder) => new Dictionary<string, object>
        {
            ["key"] = key,
            ["displayName"] = displayName,
            ["category"] = "Email intake",
            ["internal"] = true,
            ["description"] = description,
            ["sideEffect"] = "Read",
            ["risk"] = "Normal",
            ["status"] = available ? "Available" : "Planned",
            ["minConnectorVersion"] = "1.0.0",
            ["sortOrder"] = sortOrder,
            ["inputSchema"] = new Dictionary<string, object> { ["type"] = "object", ["additionalProperties"] = false, ["description"] = "Not callable as a tool." },
            ["outputSchema"] = new Dictionary<string, object> { ["type"] = "object", ["additionalProperties"] = false, ["description"] = "Not callable as a tool." },
        };

        var manifest = new Dictionary<string, object>
        {
            ["manifestVersion"] = 1,
            ["connectorType"] = MailboxAwareConnectorRegistry.ConnectorType,
            ["displayName"] = "Mailbox (email intake)",
            ["version"] = "1.0.0",
            ["engineType"] = MailboxAwareConnectorRegistry.ConnectorType,
            ["platformFeatures"] = Array.Empty<string>(),
            ["operations"] = new[]
            {
                Operation("imap", "IMAP over TLS", "The provider of a mailbox connection read over IMAP with TLS by an email intake (the Runner polls one folder and stores each message's allowed attachments). An engine entry, not a tool operation.", imapAvailable, 10),
                Operation("graph", "Microsoft 365 (Graph)", "The provider of a mailbox connection read through Microsoft Graph by an email intake. Available only when the operator enables Graph on the Runner. An engine entry, not a tool operation.", graphAvailable, 20),
            },
        };
        return System.Text.Json.JsonSerializer.Serialize(manifest);
    }
}
