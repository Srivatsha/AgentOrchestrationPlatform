// File: RelationalEngineOptions.cs
// Operator configuration of the Relational engine (configuration section "RelationalEngine"). Every numeric value can only LOWER a platform ceiling (RelationalLimits.Clamp*).
// Owner decision 2026-11-20 (build-destination-simplification): the server and port allow-lists (AllowedServers, AllowedPorts) are RETIRED; a host that still carries them logs once that they
// are no longer used and they change nothing. Outbound reach is limited by the approved connection's destination plus the fixed protections (FixedDestinationProtections). Nothing here is a
// secret and nothing here comes from a request.

namespace AgentPlatform.RelationalEngine.Domain;

/// <summary>The "RelationalEngine" configuration section.</summary>
public sealed class RelationalEngineOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "RelationalEngine";

    /// <summary>The retired configuration keys (key names only are ever logged; their values change nothing).</summary>
    public static readonly string[] RetiredKeys = { "RelationalEngine:AllowedServers", "RelationalEngine:AllowedPorts" };

    /// <summary>Host and port pairs ("host:port" or "host") of the platform's own databases; refused always (R30). The host adds the database servers of its own ConnectionStrings to this list.</summary>
    public List<string> PlatformEndpoints { get; set; } = new();

    /// <summary>Concurrent calls per connection per Runner process; only lowered below the default is honoured above 1 (R23).</summary>
    public int? MaxConcurrentCallsPerConnection { get; set; }

    /// <summary>Command timeout in seconds; can only go below the platform maximum of 30 (R21).</summary>
    public int? CommandTimeoutSeconds { get; set; }

    /// <summary>Byte cap of one result; can only go below the platform maximum of 32 MiB (R19).</summary>
    public long? MaxResultBytes { get; set; }

    /// <summary>Opt-in for the Development-only integrated-security login source (R35). Refused outside Development at start and per call.</summary>
    public bool AllowIntegratedSecurity { get; set; }

    /// <summary>Operator default of the query cost guard (S3, R22); 1 to 100, default 100. A connection may be Custom (1 to 10,000) or Off only through an approved revision.</summary>
    public int? QueryCostLimit { get; set; }

    /// <summary>The effective operator default cost limit.</summary>
    /// <returns>The limit, clamped.</returns>
    public int EffectiveQueryCostLimit() => RelationalLimits.ClampQueryCostLimit(QueryCostLimit);

    /// <summary>The effective command timeout.</summary>
    /// <returns>Seconds, clamped.</returns>
    public int EffectiveTimeoutSeconds() => RelationalLimits.ClampTimeoutSeconds(CommandTimeoutSeconds);

    /// <summary>The effective byte cap.</summary>
    /// <returns>Bytes, clamped.</returns>
    public long EffectiveMaxBytes() => RelationalLimits.ClampMaxBytes(MaxResultBytes);

    /// <summary>The effective per-connection concurrency.</summary>
    /// <returns>Calls, clamped.</returns>
    public int EffectiveConcurrency() => RelationalLimits.ClampConcurrency(MaxConcurrentCallsPerConnection);
}
