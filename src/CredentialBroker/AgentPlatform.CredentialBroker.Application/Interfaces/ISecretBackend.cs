// File: ISecretBackend.cs
// Exact contract from component-technical-specification.md §11, expressed as the composition
// of ISecretIssuer + ISecretRevoker (the spec's own ISP callout - see those files' headers).
// This is the ONLY interface a concrete Vault/CyberArk client may implement anywhere in the
// solution - application code depends on this abstraction, never a provider SDK directly
// (component-technical-specification.md §11's Do-not list; enforced by keeping every concrete
// SDK reference inside Infrastructure/ExternalServices/, per the Project structure convention).
// A caller (CredentialBrokerService) that needs both capabilities takes this composed
// interface; a caller that needs only one (e.g. a future lease-monitoring job) can depend on
// ISecretIssuer or ISecretRevoker alone instead.

namespace AgentPlatform.CredentialBroker.Application.Interfaces;

/// <summary>Thin adapter over a concrete secrets backend (Vault, CyberArk).</summary>
public interface ISecretBackend : ISecretIssuer, ISecretRevoker
{
}
