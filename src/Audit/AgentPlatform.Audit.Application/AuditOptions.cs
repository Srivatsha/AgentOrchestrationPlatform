// File: AuditOptions.cs
// The settings of the shared audit component (configuration section "Audit"). Validated at start: a retention below the 30-day floor, an unparsable
// trusted proxy entry or a non-positive coalescing window stops the host rather than silently weakening the audit trail.

namespace AgentPlatform.Audit.Application;

/// <summary>Settings of the audit component.</summary>
public sealed class AuditOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "Audit";

    /// <summary>The smallest retention the platform allows, in days (enforced here and again inside the purge procedure).</summary>
    public const int MinimumRetentionDays = 30;

    /// <summary>Gets or sets the name of the connection string the audit writer uses (default: the host's own database string is passed by the host).</summary>
    public string ConnectionStringName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the chain this host appends to and verifies. Default 1: ONE global chain for the platform. A different id is the sharding path (one chain per
    /// shard or host group, each verified separately) and is what the tests use to keep a tampering test out of the shared chain.
    /// </summary>
    public int ChainId { get; set; } = 1;

    /// <summary>Gets or sets the retention in days; rows older than this are purged (when the purge job runs). Default 400, minimum 30.</summary>
    public int RetentionDays { get; set; } = 400;

    /// <summary>Gets or sets whether the hosted purge job runs. Disabled by default.</summary>
    public bool PurgeEnabled { get; set; }

    /// <summary>Gets or sets how often the hosted purge job runs, in minutes.</summary>
    public int PurgeIntervalMinutes { get; set; } = 1440;

    /// <summary>Gets or sets the IP addresses and CIDR ranges of reverse proxies whose X-Forwarded-For header is honoured.</summary>
    public string[] TrustedProxies { get; set; } = Array.Empty<string>();

    /// <summary>Gets or sets the coalescing window of repeated failure events, in seconds.</summary>
    public int CoalesceWindowSeconds { get; set; } = 10;

    /// <summary>
    /// Gets or sets the most IMMEDIATE (first-in-window) rows the coalescing writer writes per window across ALL keys (CC-F04): beyond it an occurrence that
    /// would open a new key window only increments one in-memory counter, folded into one global summary row. 0 disables the cap. Default 100.
    /// </summary>
    public int CoalesceMaxImmediatePerWindow { get; set; } = 100;

    /// <summary>Gets or sets the capacity of the in-memory buffer of the background sink (and of the ANONYMOUS lane of the deferred queue).</summary>
    public int BufferCapacity { get; set; } = 1000;

    /// <summary>
    /// Gets or sets the capacity of the AUTHENTICATED lane of the deferred queue (build-platform-audit, PA-F05): the first-seen session rows and the 401/403 rows
    /// of authenticated callers have their own buffer, so an anonymous flood can never evict them.
    /// </summary>
    public int AuthenticatedBufferCapacity { get; set; } = 1000;

    /// <summary>
    /// Gets or sets the global per-window cap of IMMEDIATE rows of the authenticated lane (PA-F05), separate from <see cref="CoalesceMaxImmediatePerWindow"/>,
    /// which the anonymous lane uses. 0 disables the cap. Default 500.
    /// </summary>
    public int AuthenticatedCoalesceMaxImmediatePerWindow { get; set; } = 500;

    /// <summary>The production row cap of one audit CSV export.</summary>
    public const int DefaultExportRowCap = 10_000;

    /// <summary>Gets or sets the most rows one audit CSV export returns (default 10,000; a test host lowers it to prove the cap cheaply).</summary>
    public int ExportRowCap { get; set; } = DefaultExportRowCap;

    /// <summary>Gets or sets the delay before the buffer pump retries after a failed write, in milliseconds.</summary>
    public int BufferRetryDelayMs { get; set; } = 5000;

    /// <summary>Gets or sets how long an append waits for the chain lock, in milliseconds.</summary>
    public int ChainLockTimeoutMs { get; set; } = 10000;

    /// <summary>Gets or sets the logical service name recorded as CalledService (default: the entry assembly name).</summary>
    public string ServiceName { get; set; } = string.Empty;

    /// <summary>Gets or sets extra literal fragments the secret guard refuses (for example the configured vault path prefix).</summary>
    public string[] ForbiddenFragments { get; set; } = Array.Empty<string>();

    /// <summary>Checks the settings.</summary>
    /// <exception cref="InvalidOperationException">A setting is out of range or malformed.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Retention must be at least the floor (30 days).
    /// 2. Intervals, window, capacity and timeouts must be positive.
    /// 3. Every trusted proxy entry must parse as an IP address or CIDR range.
    /// </remarks>
    public void Validate()
    {
        if (RetentionDays < MinimumRetentionDays)
        {
            throw new InvalidOperationException($"Audit:RetentionDays must be at least {MinimumRetentionDays}.");
        }

        if (ChainId <= 0)
        {
            throw new InvalidOperationException("Audit:ChainId must be positive.");
        }

        if (PurgeIntervalMinutes <= 0 || CoalesceWindowSeconds <= 0 || BufferCapacity <= 0 || AuthenticatedBufferCapacity <= 0 || BufferRetryDelayMs <= 0
            || ChainLockTimeoutMs <= 0 || ExportRowCap <= 0)
        {
            throw new InvalidOperationException("Audit interval, window, capacity, export cap and timeout settings must be positive.");
        }

        if (CoalesceMaxImmediatePerWindow < 0 || AuthenticatedCoalesceMaxImmediatePerWindow < 0)
        {
            throw new InvalidOperationException("Audit:CoalesceMaxImmediatePerWindow must not be negative (0 disables the cap).");
        }

        _ = new TrustedProxyList(TrustedProxies);
    }
}
