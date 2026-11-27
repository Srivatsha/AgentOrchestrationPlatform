// File: CredentialBrokerPolicyOptions.cs
// The TTL policy component-technical-specification.md §11's Design & Build checklist requires:
// "TTL defaults to the shortest value that covers a typical session, with a hard maximum
// regardless of what a caller requests." Kept as its own small options type (bound from
// configuration at the Api composition root) so the numbers are a deployment knob, not a
// magic constant buried in CredentialBrokerService.

namespace AgentPlatform.CredentialBroker.Application.Options;

/// <summary>Configurable TTL policy applied to every credential request.</summary>
public sealed class CredentialBrokerPolicyOptions
{
    /// <summary>The configuration section name this type binds from.</summary>
    public const string SectionName = "CredentialBrokerPolicy";

    /// <summary>
    /// Used when a caller's <c>CredentialRequest.RequestedTtl</c> is <see langword="null"/>.
    /// Defaults to 15 minutes - short enough to cover a typical agent session step without
    /// leaving a long-lived standing credential if revocation is ever missed.
    /// </summary>
    public TimeSpan DefaultTtl { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>
    /// The hard ceiling no caller-requested TTL may exceed, regardless of what it asks for.
    /// Defaults to 1 hour. Enforced unconditionally by <c>CredentialBrokerService</c> - see
    /// its <c>ComputeEffectiveTtl</c> method.
    /// </summary>
    public TimeSpan MaxTtl { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// How often the lease reaper sweeps for leases past their expiry that were never revoked. Defaults to 1 minute. A value of zero or less
    /// disables the hosted sweep (a deployment that runs the sweep elsewhere); the explicit revoke path is unaffected.
    /// </summary>
    public TimeSpan ReaperInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>The most expired leases one sweep revokes (a sweep repeats on its own interval, so a backlog drains over several sweeps). Defaults to 100.</summary>
    public int ReaperBatchSize { get; set; } = 100;

    /// <summary>
    /// The longest a PROBE lease (the run-less lease of a connection test, <c>POST /credentials/probe</c>) may live. Defaults to 60 seconds and is never above
    /// <see cref="MaxTtl"/>: a probe is one GET with a ten-second budget, so its credential is short-lived by construction. The caller cannot ask for more or less.
    /// </summary>
    public TimeSpan ProbeMaxTtl { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Gets or sets the lease lifetime of one email intake cycle (build-email-intake EI-C05; default 5 minutes, never above 10 minutes or MaxTtl).</summary>
    public TimeSpan IntakeCycleTtl { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The most probe leases one tenant may be issued in any trailing hour. Defaults to 60. A probe lease also counts towards the tenant's hourly lease quota
    /// (<c>MaxCredentialLeasesPerHour</c>), so a flood of connection tests is bounded twice.
    /// </summary>
    public int ProbeMaxPerTenantPerHour { get; set; } = 60;

    /// <summary>
    /// build-email-intake EI-R06: the most email intake CYCLE leases one tenant may be issued in any trailing hour. Defaults to 360: twelve intakes polling at the
    /// default 120 s (30 cycles an hour each), or six at the 60 s floor. Counted separately from <see cref="ProbeMaxPerTenantPerHour"/> (connection tests,
    /// relational jobs and mailbox Test/Discover jobs) and from the tenant's lease quota, so polling intakes cannot exhaust wizard tests or run grants and vice versa.
    /// </summary>
    public int IntakeCycleMaxPerTenantPerHour { get; set; } = 360;

    /// <summary>The platform ceiling of query test leases per tenant per trailing hour (build-project-connections part b SE-B03). Configuration can only lower it.</summary>
    public const int QueryTestHardCapPerTenantPerHour = 100;

    /// <summary>
    /// build-project-connections part b SE-B03: the most relational QUERY TEST leases one tenant may be issued in any trailing hour. Defaults to 100 and configuration can only lower it
    /// (the effective value is clamped to 0..<see cref="QueryTestHardCapPerTenantPerHour"/>). Counted separately from <see cref="ProbeMaxPerTenantPerHour"/> and from the tenant's run lease quota (the EI-R06
    /// pattern), so a burst of query tests can starve neither run leases nor the wizard's Test and Discover.
    /// </summary>
    public int QueryTestMaxPerTenantPerHour { get; set; } = QueryTestHardCapPerTenantPerHour;

    /// <summary>The effective query test cap: the configured value clamped to 0..<see cref="QueryTestHardCapPerTenantPerHour"/>.</summary>
    /// <returns>The cap the Broker enforces.</returns>
    public int EffectiveQueryTestCap() => Math.Clamp(QueryTestMaxPerTenantPerHour, 0, QueryTestHardCapPerTenantPerHour);

    /// <summary>The platform ceiling of LinkLoginCheck leases per tenant per trailing hour (build-project-connections-b L2). Configuration can only lower it.</summary>
    public const int LinkLoginCheckHardCapPerTenantPerHour = 100;

    /// <summary>
    /// build-project-connections-b L2: the most LinkLoginCheck leases (a write-rights check of a project link's own login) one tenant may be issued in any trailing hour. Defaults to 100 and configuration can
    /// only lower it (clamped to 0..<see cref="LinkLoginCheckHardCapPerTenantPerHour"/>). Counted separately from the probe cap, the run quota, the intake cap and the query test cap.
    /// </summary>
    public int LinkLoginCheckMaxPerTenantPerHour { get; set; } = LinkLoginCheckHardCapPerTenantPerHour;

    /// <summary>The effective link login check cap: the configured value clamped to 0..<see cref="LinkLoginCheckHardCapPerTenantPerHour"/>.</summary>
    /// <returns>The cap the Broker enforces.</returns>
    public int EffectiveLinkLoginCheckCap() => Math.Clamp(LinkLoginCheckMaxPerTenantPerHour, 0, LinkLoginCheckHardCapPerTenantPerHour);

    /// <summary>build-project-connections R3-B3: how often the presence-check worker looks for queued "is this login in the vault?" rows. Defaults to 3 seconds; zero or less disables the worker.</summary>
    public TimeSpan PresencePollInterval { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>The most presence checks one pass claims. Defaults to 10 (a pass repeats on its own interval, so a backlog drains over several passes).</summary>
    public int PresenceBatchSize { get; set; } = 10;
}
