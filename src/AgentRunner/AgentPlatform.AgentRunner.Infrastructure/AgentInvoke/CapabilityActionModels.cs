// File: CapabilityActionModels.cs
// build-capabilities-17b. The shapes of "what the model is offered" for an agent version that declares capabilities (decision B): one CapabilityAction per allowed, enabled operation, named
// {capability}_{operation} (for example browser_click, sql_read_table, calculate_evaluate), described from ref.CapabilityOperations, with an input schema that carries NO connection, host,
// login, vault name or SQL text. The plan is built once per agent step (CapabilityActionPlanner) and is the allow-list the binding dispatches from (CapabilityActionRuntime).
//
// DATA, not code: names of operations, descriptions, the write class and the enabled flag come from ref.CapabilityOperations; argument shapes of browser and sql operations come from the
// connector operations catalog (connectors.ConnectorOperations.InputSchema); the names and descriptions of approved queries and tables come from the connection's published manifest.
// CODE: one adapter per capability key (Browser, Sql, Calculate), and the check that every enabled operation row maps to an operation the adapter can run (CapabilityActionPlanner).
//
// The stable codes below are what the step error carries. The three link codes (PROJECT_NOT_LINKED, OPERATION_NOT_ALLOWED, LINK_LOGIN_INVALID) are the existing project link gate's own; the
// codes here add the capability-specific ones.

using AgentPlatform.AgentCatalog.Domain.Rules;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>One action the model may call for a declared capability.</summary>
/// <param name="Name">The name the model sees and calls: {capability}_{operation}.</param>
/// <param name="Description">What the action does, from ref.CapabilityOperations (plus, for sql, the names and descriptions of the approved queries and tables).</param>
/// <param name="InputSchemaJson">The closed JSON Schema of the model's arguments; it never has a connection, host, login, vault name or SQL text.</param>
/// <param name="CapabilityKey">The capability (browser, sql, calculate).</param>
/// <param name="OperationKey">The capability operation key (a real connector operation key; evaluate for calculate).</param>
/// <param name="IsWrite">True when the operation is a Write in ref.CapabilityOperations.</param>
/// <param name="ConnectionId">The one fixed connection the version declared, or null for calculate.</param>
/// <param name="DefinitionVersionId">The newest Published definition version of the connection's definition, or null for calculate.</param>
/// <param name="CredentialTargetType">The connection's Active revision credential target type at plan time, or null.</param>
/// <param name="CredentialScopeName">The connection's Active revision credential scope at plan time, or null.</param>
/// <param name="SecureTextAssetName">The builder-fixed Credential asset NAME for typing a login (browser type_into only), or null. Never a value.</param>
/// <param name="SqlNames">For sql: the names (manifest operation keys) of the right kind the model may pick; null otherwise.</param>
public sealed record CapabilityAction(
    string Name,
    string Description,
    string InputSchemaJson,
    string CapabilityKey,
    string OperationKey,
    bool IsWrite,
    Guid? ConnectionId,
    Guid? DefinitionVersionId,
    string? CredentialTargetType,
    string? CredentialScopeName,
    string? SecureTextAssetName,
    IReadOnlyList<string>? SqlNames);

/// <summary>The actions offered to the model for one agent step, and the allow-list the binding dispatches from.</summary>
public sealed class CapabilityPlan
{
    private readonly Dictionary<string, CapabilityAction> _byName;

    /// <summary>Creates a plan.</summary>
    /// <param name="actions">The actions in display order; names are unique (the planner refuses duplicates).</param>
    public CapabilityPlan(IReadOnlyList<CapabilityAction> actions)
    {
        Actions = actions;
        _byName = actions.ToDictionary(a => a.Name, StringComparer.Ordinal);
    }

    /// <summary>An empty plan (no capability declared, or none enabled).</summary>
    public static CapabilityPlan Empty { get; } = new(Array.Empty<CapabilityAction>());

    /// <summary>The actions in display order.</summary>
    public IReadOnlyList<CapabilityAction> Actions { get; }

    /// <summary>Finds an action by its exact name (ordinal).</summary>
    /// <param name="name">The name the model called.</param>
    /// <returns>The action, or null when the name is not in the plan.</returns>
    public CapabilityAction? Find(string name) => _byName.TryGetValue(name, out var action) ? action : null;
}

/// <summary>The outcome of planning: the plan, or a stable code and a plain sentence that fails the step before any model call.</summary>
/// <param name="Plan">The plan, or null on failure.</param>
/// <param name="FailureCode">A stable code on failure, else null.</param>
/// <param name="FailureMessage">A plain, value-free sentence on failure, else null.</param>
public sealed record CapabilityPlanResult(CapabilityPlan? Plan, string? FailureCode, string? FailureMessage)
{
    /// <summary>Builds a success result.</summary>
    /// <param name="plan">The plan.</param>
    /// <returns>A successful result.</returns>
    public static CapabilityPlanResult Ok(CapabilityPlan plan) => new(plan, null, null);

    /// <summary>Builds a failure result.</summary>
    /// <param name="code">The stable code.</param>
    /// <param name="message">The plain sentence.</param>
    /// <returns>A failed result.</returns>
    public static CapabilityPlanResult Fail(string code, string message) => new(null, code, message);
}

/// <summary>The stable codes and naming scheme of capability actions.</summary>
public static class CapabilityActionCodes
{
    /// <summary>Code: the capability has no adapter, or its list row is missing, so it cannot run (a row without an adapter is refused, never offered).</summary>
    public const string NotAvailable = "CAPABILITY_NOT_AVAILABLE";

    /// <summary>Code: an operation of the capability is switched off in the capability list (ref.CapabilityOperations.IsEnabled = 0).</summary>
    public const string OperationDisabled = "CAPABILITY_OPERATION_DISABLED";

    /// <summary>Code: an enabled operation row has no operation the adapter can run.</summary>
    public const string OperationNotRunnable = "CAPABILITY_OPERATION_NOT_RUNNABLE";

    /// <summary>Code: the declared connection is missing, in another tenant, archived, without an Active revision, of another engine, or its definition has no published version.</summary>
    public const string ConnectionUnavailable = "CAPABILITY_CONNECTION_UNAVAILABLE";

    /// <summary>Code: the version's Credential asset for typing a login is missing, of the wrong type, of the wrong scope, or not reachable from this project (checked again at run time).</summary>
    public const string SecureTextAssetUnusable = "CAPABILITY_SECURE_TEXT_ASSET_UNUSABLE";

    /// <summary>Code: an action name collides with a pinned tool name or a built-in tool name.</summary>
    public const string NameCollision = "CAPABILITY_ACTION_NAME_COLLISION";

    /// <summary>Code: the capability list could not be read, so nothing is offered (fail closed).</summary>
    public const string CatalogUnavailable = "CAPABILITY_CATALOG_UNAVAILABLE";

    /// <summary>Code: a sql action named something that is not an approved query or table of the connection (the model may correct it).</summary>
    public const string SqlNameUnknown = "CAPABILITY_SQL_NAME_UNKNOWN";

    /// <summary>Code: the arguments do not fit the action (the model may correct them).</summary>
    public const string InvalidArguments = "invalid_arguments";

    /// <summary>Code: a calculate expression failed (the message names the line and reason only, never a value; the model may correct it).</summary>
    public const string CalculateFailed = "CAPABILITY_CALCULATE_FAILED";

    /// <summary>The longest action name a provider accepts (letters, digits, underscore, hyphen, 1 to 64).</summary>
    public const int MaxNameLength = 64;

    /// <summary>Builds the model-visible action name: {capability}_{operation}.</summary>
    /// <param name="capabilityKey">The capability key.</param>
    /// <param name="operationKey">The operation key.</param>
    /// <returns>The name (for example browser_click).</returns>
    public static string NameFor(string capabilityKey, string operationKey) => capabilityKey + "_" + operationKey;

    /// <summary>Tells whether a code is a capability code that FAILS the step (never handed to the model, never retried), as the project link refusals do.</summary>
    /// <param name="code">The code from the tool's error JSON.</param>
    /// <returns>True for the codes that mean the platform, not the model, must fix something.</returns>
    public static bool IsStepFailureCode(string? code) =>
        code is NotAvailable or OperationDisabled or OperationNotRunnable or ConnectionUnavailable or SecureTextAssetUnusable or CatalogUnavailable;

    /// <summary>Tells whether an action name is provider-safe (the same pattern tool names must match).</summary>
    /// <param name="name">The name.</param>
    /// <returns>True when ToolNameRule accepts it.</returns>
    public static bool IsProviderSafe(string name) => name.Length <= MaxNameLength && ToolNameRule.IsProviderSafe(name);
}
