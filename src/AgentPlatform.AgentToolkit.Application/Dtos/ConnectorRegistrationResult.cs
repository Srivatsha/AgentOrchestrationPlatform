// File: ConnectorRegistrationResult.cs
// What one registration of a connector definition did to the catalog. Returned by IConnectorCatalogStore.UpsertAsync
// and IConnectorRegistrationService.RegisterAsync so the caller (the Runner's startup registration, and tests) can log and
// assert the outcome without reading the tables back.

namespace AgentPlatform.AgentToolkit.Application.Dtos;

/// <summary>The overall effect of a registration on a connector's catalog row.</summary>
public enum ConnectorRegistrationOutcome
{
    /// <summary>The connector row did not exist and was inserted with its operations.</summary>
    Inserted = 0,

    /// <summary>The row existed and something changed (the row, a capability or an operation).</summary>
    Updated = 1,

    /// <summary>The row existed and already matched the definition: nothing was written.</summary>
    Unchanged = 2,

    /// <summary>The row exists with a Source other than Builtin (a migration or a tenant definition owns it): left alone.</summary>
    SkippedNotBuiltin = 3
}

/// <summary>The detailed result of registering one connector definition.</summary>
/// <param name="Outcome">The overall outcome.</param>
/// <param name="OperationsInserted">Operations added.</param>
/// <param name="OperationsUpdated">Operations whose row changed (including a SchemaVersion bump).</param>
/// <param name="SchemaVersionBumps">Operations whose input schema or output schema changed, so SchemaVersion rose by 1.</param>
/// <param name="OperationsNotDeclared">Builtin operations already in the catalog that the definition no longer declares: logged, left exactly as they are (a row is never deleted, and Status is not flipped behind a tool author's back).</param>
public sealed record ConnectorRegistrationResult(
    ConnectorRegistrationOutcome Outcome,
    int OperationsInserted = 0,
    int OperationsUpdated = 0,
    int SchemaVersionBumps = 0,
    int OperationsNotDeclared = 0);
