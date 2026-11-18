// File: ConnectorOperationsContracts.cs
// Wire shapes for the connector operations catalog (GET /api/v1/connectors and
// GET /api/v1/connectors/{type}/operations), mapped from the Agent Toolkit's Application/Domain types at the
// controller boundary. Enums are sent as their names ("Available", "Read", "High"). The schemas are sent as
// JSON text exactly as stored, so the tool editor can pre-fill and the viewer can show them unchanged.

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>One connector in the catalog list.</summary>
/// <param name="ConnectorType">The connector type key.</param>
/// <param name="DisplayName">Human-readable name.</param>
/// <param name="Version">The connector version.</param>
/// <param name="PlatformFeatures">The coarse platform capabilities (Screenshot, ScreenRecording, FileUpload); empty when none.</param>
/// <param name="TotalOperations">All operations.</param>
/// <param name="AvailableOperations">Operations that can run.</param>
/// <param name="PlannedOperations">Operations described only.</param>
/// <param name="EngineType">The code family that runs the connector's operations (read-only; for example HttpApi, Browser).</param>
/// <param name="Source">Where the row came from: Builtin (a runtime registered it at start), Migration (seeded, Planned) or Definition (reserved). Read-only.</param>
public sealed record ConnectorSummaryHttpDto(
    string ConnectorType,
    string DisplayName,
    string Version,
    IReadOnlyList<string> PlatformFeatures,
    int TotalOperations,
    int AvailableOperations,
    int PlannedOperations,
    string EngineType,
    string Source);

/// <summary>One operation of a connector.</summary>
/// <param name="ConnectorType">The connector type key.</param>
/// <param name="OperationKey">The operation key a tool version names.</param>
/// <param name="DisplayName">Human-readable name.</param>
/// <param name="Category">The group it is listed under.</param>
/// <param name="Description">What it does.</param>
/// <param name="InputSchemaJson">JSON Schema text of the input (may carry the x-operationConfigSchema keyword for the pinned configuration).</param>
/// <param name="OutputSchemaJson">JSON Schema text of the output.</param>
/// <param name="SideEffect">Read or Write.</param>
/// <param name="CredentialScopeHint">A hint at the credential scope usually needed, or null. Never a secret.</param>
/// <param name="Risk">Normal or High.</param>
/// <param name="Status">Available or Planned.</param>
/// <param name="MinConnectorVersion">The minimum connector version.</param>
/// <param name="IsInternal">Always false on this route: internal engine entries are never listed. Kept for the Console contract (pickableOperation.ts).</param>
public sealed record ConnectorOperationHttpDto(
    string ConnectorType,
    string OperationKey,
    string DisplayName,
    string Category,
    string Description,
    string InputSchemaJson,
    string OutputSchemaJson,
    string SideEffect,
    string? CredentialScopeHint,
    string Risk,
    string Status,
    string MinConnectorVersion,
    bool IsInternal = false);

/// <summary>Response of GET /api/v1/connectors/{type}/operations.</summary>
/// <param name="ConnectorType">The connector type key asked for.</param>
/// <param name="Operations">The matching operations in display order.</param>
/// <param name="EngineType">The connector's engine family (read-only).</param>
/// <param name="Source">The connector row's source: Builtin, Migration or Definition (read-only).</param>
public sealed record ConnectorOperationsHttpResponse(string ConnectorType, IReadOnlyList<ConnectorOperationHttpDto> Operations, string EngineType, string Source);
