// File: ConnectionDetails.cs
// The typed details of a Relational connection revision (threat model R28, R29, R33, R34): server, port, database, encrypt mode, trust policy and
// read intent. There is no password, user, key or connection-string field by construction (R28); the login comes from IDatabaseLoginSource.
// Details belong to a connection REVISION and are frozen with it (E1, R29), so a runtime reads the details of the revision it resolved, never a
// mutable per-connection row.

namespace AgentPlatform.RelationalEngine.Domain;

/// <summary>How the connection encrypts traffic (R34).</summary>
public enum EncryptMode
{
    /// <summary>No encryption required. Refused outside Development.</summary>
    Optional = 0,

    /// <summary>TLS required (TDS 7.x with encryption).</summary>
    Mandatory = 1,

    /// <summary>TLS first (TDS 8, strict).</summary>
    Strict = 2
}

/// <summary>How the query cost guard applies to a connection (S3, W37). Revision content: changing it needs a new revision approved by a second person.</summary>
public enum CostGuardMode
{
    /// <summary>The operator default limit (RelationalEngine:QueryCostLimit, 100).</summary>
    Default = 0,

    /// <summary>The revision's own limit, 1 to 10,000.</summary>
    Custom = 1,

    /// <summary>No limit (SET QUERY_GOVERNOR_COST_LIMIT 0).</summary>
    Off = 2
}

/// <summary>The target of one connection revision.</summary>
/// <param name="Server">The configured host name or IP literal (a Development-only named instance may carry a backslash).</param>
/// <param name="Port">The TCP port, 1 to 65535.</param>
/// <param name="Database">The database name; the engine checks DB_NAME() equals it after connecting (R38).</param>
/// <param name="Encrypt">The encrypt mode (R34).</param>
/// <param name="TrustServerCertificate">True skips certificate validation; refused outside Development (R34).</param>
/// <param name="ReadIntent">True sets ApplicationIntent=ReadOnly (R14).</param>
/// <param name="CostGuardMode">The cost guard mode (S3); Default unless the revision says otherwise.</param>
/// <param name="CostGuardLimit">The Custom limit (1 to 10,000), null unless the mode is Custom.</param>
public sealed record ConnectionDetails(
    string Server, int Port, string Database, EncryptMode Encrypt, bool TrustServerCertificate, bool ReadIntent,
    CostGuardMode CostGuardMode = CostGuardMode.Default, int? CostGuardLimit = null);
