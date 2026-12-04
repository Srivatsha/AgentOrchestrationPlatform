// File: RelationalLimits.cs
// The platform ceilings of the Relational data engine (owner scope 2026-11-19; threat model R16, R19, R21, R23). Configuration may only LOWER a
// ceiling, never raise it, so every value read from options goes through one of the Clamp helpers here.

namespace AgentPlatform.RelationalEngine.Domain;

/// <summary>The hard ceilings and defaults of one relational call.</summary>
public static class RelationalLimits
{
    /// <summary>Records one call may return at most (owner decision, ADR 0001 section 6 item 7).</summary>
    public const int HardCapRecords = 1000;

    /// <summary>Default byte cap of one result (8 MiB), counted as UTF-8 cell bytes while streaming (R19).</summary>
    public const long DefaultMaxBytes = 8L * 1024 * 1024;

    /// <summary>Platform maximum of the byte cap (32 MiB); configuration can only go lower.</summary>
    public const long PlatformMaxBytes = 32L * 1024 * 1024;

    /// <summary>Default command timeout in seconds (R21).</summary>
    public const int DefaultTimeoutSeconds = 15;

    /// <summary>Platform maximum command timeout in seconds (R21).</summary>
    public const int PlatformMaxTimeoutSeconds = 30;

    /// <summary>Connect timeout in seconds (R21).</summary>
    public const int ConnectTimeoutSeconds = 10;

    /// <summary>Characters kept of one character cell before it is cut and marked (R16).</summary>
    public const int MaxCellCharacters = 32_768;

    /// <summary>Default concurrent calls per connection per Runner process (R23).</summary>
    public const int DefaultMaxConcurrentCallsPerConnection = 4;

    /// <summary>Seconds a call waits for a concurrency slot before it fails CONNECTION_BUSY (R23).</summary>
    public const int ConcurrencyWaitSeconds = 5;

    /// <summary>Longest approved query template in characters (threat model 6.2).</summary>
    public const int MaxTemplateCharacters = 8000;

    /// <summary>Most declared parameters of one operation (threat model 6.2).</summary>
    public const int MaxParameters = 50;

    /// <summary>Longest bound string parameter in characters (R7: nvarchar up to 4,000).</summary>
    public const int MaxStringParameterLength = 4000;

    /// <summary>Most values of one read-table "in" filter (R9).</summary>
    public const int MaxInValues = 100;

    /// <summary>Most declared column names a COLUMN_NOT_DECLARED refusal lists for the model (more are shown as "...").</summary>
    public const int MaxColumnsInRefusal = 40;

    /// <summary>Largest read-table offset (R9).</summary>
    public const int MaxOffset = 100_000;

    /// <summary>Longest identifier (schema, object, column) in characters (R8).</summary>
    public const int MaxIdentifierLength = 128;

    /// <summary>Default estimated-cost limit of the query governor (S3, R22): SET QUERY_GOVERNOR_COST_LIMIT.</summary>
    public const int DefaultQueryCostLimit = 100;

    /// <summary>Highest per-connection (Custom) cost limit and highest operator value (S3).</summary>
    public const int MaxQueryCostLimit = 10_000;

    /// <summary>Clamps the operator's configured cost limit into 1 to 10,000 (the operator may lower the default of 100 and never raise it above 10,000).</summary>
    /// <param name="configured">The configured value, or null for the default.</param>
    /// <returns>The effective operator default.</returns>
    public static int ClampQueryCostLimit(int? configured) => Math.Clamp(configured ?? DefaultQueryCostLimit, 1, MaxQueryCostLimit);

    /// <summary>Resolves the cost limit one connection runs under: Default is the operator value, Custom is the revision's own limit (1 to 10,000), Off is 0 (no limit).</summary>
    /// <param name="mode">The connection's mode.</param>
    /// <param name="customLimit">The connection's Custom limit.</param>
    /// <param name="operatorDefault">The operator default (already clamped).</param>
    /// <returns>The integer for SET QUERY_GOVERNOR_COST_LIMIT.</returns>
    public static int ResolveQueryCostLimit(CostGuardMode mode, int? customLimit, int operatorDefault) => mode switch
    {
        CostGuardMode.Off => 0,
        CostGuardMode.Custom => Math.Clamp(customLimit ?? operatorDefault, 1, MaxQueryCostLimit),
        _ => operatorDefault,
    };

    /// <summary>Clamps a configured command timeout into 1 to the platform maximum.</summary>
    /// <param name="configuredSeconds">The configured or manifest value, or null for the default.</param>
    /// <returns>The effective timeout in seconds.</returns>
    public static int ClampTimeoutSeconds(int? configuredSeconds) =>
        Math.Clamp(configuredSeconds ?? DefaultTimeoutSeconds, 1, PlatformMaxTimeoutSeconds);

    /// <summary>Clamps a configured byte cap into 1 KiB to the platform maximum.</summary>
    /// <param name="configuredBytes">The configured value, or null for the default.</param>
    /// <returns>The effective byte cap.</returns>
    public static long ClampMaxBytes(long? configuredBytes) =>
        Math.Clamp(configuredBytes ?? DefaultMaxBytes, 1024, PlatformMaxBytes);

    /// <summary>Clamps a configured per-connection concurrency into 1 to 32.</summary>
    /// <param name="configured">The configured value, or null for the default.</param>
    /// <returns>The effective concurrency.</returns>
    public static int ClampConcurrency(int? configured) => Math.Clamp(configured ?? DefaultMaxConcurrentCallsPerConnection, 1, 32);
}
