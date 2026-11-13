// File: LlmSettingsRecords.cs
// EF Core persistence shapes for the llm schema (migration 0037): routes and their chain entries,
// per-tenant and per-project provider key rows, and tenant settings. The key rows hold METADATA plus one of
// two storage forms (Vault path, or AES-GCM ciphertext, nonce, tag and key-encryption-key id); no column
// ever holds a plaintext key. Grouped in one file because they are plain mirrors of the tables.

namespace AgentPlatform.LlmGateway.Infrastructure.Persistence;

/// <summary>Mirror of llm.Routes.</summary>
public sealed class RouteRecord
{
    /// <summary>Primary key.</summary>
    public Guid RouteId { get; set; }

    /// <summary>Owning tenant.</summary>
    public Guid TenantId { get; set; }

    /// <summary>Alias or hint name.</summary>
    public string RouteKey { get; set; } = string.Empty;

    /// <summary>"Alias" or "ComplexityHint".</summary>
    public string RouteKind { get; set; } = string.Empty;

    /// <summary>Last change (UTC).</summary>
    public DateTime UpdatedAt { get; set; }

    /// <summary>Last editor, or null when seeded.</summary>
    public Guid? UpdatedByUserId { get; set; }

    /// <summary>The ordered chain.</summary>
    public List<RouteChainEntryRecord> Entries { get; set; } = new();
}

/// <summary>Mirror of llm.RouteChainEntries.</summary>
public sealed class RouteChainEntryRecord
{
    /// <summary>The route this entry belongs to.</summary>
    public Guid RouteId { get; set; }

    /// <summary>One-based position; 1 is tried first.</summary>
    public int Ordinal { get; set; }

    /// <summary>Provider id.</summary>
    public string ProviderId { get; set; } = string.Empty;

    /// <summary>Real model id.</summary>
    public string ModelId { get; set; } = string.Empty;

    /// <summary>Context window, or null.</summary>
    public int? ContextWindowTokens { get; set; }

    /// <summary>USD per 1,000 input tokens, or null.</summary>
    public decimal? InputPricePer1KUsd { get; set; }

    /// <summary>USD per 1,000 output tokens, or null.</summary>
    public decimal? OutputPricePer1KUsd { get; set; }

    /// <summary>False skips the entry.</summary>
    public bool Enabled { get; set; }
}

/// <summary>The columns shared by tenant-default and project key rows (not itself mapped).</summary>
public abstract class ProviderKeyRecordBase
{
    /// <summary>The opaque key id (the cost ledger's ProviderKeyRef).</summary>
    public Guid ProviderKeyId { get; set; }

    /// <summary>Owning tenant.</summary>
    public Guid TenantId { get; set; }

    /// <summary>Provider id.</summary>
    public string ProviderId { get; set; } = string.Empty;

    /// <summary>Last four characters of the key.</summary>
    public string Last4 { get; set; } = string.Empty;

    /// <summary>"Vault" or "Encrypted".</summary>
    public string StorageKind { get; set; } = string.Empty;

    /// <summary>Vault path when StorageKind is Vault.</summary>
    public string? VaultPath { get; set; }

    /// <summary>AES-GCM ciphertext when StorageKind is Encrypted.</summary>
    public byte[]? Ciphertext { get; set; }

    /// <summary>12-byte nonce when Encrypted.</summary>
    public byte[]? Nonce { get; set; }

    /// <summary>16-byte tag when Encrypted.</summary>
    public byte[]? Tag { get; set; }

    /// <summary>Key-encryption-key id when Encrypted.</summary>
    public string? KekId { get; set; }

    /// <summary>Last change (UTC).</summary>
    public DateTime UpdatedAt { get; set; }

    /// <summary>Who last changed it.</summary>
    public Guid UpdatedByUserId { get; set; }
}

/// <summary>Mirror of llm.TenantProviderKeys.</summary>
public sealed class TenantProviderKeyRecord : ProviderKeyRecordBase
{
}

/// <summary>Mirror of llm.ProjectProviderKeys.</summary>
public sealed class ProjectProviderKeyRecord : ProviderKeyRecordBase
{
    /// <summary>The owning project.</summary>
    public Guid ProjectId { get; set; }
}

/// <summary>Mirror of llm.TenantSettings.</summary>
public sealed class TenantSettingsRecord
{
    /// <summary>Primary key.</summary>
    public Guid TenantId { get; set; }

    /// <summary>Refuse calls from a project with no key of its own.</summary>
    public bool RequireProjectKeys { get; set; }

    /// <summary>Last change (UTC).</summary>
    public DateTime UpdatedAt { get; set; }

    /// <summary>Last editor.</summary>
    public Guid? UpdatedByUserId { get; set; }
}
