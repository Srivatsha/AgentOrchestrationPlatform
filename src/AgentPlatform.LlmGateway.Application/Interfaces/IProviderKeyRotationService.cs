// File: IProviderKeyRotationService.cs
// The operator-side maintenance port for provider-key encryption: count stored rows per key-encryption-key id, and
// re-encrypt rows from older key-encryption keys to the active one, row by row. It is NOT reachable over HTTP: the platform
// has no platform-admin role (a tenant Admin may not act on other tenants' rows), so it is run only from a command-line
// switch on the Platform API host by the operator (see docs/local-development.md). Results carry counts and key-encryption
// key ids only, never key material, row ids or tenant data.

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>Rows stored under one key-encryption key id.</summary>
/// <param name="KekId">The key-encryption key id recorded on the rows.</param>
/// <param name="Rows">How many encrypted rows (tenant default and project keys together) carry it.</param>
/// <param name="Configured">Whether this host holds that key (it can decrypt those rows).</param>
public sealed record ProviderKeyKekCount(string KekId, int Rows, bool Configured);

/// <summary>The outcome of one rotation run.</summary>
/// <param name="ActiveKekId">The key-encryption key rows were moved to.</param>
/// <param name="Rotated">Rows re-encrypted and written.</param>
/// <param name="SkippedConcurrent">Rows whose compare-and-swap found the row changed or deleted meanwhile (left as they are).</param>
/// <param name="Failed">Rows that could not be decrypted (unknown or wrong key, tampered); left unchanged.</param>
/// <param name="Remaining">Encrypted rows still on a key other than the active one after the run.</param>
public sealed record ProviderKeyRotationResult(string ActiveKekId, int Rotated, int SkippedConcurrent, int Failed, int Remaining);

/// <summary>Counts and rotates encrypted provider-key rows.</summary>
public interface IProviderKeyRotationService
{
    /// <summary>Counts encrypted rows per key-encryption key id.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>One entry per id found, ordered by id.</returns>
    Task<IReadOnlyList<ProviderKeyKekCount>> CountByKekAsync(CancellationToken ct);

    /// <summary>Re-encrypts rows that are not on the active key-encryption key; idempotent and resumable.</summary>
    /// <param name="maxRows">Stop after this many rows were rotated (null for no limit); a rerun continues.</param>
    /// <param name="ct">Cancellation (stops cleanly between rows; a rerun continues).</param>
    /// <returns>The counts for this run.</returns>
    Task<ProviderKeyRotationResult> RotateAsync(int? maxRows, CancellationToken ct);
}
