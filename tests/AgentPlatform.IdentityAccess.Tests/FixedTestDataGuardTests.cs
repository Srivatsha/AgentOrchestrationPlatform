// File: FixedTestDataGuardTests.cs
// Guard for the fixed test tenants and users rule (CLAUDE.md "Fixed test tenants and users", queue step 16): no test creates its own
// tenant, user, role or service account. The test scans every .cs and .sql file under tests/ (after stripping // , /* */ and -- comments) for
// INSERT / MERGE / SELECT INTO on tenancy.Tenants, Users, Roles or ServiceAccounts (case-insensitive, whitespace, bracket and database-qualified name
// tolerant) and for EF style inserts (Tenants.Add, Users.Add, ServiceAccounts.Add, Roles.Add, Set<...>().Add, .Add(new Tenant|User|ServiceAccount|Role...)),
// and fails listing each offending file. Each exempt file also stores its insert COUNT: an exempt file that adds another insert fails.
//
// Excluded outright: everything under tests/Shared (the FixedTestData helper and its SQL legitimately insert) and this file.
//
// THE EXEMPTION LIST BELOW MAY ONLY SHRINK. Every entry names a file, a reason and a follow-up tag:
//   "16c" = migrate to the fixed tenants and users in the follow-up chunk "16c Gateway wave 2 / small projects";
//   "permanent: ..." = proves a migration, or out of scope by owner decision.
// The test fails when an entry's file no longer exists, when an exempt file no longer contains a forbidden insert, and when its insert count differs
// from the stored count, so entries must be removed (or the count lowered) as files are fixed. Never add an entry to make a new violation pass; use the fixed data instead.

using System.Text.RegularExpressions;
using Xunit;

namespace AgentPlatform.IdentityAccess.Tests;

/// <summary>Architecture guard: tests must not insert tenants, users, roles or service accounts outside the shared helper.</summary>
public sealed partial class FixedTestDataGuardTests
{
    private const string Wave2 = "16c Gateway wave 2 / small projects";

    /// <summary>One exemption: the reason with its follow-up tag, and the number of forbidden inserts the file holds today (it may never grow).</summary>
    /// <param name="Reason">The reason, starting with the 16c tag or "permanent: ".</param>
    /// <param name="Inserts">The exact count of forbidden insert patterns in the file after comment stripping.</param>
    private sealed record Exempt(string Reason, int Inserts);

    /// <summary>Exempt files (path relative to tests/, forward slashes) mapped to their reason, follow-up tag and insert count.</summary>
    private static readonly Dictionary<string, Exempt> Exemptions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AgentPlatform.ApprovalsHitl.Tests/Integration/ApprovalMembershipHardeningIntegrationTests.cs"] = new("permanent: creates roles to prove the membership hardening rules (owner decision 2026-11-29)", 1),
        ["AgentPlatform.BrowserEngine.Tests/Live/EndToEndPathTests.cs"] = new("permanent: live browser test with its own scratch services (owner decision 2026-11-29)", 2),
        ["AgentPlatform.ProjectsService.Tests/Integration/ProjectMembershipBackfillMigrationTests.cs"] = new("permanent: proves a migration against rows it creates", 2),
        ["AgentPlatform.RelationalEngine.Tests/Live/PlatformSeed.cs"] = new("permanent: live relational test with its own scratch services (owner decision 2026-11-29)", 3),

        ["AgentPlatform.CredentialBroker.Tests/Integration/CredentialBrokerRealDbIntegrationTests.cs"] = new(Wave2 + ": Broker real-DB test", 1),
        ["AgentPlatform.CredentialBroker.Tests/TestSupport/BrokerTestData.cs"] = new(Wave2 + ": Broker test data helper", 2),
        ["AgentPlatform.CredentialBroker.Tests/TestSupport/LinkTestData.cs"] = new(Wave2 + ": Broker link test data helper", 1),
        ["AgentPlatform.CredentialHosts.Tests/DbFixture.cs"] = new(Wave2 + ": CredentialHosts fixture", 2),
        ["AgentPlatform.EmailIntake.Tests/TestSupport/IntakeHarness.cs"] = new(Wave2 + ": intake harness", 3),
        ["AgentPlatform.IdentityAccess.Tests/Integration/PrincipalPermissionCheckerIntegrationTests.cs"] = new(Wave2 + ": IdentityAccess integration test", 1),
        ["AgentPlatform.IdentityAccess.Tests/Integration/TestSupport.cs"] = new(Wave2 + ": IdentityAccess test support", 2),
        ["AgentPlatform.IdentityAccess.Tests/Services/TenantUserAdminServiceTests.cs"] = new(Wave2 + ": IdentityAccess service test", 1),
        ["AgentPlatform.LlmGateway.Tests/Integration/CostLedgerIntegrationFixture.cs"] = new(Wave2 + ": LlmGateway fixture", 1),
        ["AgentPlatform.LlmGateway.Tests/Integration/DatabaseRoutingIntegrationTests.cs"] = new(Wave2 + ": LlmGateway test", 1),
        ["AgentPlatform.LlmGateway.Tests/Integration/LlmKeysFixture.cs"] = new(Wave2 + ": LlmGateway fixture", 1),
        ["AgentPlatform.LlmGateway.Tests/Integration/LlmProviderSettingsMigrationTests.cs"] = new(Wave2 + ": LlmGateway test", 2),
        ["AgentPlatform.LlmGateway.Tests/Integration/PerProjectKeyPipelineTests.cs"] = new(Wave2 + ": LlmGateway test", 1),
        ["AgentPlatform.LlmGateway.Tests/Integration/ProviderKeyFollowUpIntegrationTests.cs"] = new(Wave2 + ": LlmGateway test", 1),
        ["AgentPlatform.LlmGateway.Tests/Integration/ProviderKeyStoreIntegrationTests.cs"] = new(Wave2 + ": LlmGateway test", 1),
        ["AgentPlatform.LlmGateway.Tests/Integration/UsageQueryIntegrationTests.cs"] = new(Wave2 + ": LlmGateway test", 1),
        ["AgentPlatform.LlmGateway.Tests/Integration/VaultRowGuardIntegrationTests.cs"] = new(Wave2 + ": LlmGateway test", 1),
        ["AgentPlatform.PlatformApi.Tests/Hosts/QueueTriggerRoutesHostTests.cs"] = new(Wave2 + ": trigger host test", 1),
        ["AgentPlatform.PlatformApi.Tests/Hosts/TriggerSeed.cs"] = new(Wave2 + ": trigger seed", 2),
        ["AgentPlatform.WebApiGateway.Tests/Integration/PagingHttpTests.cs"] = new(Wave2 + ": mass users for paging", 1),
        ["AgentPlatform.WebApiGateway.Tests/Integration/PrincipalKindHttpTests.cs"] = new(Wave2 + ": two service accounts", 1),
    };

    private const string TenancyTable = @"(?:(?:\[[^\]]+\]|[A-Za-z0-9_]+)\s*\.\s*)?\[?\s*tenancy\s*\]?\s*\.\s*\[?\s*(?:Tenants|Users|Roles|ServiceAccounts)\s*\]?(?![A-Za-z0-9_])";

    /// <summary>INSERT [INTO], MERGE [INTO] or SELECT ... INTO on a tenancy identity table, the name optionally database-qualified and bracketed with inner spaces.</summary>
    [GeneratedRegex(@"\b(?:insert\s+into|insert|merge\s+into|merge|into)\s+" + TenancyTable, RegexOptions.IgnoreCase)]
    private static partial Regex SqlInsert();

    /// <summary>EF style inserts: DbSet.Add, Set&lt;T&gt;().Add and .Add(new Tenant|User|ServiceAccount|Role...) (plain, Async or Range).</summary>
    [GeneratedRegex(@"\.\s*(?:Tenants|Users|ServiceAccounts|Roles)\s*\.\s*Add(?:Range)?(?:Async)?\s*\(|Set\s*<\s*(?:Tenant|User|ServiceAccount|Role)\w*\s*>\s*\(\s*\)\s*\.\s*Add\w*\s*\(|\.\s*Add(?:Async)?\s*\(\s*new\s+(?:Tenant|User|ServiceAccount|Role)(?:Record|Entity)?\s*[({]", RegexOptions.IgnoreCase)]
    private static partial Regex EfInsert();

    /// <summary>Block comments, and line comments that start a line or follow whitespace (so a URL such as http:// inside a string is not mistaken for one).</summary>
    [GeneratedRegex(@"/\*.*?\*/|(?<=^|\s)(?://|--)[^\r\n]*", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex Comments();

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

    /// <summary>Counts the forbidden insert patterns in a file's text after stripping comments.</summary>
    /// <param name="text">The file text.</param>
    /// <returns>The number of SQL and EF insert matches.</returns>
    /// <remarks>Steps: 1. Remove block and line comments. 2. Count SQL matches plus EF matches.</remarks>
    private static int CountInserts(string text)
    {
        var code = Comments().Replace(text, " ");
        return SqlInsert().Matches(code).Count + EfInsert().Matches(code).Count;
    }

    /// <summary>Lists the files under tests/ that contain a forbidden insert, with their insert counts, as paths relative to tests/ with forward slashes.</summary>
    /// <returns>The offending files and counts, sorted by path.</returns>
    /// <remarks>Steps: walk tests/ for .cs and .sql files; skip bin, obj, tests/Shared and this file; keep files whose comment-stripped text has at least one match.</remarks>
    private static SortedDictionary<string, int> FilesWithInserts()
    {
        var tests = Path.Combine(FindRoot(), "tests");
        var sep = Path.DirectorySeparatorChar;
        var hits = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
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

            var count = CountInserts(File.ReadAllText(file));
            if (count > 0)
            {
                hits[relative] = count;
            }
        }

        return hits;
    }

    /// <summary>No test file outside the exemption list inserts a tenant, user, role or service account.</summary>
    [Fact]
    public void NoTestInsertsTenantsUsersRolesOrServiceAccounts_OutsideTheExemptionList()
    {
        var offenders = FilesWithInserts().Keys.Where(f => !Exemptions.ContainsKey(f)).ToList();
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
        var hits = FilesWithInserts().Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stale = Exemptions.Keys.Where(k => File.Exists(Path.Combine(FindRoot(), "tests", k)) && !hits.Contains(k)).ToList();
        Assert.True(stale.Count == 0, "These files no longer insert tenants, users, roles or service accounts; remove their exemptions:\n" + string.Join("\n", stale));
    }

    /// <summary>Every exempt file holds exactly its stored number of inserts: a file that adds one more fails, and one that removed some must lower its number.</summary>
    [Fact]
    public void EveryExemption_InsertCountMatchesTheStoredCount()
    {
        var actual = FilesWithInserts();
        var wrong = Exemptions.Where(e => actual.TryGetValue(e.Key, out var n) && n != e.Value.Inserts).Select(e => $"{e.Key}: stored {e.Value.Inserts}, found {actual[e.Key]}").ToList();
        Assert.True(wrong.Count == 0, "Exempt files may not add inserts (and must lower their stored count when they remove some):\n" + string.Join("\n", wrong));
    }

    /// <summary>Proves the patterns catch each insert form and ignore comments and look-alike tables.</summary>
    /// <param name="text">A code fragment.</param>
    /// <param name="expected">The number of forbidden inserts the fragment holds.</param>
    [Theory]
    [InlineData("INSERT INTO tenancy.Users (a) VALUES (1)", 1)]
    [InlineData("insert into [tenancy].[Roles] (Name)", 1)]
    [InlineData("INSERT [ tenancy ] . [ Tenants ] (a)", 1)]
    [InlineData("MERGE tenancy.Users AS t USING x", 1)]
    [InlineData("MERGE INTO tenancy.ServiceAccounts AS t", 1)]
    [InlineData("SELECT a INTO tenancy.Tenants FROM b", 1)]
    [InlineData("INSERT INTO AgentPlatformOwnerTest.tenancy.Users (a)", 1)]
    [InlineData("INSERT INTO [Db].[tenancy].[Users] (a)", 1)]
    [InlineData("db.Users.AddAsync(x)", 1)]
    [InlineData("ctx.Set<User>().Add(x)", 1)]
    [InlineData("list.Add(new TenantRecord { })", 1)]
    [InlineData("// INSERT INTO tenancy.Users", 0)]
    [InlineData("-- INSERT INTO tenancy.Users", 0)]
    [InlineData("/* INSERT INTO tenancy.Users */ var x = 1;", 0)]
    [InlineData("INSERT INTO tenancy.UserRoles (a)", 0)]
    [InlineData("INSERT INTO tenancy.TenantUserRoles (a)", 0)]
    [InlineData("var u = \"http://x\"; INSERT INTO tenancy.Users", 1)]
    public void Patterns_CatchEachInsertForm_AndIgnoreComments(string text, int expected) => Assert.Equal(expected, CountInserts(text));

    /// <summary>Every exemption carries a follow-up tag: the 16c chunk or a documented permanent reason.</summary>
    [Fact]
    public void EveryExemption_HasAFollowUpTag()
    {
        var bad = Exemptions.Where(e => !e.Value.Reason.StartsWith(Wave2, StringComparison.Ordinal) && !e.Value.Reason.StartsWith("permanent: ", StringComparison.Ordinal)).Select(e => e.Key).ToList();
        Assert.Empty(bad);
    }
}
