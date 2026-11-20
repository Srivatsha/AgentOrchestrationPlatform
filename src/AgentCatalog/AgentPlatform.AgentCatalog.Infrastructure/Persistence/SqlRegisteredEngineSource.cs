// File: SqlRegisteredEngineSource.cs
// IRegisteredEngineSource over the Runner-written connector catalog (build-connector-framework, C7). An engine is registered when a
// platform-owned (Source Builtin, TenantId NULL) connector with that EngineType has at least one Available operation: the Runner wrote
// those rows at start and N3 demotes what it no longer declares. The provider list per engine is the engine's own manifest data, kept
// here as the one map until a second engine ships its provider list in its manifest: HttpApi runs the generic provider, and Relational runs the SqlServer provider (QA-B01: without this entry a
// real deployment never reported Relational -> {SqlServer}, so the sql-server wizard card stayed "coming soon" and relational saves and validation failed). The registration rows carry no provider
// column, so the provider list cannot be derived from them; the map is the explicit source.
// Mailbox (build-email-intake) ships its provider list as data: its providers ARE its Available operations (imap; graph only when the Runner enables Graph), all of
// them internal engine entries that no tool can pick, so a Runner without EmailIntake:Enabled (every operation Planned) registers no Mailbox engine at all.

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentToolkit.Application.Manifests;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>Reads the registered engines from the catalog.</summary>
public sealed class SqlRegisteredEngineSource : IRegisteredEngineSource
{
    private static readonly IReadOnlyDictionary<string, string[]> ProvidersByEngine = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["HttpApi"] = new[] { "generic" },
        ["Relational"] = new[] { "SqlServer" },
        ["Browser"] = new[] { "playwright" }, // build-browser-engine: a Browser definition is registered once a Runner with the engine has registered the connector
    };

    /// <summary>The Mailbox engine, whose providers are its Available operation keys.</summary>
    private const string MailboxEngineType = "Mailbox";

    private readonly string _connectionString;

    /// <summary>Creates the source.</summary>
    /// <param name="connectionString">The platform database.</param>
    public SqlRegisteredEngineSource(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Select the distinct EngineType of platform-owned connectors that have an Available operation.
    /// 2. Keep the engines the code knows providers for (an engine without a provider list registers no provider); Mailbox's providers are its Available operation keys.
    /// </remarks>
    public async Task<RegisteredEngines> GetAsync(CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT DISTINCT r.EngineType, o.OperationKey FROM connectors.ConnectorRegistry r
              INNER JOIN connectors.ConnectorOperations o ON o.ConnectorType = r.ConnectorType AND o.Status = N'Available'
              WHERE r.Source = N'Builtin' AND r.TenantId IS NULL;");
        var engines = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var engine = reader.GetString(0);
            if (string.Equals(engine, MailboxEngineType, StringComparison.Ordinal))
            {
                var set = engines.TryGetValue(engine, out var existing) ? (HashSet<string>)existing : new HashSet<string>(StringComparer.Ordinal);
                set.Add(reader.GetString(1));
                engines[engine] = set;
                continue;
            }

            if (!engines.ContainsKey(engine))
            {
                engines[engine] = ProvidersByEngine.TryGetValue(engine, out var providers)
                    ? new HashSet<string>(providers, StringComparer.Ordinal)
                    : new HashSet<string>(StringComparer.Ordinal);
            }
        }

        return new RegisteredEngines(engines);
    }
}
