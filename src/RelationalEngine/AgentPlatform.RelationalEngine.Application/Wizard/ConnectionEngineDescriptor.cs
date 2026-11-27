// File: ConnectionEngineDescriptor.cs
// The connection-wizard hook (owner scope item 4; build-connection-wizard, owner 2026-11-18). The wizard is NOT built here: the engine only exposes, as
// interfaces and a registry, what the wizard will pick up later without any engine-specific screen:
//   * the Details FORM SCHEMA (server, port, database, encrypt, trust-server-certificate policy, read intent) - there is no password, user or key field,
//     because the login comes from IDatabaseLoginSource, never from the details (R28);
//   * the Test behaviour (IRelationalConnectionTestService, a Runner-side job);
//   * the Discover provider (IRelationalDiscoveryService, a Runner-side job that proposes a Draft definition version).
// A descriptor is data plus delegation; it opens no connection itself and the Platform API never calls Test or Discover directly (it inserts job rows, R40).

using AgentPlatform.RelationalEngine.Application.Discovery;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.RelationalEngine.Application.Wizard;

/// <summary>One field of a Details form.</summary>
/// <param name="Name">The details field name (matches a ConnectionDetails property in camel case).</param>
/// <param name="Label">Label text for the wizard.</param>
/// <param name="Type">text, integer, select or boolean.</param>
/// <param name="Required">Whether the field must be supplied.</param>
/// <param name="DefaultValue">The default as text, or null.</param>
/// <param name="Options">The allowed values of a select, or null.</param>
/// <param name="HelpText">Plain help text (never database text).</param>
public sealed record DetailsFormField(string Name, string Label, string Type, bool Required, string? DefaultValue, IReadOnlyList<string>? Options, string? HelpText);

/// <summary>The Details form of an engine and provider.</summary>
/// <param name="Engine">The engine type.</param>
/// <param name="Provider">The provider.</param>
/// <param name="Fields">The fields in display order.</param>
/// <param name="JsonSchema">The same fields as a JSON Schema text with additionalProperties false.</param>
public sealed record DetailsFormSchema(string Engine, string Provider, IReadOnlyList<DetailsFormField> Fields, string JsonSchema);

/// <summary>What the connection wizard needs from one engine and provider.</summary>
public interface IConnectionEngineDescriptor
{
    /// <summary>The engine type, for example "Relational".</summary>
    string Engine { get; }

    /// <summary>The provider, for example "SqlServer".</summary>
    string Provider { get; }

    /// <summary>Gets the Details form schema.</summary>
    /// <returns>The form schema.</returns>
    DetailsFormSchema GetDetailsFormSchema();

    /// <summary>Runs the Test behaviour for a job row's ids (a Runner-side job).</summary>
    /// <param name="target">The ids of the job.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A code, warnings and the elapsed time.</returns>
    Task<ConnectionTestResult> TestAsync(RelationalJobTarget target, CancellationToken cancellationToken);

    /// <summary>Runs the Discover provider for a job row's ids (a Runner-side job).</summary>
    /// <param name="target">The ids of the job.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A proposal or a failure code.</returns>
    Task<DiscoveryOutcome> DiscoverAsync(RelationalJobTarget target, CancellationToken cancellationToken);

    /// <summary>Runs the query test for a claimed QueryTest job (a Runner-side job; project connections part b).</summary>
    /// <param name="target">The ids of the job.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The outcome code and the result document to store, if any.</returns>
    Task<QueryTestOutcome> QueryTestAsync(RelationalJobTarget target, CancellationToken cancellationToken);

    /// <summary>Runs the write-rights check of a project link revision's own login for a claimed LinkLoginCheck job (a Runner-side job; project connections part b, owner revision 2026-11-27).</summary>
    /// <param name="target">The ids of the job.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A code, the write-right warning codes, the elapsed time and the evidence hash (null unless pinned).</returns>
    Task<ConnectionTestResult> LinkLoginCheckAsync(RelationalJobTarget target, CancellationToken cancellationToken);
}

/// <summary>Finds descriptors by engine and provider.</summary>
public interface IConnectionEngineDescriptorRegistry
{
    /// <summary>Every registered descriptor.</summary>
    IReadOnlyList<IConnectionEngineDescriptor> All { get; }

    /// <summary>Finds a descriptor (ordinal match on engine and provider).</summary>
    /// <param name="engine">The engine type.</param>
    /// <param name="provider">The provider.</param>
    /// <returns>The descriptor, or null.</returns>
    IConnectionEngineDescriptor? Find(string engine, string provider);
}

/// <summary>The registry over the descriptors the container holds.</summary>
public sealed class ConnectionEngineDescriptorRegistry : IConnectionEngineDescriptorRegistry
{
    private readonly IReadOnlyList<IConnectionEngineDescriptor> _descriptors;

    /// <summary>Creates the registry.</summary>
    /// <param name="descriptors">Every registered descriptor.</param>
    public ConnectionEngineDescriptorRegistry(IEnumerable<IConnectionEngineDescriptor> descriptors) => _descriptors = descriptors.ToList();

    /// <inheritdoc/>
    public IReadOnlyList<IConnectionEngineDescriptor> All => _descriptors;

    /// <inheritdoc/>
    public IConnectionEngineDescriptor? Find(string engine, string provider) =>
        _descriptors.FirstOrDefault(d => string.Equals(d.Engine, engine, StringComparison.Ordinal) && string.Equals(d.Provider, provider, StringComparison.Ordinal));
}

/// <summary>The descriptor of the Relational engine with the SqlServer provider.</summary>
public sealed class SqlServerConnectionEngineDescriptor : IConnectionEngineDescriptor
{
    private readonly IRelationalConnectionTestService _test;
    private readonly IRelationalDiscoveryService _discovery;
    private readonly IRelationalQueryTestService? _queryTest;
    private readonly IRelationalLinkLoginCheckService? _linkLoginCheck;

    /// <summary>Creates the descriptor.</summary>
    /// <param name="test">The Test behaviour.</param>
    /// <param name="discovery">The Discover provider.</param>
    /// <param name="queryTest">The query test behaviour; null answers every query test with ENGINE_NOT_AVAILABLE.</param>
    /// <param name="linkLoginCheck">The link login check behaviour; null answers every link login check with ENGINE_NOT_AVAILABLE.</param>
    public SqlServerConnectionEngineDescriptor(IRelationalConnectionTestService test, IRelationalDiscoveryService discovery, IRelationalQueryTestService? queryTest = null, IRelationalLinkLoginCheckService? linkLoginCheck = null)
    {
        _test = test;
        _discovery = discovery;
        _queryTest = queryTest;
        _linkLoginCheck = linkLoginCheck;
    }

    /// <inheritdoc/>
    public string Engine => RelationalConstants.EngineType;

    /// <inheritdoc/>
    public string Provider => RelationalConstants.SqlServerProvider;

    /// <inheritdoc/>
    /// <remarks>The fields mirror <see cref="ConnectionDetails"/>; there is deliberately no password, user or connection-string field.</remarks>
    public DetailsFormSchema GetDetailsFormSchema() => BuildDetailsFormSchema();

    /// <summary>Builds the Details form schema without any service (the Platform API, which never connects, bridges its wizard registration to this so the engine owns the field list).</summary>
    /// <returns>The form schema: server, port, database, encrypt, trustServerCertificate, readIntent, costGuardMode, costGuardLimit; no secret field.</returns>
    public static DetailsFormSchema BuildDetailsFormSchema()
    {
        var fields = new List<DetailsFormField>
        {
            new("server", "Server", "text", true, null, null, "Host name or IP address of the database server. The database login is sent only to this server, and only after a second person approves the connection."),
            new("port", "Port", "integer", true, "1433", null, "TCP port. It must be on the platform's allowed port list."),
            new("database", "Database", "text", true, null, null, "The database to connect to. The engine checks it after connecting."),
            new("encrypt", "Encryption", "select", true, "Mandatory", new[] { "Mandatory", "Strict", "Optional" }, "Mandatory or Strict encrypt the connection. Optional is only allowed in Development."),
            new("trustServerCertificate", "Trust the server certificate", "boolean", false, "false", null, "Skips certificate checks. Only allowed in Development."),
            new("readIntent", "Read intent", "boolean", false, "true", null, "Asks for a read-only replica where the server offers one."),
            new("costGuardMode", "Query cost limit", "select", false, "Default", new[] { "Default", "Custom", "Off" }, "Default refuses queries the server estimates as very expensive. Custom or Off is approved with the connection."),
            new("costGuardLimit", "Custom cost limit", "integer", false, null, null, "Only with Custom: an estimated-cost limit from 1 to 10,000."),
        };
        const string schema = "{\"type\":\"object\",\"additionalProperties\":false,\"required\":[\"server\",\"port\",\"database\",\"encrypt\"],\"properties\":{"
            + "\"server\":{\"type\":\"string\",\"maxLength\":253},\"port\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":65535},\"database\":{\"type\":\"string\",\"minLength\":1,\"maxLength\":128},"
            + "\"encrypt\":{\"type\":\"string\",\"enum\":[\"Mandatory\",\"Strict\",\"Optional\"]},\"trustServerCertificate\":{\"type\":\"boolean\"},\"readIntent\":{\"type\":\"boolean\"},"
            + "\"costGuardMode\":{\"type\":\"string\",\"enum\":[\"Default\",\"Custom\",\"Off\"]},\"costGuardLimit\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":10000}}}";
        return new DetailsFormSchema(RelationalConstants.EngineType, RelationalConstants.SqlServerProvider, fields, schema);
    }

    /// <inheritdoc/>
    public Task<ConnectionTestResult> TestAsync(RelationalJobTarget target, CancellationToken cancellationToken) => _test.TestAsync(target, cancellationToken);

    /// <inheritdoc/>
    public Task<DiscoveryOutcome> DiscoverAsync(RelationalJobTarget target, CancellationToken cancellationToken) => _discovery.DiscoverAsync(target, cancellationToken);

    /// <inheritdoc/>
    public Task<QueryTestOutcome> QueryTestAsync(RelationalJobTarget target, CancellationToken cancellationToken) =>
        _queryTest is null ? Task.FromResult(new QueryTestOutcome(RelationalErrorCodes.EngineNotAvailable, null, 0)) : _queryTest.TestAsync(target, cancellationToken);

    /// <inheritdoc/>
    public Task<ConnectionTestResult> LinkLoginCheckAsync(RelationalJobTarget target, CancellationToken cancellationToken) =>
        _linkLoginCheck is null ? Task.FromResult(new ConnectionTestResult(RelationalErrorCodes.EngineNotAvailable, Array.Empty<string>(), 0)) : _linkLoginCheck.CheckAsync(target, cancellationToken);
}
