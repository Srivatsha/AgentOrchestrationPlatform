// File: FixedTestDataGuardTests.cs
// Guard for the fixed test tenants and users rule (CLAUDE.md "Fixed test tenants and users", queue step 16): no test creates its own
// tenant, user, role or service account. The test scans every .cs and .sql file under tests/ for an INSERT into tenancy.Tenants, Users,
// Roles or ServiceAccounts (case-insensitive, whitespace and bracket tolerant) and for EF style Tenants.Add / Users.Add / ServiceAccounts.Add
// inserts, and fails listing each offending file.
//
// Excluded outright: everything under tests/Shared (the FixedTestData helper and its SQL legitimately insert) and this file.
//
// THE EXEMPTION LIST BELOW MAY ONLY SHRINK. Every entry names a file, a reason and a follow-up tag:
//   "16c" = migrate to the fixed tenants and users in the follow-up chunk "16c Gateway wave 2 / small projects";
//   "permanent: ..." = proves a migration, or out of scope by owner decision.
// The test fails when an entry's file no longer exists and when an exempt file no longer contains a forbidden insert, so entries must be
// removed as files are fixed. Never add an entry to make a new violation pass; use the fixed data instead.

using System.Text.RegularExpressions;
using Xunit;

namespace AgentPlatform.IdentityAccess.Tests;

/// <summary>Architecture guard: tests must not insert tenants, users, roles or service accounts outside the shared helper.</summary>
public sealed partial class FixedTestDataGuardTests
{
    private const string Wave2 = "16c Gateway wave 2 / small projects";

    /// <summary>Exempt files (path relative to tests/, forward slashes) mapped to their reason and follow-up tag.</summary>
    private static readonly Dictionary<string, string> Exemptions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AgentPlatform.ApprovalsHitl.Tests/Integration/ApprovalMembershipHardeningIntegrationTests.cs"] = "permanent: creates roles to prove the membership hardening rules (owner decision 2026-11-29)",
        ["AgentPlatform.BrowserEngine.Tests/Live/EndToEndPathTests.cs"] = "permanent: live browser test with its own scratch services (owner decision 2026-11-29)",
        ["AgentPlatform.ProjectsService.Tests/Integration/ProjectMembershipBackfillMigrationTests.cs"] = "permanent: proves a migration against rows it creates",
        ["AgentPlatform.RelationalEngine.Tests/Live/PlatformSeed.cs"] = "permanent: live relational test with its own scratch services (owner decision 2026-11-29)",

        ["AgentPlatform.CredentialBroker.Tests/Integration/CredentialBrokerRealDbIntegrationTests.cs"] = Wave2 + ": Broker real-DB test",
        ["AgentPlatform.CredentialBroker.Tests/TestSupport/BrokerTestData.cs"] = Wave2 + ": Broker test data helper",
        ["AgentPlatform.CredentialBroker.Tests/TestSupport/LinkTestData.cs"] = Wave2 + ": Broker link test data helper",
        ["AgentPlatform.CredentialHosts.Tests/DbFixture.cs"] = Wave2 + ": CredentialHosts fixture",
        ["AgentPlatform.EmailIntake.Tests/TestSupport/IntakeHarness.cs"] = Wave2 + ": intake harness",
        ["AgentPlatform.IdentityAccess.Tests/Integration/PrincipalPermissionCheckerIntegrationTests.cs"] = Wave2 + ": IdentityAccess integration test",
        ["AgentPlatform.IdentityAccess.Tests/Integration/TestSupport.cs"] = Wave2 + ": IdentityAccess test support",
        ["AgentPlatform.IdentityAccess.Tests/Services/TenantUserAdminServiceTests.cs"] = Wave2 + ": IdentityAccess service test",
        ["AgentPlatform.LlmGateway.Tests/Integration/CostLedgerIntegrationFixture.cs"] = Wave2 + ": LlmGateway fixture",
        ["AgentPlatform.LlmGateway.Tests/Integration/DatabaseRoutingIntegrationTests.cs"] = Wave2 + ": LlmGateway test",
        ["AgentPlatform.LlmGateway.Tests/Integration/LlmKeysFixture.cs"] = Wave2 + ": LlmGateway fixture",
        ["AgentPlatform.LlmGateway.Tests/Integration/LlmProviderSettingsMigrationTests.cs"] = Wave2 + ": LlmGateway test",
        ["AgentPlatform.LlmGateway.Tests/Integration/PerProjectKeyPipelineTests.cs"] = Wave2 + ": LlmGateway test",
        ["AgentPlatform.LlmGateway.Tests/Integration/ProviderKeyFollowUpIntegrationTests.cs"] = Wave2 + ": LlmGateway test",
        ["AgentPlatform.LlmGateway.Tests/Integration/ProviderKeyStoreIntegrationTests.cs"] = Wave2 + ": LlmGateway test",
        ["AgentPlatform.LlmGateway.Tests/Integration/UsageQueryIntegrationTests.cs"] = Wave2 + ": LlmGateway test",
        ["AgentPlatform.LlmGateway.Tests/Integration/VaultRowGuardIntegrationTests.cs"] = Wave2 + ": LlmGateway test",
        ["AgentPlatform.PlatformApi.Tests/Hosts/QueueTriggerRoutesHostTests.cs"] = Wave2 + ": trigger host test",
        ["AgentPlatform.PlatformApi.Tests/Hosts/TriggerSeed.cs"] = Wave2 + ": trigger seed",
        ["AgentPlatform.WebApiGateway.Tests/Integration/PagingHttpTests.cs"] = Wave2 + ": mass users for paging",
        ["AgentPlatform.WebApiGateway.Tests/Integration/PrincipalKindHttpTests.cs"] = Wave2 + ": two service accounts",
    };

    [GeneratedRegex(@"insert\s+(into\s+)?\[?tenancy\]?\s*\.\s*\[?(Tenants|Users|Roles|ServiceAccounts)\]?(?![A-Za-z0-9_])", RegexOptions.IgnoreCase)]
    private static partial Regex SqlInsert();

    [GeneratedRegex(@"\.\s*(Tenants|Users|ServiceAccounts)\s*\.\s*Add(Range)?\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex EfInsert();

    /// <summary>Finds the repository root by walking up to AgentOrchestrationPlatform.sln.</summary>
    /// <returns>The root directory path.</returns>
    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AgentOrchestrationPlatform.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }

    /// <summary>Lists the files under tests/ that contain a forbidden insert, as paths relative to tests/ with forward slashes.</summary>
    /// <returns>The offending files, sorted.</returns>
    /// <remarks>Steps: walk tests/ for .cs and .sql files; skip bin, obj, tests/Shared and this file; keep files matching either regex.</remarks>
    private static List<string> FilesWithInserts()
    {
        var tests = Path.Combine(FindRoot(), "tests");
        var sep = Path.DirectorySeparatorChar;
        var hits = new List<string>();
        foreach (var file in Directory.EnumerateFiles(tests, "*.*", SearchOption.AllDirectories))
        {
            var ext = Path.GetExtension(file);
            if (!ext.Equals(".cs", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".sql", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relative = Path.GetRelativePath(tests, file).Replace('\\', '/');
            if (file.Contains($"{sep}obj{sep}") || file.Contains($"{sep}bin{sep}")
                || relative.StartsWith("Shared/", StringComparison.OrdinalIgnoreCase)
                || relative.Equals("AgentPlatform.IdentityAccess.Tests/FixedTestDataGuardTests.cs", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var text = File.ReadAllText(file);
            if (SqlInsert().IsMatch(text) || EfInsert().IsMatch(text))
            {
                hits.Add(relative);
            }
        }

        hits.Sort(StringComparer.OrdinalIgnoreCase);
        return hits;
    }

    /// <summary>No test file outside the exemption list inserts a tenant, user, role or service account.</summary>
    [Fact]
    public void NoTestInsertsTenantsUsersRolesOrServiceAccounts_OutsideTheExemptionList()
    {
        var offenders = FilesWithInserts().Where(f => !Exemptions.ContainsKey(f)).ToList();
        Assert.True(offenders.Count == 0,
            "Tests must use tests/Shared/FixedTestData instead of inserting tenants, users, roles or service accounts. Offending files:\n" + string.Join("\n", offenders));
    }

    /// <summary>Every exemption names a file that still exists, so the list stays honest.</summary>
    [Fact]
    public void EveryExemption_NamesAnExistingFile()
    {
        var tests = Path.Combine(FindRoot(), "tests");
        var missing = Exemptions.Keys.Where(k => !File.Exists(Path.Combine(tests, k))).ToList();
        Assert.True(missing.Count == 0, "Remove these exemptions, the files no longer exist:\n" + string.Join("\n", missing));
    }

    /// <summary>Every exempt file still contains a forbidden insert; once a file is fixed its entry must go.</summary>
    [Fact]
    public void EveryExemption_StillContainsAForbiddenInsert()
    {
        var hits = FilesWithInserts().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stale = Exemptions.Keys.Where(k => File.Exists(Path.Combine(FindRoot(), "tests", k)) && !hits.Contains(k)).ToList();
        Assert.True(stale.Count == 0, "These files no longer insert tenants, users, roles or service accounts; remove their exemptions:\n" + string.Join("\n", stale));
    }

    /// <summary>Every exemption carries a follow-up tag: the 16c chunk or a documented permanent reason.</summary>
    [Fact]
    public void EveryExemption_HasAFollowUpTag()
    {
        var bad = Exemptions.Where(e => !e.Value.StartsWith(Wave2, StringComparison.Ordinal) && !e.Value.StartsWith("permanent: ", StringComparison.Ordinal)).Select(e => e.Key).ToList();
        Assert.Empty(bad);
    }
}
