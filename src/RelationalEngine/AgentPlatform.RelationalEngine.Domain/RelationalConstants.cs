// File: RelationalConstants.cs
// The names the Relational engine registers under: the engine type, the provider, the connector type of the catalog, the three operation keys a
// tool names, and the manifest operation kinds. Ordinal comparison only; the SQL catalog collation is case-insensitive, so these are compared in
// code exactly as stored (the same rule as ConnectorOperationRule).

namespace AgentPlatform.RelationalEngine.Domain;

/// <summary>Names of the engine, provider, connector and operations.</summary>
public static class RelationalConstants
{
    /// <summary>The engine type of a Relational connector definition.</summary>
    public const string EngineType = "Relational";

    /// <summary>The connector type in the connector catalog (equal to the engine type).</summary>
    public const string ConnectorType = "Relational";

    /// <summary>The only provider in this release.</summary>
    public const string SqlServerProvider = "SqlServer";

    /// <summary>The tool operation key that runs an approved query.</summary>
    public const string QueryOperationKey = "query";

    /// <summary>The tool operation key that reads a table or view with typed filters.</summary>
    public const string ReadTableOperationKey = "read_table";

    /// <summary>The tool operation key that describes the declared objects.</summary>
    public const string DescribeSchemaOperationKey = "describe_schema";

    /// <summary>The manifest kind of an approved query operation.</summary>
    public const string ApprovedQueryKind = "approvedQuery";

    /// <summary>The manifest kind of a read-table operation.</summary>
    public const string ReadTableKind = "readTable";

    /// <summary>The manifest kind of a describe-schema operation.</summary>
    public const string DescribeSchemaKind = "describeSchema";

    /// <summary>The Application Name every customer-database connection carries (R37, R46).</summary>
    public const string ApplicationName = "AgentPlatform.Relational";

    /// <summary>The environment name that unlocks Development-only behaviour; compared exactly, case-sensitive (R35).</summary>
    public const string DevelopmentEnvironment = "Development";

    /// <summary>Gets whether a tool operation key is one of the three Relational operations (exact ordinal).</summary>
    /// <param name="operationKey">The effective operation key, not trimmed or case-folded.</param>
    /// <returns>True for query, read_table or describe_schema.</returns>
    public static bool IsOperationKey(string? operationKey) =>
        operationKey is QueryOperationKey or ReadTableOperationKey or DescribeSchemaOperationKey;

    /// <summary>Maps a tool operation key to the manifest kind it must run.</summary>
    /// <param name="operationKey">The tool operation key.</param>
    /// <returns>The manifest kind, or null for an unknown key.</returns>
    public static string? KindForOperationKey(string? operationKey) => operationKey switch
    {
        QueryOperationKey => ApprovedQueryKind,
        ReadTableOperationKey => ReadTableKind,
        DescribeSchemaOperationKey => DescribeSchemaKind,
        _ => null,
    };
}
