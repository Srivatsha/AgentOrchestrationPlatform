// File: ProviderKeyMissingException.cs
// Thrown by IProviderKeyResolver when no usable provider API key exists for a call: the project has no
// key of its own and either the tenant has no default key or the tenant requires project keys. It is a
// distinct, caller-visible category (ProviderKeyMissing) so a project owner can tell "set a key" apart
// from "the provider is down". The message names the provider and, when relevant, that a project key is
// required; it never carries any key material.

namespace AgentPlatform.LlmGateway.Domain.Exceptions;

/// <summary>Raised when no provider API key can be resolved for a call.</summary>
public sealed class ProviderKeyMissingException : Exception
{
    /// <summary>The stable error category surfaced to callers (for example in an error response).</summary>
    public const string Category = "ProviderKeyMissing";

    /// <summary>The provider whose key is missing.</summary>
    public string ProviderId { get; }

    /// <summary>True when the tenant requires each project to hold its own key.</summary>
    public bool ProjectKeyRequired { get; }

    /// <summary>Creates the exception for one provider.</summary>
    /// <param name="providerId">The provider whose key is missing.</param>
    /// <param name="projectKeyRequired">Whether the tenant's "require project keys" setting caused the refusal.</param>
    public ProviderKeyMissingException(string providerId, bool projectKeyRequired)
        : base(projectKeyRequired
            ? $"{Category}: no API key is set for provider '{providerId}' on this project, and the tenant requires a project key."
            : $"{Category}: no API key is set for provider '{providerId}' (neither a project key nor a tenant default).")
    {
        ProviderId = providerId;
        ProjectKeyRequired = projectKeyRequired;
    }
}
