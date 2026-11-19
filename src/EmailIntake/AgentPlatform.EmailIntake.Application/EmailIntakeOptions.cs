// File: EmailIntakeOptions.cs
// The operator settings of email intake (section "EmailIntake" of a host's configuration). Every limit has a safe default; the operator lists (AllowedServers,
// AllowedPorts) are REQUIRED together with the credential scope's allowed hosts (EI-C07): an empty AllowedServers list allows no server at all. The Development
// certificate pin (EI-C08) is honoured only in the Development environment and only for a loopback server; EmailIntakeOptionsValidator stops any other host that
// carries it. Graph is OFF by default (Q7 architect decision: no Broker token exchange yet; when enabled, the client secret is delivered to the Runner, residual risk).

namespace AgentPlatform.EmailIntake.Application;

/// <summary>Email intake settings.</summary>
public sealed class EmailIntakeOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "EmailIntake";

    /// <summary>Gets or sets whether the Runner polls mailboxes and runs mailbox jobs (default FALSE: deny by default; the Runner's Development settings turn it on, any other environment must opt in).</summary>
    public bool Enabled { get; set; }

    /// <summary>Gets or sets the operator's allowed mail servers (host names, or CIDR ranges for IP literals). Empty allows none (EI-C07).</summary>
    public List<string> AllowedServers { get; set; } = new();

    /// <summary>Gets or sets the allowed ports (default 993 and 143; 143 only with STARTTLS).</summary>
    public List<int> AllowedPorts { get; set; } = new() { 993, 143 };

    /// <summary>Gets or sets the maximum raw message size (default 25 MiB).</summary>
    public long MaxMessageBytes { get; set; } = Domain.IntakeLimits.DefaultMaxMessageBytes;

    /// <summary>Gets or sets the authserv-id of the receiving server whose Authentication-Results header is trusted as data (EI-C21), or null.</summary>
    public string? TrustedAuthServId { get; set; }

    /// <summary>Gets or sets the per-tenant messages per minute (EI-C41, default 120).</summary>
    public int TenantMessagesPerMinute { get; set; } = 120;

    /// <summary>Gets or sets the per-tenant bytes per hour (EI-C41, default 500 MiB).</summary>
    public long TenantBytesPerHour { get; set; } = 500L * 1024 * 1024;

    /// <summary>Gets or sets after how many days sender addresses are nulled (EI-C48, default 30).</summary>
    public int SenderRetentionDays { get; set; } = 30;

    /// <summary>Gets or sets the cycle budget in seconds (the Broker clamps the lease to 10 minutes; default 300).</summary>
    public int CycleBudgetSeconds { get; set; } = 300;

    /// <summary>Gets or sets how often the worker looks for due intakes, in seconds (default 15). Each intake still respects its own poll interval (floor 60 s).</summary>
    public int WorkerTickSeconds { get; set; } = 15;

    /// <summary>Gets the Graph settings.</summary>
    public GraphOptions Graph { get; set; } = new();

    /// <summary>Gets the Development-only settings.</summary>
    public DevelopmentOptions Development { get; set; } = new();

    /// <summary>Microsoft Graph settings.</summary>
    public sealed class GraphOptions
    {
        /// <summary>Gets or sets whether the Graph provider is enabled (default false; never tested against a real tenant).</summary>
        public bool Enabled { get; set; }

        /// <summary>Gets or sets the Graph base URL (tests point it at a loopback stub).</summary>
        public string BaseUrl { get; set; } = "https://graph.microsoft.com/v1.0";

        /// <summary>Gets or sets the token authority base URL.</summary>
        public string AuthorityUrl { get; set; } = "https://login.microsoftonline.com";
    }

    /// <summary>Development-only settings (refused in any other environment).</summary>
    public sealed class DevelopmentOptions
    {
        /// <summary>Gets or sets the SHA-256 (hex) of the test server leaf certificate's SubjectPublicKeyInfo (EI-C08), or null.</summary>
        public string? PinnedSpkiSha256 { get; set; }

        /// <summary>Gets or sets whether loopback mail servers are allowed (Development only; tests use GreenMail on 127.0.0.1).</summary>
        public bool AllowLoopback { get; set; }
    }
}
