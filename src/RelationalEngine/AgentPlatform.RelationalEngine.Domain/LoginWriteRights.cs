// File: LoginWriteRights.cs
// build-project-connections-b, slice L2 (owner-requested revision 2026-11-27: a project link's login must meet the same read-only rule as the connection's own login): the ONE pure place that
// decides "does this write-rights evidence say the login can change data?". Three callers use it and so cannot drift apart: the Runner's run-time gate (a Relational step under a project link
// refuses a login whose newest matching check says can-write), the Platform API's link approval and link detail (later slices), and the Runner's own audit field loginCanWrite.
// Pure: no I/O, no references. RelationalEngine.Domain references nothing, so AgentCatalog, the Platform API and the Runner all share it without a new project reference.
// The write-right codes are the fixed engine warning codes of WriteRightWarnings (RelationalEngine.Application); they are repeated here as constants because Domain cannot reference Application,
// and a parity test keeps the two lists equal.

namespace AgentPlatform.RelationalEngine.Domain;

/// <summary>What a piece of write-rights evidence says about a login.</summary>
public enum LoginRightsVerdict
{
    /// <summary>There is no usable evidence: no check, a check that did not complete OK, or a check of another login or destination (hash mismatch). Callers treat the login as unchecked.</summary>
    NoEvidence = 0,

    /// <summary>The check completed OK for exactly this login and destination and reported no can-write code and no unknown marker: the login looked read-only.</summary>
    ReadOnly = 1,

    /// <summary>The check completed OK for exactly this login and destination and reported a can-write code (write, alter, execute or sysadmin).</summary>
    CanWrite = 2,

    /// <summary>The check connected but the rights probe did not answer (LOGIN_RIGHTS_UNKNOWN): the rights are unknown, so the login is unchecked.</summary>
    Unchecked = 3,
}

/// <summary>The write-rights decision shared by the Runner and the Platform API.</summary>
public static class LoginWriteRights
{
    /// <summary>The login can insert, update or delete somewhere.</summary>
    public const string CanWriteCode = "LOGIN_CAN_WRITE";

    /// <summary>The login can alter or create objects.</summary>
    public const string CanAlterCode = "LOGIN_CAN_ALTER";

    /// <summary>The login can execute procedures.</summary>
    public const string CanExecuteCode = "LOGIN_CAN_EXECUTE";

    /// <summary>The login is a server sysadmin.</summary>
    public const string IsSysadminCode = "LOGIN_IS_SYSADMIN";

    /// <summary>The connection answered but the rights probe did not: unchecked.</summary>
    public const string RightsUnknownCode = "LOGIN_RIGHTS_UNKNOWN";

    /// <summary>The warning codes that mean "this login can change data" (the owner's read-only rule).</summary>
    public static readonly IReadOnlyList<string> CanWriteCodes = new[] { CanWriteCode, CanAlterCode, CanExecuteCode, IsSysadminCode };

    /// <summary>True when any code is one of <see cref="CanWriteCodes"/>.</summary>
    /// <param name="codes">The warning codes of a check.</param>
    /// <returns>True when the login can change data.</returns>
    /// <remarks>Steps: ordinal comparison of every code against the four can-write codes.</remarks>
    public static bool CanWrite(IEnumerable<string> codes)
    {
        ArgumentNullException.ThrowIfNull(codes);
        return codes.Any(c => CanWriteCodes.Contains(c, StringComparer.Ordinal));
    }

    /// <summary>Splits the comma list stored in <c>WarningCodes</c> into codes (null or empty gives none).</summary>
    /// <param name="stored">The stored list, for example <c>LOGIN_CAN_WRITE,LOGIN_CAN_ALTER</c>.</param>
    /// <returns>The trimmed, non-empty codes.</returns>
    public static IReadOnlyList<string> Split(string? stored) =>
        string.IsNullOrWhiteSpace(stored) ? Array.Empty<string>() : stored.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Judges one finished check against the login and destination the caller expects.</summary>
    /// <param name="status">The job's status (only <c>Completed</c> counts).</param>
    /// <param name="outcomeCode">The job's outcome code (only <c>OK</c> counts).</param>
    /// <param name="warningCodes">The stored warning code list (comma separated), or null.</param>
    /// <param name="testedTargetSha256">The hash the Runner stored (<see cref="WriteRightsTarget.Hash"/> of the pair and destination it connected with), or null.</param>
    /// <param name="expectedTargetSha256">The hash of the pair and destination the caller is deciding about; compared ordinally, case-insensitively on the hex.</param>
    /// <returns>The verdict; anything that is not a completed OK check of exactly the expected target is <see cref="LoginRightsVerdict.NoEvidence"/>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Not Completed, not OK, no stored hash or a hash different from the expected one is NoEvidence (evidence of another login or destination never counts).
    /// 2. A can-write code is CanWrite (it wins over an unknown marker).
    /// 3. The unknown marker is Unchecked.
    /// 4. Otherwise ReadOnly.
    /// </remarks>
    public static LoginRightsVerdict Judge(string? status, string? outcomeCode, string? warningCodes, string? testedTargetSha256, string expectedTargetSha256)
    {
        ArgumentNullException.ThrowIfNull(expectedTargetSha256);
        if (!string.Equals(status, "Completed", StringComparison.Ordinal)
            || !string.Equals(outcomeCode, "OK", StringComparison.Ordinal)
            || string.IsNullOrEmpty(testedTargetSha256)
            || !string.Equals(testedTargetSha256, expectedTargetSha256, StringComparison.OrdinalIgnoreCase))
        {
            return LoginRightsVerdict.NoEvidence;
        }

        var codes = Split(warningCodes);
        if (CanWrite(codes))
        {
            return LoginRightsVerdict.CanWrite;
        }

        return codes.Contains(RightsUnknownCode, StringComparer.Ordinal) ? LoginRightsVerdict.Unchecked : LoginRightsVerdict.ReadOnly;
    }
}
