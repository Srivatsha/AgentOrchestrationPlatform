// File: HeldTenants.cs
// The held-tenant helper of the Gateway tests that need a WHOLE tenant to themselves (queue step 16, Gateway wave 2, owner 2026-11-29): tests that count a tenant's agents, tools,
// approvals or audit events, change personas or settings, or need a user in every persona plus a member who holds none. It takes the cross-process locks of TestTenantHold (Test
// Settings, and Test Isolation as "the other tenant" when asked; always Settings first, released in the opposite order), strips the persona grants, grants each of the six
// persona labels ("Admin", "Project Owner", "Author", "Approver", "Viewer" and the persona-less "None") to a fixed Test Settings user, and hands the tenants out as the same
// PersonaTenant objects the other Gateway tests use, so a migrated test changes only the line that built its throwaway tenant. Nothing is inserted into tenancy.Tenants,
// tenancy.Users or tenancy.ServiceAccounts; the lock's reset restores every grant when the test ends. xunit never calls IAsyncDisposable on a test class, so a test class
// holds one in InitializeAsync/DisposeAsync (IAsyncLifetime), and a test method that holds it uses `await using`.
// What a held tenant is NOT: it is not empty. Published agents, tools, definitions and connections are immutable (a guard trigger refuses their delete) and stay behind with their
// "tst-" names, and so do projects such rows pin; the hold deletes everything it can (drafts, limit rows, credential scopes and vault checks, intakes, jobs) at acquire and release, hands
// out the audit time floor (AuditSince, AuditFromQuery) because the audit trail is append-only, and offers ListAllAsync to read every page of a list. Tests therefore look for
// their own rows by id or unique name, and compare counts before and after.

using System.Text.Json;
using System.Net.Http.Json;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>An exclusive hold on Test Settings (and optionally Test Isolation) with persona users arranged; see this file's header.</summary>
public sealed class HeldTenants : IAsyncDisposable
{
    private readonly TestTenantHold _hold;
    private readonly Queue<Guid> _spareSettingsUsers = new(new[] { FixedTestData.Users.SettingsMakerChecker, FixedTestData.Users.SettingsOperator });

    private HeldTenants(TestTenantHold hold, PersonaTenant tenant, PersonaTenant? other, DateTime auditSince)
    {
        _hold = hold;
        AuditSince = auditSince;
        Tenant = tenant;
        Other = other;
    }

    /// <summary>
    /// The database's UTC clock when the hold was taken. Audit events are append-only and survive the hold, so a test that reads the audit rows of a held tenant adds
    /// <c>OccurredAtUtc &gt;= AuditSince</c> to see only what its own requests wrote (nothing else writes to a held tenant meanwhile).
    /// </summary>
    public DateTime AuditSince { get; }

    /// <summary>
    /// The audit export filter <c>from=</c> for the time the hold was taken (URL-escaped, without a leading separator). The held tenants keep a long append-only audit trail, and an unfiltered export
    /// or list of all of it outlasts the request, so a test that needs "the export route" narrows it to what its own requests wrote.
    /// </summary>
    public string AuditFromQuery => "from=" + Uri.EscapeDataString(DateTime.SpecifyKind(AuditSince, DateTimeKind.Utc).ToString("o"));

    /// <summary>The held Test Settings tenant with one user per persona label ("Admin", "Project Owner", "Author", "Approver", "Viewer", "None").</summary>
    public PersonaTenant Tenant { get; }

    /// <summary>The held Test Isolation tenant as "the other tenant" ("Admin", "Author", "Project Owner" and "Approver" labels; "Approver" is the Author user, who also holds the Approver persona there), or null when it was not asked for.</summary>
    public PersonaTenant? Other { get; }

    /// <summary>Takes the locks, arranges the persona users and builds the persona tenants.</summary>
    /// <param name="withOther">True to hold Test Isolation too, as a second tenant whose rows the test may write.</param>
    /// <returns>The held tenants; dispose it (await using, or in DisposeAsync of the class) at the end of the test.</returns>
    /// <remarks>
    /// Steps: 1. Take the hold (Settings, then Isolation when asked; the persona grants are stripped and workflow, run and approval rows are purged).
    /// 2. Grant the six labels to the fixed Settings users (the persona-less "None" member gets no grant). 3. When Isolation is held, grant it Admin, Author and Project Owner.
    /// 4. A failure after the locks were taken releases them again.
    /// </remarks>
    public static async Task<HeldTenants> AcquireAsync(bool withOther = false)
    {
        await FixedTestData.EnsureAsync();
        var hold = await TestTenantHold.AcquireAsync(withOther);
        try
        {
            var users = new Dictionary<string, Guid>
            {
                ["Admin"] = FixedTestData.Users.SettingsAdmin,
                ["Project Owner"] = FixedTestData.Users.SettingsProjectOwner,
                ["Author"] = FixedTestData.Users.SettingsAuthor,
                ["Approver"] = FixedTestData.Users.SettingsApprover,
                ["Viewer"] = FixedTestData.Users.SettingsViewer,
                [PersonaTenant.None] = FixedTestData.Users.SettingsNoAccess,
            };
            await using var connection = new SqlConnection(TestSupport.ConnectionString);
            await connection.OpenAsync();
            foreach (var persona in PersonaTenant.Personas)
            {
                await TestTenantHold.GrantAsync(connection, FixedTestData.TestSettings, users[persona], persona);
            }

            PersonaTenant? other = null;
            if (withOther)
            {
                var otherUsers = new Dictionary<string, Guid>
                {
                    ["Admin"] = FixedTestData.Users.IsolationAdmin,
                    ["Author"] = FixedTestData.Users.IsolationAuthor,
                    ["Project Owner"] = FixedTestData.Users.IsolationProjectOwner,
                };
                foreach (var (persona, userId) in otherUsers)
                {
                    await TestTenantHold.GrantAsync(connection, FixedTestData.TestIsolation, userId, persona);
                }

                // The other tenant has only three fixed users, so its "Approver" is the Author user, who is also given the Approver persona (a different person from its Admin and Project Owner).
                await TestTenantHold.GrantAsync(connection, FixedTestData.TestIsolation, FixedTestData.Users.IsolationAuthor, "Approver");
                otherUsers["Approver"] = FixedTestData.Users.IsolationAuthor;

                other = PersonaTenant.ForUsers(FixedTestData.TestIsolation, otherUsers);
            }

            await CleanDraftCatalogAsync(FixedTestData.TestSettings);
            if (withOther)
            {
                await CleanDraftCatalogAsync(FixedTestData.TestIsolation);
            }

            DateTime since;
            await using (var clock = connection.CreateCommand())
            {
                clock.CommandText = "SELECT SYSUTCDATETIME();";
                since = (DateTime)(await clock.ExecuteScalarAsync())!;
            }

            return new HeldTenants(hold, PersonaTenant.ForUsers(FixedTestData.TestSettings, users), other, since);
        }
        catch
        {
            await hold.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Reads every page of a paged list route (<c>{ items, totalCount, page, pageSize }</c>) and returns all the items as one JSON array. The held tenants keep the published agents, tools
    /// and connections earlier tests could not delete, so a test that looks for its own row cannot rely on it being on the first page.
    /// </summary>
    /// <param name="client">An authenticated client.</param>
    /// <param name="url">The list route, with or without a query string (page and pageSize are appended).</param>
    /// <returns>A JSON array holding the items of every page, in the route's order.</returns>
    /// <remarks>Steps: 1. Request page 1, 2, ... with pageSize 100. 2. Collect each page's items. 3. Stop when the collected count reaches totalCount or a page is empty.</remarks>
    public static async Task<JsonElement> ListAllAsync(HttpClient client, string url)
    {
        var items = new List<JsonElement>();
        var separator = url.Contains('?') ? "&" : "?";
        for (var page = 1; ; page++)
        {
            var response = await client.GetAsync($"{url}{separator}page={page}&pageSize=100");
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            var pageItems = body.GetProperty("items").EnumerateArray().Select(e => e.Clone()).ToList();
            items.AddRange(pageItems);
            if (pageItems.Count == 0 || items.Count >= body.GetProperty("totalCount").GetInt32())
            {
                return JsonSerializer.SerializeToElement(items);
            }
        }
    }

    private readonly Dictionary<string, Guid> _secondUsers = new();

    /// <summary>
    /// Returns a second user holding <paramref name="personaName"/> in the held Test Settings tenant (a different person from the one <see cref="Tenant"/> lists for that persona): the fixed
    /// Maker+Checker user, granted the persona on the first call. The same user comes back on every later call for that persona, so a helper that needs "a second Admin" can ask each time.
    /// </summary>
    /// <param name="personaName">The persona to hold.</param>
    /// <returns>The user id.</returns>
    /// <remarks>Steps: 1. Return the cached user for the persona when there is one. 2. Otherwise take the next spare user, grant the persona, and cache it.</remarks>
    public async Task<Guid> SecondAsync(string personaName)
    {
        if (_secondUsers.TryGetValue(personaName, out var known))
        {
            return known;
        }

        var userId = await SpareUserAsync(personaName);
        _secondUsers[personaName] = userId;
        return userId;
    }

    /// <summary>Gives the next spare fixed Test Settings user a persona (or none), for a test that needs a second Admin or a second member of the held tenant.</summary>
    /// <param name="personaName">The persona to grant, or null for a plain member.</param>
    /// <returns>The user id.</returns>
    /// <exception cref="InvalidOperationException">Both spare users are already used by this hold.</exception>
    /// <remarks>Steps: 1. Take the next spare user (the fixed Maker+Checker, then the fixed Operator, both stripped by the hold). 2. Grant the persona when one is named.</remarks>
    public async Task<Guid> SpareUserAsync(string? personaName)
    {
        if (!_spareSettingsUsers.TryDequeue(out var userId))
        {
            throw new InvalidOperationException("Both spare Test Settings users are in use.");
        }

        if (personaName is not null)
        {
            await using var connection = new SqlConnection(TestSupport.ConnectionString);
            await connection.OpenAsync();
            await TestTenantHold.GrantAsync(connection, FixedTestData.TestSettings, userId, personaName);
        }

        return userId;
    }

    /// <summary>Releases the hold: removes the draft agents and tools the test left, purges the other rows and resets the tenants (which also removes every persona grant the test made).</summary>
    /// <returns>A task that completes when the locks are released.</returns>
    /// <remarks>Steps: 1. Remove the draft-only agents and tools of each held tenant (published ones are immutable and keep their "tst-" names). 2. Release the hold.</remarks>
    public async ValueTask DisposeAsync()
    {
        try
        {
            await CleanDraftCatalogAsync(FixedTestData.TestSettings);
            if (Other is not null)
            {
                await CleanDraftCatalogAsync(FixedTestData.TestIsolation);
            }
        }
        finally
        {
            await _hold.DisposeAsync();
        }
    }

    private static readonly string[] DraftCatalogStatements =
    {
        "DELETE p FROM connectors.RelationalQueryTestPayloads p WHERE p.TenantId = @T;",
        "DELETE FROM connectors.RelationalIntrospectionJobs WHERE TenantId = @T;",
        "DELETE FROM connectors.SpecImportJobs WHERE TenantId = @T;",
        "DELETE FROM connectors.ConnectionTests WHERE TenantId = @T;",
        "DELETE FROM security.CredentialPresenceChecks WHERE TenantId = @T;",
        "DELETE FROM security.TenantCredentialScopes WHERE TenantId = @T;",
        "DELETE FROM intake.Intakes WHERE TenantId = @T;",
        "DELETE c FROM agents.AgentVersionCapabilities c JOIN agents.AgentVersions v ON v.AgentVersionId = c.AgentVersionId JOIN agents.Agents a ON a.AgentId = v.AgentId WHERE a.TenantId = @T AND NOT EXISTS (SELECT 1 FROM agents.AgentVersions p WHERE p.AgentId = a.AgentId AND p.Status <> N'Draft');",
        "DELETE l FROM agents.AgentVersionTools l JOIN agents.AgentVersions v ON v.AgentVersionId = l.AgentVersionId JOIN agents.Agents a ON a.AgentId = v.AgentId WHERE a.TenantId = @T AND NOT EXISTS (SELECT 1 FROM agents.AgentVersions p WHERE p.AgentId = a.AgentId AND p.Status <> N'Draft');",
        "DELETE v FROM agents.AgentVersions v JOIN agents.Agents a ON a.AgentId = v.AgentId WHERE a.TenantId = @T AND NOT EXISTS (SELECT 1 FROM agents.AgentVersions p WHERE p.AgentId = a.AgentId AND p.Status <> N'Draft');",
        "DELETE t FROM agents.AgentTemplateTools t JOIN agents.Agents a ON a.AgentId = t.AgentId WHERE a.TenantId = @T AND NOT EXISTS (SELECT 1 FROM agents.AgentVersions p WHERE p.AgentId = a.AgentId);",
        "DELETE a FROM agents.Agents a WHERE a.TenantId = @T AND NOT EXISTS (SELECT 1 FROM agents.AgentVersions p WHERE p.AgentId = a.AgentId);",
        "DELETE t FROM agents.AgentTemplateTools t JOIN agents.Tools x ON x.ToolId = t.ToolId WHERE x.TenantId = @T AND NOT EXISTS (SELECT 1 FROM agents.ToolVersions p WHERE p.ToolId = x.ToolId AND p.Status <> N'Draft');",
        "DELETE v FROM agents.ToolVersions v JOIN agents.Tools x ON x.ToolId = v.ToolId WHERE x.TenantId = @T AND NOT EXISTS (SELECT 1 FROM agents.ToolVersions p WHERE p.ToolId = x.ToolId AND p.Status <> N'Draft');",
        "DELETE x FROM agents.Tools x WHERE x.TenantId = @T AND NOT EXISTS (SELECT 1 FROM agents.ToolVersions p WHERE p.ToolId = x.ToolId);",
    };

    /// <summary>Deletes the limit rows (connection test requests, import and relational jobs, credential scopes and vault checks, e-mail intakes) and the agents and tools of a held tenant that have no published version (drafts a test created), one statement at a time.</summary>
    /// <param name="tenantId">A tenant this hold owns (Test Settings or Test Isolation).</param>
    /// <returns>A task that completes when every statement ran or was refused.</returns>
    /// <remarks>
    /// Steps: 1. Delete the draft agent versions, their tool pins and template links, then the agents that have no version left. 2. Delete the draft tool versions and the tools
    /// that have no version left. 3. A refusal (a pin from a published agent, a guard trigger) is traced and ignored: the row stays for the cleanup script (names start with "tst-").
    /// </remarks>
    public static async Task CleanDraftCatalogAsync(Guid tenantId)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        foreach (var statement in DraftCatalogStatements)
        {
            try
            {
                await using var command = connection.CreateCommand();
                command.CommandText = statement;
                command.CommandTimeout = 120;
                command.Parameters.AddWithValue("@T", tenantId);
                await command.ExecuteNonQueryAsync();
            }
            catch (SqlException ex)
            {
                System.Diagnostics.Trace.TraceWarning($"Held-tenant draft catalog cleanup refused (SQL error {ex.Number}): {ex.Message}");
            }
        }
    }
}
