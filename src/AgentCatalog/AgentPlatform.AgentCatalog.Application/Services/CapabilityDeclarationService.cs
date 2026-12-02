// File: CapabilityDeclarationService.cs
// build-capabilities-17a. Judges the capabilities an agent version declares ("may use Browser on Vendor Portal"), on draft save and again at publish, with stable
// plain-language codes. The capability list (types, operations, Read/Write class, enabled flag, secure-text support) is DATA read from ref.CapabilityCodes and ref.CapabilityOperations through
// the cached ICapabilityCatalogReader (owner, 2026-12-02); code adds only "has a run-time adapter" (a row without one is refused as CAPABILITY_NOT_AVAILABLE). Two layers:
//   * Shape (no per-declaration reads): known capability with an adapter, one declaration per capability (so ONE connection per capability), a connection exactly when the capability uses one
//     (calculate is refused a connection), at least one operation, every operation an operation of that capability and enabled (a disabled one cannot be newly declared), secure text only where the capability supports it, together with type_into.
//   * Facts (reads): the connection exists in the CALLER'S tenant (another tenant's id is "not found", never "forbidden"), is Active, has the capability's engine type; every
//     allowed operation is Available in connectors.ConnectorOperations (the same rule and codes tool pins use); the secure-text Credential asset name resolves through the very
//     check browser tools use (the asset must exist in the agent's project or the shared assets, be a Credential asset, and match the connection's credential pair).
// The calculate capability has no connector rows, so it is not looked up in connectors.ConnectorOperations. Nothing here reads or returns a secret value; asset names are not logged.
// The SQL trigger on agents.AgentVersionCapabilities repeats the tenant, connection-presence and engine rules for any writer that bypasses this class.

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Templates;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;

namespace AgentPlatform.AgentCatalog.Application.Services;

/// <summary>Validates an agent version's capability declarations.</summary>
public interface ICapabilityDeclarationService
{
    /// <summary>Checks the declarations; returns when they are acceptable.</summary>
    /// <param name="tenantId">The caller's tenant (from the validated caller, never the request).</param>
    /// <param name="agentProjectId">The agent's project (for the secure-text asset check), or null for a tenant-wide agent.</param>
    /// <param name="declarations">The declarations; null or empty is acceptable (an agent that declares nothing).</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <exception cref="AgentCatalogValidationException">Every problem found, each with a stable code, a masked path and fixed text; the exception's own code is the first problem's.</exception>
    Task ValidateAsync(Guid tenantId, Guid? agentProjectId, IReadOnlyList<CapabilityDeclaration>? declarations, CancellationToken cancellationToken);

    /// <summary>Decides whether the declarations make a version need a second person to publish: an allowed operation is a Write in ref.CapabilityOperations (or not in it), or secure text is set.</summary>
    /// <param name="declarations">The declarations; null or empty needs no checker.</param>
    /// <param name="cancellationToken">Cancels the read of the capability list.</param>
    /// <returns>True when maker-checker applies (fail closed for an unknown capability or operation).</returns>
    Task<bool> RequiresCheckerAsync(IReadOnlyList<CapabilityDeclaration>? declarations, CancellationToken cancellationToken);
}

/// <summary>The default declaration check over the capability list and four read ports.</summary>
public sealed class CapabilityDeclarationService : ICapabilityDeclarationService
{
    /// <summary>Code: the capability key is not in the capability list.</summary>
    public const string UnknownCode = "CAPABILITY_UNKNOWN";

    /// <summary>Code: the capability is in the list but the platform has no run-time adapter for it yet.</summary>
    public const string NotAvailableCode = "CAPABILITY_NOT_AVAILABLE";

    /// <summary>Code: the operation exists but is disabled, so it cannot be newly declared.</summary>
    public const string OperationDisabledCode = "CAPABILITY_OPERATION_DISABLED";

    /// <summary>Code: the same capability is declared twice (a version may use a capability on one connection only).</summary>
    public const string DuplicateCode = "CAPABILITY_DUPLICATE";

    /// <summary>Code: the capability needs a connection and none was given.</summary>
    public const string ConnectionRequiredCode = "CAPABILITY_CONNECTION_REQUIRED";

    /// <summary>Code: the capability uses no connection and one was given.</summary>
    public const string ConnectionNotAllowedCode = "CAPABILITY_CONNECTION_NOT_ALLOWED";

    /// <summary>Code: the connection does not exist in this tenant (missing and foreign look the same).</summary>
    public const string ConnectionNotFoundCode = "CAPABILITY_CONNECTION_NOT_FOUND";

    /// <summary>Code: the connection is archived or has no Active revision.</summary>
    public const string ConnectionInactiveCode = "CAPABILITY_CONNECTION_INACTIVE";

    /// <summary>Code: the connection's engine is not the one the capability needs.</summary>
    public const string EngineMismatchCode = "CAPABILITY_ENGINE_MISMATCH";

    /// <summary>Code: no operation was allowed.</summary>
    public const string OperationsRequiredCode = "CAPABILITY_OPERATIONS_REQUIRED";

    /// <summary>Code: an operation key is not an operation of the capability.</summary>
    public const string OperationUnknownCode = "CAPABILITY_OPERATION_UNKNOWN";

    /// <summary>Code: an operation key is listed twice.</summary>
    public const string OperationDuplicateCode = "CAPABILITY_OPERATION_DUPLICATE";

    /// <summary>Code: secure text was given for a capability that has none.</summary>
    public const string SecureTextNotSupportedCode = "SECURE_TEXT_NOT_SUPPORTED";

    /// <summary>Code: secure text was given but type_into is not an allowed operation.</summary>
    public const string SecureTextNeedsTypeCode = "SECURE_TEXT_NEEDS_TYPE";

    /// <summary>Code: the secure-text asset name is blank or too long.</summary>
    public const string SecureTextInvalidCode = "SECURE_TEXT_INVALID";

    /// <summary>The longest Credential asset name a declaration may carry (the column width).</summary>
    public const int MaxSecureTextAssetNameLength = 200;

    private readonly ICapabilityCatalogReader _catalog;
    private readonly ICapabilityConnectionReader _connections;
    private readonly IConnectorAvailabilityReader _availability;
    private readonly ISecureTextAssetCheck _secureText;

    /// <summary>Creates the service.</summary>
    /// <param name="catalog">Reads the capability list (cached).</param>
    /// <param name="connections">Reads connection facts in the caller's tenant.</param>
    /// <param name="availability">Reads whether a connector operation is Available.</param>
    /// <param name="secureText">Checks a Credential asset name against the connection's credential pair.</param>
    public CapabilityDeclarationService(
        ICapabilityCatalogReader catalog, ICapabilityConnectionReader connections, IConnectorAvailabilityReader availability, ISecureTextAssetCheck secureText)
    {
        _catalog = catalog;
        _connections = connections;
        _availability = availability;
        _secureText = secureText;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Nothing declared is acceptable.
    /// 2. Load the capability list (cached; a failed read throws, so nothing is accepted unchecked), then judge the shape of every declaration against it; collect the problems.
    /// 3. Read the facts of the named connections in the caller's tenant in one query.
    /// 4. For each declaration whose shape is sound: connection found, Active, right engine; every operation Available in the catalog (connection-less capabilities are not looked up);
    ///    the secure-text asset resolves for the agent's project and the connection.
    /// 5. Throw one validation exception listing every problem; its code is the first problem's code.
    /// </remarks>
    public async Task ValidateAsync(Guid tenantId, Guid? agentProjectId, IReadOnlyList<CapabilityDeclaration>? declarations, CancellationToken cancellationToken)
    {
        if (declarations is null || declarations.Count == 0)
        {
            return;
        }

        var catalog = await _catalog.GetAsync(cancellationToken).ConfigureAwait(false);
        var problems = new List<ValidationDetail>();
        var soundIndexes = new List<int>();
        for (var i = 0; i < declarations.Count; i++)
        {
            if (CheckShape(catalog, declarations, i, problems))
            {
                soundIndexes.Add(i);
            }
        }

        var ids = soundIndexes.Select(i => declarations[i].ConnectionId).OfType<Guid>().Distinct().ToArray();
        var facts = ids.Length == 0
            ? new Dictionary<Guid, CapabilityConnectionFacts>()
            : (await _connections.GetAsync(tenantId, ids, cancellationToken).ConfigureAwait(false)).ToDictionary(f => f.ConnectionId);

        foreach (var i in soundIndexes)
        {
            var declaration = declarations[i];
            var capability = catalog.Find(declaration.CapabilityKey)!;
            var path = $"capabilities[{i}]";
            var connectionUsable = true;
            if (capability.RequiresConnection)
            {
                if (!facts.TryGetValue(declaration.ConnectionId!.Value, out var connection))
                {
                    problems.Add(new ValidationDetail(ConnectionNotFoundCode, path + ".connectionId", "The connection was not found. Choose a connection from your own tenant."));
                    connectionUsable = false;
                }
                else if (!connection.IsActive)
                {
                    problems.Add(new ValidationDetail(ConnectionInactiveCode, path + ".connectionId", "The connection is archived or not active yet. Choose an active connection."));
                    connectionUsable = false;
                }
                else if (!string.Equals(connection.EngineType, capability.EngineType, StringComparison.Ordinal))
                {
                    problems.Add(new ValidationDetail(EngineMismatchCode, path + ".connectionId", $"This capability needs a {capability.EngineType} connection."));
                    connectionUsable = false;
                }
            }

            if (capability.ConnectorType is { } connectorType)
            {
                foreach (var operation in declaration.AllowedOperations)
                {
                    var availability = await _availability.GetAsync(connectorType, operation, cancellationToken).ConfigureAwait(false);
                    if (availability.RefusalCode is { } refusal)
                    {
                        problems.Add(new ValidationDetail(refusal, path + ".allowedOperations", "An allowed operation is not available on this platform yet. Remove it."));
                        break;
                    }
                }
            }

            if (connectionUsable && !string.IsNullOrWhiteSpace(declaration.SecureTextAssetName) && declaration.ConnectionId is { } secureConnection)
            {
                var code = await _secureText.CheckAsync(tenantId, agentProjectId, declaration.SecureTextAssetName!, secureConnection, cancellationToken).ConfigureAwait(false);
                if (code is not null)
                {
                    problems.Add(new ValidationDetail(code, path + ".secureTextAssetName", "The secure text must name a Credential asset of this project (or a shared one) that matches the connection's login."));
                }
            }
        }

        if (problems.Count > 0)
        {
            throw new AgentCatalogValidationException(problems[0].Code, problems);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Nothing declared needs no checker.
    /// 2. Load the cached capability list.
    /// 3. Any declaration that sets secure text, names an unknown capability, or allows a Write (or unlisted) operation needs a checker.
    /// </remarks>
    public async Task<bool> RequiresCheckerAsync(IReadOnlyList<CapabilityDeclaration>? declarations, CancellationToken cancellationToken)
    {
        if (declarations is null || declarations.Count == 0)
        {
            return false;
        }

        var catalog = await _catalog.GetAsync(cancellationToken).ConfigureAwait(false);
        return declarations.Any(d => CapabilityRegistry.RequiresChecker(catalog.Find(d.CapabilityKey), d.AllowedOperations ?? Array.Empty<string>(), d.SecureTextAssetName));
    }

    /// <summary>Judges one declaration's shape against the loaded capability list, without reading anything else.</summary>
    /// <param name="catalog">The loaded capability list.</param>
    /// <param name="all">Every declaration (to find a repeated capability).</param>
    /// <param name="index">The declaration to judge.</param>
    /// <param name="problems">Receives the problems found.</param>
    /// <returns>True when the shape is sound (the fact checks may run).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Unknown key, a key with no run-time adapter, or a key declared earlier, is refused.
    /// 2. A connection must be present exactly when the capability uses one.
    /// 3. At least one operation, each an operation of the capability and enabled, none repeated.
    /// 4. Secure text only where the list says the capability supports it, only with type_into, non-blank and within the column width.
    /// </remarks>
    private static bool CheckShape(CapabilityCatalog catalog, IReadOnlyList<CapabilityDeclaration> all, int index, List<ValidationDetail> problems)
    {
        var before = problems.Count;
        var declaration = all[index];
        var path = $"capabilities[{index}]";
        var capability = declaration is null ? null : catalog.Find(declaration.CapabilityKey);
        if (capability is null)
        {
            problems.Add(new ValidationDetail(UnknownCode, path + ".capabilityKey", "This capability is not offered by the platform."));
            return false;
        }

        if (!capability.IsAvailable)
        {
            problems.Add(new ValidationDetail(NotAvailableCode, path + ".capabilityKey", "This capability is not available on this platform yet."));
            return false;
        }

        if (all.Take(index).Any(d => d is not null && string.Equals(d.CapabilityKey, declaration!.CapabilityKey, StringComparison.Ordinal)))
        {
            problems.Add(new ValidationDetail(DuplicateCode, path + ".capabilityKey", "A version can use a capability on one connection only. Declare it once."));
            return false;
        }

        if (capability.RequiresConnection && declaration!.ConnectionId is null)
        {
            problems.Add(new ValidationDetail(ConnectionRequiredCode, path + ".connectionId", "Choose the connection this capability uses."));
        }
        else if (!capability.RequiresConnection && declaration!.ConnectionId is not null)
        {
            problems.Add(new ValidationDetail(ConnectionNotAllowedCode, path + ".connectionId", "This capability uses no connection. Leave the connection empty."));
        }

        var operations = declaration!.AllowedOperations ?? Array.Empty<string>();
        if (operations.Count == 0)
        {
            problems.Add(new ValidationDetail(OperationsRequiredCode, path + ".allowedOperations", "Allow at least one operation."));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var operation in operations)
        {
            if (operation is null || capability.FindOperation(operation) is not { } found)
            {
                problems.Add(new ValidationDetail(OperationUnknownCode, path + ".allowedOperations", "An allowed operation does not belong to this capability."));
            }
            else if (!found.IsEnabled)
            {
                problems.Add(new ValidationDetail(OperationDisabledCode, path + ".allowedOperations", "An allowed operation is switched off. Remove it."));
            }
            else if (!seen.Add(operation))
            {
                problems.Add(new ValidationDetail(OperationDuplicateCode, path + ".allowedOperations", "An operation is listed more than once."));
            }
        }

        if (declaration.SecureTextAssetName is { } assetName)
        {
            if (!capability.SupportsSecureText)
            {
                problems.Add(new ValidationDetail(SecureTextNotSupportedCode, path + ".secureTextAssetName", "This capability has no secure text."));
            }
            else if (string.IsNullOrWhiteSpace(assetName) || assetName.Length > MaxSecureTextAssetNameLength)
            {
                problems.Add(new ValidationDetail(SecureTextInvalidCode, path + ".secureTextAssetName", $"The secure text must name a Credential asset (1 to {MaxSecureTextAssetNameLength} characters)."));
            }
            else if (!seen.Contains(CapabilityRegistry.TypeIntoOperationKey))
            {
                problems.Add(new ValidationDetail(SecureTextNeedsTypeCode, path + ".secureTextAssetName", "Secure text is typed with the type_into operation. Allow it, or remove the secure text."));
            }
        }

        return problems.Count == before;
    }
}
