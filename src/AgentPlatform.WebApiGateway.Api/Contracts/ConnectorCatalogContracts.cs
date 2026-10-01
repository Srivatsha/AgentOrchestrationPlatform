// File: ConnectorCatalogContracts.cs
// Wire-level response shape for GET /api/v1/connector-catalog - mapped from the Agent Toolkit's
// own Domain.Entities.ConnectorDefinition at the controller boundary, per the Project structure
// convention's Contracts/ rule ("a Domain entity is never serialized directly over the wire").
// This is the one response Studio's INodeTypeDefinition registry seeds its "toolkit.http" node
// type's ConnectorType property schema from (build-agent-studio-ui's dispatch brief, Architect
// decision (3)) - never a hardcoded palette list.

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>Response body for <c>GET /api/v1/connector-catalog</c>.</summary>
/// <param name="Connectors">Every connector type currently registered in the real catalog, in no particular order.</param>
public sealed record ConnectorCatalogHttpResponse(IReadOnlyList<ConnectorCatalogEntryHttpDto> Connectors);

/// <summary>One registered connector type and the capabilities it declares.</summary>
/// <param name="ConnectorType">The unique connector type key (e.g. "HttpApi") - the exact value a graph node's <c>ConnectorType</c> property must carry to select this connector.</param>
/// <param name="DisplayName">Human-readable name for the palette (e.g. "Generic HTTP/REST API").</param>
/// <param name="Version">The connector implementation's semantic version.</param>
/// <param name="Capabilities">The optional capabilities this connector declares (e.g. "Screenshot"), as strings - empty if none.</param>
public sealed record ConnectorCatalogEntryHttpDto(
    string ConnectorType,
    string DisplayName,
    string Version,
    IReadOnlyList<string> Capabilities);
