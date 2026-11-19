// File: AuditHashing.cs
// The hash-chain arithmetic and the column limits. Hash(row) = SHA-256( previousHash (32 bytes) || UTF-8( canonical serialization of the row's own
// fields ) ). The canonical serialization is deterministic: a fixed field order, each field written as "name=length:value" (the length prefix makes
// the encoding unambiguous whatever the value holds), null written as "name=~", timestamps as UTC ISO-8601 with 7 fractional digits, numbers and GUIDs
// in invariant form. The version label "AUDIT-v1" starts the text, so a future change of the field list can be told apart.
//
// The same function runs at write time (inside the chain lock) and at verification time (over the stored columns), which is why every string is
// truncated to the column limit BEFORE hashing: what is hashed is exactly what is stored.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace AgentPlatform.Audit.Domain;

/// <summary>Column widths of audit.AuditEvents; the writer truncates to these before hashing.</summary>
public static class AuditFieldLimits
{
    /// <summary>Category.</summary>
    public const int Category = 40;

    /// <summary>EventType.</summary>
    public const int EventType = 100;

    /// <summary>ReasonCode.</summary>
    public const int ReasonCode = 60;

    /// <summary>CorrelationId.</summary>
    public const int CorrelationId = 100;

    /// <summary>TraceId.</summary>
    public const int TraceId = 64;

    /// <summary>NodeId, Role, TargetSystem and TokenId.</summary>
    public const int Identifier = 100;

    /// <summary>ClientId.</summary>
    public const int ClientId = 128;

    /// <summary>PersonaAtTime.</summary>
    public const int Persona = 200;

    /// <summary>TokenIssuer and TokenAudience.</summary>
    public const int TokenClaim = 200;

    /// <summary>CallerIp (an IPv6 literal fits in 45).</summary>
    public const int Ip = 45;

    /// <summary>ForwardedFor.</summary>
    public const int Forwarded = 45;

    /// <summary>CallerHostReported and CalledMachine.</summary>
    public const int Host = 255;

    /// <summary>UserAgent.</summary>
    public const int UserAgent = 256;

    /// <summary>CalledService.</summary>
    public const int Service = 100;

    /// <summary>CalledServiceVersion.</summary>
    public const int ServiceVersion = 50;

    /// <summary>CalledEndpoint.</summary>
    public const int Endpoint = 300;

    /// <summary>TargetType and VaultProvider.</summary>
    public const int Short = 50;

    /// <summary>ScopeName.</summary>
    public const int ScopeName = 100;

    /// <summary>Truncates text to a limit and strips control characters (a header an attacker chose cannot smuggle a line break into a log line).</summary>
    /// <param name="value">The text.</param>
    /// <param name="max">The column width.</param>
    /// <returns>The cleaned text, or null for null or blank input.</returns>
    public static string? Clean(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var cleaned = new string(value.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        if (cleaned.Length == 0)
        {
            return null;
        }

        if (cleaned.Length <= max)
        {
            return cleaned;
        }

        // Do not cut a surrogate pair in half.
        var cut = max;
        if (char.IsHighSurrogate(cleaned[cut - 1]))
        {
            cut--;
        }

        return cleaned[..cut];
    }
}

/// <summary>Computes and checks the chain hashes.</summary>
public static class AuditHashing
{
    /// <summary>The previous-hash value at the very start of a chain: 32 zero bytes.</summary>
    public static byte[] Genesis => new byte[32];

    /// <summary>Serializes a record's own fields (not PrevHash or Hash) deterministically.</summary>
    /// <param name="r">The record.</param>
    /// <returns>The canonical text.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Start with the version label.
    /// 2. Append every field in the fixed order below as name=length:value (null as name=~), one per line.
    /// 3. Timestamps are UTC with 7 fractional digits; GUIDs are lower-case D; integers use the invariant culture.
    /// </remarks>
    public static string Canonicalize(AuditRecord r)
    {
        var sb = new StringBuilder(1024);
        sb.Append("AUDIT-v1\n");
        Add(sb, "ChainId", r.ChainId.ToString(CultureInfo.InvariantCulture));
        Add(sb, "Sequence", r.Sequence.ToString(CultureInfo.InvariantCulture));
        Add(sb, "EventId", G(r.EventId));
        Add(sb, "OccurredAtUtc", DateTime.SpecifyKind(r.OccurredAtUtc, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture));
        Add(sb, "Category", r.Category);
        Add(sb, "EventType", r.EventType);
        Add(sb, "Outcome", r.Outcome);
        Add(sb, "ReasonCode", r.ReasonCode);
        Add(sb, "CorrelationId", r.CorrelationId);
        Add(sb, "TraceId", r.TraceId);
        Add(sb, "TenantId", G(r.TenantId));
        Add(sb, "ProjectId", G(r.ProjectId));
        Add(sb, "RunId", G(r.RunId));
        Add(sb, "WorkflowId", G(r.WorkflowId));
        Add(sb, "WorkflowVersionId", G(r.WorkflowVersionId));
        Add(sb, "NodeId", r.NodeId);
        Add(sb, "PrincipalType", r.PrincipalType);
        Add(sb, "ServiceAccountId", G(r.ServiceAccountId));
        Add(sb, "ClientId", r.ClientId);
        Add(sb, "UserId", G(r.UserId));
        Add(sb, "PersonaAtTime", r.PersonaAtTime);
        Add(sb, "TokenId", r.TokenId);
        Add(sb, "TokenIssuer", r.TokenIssuer);
        Add(sb, "TokenAudience", r.TokenAudience);
        Add(sb, "CallerIp", r.CallerIp);
        Add(sb, "ForwardedFor", r.ForwardedFor);
        Add(sb, "CallerHostReported", r.CallerHostReported);
        Add(sb, "UserAgent", r.UserAgent);
        Add(sb, "CalledMachine", r.CalledMachine);
        Add(sb, "CalledProcessId", I(r.CalledProcessId));
        Add(sb, "CalledService", r.CalledService);
        Add(sb, "CalledServiceVersion", r.CalledServiceVersion);
        Add(sb, "CalledEndpoint", r.CalledEndpoint);
        Add(sb, "TargetSystem", r.TargetSystem);
        Add(sb, "TargetType", r.TargetType);
        Add(sb, "ScopeName", r.ScopeName);
        Add(sb, "Role", r.Role);
        Add(sb, "LeaseId", G(r.LeaseId));
        Add(sb, "RequestedTtlSeconds", I(r.RequestedTtlSeconds));
        Add(sb, "GrantedTtlSeconds", I(r.GrantedTtlSeconds));
        Add(sb, "VaultProvider", r.VaultProvider);
        Add(sb, "DurationMs", I(r.DurationMs));
        Add(sb, "Attributes", r.AttributesJson);
        return sb.ToString();
    }

    /// <summary>Computes the hash of a record given the previous hash.</summary>
    /// <param name="previousHash">The previous row's hash (32 bytes; <see cref="Genesis"/> at the start).</param>
    /// <param name="record">The record (its own PrevHash and Hash are ignored).</param>
    /// <returns>The 32-byte SHA-256.</returns>
    /// <exception cref="ArgumentException">The previous hash is not 32 bytes.</exception>
    public static byte[] Compute(byte[] previousHash, AuditRecord record)
    {
        if (previousHash.Length != 32)
        {
            throw new ArgumentException("The previous hash must be 32 bytes.", nameof(previousHash));
        }

        var body = Encoding.UTF8.GetBytes(Canonicalize(record));
        var buffer = new byte[32 + body.Length];
        Buffer.BlockCopy(previousHash, 0, buffer, 0, 32);
        Buffer.BlockCopy(body, 0, buffer, 32, body.Length);
        return SHA256.HashData(buffer);
    }

    /// <summary>Returns a copy of the record chained after the previous hash.</summary>
    /// <param name="record">The record with chain id and sequence set.</param>
    /// <param name="previousHash">The previous hash.</param>
    /// <returns>The record with PrevHash and Hash set.</returns>
    public static AuditRecord Seal(AuditRecord record, byte[] previousHash) =>
        record with { PrevHash = previousHash, Hash = Compute(previousHash, record) };

    private static string? G(Guid? value) => value?.ToString("D", CultureInfo.InvariantCulture);

    private static string? I(int? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static void Add(StringBuilder sb, string name, string? value)
    {
        sb.Append(name).Append('=');
        if (value is null)
        {
            sb.Append('~');
        }
        else
        {
            sb.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
        }

        sb.Append('\n');
    }
}
