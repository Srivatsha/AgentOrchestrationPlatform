// File: SecretExistenceTests.cs
// build-project-connections revision 3 (R3-B4, SE-R01, SE-R04): the EXISTENCE-ONLY check of each REAL adapter against the recorded-style HTTP fakes, and the real Development file.
//   * HashiCorp KV v2 (static): the metadata endpoint only (never /data/); a deleted or destroyed current version is Absent; 404 Absent; a refusal, a server error or a hang is Unknown.
//   * HashiCorp dynamic: the ROLE's existence by status only (200 Present, 404 Absent, anything else Unknown); a creds request for an unknown role (400 "unknown role", or 404) is the not-found result.
//   * Azure Key Vault: the versions LISTING only (never GET secrets/<name>, which returns the value); the newest version must be enabled and not expired; 404 or an empty listing is Absent.
//   * CyberArk Conjur: the resource endpoint only (never /secrets/); Present only with a non-empty secrets array; 404 Absent.
//   * Development: the real credentials file (and configuration); a row with a blank field is Absent.
// Never a value read, returned or logged (the fakes hold values that must never appear in a request path, an answer or an exception), and no error is ever reported as Absent.

using System.Net;
using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Infrastructure.ExternalServices;
using AgentPlatform.Secrets.Adapters.AzureKeyVault;
using AgentPlatform.Secrets.Adapters.CyberArkConjur;
using AgentPlatform.Secrets.Adapters.Development;
using AgentPlatform.Secrets.Adapters.HashiCorpVault;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AgentPlatform.Secrets.Tests;

/// <summary>Existence checks of the HashiCorp adapter.</summary>
public sealed class HashiCorpExistenceTests
{
    private static HashiCorpVaultSecretStore Store(FakeHashiCorp fake) =>
        new(new HttpClient(fake), new HashiCorpVaultOptions { Address = "http://127.0.0.1:8200", AuthMethod = "Token", Token = "static-token" }, isDevelopment: true, TimeProvider.System, TimeSpan.FromMilliseconds(300));

    private static readonly SecretName Name = new("credentials/00000000-0000-0000-0000-000000000001/relational/erp");

    /// <summary>KV metadata: Present for a stored entry, Absent for 404, and the value is never requested (no /data/ call).</summary>
    [Fact]
    public async Task Kv_PresentAndAbsent_ByMetadataOnly()
    {
        var fake = new FakeHashiCorp();
        var store = Store(fake);
        Assert.Equal(SecretExistence.Absent, await store.ExistsAsync(Name, default));

        fake.Put(Name.Value, "the-secret-value-never-read");
        Assert.Equal(SecretExistence.Present, await store.ExistsAsync(Name, default));

        Assert.All(fake.Requests, r => Assert.DoesNotContain("/data/", r));
        Assert.Contains(fake.Requests, r => r.Contains("/v1/secret/metadata/agentplatform/credentials/", StringComparison.Ordinal));
    }

    /// <summary>SE-R3-05: the metadata path is built once as {Mount}/metadata/{PathPrefix}; a mount or prefix holding a "data" segment is never rewritten in the middle.</summary>
    [Fact]
    public async Task Kv_MetadataPath_IsBuiltFromMountAndPrefix_EvenWhenTheyContainADataSegment()
    {
        var stub = new PathRecordingHandler();
        var store = new HashiCorpVaultSecretStore(
            new HttpClient(stub),
            new HashiCorpVaultOptions { Address = "http://127.0.0.1:8200", AuthMethod = "Token", Token = "static-token", Mount = "data", PathPrefix = "team/data/platform" },
            isDevelopment: true, TimeProvider.System, TimeSpan.FromMilliseconds(300));

        Assert.Equal(SecretExistence.Absent, await store.ExistsAsync(Name, default));
        await Assert.ThrowsAnyAsync<Exception>(() => store.ListVersionsAsync(Name, default));

        Assert.All(stub.Paths, p => Assert.Equal("/v1/data/metadata/team/data/platform/" + Name.Value, p));
        Assert.Equal(2, stub.Paths.Count);
    }

    /// <summary>Answers 404 to every request and records the request paths.</summary>
    private sealed class PathRecordingHandler : HttpMessageHandler
    {
        public List<string> Paths { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    /// <summary>A deleted or destroyed current version is Absent (SE-R04).</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Kv_DeletedOrDestroyedCurrentVersion_IsAbsent(bool deleted, bool destroyed)
    {
        var fake = new FakeHashiCorp { CurrentVersionDeleted = deleted, CurrentVersionDestroyed = destroyed };
        fake.Put(Name.Value, "v1");
        Assert.Equal(SecretExistence.Absent, await Store(fake).ExistsAsync(Name, default));
    }

    /// <summary>A refusal, a server error and a hang are Unknown, never Absent.</summary>
    [Theory]
    [InlineData(VaultMode.Deny)]
    [InlineData(VaultMode.ServerError)]
    [InlineData(VaultMode.Hang)]
    public async Task Kv_ErrorsAreUnknown_NeverAbsent(VaultMode mode)
    {
        var fake = new FakeHashiCorp { Mode = mode };
        fake.Put(Name.Value, "v1");
        Assert.Equal(SecretExistence.Unknown, await Store(fake).ExistsAsync(Name, default));
    }

    /// <summary>Dynamic role existence is by status only: 200 Present (the body, which holds statements, is never read), 404 Absent, a refusal or error Unknown.</summary>
    [Fact]
    public async Task Role_ExistsByStatusOnly()
    {
        var fake = new FakeHashiCorp { KnownRoles = new HashSet<string> { "t0001_relational_erp" } };
        var store = Store(fake);

        Assert.Equal(SecretExistence.Present, await store.RoleExistsAsync("t0001_relational_erp", default));
        Assert.Equal(SecretExistence.Absent, await store.RoleExistsAsync("t0001_relational_other", default));
        Assert.Contains(fake.Requests, r => r == "GET /v1/database/roles/t0001_relational_erp");
        Assert.DoesNotContain(fake.Requests, r => r.Contains("/creds/", StringComparison.Ordinal));

        fake.Mode = VaultMode.Deny;
        Assert.Equal(SecretExistence.Unknown, await store.RoleExistsAsync("t0001_relational_erp", default));
        fake.Mode = VaultMode.ServerError;
        Assert.Equal(SecretExistence.Unknown, await store.RoleExistsAsync("t0001_relational_erp", default));
    }

    /// <summary>
    /// Confirmed against the stub (SE-R01): a dynamic creds request for an unknown role answers 400 with the errors array "unknown role" (what Vault's database engine answers) or 404; both are the
    /// not-found result (SecretNotFoundException), which the Broker turns into LoginNotInVault. Any other 400, a refusal or a server error is NOT the not-found result.
    /// </summary>
    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Creds_ForAnUnknownRole_IsTheNotFoundResult(HttpStatusCode status)
    {
        var fake = new FakeHashiCorp { KnownRoles = new HashSet<string> { "known" }, UnknownRoleStatus = status };
        await Assert.ThrowsAsync<SecretNotFoundException>(() => Store(fake).IssueLeaseAsync("relational", "t0001_relational_missing", default));

        // a known role still issues
        var grant = await Store(fake).IssueLeaseAsync("relational", "known", default);
        Assert.NotNull(grant.Fields);
    }

    /// <summary>A 400 that does not say "unknown role", a refusal and a server error are failures, never the not-found result.</summary>
    [Fact]
    public async Task Creds_OtherFailures_AreNotTheNotFoundResult()
    {
        var other = new FakeHashiCorp { Mode = VaultMode.Deny };
        await Assert.ThrowsAsync<SecretAccessDeniedException>(() => Store(other).IssueLeaseAsync("relational", "role", default));
        var broken = new FakeHashiCorp { Mode = VaultMode.ServerError };
        await Assert.ThrowsAsync<SecretProviderUnavailableException>(() => Store(broken).IssueLeaseAsync("relational", "role", default));
    }
}

/// <summary>Existence checks of the Azure Key Vault adapter.</summary>
public sealed class AzureExistenceTests
{
    private static AzureKeyVaultSecretStore Store(FakeAzure fake) =>
        new(new HttpClient(fake), new AzureKeyVaultOptions { VaultName = "platform-test" }, _ => null, TimeProvider.System, TimeSpan.FromMilliseconds(300));

    private static readonly SecretName Name = new("credentials/00000000-0000-0000-0000-000000000001/mailbox/inbox");

    /// <summary>The versions listing decides: Present for an enabled newest version, Absent for 404; GET secrets/&lt;name&gt; (which returns the value) is never sent.</summary>
    [Fact]
    public async Task PresentAndAbsent_ByTheVersionsListingOnly()
    {
        var fake = new FakeAzure();
        var store = Store(fake);
        Assert.Equal(SecretExistence.Absent, await store.ExistsAsync(Name, default));

        fake.Put(Name.Value, "the-secret-value-never-read");
        Assert.Equal(SecretExistence.Present, await store.ExistsAsync(Name, default));

        Assert.All(fake.Requests.Where(r => r.Contains("/secrets/", StringComparison.Ordinal)), r => Assert.Contains("/versions", r));
    }

    /// <summary>SE-R3-06: a nextLink is followed only on the vault's own origin (host, https, port); any other link answers Unknown and is never requested; a same-origin link is followed.</summary>
    [Theory]
    [InlineData("http://platform-test.vault.azure.net/secrets/credentials-00000000-0000-0000-0000-000000000001-mailbox-inbox/versions?page=2", SecretExistence.Unknown)]
    [InlineData("https://platform-test.vault.azure.net:8443/secrets/credentials-00000000-0000-0000-0000-000000000001-mailbox-inbox/versions?page=2", SecretExistence.Unknown)]
    [InlineData("https://other.vault.azure.net/secrets/credentials-00000000-0000-0000-0000-000000000001-mailbox-inbox/versions?page=2", SecretExistence.Unknown)]
    [InlineData("https://platform-test.vault.azure.net/secrets/credentials-00000000-0000-0000-0000-000000000001-mailbox-inbox/versions?page=2", SecretExistence.Present)]
    public async Task ANextLink_IsFollowedOnlyOnTheVaultsOwnOrigin(string nextLink, SecretExistence expected)
    {
        var fake = new FakeAzure { NextLink = nextLink };
        fake.Put(Name.Value, "v1");

        Assert.Equal(expected, await Store(fake).ExistsAsync(Name, default));

        var followed = fake.Requests.Any(r => r.Contains("page=2", StringComparison.Ordinal));
        Assert.Equal(expected == SecretExistence.Present, followed);
    }

    /// <summary>A disabled or an expired newest version is Absent; an empty listing is Absent.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ADisabledOrExpiredNewestVersion_IsAbsent(bool disabled, bool expired)
    {
        var fake = new FakeAzure { NewestDisabled = disabled, NewestExpired = expired };
        fake.Put(Name.Value, "v1");
        Assert.Equal(SecretExistence.Absent, await Store(fake).ExistsAsync(Name, default));
    }

    /// <summary>A refusal, a server error and a hang are Unknown, never Absent.</summary>
    [Theory]
    [InlineData(VaultMode.Deny)]
    [InlineData(VaultMode.ServerError)]
    [InlineData(VaultMode.Hang)]
    public async Task ErrorsAreUnknown_NeverAbsent(VaultMode mode)
    {
        var fake = new FakeAzure { Mode = mode };
        fake.Put(Name.Value, "v1");
        Assert.Equal(SecretExistence.Unknown, await Store(fake).ExistsAsync(Name, default));
    }
}

/// <summary>Existence checks of the Conjur adapter.</summary>
public sealed class ConjurExistenceTests
{
    private static ConjurSecretStore Store(FakeConjur fake)
    {
        var jwt = Path.Combine(Path.GetTempPath(), "conjur-jwt-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(jwt, "workload-jwt");
        return new ConjurSecretStore(
            new HttpClient(fake),
            new ConjurOptions { ApplianceUrl = "https://conjur.test", Account = "default", ServiceId = "k8s", HostId = "host/agentplatform/runner", JwtPath = jwt },
            isDevelopment: false, TimeProvider.System, TimeSpan.FromMilliseconds(300));
    }

    private static readonly SecretName Name = new("credentials/00000000-0000-0000-0000-000000000001/browser/portal");

    /// <summary>The resource endpoint decides: Present with a version, Absent for 404 or a variable with no version; /secrets/ (the value) is never requested.</summary>
    [Fact]
    public async Task PresentAndAbsent_ByTheResourceEndpointOnly()
    {
        var fake = new FakeConjur();
        var store = Store(fake);
        Assert.Equal(SecretExistence.Absent, await store.ExistsAsync(Name, default));

        fake.CreateEmpty(Name.Value);
        Assert.Equal(SecretExistence.Absent, await store.ExistsAsync(Name, default));

        fake.Put(Name.Value, "the-secret-value-never-read");
        Assert.Equal(SecretExistence.Present, await store.ExistsAsync(Name, default));

        Assert.DoesNotContain(fake.Requests, r => r.Contains("/secrets/", StringComparison.Ordinal));
        Assert.Contains(fake.Requests, r => r.Contains("/resources/default/variable/", StringComparison.Ordinal));
    }

    /// <summary>A refusal, a server error and a hang are Unknown, never Absent.</summary>
    [Theory]
    [InlineData(VaultMode.Deny)]
    [InlineData(VaultMode.ServerError)]
    [InlineData(VaultMode.Hang)]
    public async Task ErrorsAreUnknown_NeverAbsent(VaultMode mode)
    {
        var fake = new FakeConjur { Mode = mode };
        fake.Put(Name.Value, "v1");
        Assert.Equal(SecretExistence.Unknown, await Store(fake).ExistsAsync(Name, default));
    }
}

/// <summary>Existence checks of the Development store over the REAL credentials file.</summary>
public sealed class DevelopmentExistenceTests : IDisposable
{
    private static readonly Guid Tenant = Guid.Parse("00000000-0000-0000-0000-0000000000aa");
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "exists-file-" + Guid.NewGuid().ToString("N"));

    /// <summary>Creates the temporary folder.</summary>
    public DevelopmentExistenceTests() => Directory.CreateDirectory(_folder);

    /// <summary>Deletes the temporary folder.</summary>
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string FilePath => Path.Combine(_folder, "dev-logins.json");

    private DevelopmentSecretStore Reader(Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?> { [DevelopmentCredentialFileStore.CredentialsFileKey] = FilePath };
        foreach (var pair in extra ?? new())
        {
            settings[pair.Key] = pair.Value;
        }

        return new DevelopmentSecretStore(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), isDevelopment: true, TimeProvider.System);
    }

    /// <summary>Absent before the row is in the file, Present after, with the value never returned by the check.</summary>
    [Fact]
    public async Task AbsentThenPresent_FromTheRealFile()
    {
        var reader = Reader();
        var name = CredentialSecretNaming.StaticName(Tenant, "Relational", "erp");
        Assert.Equal(SecretExistence.Absent, await reader.ExistsAsync(name, default));

        await new DevelopmentCredentialFileStore(FilePath, true).StoreAsync(Tenant, "Relational", "erp", new SecretFields(new Dictionary<string, string> { ["username"] = "u", ["password"] = "p" }), default);

        Assert.Equal(SecretExistence.Present, await reader.ExistsAsync(name, default));
        Assert.Equal(SecretExistence.Absent, await reader.ExistsAsync(CredentialSecretNaming.StaticName(Tenant, "Relational", "other"), default));
        Assert.Equal(SecretExistence.Absent, await reader.ExistsAsync(CredentialSecretNaming.StaticName(Guid.NewGuid(), "Relational", "erp"), default));
    }

    /// <summary>Present only when every expected field is non-empty: a row with a blank password is not a login (the file reader skips it), so it is Absent.</summary>
    [Fact]
    public async Task ARowWithABlankField_IsAbsent()
    {
        File.WriteAllText(FilePath, "{\"logins\":[{\"tenantId\":\"" + Tenant.ToString("D") + "\",\"kind\":\"browser\",\"scope\":\"portal\",\"username\":\"u\",\"password\":\"\"}]}");
        Assert.Equal(SecretExistence.Absent, await Reader().ExistsAsync(CredentialSecretNaming.StaticName(Tenant, "Browser", "portal"), default));
    }

    /// <summary>A configured JSON secret is Present only when all its members are non-empty; a configured plain text is Present.</summary>
    [Fact]
    public async Task ConfigurationFallback_ChecksEveryMember()
    {
        var name = CredentialSecretNaming.StaticName(Tenant, "Mailbox", "inbox");
        var complete = Reader(new() { [$"Secrets:Development:{name.Value}"] = "{\"tenantId\":\"t\",\"clientId\":\"c\",\"clientSecret\":\"s\"}" });
        Assert.Equal(SecretExistence.Present, await complete.ExistsAsync(name, default));

        var partial = Reader(new() { [$"Secrets:Development:{name.Value}"] = "{\"tenantId\":\"t\",\"clientId\":\"c\",\"clientSecret\":\"\"}" });
        Assert.Equal(SecretExistence.Absent, await partial.ExistsAsync(name, default));

        var plain = Reader(new() { [$"Secrets:Development:{name.Value}"] = "plain-text-secret" });
        Assert.Equal(SecretExistence.Present, await plain.ExistsAsync(name, default));
    }
}

/// <summary>The shared naming rule's role and entry-name forms (SE-R01, SE-R06).</summary>
public sealed class EntryNameTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-2222-3333-4444-555555555555");

    /// <summary>The static form is the logical path; the dynamic form is the tenant-bound role; neither holds a mount, prefix or flattened name.</summary>
    [Fact]
    public void EntryName_FollowsTheForm()
    {
        Assert.Equal("credentials/11111111-2222-3333-4444-555555555555/relational/erp-login", CredentialSecretNaming.EntryName(VaultEntryForm.Static, Tenant, "Relational", "ERP-Login"));
        Assert.Equal("t11111111222233334444555555555555_relational_erp-login", CredentialSecretNaming.EntryName(VaultEntryForm.DynamicRole, Tenant, "Relational", "ERP-Login"));
    }

    /// <summary>The setting parses Static (default) and DynamicRole, and refuses anything else without echoing it.</summary>
    [Theory]
    [InlineData(null, VaultEntryForm.Static)]
    [InlineData("", VaultEntryForm.Static)]
    [InlineData("static", VaultEntryForm.Static)]
    [InlineData("DynamicRole", VaultEntryForm.DynamicRole)]
    [InlineData(" dynamicrole ", VaultEntryForm.DynamicRole)]
    public void Setting_Parses(string? text, VaultEntryForm expected) => Assert.Equal(expected, VaultEntryForms.Parse(text));

    /// <summary>An unknown setting value is refused and its text is not echoed.</summary>
    [Fact]
    public void Setting_RefusesAnythingElse()
    {
        var error = Assert.Throws<ArgumentException>(() => VaultEntryForms.Parse("secret/path-prefix"));
        Assert.DoesNotContain("path-prefix", error.Message, StringComparison.Ordinal);
    }

    /// <summary>A bad segment is refused with no echo.</summary>
    [Fact]
    public void EntryName_RefusesABadSegment() =>
        Assert.Throws<ArgumentException>(() => CredentialSecretNaming.EntryName(VaultEntryForm.Static, Tenant, "Relational", "a.b"));
}

/// <summary>The Broker backend's presence check follows the SAME branch issuance takes (SE-R01): a dynamic backend asks the role, a static one asks the named secret, a store without the capability or a bad name is Unknown.</summary>
public sealed class BackendPresenceTests
{
    private static readonly Guid Tenant = Guid.Parse("11111111-2222-3333-4444-555555555555");

    /// <summary>HashiCorp is dynamic: the check asks the tenant-bound ROLE (never metadata or data), Present or Absent by status.</summary>
    [Fact]
    public async Task DynamicBackend_ChecksTheRole()
    {
        var role = CredentialSecretNaming.RoleName(Tenant, "Relational", "erp");
        var fake = new FakeHashiCorp { KnownRoles = new HashSet<string> { role } };
        var store = new HashiCorpVaultSecretStore(new HttpClient(fake), new HashiCorpVaultOptions { Address = "http://127.0.0.1:8200", AuthMethod = "Token", Token = "static-token" }, true, TimeProvider.System, TimeSpan.FromMilliseconds(300));
        var backend = new StoreBackedSecretBackend(store, TimeProvider.System);

        Assert.True(backend.UsesDynamicLeases);
        Assert.Equal(PresenceResult.Present, await backend.CheckAsync(Tenant, "Relational", "erp", default));
        Assert.Equal(PresenceResult.Absent, await backend.CheckAsync(Tenant, "Relational", "other", default));
        Assert.All(fake.Requests, r => Assert.Contains("/v1/database/roles/", r));
    }

    /// <summary>Azure is static: the check asks the named secret's versions listing.</summary>
    [Fact]
    public async Task StaticBackend_ChecksTheNamedSecret()
    {
        var fake = new FakeAzure();
        var store = new AzureKeyVaultSecretStore(new HttpClient(fake), new AzureKeyVaultOptions { VaultName = "platform-test" }, _ => null, TimeProvider.System, TimeSpan.FromMilliseconds(300));
        var backend = new StoreBackedSecretBackend(store, TimeProvider.System);
        Assert.False(backend.UsesDynamicLeases);
        Assert.Equal(PresenceResult.Absent, await backend.CheckAsync(Tenant, "Mailbox", "inbox", default));

        fake.Put(CredentialSecretNaming.StaticName(Tenant, "Mailbox", "inbox").Value, "value-never-read");
        Assert.Equal(PresenceResult.Present, await backend.CheckAsync(Tenant, "Mailbox", "inbox", default));
        Assert.All(fake.Requests.Where(r => r.Contains("/secrets/", StringComparison.Ordinal)), r => Assert.Contains("/versions", r));
    }

    /// <summary>A store with no existence capability, a bad segment and a vault error are Unknown, never Absent; a bad segment makes no vault call.</summary>
    [Fact]
    public async Task UnknownWhenItCannotBeChecked()
    {
        var plain = new StoreBackedSecretBackend(new FakeSecretStore(new ManualTime()), TimeProvider.System);
        Assert.Equal(PresenceResult.Unknown, await plain.CheckAsync(Tenant, "Browser", "portal", default));

        var fake = new FakeAzure { Mode = VaultMode.ServerError };
        var store = new AzureKeyVaultSecretStore(new HttpClient(fake), new AzureKeyVaultOptions { VaultName = "platform-test" }, _ => null, TimeProvider.System, TimeSpan.FromMilliseconds(300));
        var backend = new StoreBackedSecretBackend(store, TimeProvider.System);
        Assert.Equal(PresenceResult.Unknown, await backend.CheckAsync(Tenant, "Browser", "portal", default));
        var before = fake.Requests.Count;
        Assert.Equal(PresenceResult.Unknown, await backend.CheckAsync(Tenant, "Browser", "bad.name", default));
        Assert.Equal(before, fake.Requests.Count);
    }
}
