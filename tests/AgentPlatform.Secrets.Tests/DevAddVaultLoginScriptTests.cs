// File: DevAddVaultLoginScriptTests.cs
// build-project-connections revision 3 (R3-B6, SE-R08): the Development "vault team" script scripts/dev-add-vault-login.ps1, run for real (Windows PowerShell, piped prompts) from a COPY in a temporary
// scripts folder so the repository's own scripts/.logs is never touched. Proven: it writes the row in the format the Broker's DevelopmentSecretStore reads (the real reader returns the stored username and
// password), replaces a row for the same pair and keeps others (hand-made rows included), never prints a value, refuses when ASPNETCORE_ENVIRONMENT or DOTNET_ENVIRONMENT is anything but Development,
// refuses a target file outside scripts/.logs, refuses a bad tenant or segment (a dot, 41 characters, the Kelvin sign), never overwrites a file that is not valid JSON, and has no parameter that carries a value.

using System.Diagnostics;
using System.Text.Json;
using AgentPlatform.Secrets.Adapters.Development;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AgentPlatform.Secrets.Tests;

/// <summary>Runs the real dev-add-vault-login.ps1.</summary>
public sealed class DevAddVaultLoginScriptTests : IDisposable
{
    private const string Username = "dev-user-4f2a";
    private const string Password = "S3cret!dev-pw-9b7c";
    private static readonly Guid Tenant = Guid.Parse("6f1c2d3e-0000-4000-8000-000000000001");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "dev-add-vault-" + Guid.NewGuid().ToString("N"));

    /// <summary>Creates a temporary folder holding a copy of the script in its own scripts folder.</summary>
    public DevAddVaultLoginScriptTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "scripts"));
        File.Copy(ScriptSource(), Script);
    }

    /// <summary>Deletes the temporary folder.</summary>
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Script => Path.Combine(_root, "scripts", "dev-add-vault-login.ps1");

    private string LoginFile => Path.Combine(_root, "scripts", ".logs", "dev-logins.json");

    private static string ScriptSource()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "scripts", "dev-add-vault-login.ps1")))
        {
            folder = folder.Parent;
        }

        return Path.Combine(folder?.FullName ?? throw new FileNotFoundException("scripts/dev-add-vault-login.ps1 was not found above the test binaries."), "scripts", "dev-add-vault-login.ps1");
    }

    private static string EntryName(string target = "relational", string scope = "finance-erp-db") => $"credentials/{Tenant:D}/{target}/{scope}";

    /// <summary>Runs the script with the given arguments, piping the prompts; returns the exit code and everything it printed.</summary>
    private async Task<(int Exit, string Output)> RunAsync(string[] arguments, string stdin = $"{Username}\n{Password}\n", Dictionary<string, string?>? environment = null)
    {
        var start = new ProcessStartInfo("powershell.exe")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = _root,
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Script }.Concat(arguments))
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment.Remove("ASPNETCORE_ENVIRONMENT");
        start.Environment.Remove("DOTNET_ENVIRONMENT");
        foreach (var pair in environment ?? new())
        {
            start.Environment[pair.Key] = pair.Value;
        }

        using var process = Process.Start(start)!;
        await process.StandardInput.WriteAsync(stdin);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(90_000), "the script did not finish");
        return (process.ExitCode, await output + await error);
    }

    private static DevelopmentSecretStore Reader(string file) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [DevelopmentCredentialFileStore.CredentialsFileKey] = file }).Build(), isDevelopment: true, TimeProvider.System);

    /// <summary>The script writes the row; the Broker's own reader returns it by name; nothing it printed holds a value; a second run replaces the row and keeps a hand-made one.</summary>
    [Fact]
    public async Task WritesTheRow_TheBrokersReaderFindsIt_AndNothingIsPrinted()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LoginFile)!);
        await File.WriteAllTextAsync(LoginFile, "{\"logins\":[{\"tenantId\":\"" + Guid.NewGuid() + "\",\"kind\":\"httpapi\",\"scope\":\"hand-made\",\"apiKey\":\"keep-me\"}]}");

        var (exit, output) = await RunAsync(new[] { "-EntryName", EntryName() });

        Assert.Equal(0, exit);
        Assert.DoesNotContain(Username, output, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, output, StringComparison.Ordinal);
        var secret = await Reader(LoginFile).GetAsync(CredentialSecretNaming.StaticName(Tenant, "Relational", "finance-erp-db"), default);
        using (var document = JsonDocument.Parse(secret.Reveal()))
        {
            Assert.Equal(Username, document.RootElement.GetProperty("username").GetString());
            Assert.Equal(Password, document.RootElement.GetProperty("password").GetString());
        }

        var (again, againOutput) = await RunAsync(new[] { "-EntryName", EntryName() }, stdin: "other-user\nOther-pw-1\n");
        Assert.Equal(0, again);
        Assert.DoesNotContain("Other-pw-1", againOutput, StringComparison.Ordinal);
        using var rows = JsonDocument.Parse(await File.ReadAllTextAsync(LoginFile));
        var logins = rows.RootElement.GetProperty("logins").EnumerateArray().ToList();
        Assert.Equal(2, logins.Count);
        Assert.Contains(logins, r => r.TryGetProperty("apiKey", out var key) && key.GetString() == "keep-me");
        var mine = Assert.Single(logins, r => r.TryGetProperty("scope", out var scope) && scope.GetString() == "finance-erp-db");
        Assert.Equal(("other-user", "Other-pw-1"), (mine.GetProperty("username").GetString(), mine.GetProperty("password").GetString()));
        Assert.False(File.Exists(LoginFile + ".lock"));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(LoginFile)!, "*.tmp"));
    }

    /// <summary>The three-part form works the same and lower-cases the segments as the Broker does.</summary>
    [Fact]
    public async Task ThePartsForm_LowerCasesLikeTheBroker()
    {
        var (exit, _) = await RunAsync(new[] { "-TenantId", Tenant.ToString("D").ToUpperInvariant(), "-TargetType", "Browser", "-Scope", "Acme-Portal" });

        Assert.Equal(0, exit);
        Assert.Equal(SecretExistence.Present, await Reader(LoginFile).ExistsAsync(CredentialSecretNaming.StaticName(Tenant, "Browser", "acme-portal"), default));
    }

    /// <summary>It refuses outside Development: ASPNETCORE_ENVIRONMENT or DOTNET_ENVIRONMENT set to anything else stops it before any prompt, and nothing is written.</summary>
    [Theory]
    [InlineData("ASPNETCORE_ENVIRONMENT", "Production")]
    [InlineData("DOTNET_ENVIRONMENT", "Staging")]
    public async Task RefusesOutsideDevelopment(string variable, string value)
    {
        var (exit, output) = await RunAsync(new[] { "-EntryName", EntryName() }, environment: new() { [variable] = value });

        Assert.NotEqual(0, exit);
        Assert.Contains("Development", output, StringComparison.Ordinal);
        Assert.False(File.Exists(LoginFile));
        Assert.DoesNotContain(Password, output, StringComparison.Ordinal);
    }

    /// <summary>Development set explicitly is fine.</summary>
    [Fact]
    public async Task AcceptsAnExplicitDevelopmentEnvironment()
    {
        var (exit, _) = await RunAsync(new[] { "-EntryName", EntryName() }, environment: new() { ["ASPNETCORE_ENVIRONMENT"] = "Development" });
        Assert.Equal(0, exit);
        Assert.True(File.Exists(LoginFile));
    }

    /// <summary>A target file outside scripts/.logs (a sibling folder, a path that climbs out) is refused and nothing is created.</summary>
    [Fact]
    public async Task RefusesAFileOutsideScriptsLogs()
    {
        var outside = Path.Combine(_root, "elsewhere", "dev-logins.json");
        var climbing = Path.Combine(_root, "scripts", ".logs", "..", "..", "climb.json");

        foreach (var target in new[] { outside, climbing })
        {
            var (exit, output) = await RunAsync(new[] { "-EntryName", EntryName(), "-File", target });
            Assert.NotEqual(0, exit);
            Assert.Contains(".logs", output, StringComparison.Ordinal);
            Assert.DoesNotContain(Password, output, StringComparison.Ordinal);
        }

        Assert.False(File.Exists(outside));
        Assert.False(File.Exists(Path.GetFullPath(climbing)));
    }

    /// <summary>A bad tenant, a dotted scope, a 41-character segment and the Kelvin sign are refused before any prompt; nothing is written.</summary>
    [Theory]
    [InlineData("credentials/not-a-guid/relational/erp")]
    [InlineData("credentials/6f1c2d3e-0000-4000-8000-000000000001/relational/a.b")]
    [InlineData("credentials/6f1c2d3e-0000-4000-8000-000000000001/relational/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("credentials/6f1c2d3e-0000-4000-8000-000000000001/relational/-erp")]
    [InlineData("credentials/6f1c2d3e-0000-4000-8000-000000000001/relational/erp-")]
    [InlineData("credentials/6f1c2d3e-0000-4000-8000-000000000001/relational/erp/extra")]
    [InlineData("t6f1c2d3e000040008000000000000001_relational_erp")]
    public async Task RefusesABadEntryName(string entry)
    {
        var (exit, _) = await RunAsync(new[] { "-EntryName", entry });
        Assert.NotEqual(0, exit);
        Assert.False(File.Exists(LoginFile));
    }

    /// <summary>The Kelvin sign (which lower-cases to k) is refused on the raw text.</summary>
    [Fact]
    public async Task RefusesTheKelvinSign()
    {
        var (exit, _) = await RunAsync(new[] { "-EntryName", $"credentials/{Tenant:D}/relational/Kerp" });
        Assert.NotEqual(0, exit);
        Assert.False(File.Exists(LoginFile));
    }

    /// <summary>An existing file that is not valid JSON is NEVER overwritten.</summary>
    [Fact]
    public async Task NeverOverwritesAFileThatIsNotValidJson()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LoginFile)!);
        await File.WriteAllTextAsync(LoginFile, "this is hand-made, not json");

        var (exit, output) = await RunAsync(new[] { "-EntryName", EntryName() });

        Assert.NotEqual(0, exit);
        Assert.Equal("this is hand-made, not json", await File.ReadAllTextAsync(LoginFile));
        Assert.DoesNotContain(Password, output, StringComparison.Ordinal);
    }

    /// <summary>SE-R3-07: the bash twin's failure path (an existing file that is not valid JSON, or has no "logins" list) exits non-zero, leaves the file unchanged and leaves NO lock file behind (the editor never calls process.exit inside its try).</summary>
    [Theory]
    [InlineData("this is hand-made, not json")]
    [InlineData("{\"other\":[]}")]
    public async Task TheBashTwin_OnAFailure_LeavesNoLockFile(string existing)
    {
        const string bash = @"C:\Program Files\Git\bin\bash.exe";
        if (!File.Exists(bash))
        {
            return; // Git Bash is not installed on this machine; the PowerShell script's tests above still run.
        }

        var shScript = Path.Combine(_root, "scripts", "dev-add-vault-login.sh");
        File.Copy(Path.Combine(Path.GetDirectoryName(ScriptSource())!, "dev-add-vault-login.sh"), shScript);
        Directory.CreateDirectory(Path.GetDirectoryName(LoginFile)!);
        await File.WriteAllTextAsync(LoginFile, existing);
        var start = new ProcessStartInfo(bash) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = _root };
        start.ArgumentList.Add(shScript.Replace('\\', '/'));
        start.ArgumentList.Add(EntryName());
        start.Environment.Remove("ASPNETCORE_ENVIRONMENT");
        start.Environment.Remove("DOTNET_ENVIRONMENT");

        using var process = Process.Start(start)!;
        await process.StandardInput.WriteAsync($"{Username}\n{Password}\n");
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(90_000), "the script did not finish");
        var text = await output + await error;

        Assert.NotEqual(0, process.ExitCode);
        Assert.Contains("NOT changed", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
        Assert.Equal(existing, await File.ReadAllTextAsync(LoginFile));
        Assert.False(File.Exists(LoginFile + ".lock"));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(LoginFile)!, "*.tmp"));
    }

    /// <summary>A missing username or password is refused and nothing is written.</summary>
    [Theory]
    [InlineData("\npw\n")]
    [InlineData("user\n\n")]
    public async Task RefusesAMissingValue(string stdin)
    {
        var (exit, _) = await RunAsync(new[] { "-EntryName", EntryName() }, stdin);
        Assert.NotEqual(0, exit);
        Assert.False(File.Exists(LoginFile));
    }

    /// <summary>No parameter of the script (or of the bash twin) can carry a value: the values come only from the prompts.</summary>
    [Fact]
    public void NoParameterCarriesAValue()
    {
        var script = File.ReadAllText(ScriptSource()).Replace("\r", string.Empty);
        var parameters = script[script.IndexOf("param(", StringComparison.Ordinal)..script.IndexOf(")\n\n$ErrorActionPreference", StringComparison.Ordinal)];
        foreach (var name in new[] { "Username", "Password", "Secret", "ApiKey", "Token", "Credential" })
        {
            Assert.DoesNotContain("$" + name, parameters, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("-AsSecureString", script, StringComparison.Ordinal);
        Assert.Contains("read -r -s", File.ReadAllText(Path.Combine(Path.GetDirectoryName(ScriptSource())!, "dev-add-vault-login.sh")), StringComparison.Ordinal);
    }
}
