// File: ConnectorCatalogRegistrationOptions.cs
// Settings for the Runner's startup registration of its runtime connectors in the connector catalog
// (ConnectorCatalogRegistrationHostedService). Bound from the "ConnectorRegistration" configuration section; every value has a
// safe default, so no configuration is required.

namespace AgentPlatform.AgentRunner.Infrastructure.Options;

/// <summary>Retry settings for the startup catalog registration.</summary>
public sealed class ConnectorCatalogRegistrationOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "ConnectorRegistration";

    /// <summary>How many times one connector's registration is tried when the catalog database is unreachable or fails transiently (default 4, at least 1).</summary>
    public int MaxAttempts { get; set; } = 4;

    /// <summary>The wait before the second attempt, in seconds; it doubles each attempt up to 30 seconds (default 2).</summary>
    public int InitialDelaySeconds { get; set; } = 2;
}
