// File: DevelopmentCredentialFileTests.cs
// build-browser-connection-wizard A5: the shared name rule (CredentialSecretNaming) and the Development credentials file (DevelopmentCredentialFileStore writes it, DevelopmentSecretStore reads it)
// against a REAL file in a temporary folder. Proven here: the single name rule (CC-F10 included, no echo of the text); the write-only writer refuses to be constructed outside Development;
// atomic upsert (replace a row, keep other rows including apiKey rows and hand-made ones, never destroy a file it cannot parse); concurrent writers lose no row; a login written after the
// reader was built is served on the next read with no restart, even when the rewrite has the same size and falls within the same clock tick window; a BOM-prefixed file written by the
// PowerShell helper reads; the file's configuration key is never served as a secret; nothing in an exception message holds a username, password or path.

using System.Text.Json.Nodes;
using AgentPlatform.Secrets.Adapters.Development;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using Microsoft.Extensions.Configuration;

namespace AgentPlatform.Secrets.Tests;

/// <summary>Tests of the credential name rule and the Development credentials file.</summary>
public sealed class DevelopmentCredentialFileTests : IDisposable
{
    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "cred-file-" + Guid.NewGuid().ToString("N"));

    /// <summary>Creates the temporary folder.</summary>
    public DevelopmentCredentialFileTests()
    {
        Directory.CreateDirectory(_folder);
    }

    /// <summary>Deletes the temporary folder.</summary>
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string FilePath => Path.Combine(_folder, "dev-logins.json");

    private static SecretFields Login(string user, string password) =>
        new(new Dictionary<string, string> { ["username"] = user, ["password"] = password });

    private DevelopmentSecretStore Reader(Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?> { [DevelopmentCredentialFileStore.CredentialsFileKey] = FilePath };
        foreach (var pair in extra ?? new())
        {
            settings[pair.Key] = pair.Value;
        }

        return new DevelopmentSecretStore(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), isDevelopment: true, TimeProvider.System);
    }

    /// <summary>The name is credentials/&lt;tenant&gt;/&lt;target&gt;/&lt;scope&gt;, lower-cased, from the one shared function.</summary>
    [Fact]
    public void StaticName_IsLowerCasedAndTenantBound()
    {
        Assert.Equal($"credentials/{Tenant:D}/browser/portal-login", CredentialSecretNaming.StaticName(Tenant, "Browser", "Portal-Login").Value);
    }

    /// <summary>CC-F10 and the segment rule: characters that fold onto ASCII, separators, dots, underscores, empty, long and edge hyphens are refused, and the message never echoes the text.</summary>
    [Theory]
    [InlineData("K")] // the Kelvin sign lower-cases to k
    [InlineData("a/b")]
    [InlineData("a.b")]
    [InlineData("a_b")]
    [InlineData("")]
    [InlineData("-a")]
    [InlineData("a-")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")] // 41 characters
    public void Segment_RefusesWhatBreaksTheRule_WithoutEchoing(string value)
    {
        var error = Assert.Throws<ArgumentException>(() => CredentialSecretNaming.Segment(value));
        Assert.DoesNotContain(value.Length > 1 ? value : "\u0001never", error.Message, StringComparison.Ordinal);
        Assert.False(CredentialSecretNaming.IsValidSegment(value));
    }

    /// <summary>The writer is Development only and needs a file path; neither message holds the path.</summary>
    [Fact]
    public void Writer_RefusesOutsideDevelopmentAndWithoutAPath()
    {
        var outside = Assert.Throws<SecretConfigurationException>(() => new DevelopmentCredentialFileStore(FilePath, isDevelopment: false));
        Assert.DoesNotContain(_folder, outside.Message, StringComparison.Ordinal);
        Assert.Throws<SecretConfigurationException>(() => new DevelopmentCredentialFileStore("  ", isDevelopment: true));
        Assert.Throws<SecretConfigurationException>(() => new DevelopmentSecretStore(new ConfigurationBuilder().Build(), isDevelopment: false, TimeProvider.System));
    }

    /// <summary>A stored login is a row of the dev-logins format; the reader serves it as {"username","password"} under the shared name.</summary>
    [Fact]
    public async Task StoredLogin_IsReadByNameFromTheSharedFile()
    {
        var writer = new DevelopmentCredentialFileStore(FilePath, isDevelopment: true);
        await writer.StoreAsync(Tenant, "Browser", "portal-login", Login("alice", "p\"w\\d"), CancellationToken.None);

        var value = await Reader().GetAsync(CredentialSecretNaming.StaticName(Tenant, "browser", "portal-login"), CancellationToken.None);

        var fields = JsonNode.Parse(value.Reveal())!.AsObject();
        Assert.Equal("alice", (string?)fields["username"]);
        Assert.Equal("p\"w\\d", (string?)fields["password"]);
        var row = JsonNode.Parse(File.ReadAllText(FilePath))!["logins"]!.AsArray().Single()!.AsObject();
        Assert.Equal("browser", (string?)row["kind"]);
        Assert.Equal("portal-login", (string?)row["scope"]);
        Assert.Equal(Tenant.ToString("D"), (string?)row["tenantId"]);
    }

    /// <summary>Replacing a login rewrites the row; other rows (another tenant, an apiKey row, a hand-made row with extra members) are kept untouched.</summary>
    [Fact]
    public async Task Upsert_ReplacesOneRow_AndKeepsTheOthers()
    {
        File.WriteAllText(FilePath, "{\"logins\":[{\"tenantId\":\"" + Tenant + "\",\"kind\":\"httpapi\",\"scope\":\"invoke\",\"apiKey\":\"k1\"},"
            + "{\"tenantId\":\"22222222-2222-2222-2222-222222222222\",\"kind\":\"browser\",\"scope\":\"portal-login\",\"username\":\"other\",\"password\":\"tenant\",\"note\":\"hand made\"}]}");
        var writer = new DevelopmentCredentialFileStore(FilePath, isDevelopment: true);
        await writer.StoreAsync(Tenant, "Browser", "portal-login", Login("first", "one"), CancellationToken.None);
        await writer.StoreAsync(Tenant, "Browser", "portal-login", Login("second", "two"), CancellationToken.None);

        var reader = Reader();
        var mine = JsonNode.Parse((await reader.GetAsync(CredentialSecretNaming.StaticName(Tenant, "browser", "portal-login"), CancellationToken.None)).Reveal())!;
        Assert.Equal("second", (string?)mine["username"]);
        var api = JsonNode.Parse((await reader.GetAsync(CredentialSecretNaming.StaticName(Tenant, "httpapi", "invoke"), CancellationToken.None)).Reveal())!;
        Assert.Equal("k1", (string?)api["apiKey"]);
        var other = JsonNode.Parse((await reader.GetAsync(CredentialSecretNaming.StaticName(Guid.Parse("22222222-2222-2222-2222-222222222222"), "browser", "portal-login"), CancellationToken.None)).Reveal())!;
        Assert.Equal("other", (string?)other["username"]);
        var rows = JsonNode.Parse(File.ReadAllText(FilePath))!["logins"]!.AsArray();
        Assert.Equal(3, rows.Count);
        Assert.Contains(rows, r => (string?)r!["note"] == "hand made");
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }

    /// <summary>A file the writer cannot parse is NOT overwritten (hand-made rows are never destroyed); the failure message holds no value or path.</summary>
    [Fact]
    public async Task Upsert_NeverOverwritesAFileItCannotParse()
    {
        File.WriteAllText(FilePath, "this is not json but it is precious");
        var writer = new DevelopmentCredentialFileStore(FilePath, isDevelopment: true);

        var error = await Assert.ThrowsAsync<SecretProviderUnavailableException>(() => writer.StoreAsync(Tenant, "Browser", "x", Login("alice", "secret-pw"), CancellationToken.None));

        Assert.Equal("this is not json but it is precious", File.ReadAllText(FilePath));
        Assert.DoesNotContain("secret-pw", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(_folder, error.Message, StringComparison.Ordinal);
    }

    /// <summary>The writer takes exactly a username and a password, both non-empty; a bad name segment is refused before the file is touched.</summary>
    [Fact]
    public async Task Writer_RefusesWrongFieldsAndBadNames()
    {
        var writer = new DevelopmentCredentialFileStore(FilePath, isDevelopment: true);
        await Assert.ThrowsAsync<ArgumentException>(() => writer.StoreAsync(Tenant, "Browser", "x", new SecretFields(new Dictionary<string, string> { ["username"] = "u" }), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => writer.StoreAsync(Tenant, "Browser", "x", new SecretFields(new Dictionary<string, string> { ["username"] = "u", ["password"] = "" }), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => writer.StoreAsync(Tenant, "Browser", "../x", Login("u", "p"), CancellationToken.None));
        Assert.False(File.Exists(FilePath));
    }

    /// <summary>Many writers in parallel (16 stores, 96 writes; SE-L06: on Windows the lock file another writer is deleting can answer access denied, which is retried like a sharing violation) lose no row (the cross-process lock serialises the read-modify-write); the file is always complete JSON.</summary>
    [Fact]
    public async Task ConcurrentWriters_LoseNoRow()
    {
        const int writerCount = 16;
        const int writes = 96;
        var writers = Enumerable.Range(0, writerCount).Select(_ => new DevelopmentCredentialFileStore(FilePath, isDevelopment: true)).ToArray();
        await Task.WhenAll(Enumerable.Range(0, writes).Select(i => Task.Run(() =>
            writers[i % writerCount].StoreAsync(Tenant, "Browser", "scope-" + i, Login("u" + i, "p" + i), CancellationToken.None))));

        var rows = JsonNode.Parse(File.ReadAllText(FilePath))!["logins"]!.AsArray();
        Assert.Equal(writes, rows.Count);
        Assert.Equal(writes, rows.Select(r => (string?)r!["scope"]).Distinct().Count());
    }

    /// <summary>The reader built BEFORE the write serves a login written later, and a replacement of the SAME size straight afterwards (no restart, no stale cache).</summary>
    [Fact]
    public async Task Reader_SeesLaterWrites_WithoutRestart_EvenForSameSizeRewrites()
    {
        var reader = Reader();
        var name = CredentialSecretNaming.StaticName(Tenant, "browser", "portal-login");
        await Assert.ThrowsAsync<SecretNotFoundException>(() => reader.GetAsync(name, CancellationToken.None));

        var writer = new DevelopmentCredentialFileStore(FilePath, isDevelopment: true);
        await writer.StoreAsync(Tenant, "Browser", "portal-login", Login("alice", "aaaa"), CancellationToken.None);
        Assert.Equal("aaaa", (string?)JsonNode.Parse((await reader.GetAsync(name, CancellationToken.None)).Reveal())!["password"]);
        await writer.StoreAsync(Tenant, "Browser", "portal-login", Login("alice", "bbbb"), CancellationToken.None);
        Assert.Equal("bbbb", (string?)JsonNode.Parse((await reader.GetAsync(name, CancellationToken.None)).Reveal())!["password"]);
    }

    /// <summary>A file written by the PowerShell helper (UTF-8 with a byte order mark, a seeded relational row) is read; names the Broker could never ask for are skipped.</summary>
    [Fact]
    public async Task Reader_ReadsABomFile_AndSkipsUnaskableRows()
    {
        var json = "{\"logins\":[{\"tenantId\":\"" + Tenant + "\",\"kind\":\"relational\",\"scope\":\"db-read\",\"username\":\"demolab_reader\",\"password\":\"pw\"},"
            + "{\"tenantId\":\"" + Tenant + "\",\"kind\":\"relational\",\"scope\":\"has.dot\",\"username\":\"u\",\"password\":\"p\"},"
            + "{\"tenantId\":\"not-a-guid\",\"kind\":\"relational\",\"scope\":\"x\",\"username\":\"u\",\"password\":\"p\"}]}";
        File.WriteAllBytes(FilePath, new byte[] { 0xEF, 0xBB, 0xBF }.Concat(System.Text.Encoding.UTF8.GetBytes(json)).ToArray());
        var reader = Reader();

        var value = await reader.GetAsync(CredentialSecretNaming.StaticName(Tenant, "relational", "db-read"), CancellationToken.None);

        Assert.Equal("demolab_reader", (string?)JsonNode.Parse(value.Reveal())!["username"]);
        Assert.Single(await reader.ListVersionsAsync(CredentialSecretNaming.StaticName(Tenant, "relational", "db-read"), CancellationToken.None));
    }

    /// <summary>A name not in the file falls back to configuration as before; the configuration key that names the file is never served as a secret.</summary>
    [Fact]
    public async Task Reader_FallsBackToConfiguration_AndNeverServesTheFileKey()
    {
        var name = CredentialSecretNaming.StaticName(Tenant, "httpapi", "invoke");
        var reader = Reader(new() { [$"Secrets:Development:{name.Value}"] = "{\"apiKey\":\"from-config\"}" });

        Assert.Equal("from-config", (string?)JsonNode.Parse((await reader.GetAsync(name, CancellationToken.None)).Reveal())!["apiKey"]);
        await Assert.ThrowsAsync<SecretNotFoundException>(() => reader.GetAsync(new SecretName("credentialsfile"), CancellationToken.None));
    }

    /// <summary>With no file configured the store behaves exactly as before (configuration only).</summary>
    [Fact]
    public async Task NoFileConfigured_ConfigurationOnly()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Secrets:Development:artifacts/kek-ring"] = "v" }).Build();
        var store = new DevelopmentSecretStore(config, isDevelopment: true, TimeProvider.System);

        Assert.Equal("v", (await store.GetAsync(new SecretName("artifacts/kek-ring"), CancellationToken.None)).Reveal());
    }
}
