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
}
