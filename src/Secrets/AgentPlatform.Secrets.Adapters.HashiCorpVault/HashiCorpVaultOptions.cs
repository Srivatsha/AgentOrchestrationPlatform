// File: HashiCorpVaultOptions.cs
// Settings of the HashiCorp Vault adapter, bound from "Secrets:HashiCorp":
//   Address              https URL of Vault (plain http only to a loopback host, which a dev container uses).
//   Namespace            optional Vault Enterprise namespace (X-Vault-Namespace header).
//   Mount                the KV v2 mount (default "secret").
//   PathPrefix           the path under the mount that holds this platform's secrets (default "agentplatform"). Use a different prefix for the
//                        platform provider and for the Broker's customer credentials so the two stay separate logical paths.
//   AuthMethod           Kubernetes | AppRole | Token. Token is accepted ONLY in Development.
//   Role                 the Vault role (Kubernetes) ; JwtPath = the mounted service account token file; KubernetesMount = the auth mount.
//   RoleId / SecretIdPath  AppRole; the secret id is read from a mounted FILE, never from configuration or an environment value.
//   Token                static token, Development only.
//   LeaseMount           the secrets engine used for dynamic leases (default "database"); used by the Broker only.

namespace AgentPlatform.Secrets.Adapters.HashiCorpVault;

/// <summary>HashiCorp Vault adapter settings.</summary>
public sealed class HashiCorpVaultOptions
{
    /// <summary>The configuration section path.</summary>
    public const string SectionPath = "Secrets:HashiCorp";

    /// <summary>Gets or sets the Vault address.</summary>
    public string? Address { get; set; }

    /// <summary>Gets or sets the Vault Enterprise namespace.</summary>
    public string? Namespace { get; set; }

    /// <summary>Gets or sets the KV v2 mount.</summary>
    public string Mount { get; set; } = "secret";

    /// <summary>Gets or sets the path prefix under the mount.</summary>
    public string PathPrefix { get; set; } = "agentplatform";

    /// <summary>Gets or sets the auth method: Kubernetes, AppRole or Token (Development only).</summary>
    public string AuthMethod { get; set; } = "Kubernetes";

    /// <summary>Gets or sets the Vault role for Kubernetes auth.</summary>
    public string? Role { get; set; }

    /// <summary>Gets or sets the Kubernetes auth mount.</summary>
    public string KubernetesMount { get; set; } = "kubernetes";

    /// <summary>Gets or sets the path of the mounted service account token file.</summary>
    public string JwtPath { get; set; } = "/var/run/secrets/kubernetes.io/serviceaccount/token";

    /// <summary>Gets or sets the AppRole auth mount.</summary>
    public string AppRoleMount { get; set; } = "approle";

    /// <summary>Gets or sets the AppRole role id (not a secret).</summary>
    public string? RoleId { get; set; }

    /// <summary>Gets or sets the path of the file holding the AppRole secret id.</summary>
    public string? SecretIdPath { get; set; }

    /// <summary>Gets or sets the static token (Development only).</summary>
    public string? Token { get; set; }

    /// <summary>Gets or sets the secrets engine mount used for dynamic leases.</summary>
    public string LeaseMount { get; set; } = "database";
}
