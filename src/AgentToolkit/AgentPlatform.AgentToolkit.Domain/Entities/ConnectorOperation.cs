// File: ConnectorOperation.cs
// The Domain shape of one row of connectors.ConnectorOperations (migration 0044): an operation a
// connector offers, described at the level a tool author thinks in (click, type into, request ...).
// It is catalog METADATA. A credential scope hint is a hint for an editor, never a secret and never a binding.

using AgentPlatform.AgentToolkit.Domain.Enums;

namespace AgentPlatform.AgentToolkit.Domain.Entities;

/// <summary>One operation of a connector as described in the catalog.</summary>
/// <param name="ConnectorType">The connector the operation belongs to (for example "HttpApi").</param>
/// <param name="OperationKey">The stable key: lower-case letters, digits and underscores.</param>
/// <param name="DisplayName">Human-readable name.</param>
/// <param name="Category">The group the operation is listed under (for example "Element interaction").</param>
/// <param name="Description">What the operation does.</param>
/// <param name="InputSchemaJson">JSON Schema (an object) of the operation's input.</param>
/// <param name="OutputSchemaJson">JSON Schema (an object) of the operation's output.</param>
/// <param name="SideEffect">Read or Write.</param>
/// <param name="CredentialScopeHint">A hint at the credential scope the operation usually needs, or null. Never a secret.</param>
/// <param name="Risk">Normal or High.</param>
/// <param name="Status">Available (has a runtime) or Planned (described only).</param>
/// <param name="MinConnectorVersion">The minimum connector version that offers the operation.</param>
/// <param name="SortOrder">Display order inside the connector.</param>
/// <param name="IsInternal">True for an engine entry that is not a tool author's pick (the HttpApi 'definition' operation): never listed or counted by the operations routes and refused when named directly.</param>
public sealed record ConnectorOperation(
    string ConnectorType,
    string OperationKey,
    string DisplayName,
    string Category,
    string Description,
    string InputSchemaJson,
    string OutputSchemaJson,
    ConnectorOperationSideEffect SideEffect,
    string? CredentialScopeHint,
    ConnectorOperationRisk Risk,
    ConnectorOperationStatus Status,
    string MinConnectorVersion,
    int SortOrder,
    bool IsInternal = false);
