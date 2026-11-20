// File: LoginTests.cs
// The login seam (threat model R35, R36, R39, R45): DatabaseLogin never prints or serialises its secret, and the real IntegratedSecurityLoginSource
// refuses outside Development, per call and at host start, with no fallback.

using System.Reflection;
using System.Text.Json;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.Infrastructure.DependencyInjection;
using AgentPlatform.RelationalEngine.Infrastructure.Login;
using AgentPlatform.RelationalEngine.Tests.TestSupport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Login;

/// <summary>DatabaseLogin redaction and the integrated-security source.</summary>
public sealed class LoginTests
{
    private const string Marker = "MARKER-PASSWORD-5e2b";
    private const string User = "MARKER-USER-1a9c";

    /// <summary>ToString, interpolation, JSON, structured logging and exception data never carry the secret (R36, R45).</summary>
    [Fact]
    public void NeverPrintsOrSerialisesSecret()
    {
        using var login = DatabaseLogin.SqlPassword(User, Marker, "v1");

        Assert.Equal(DatabaseLogin.RedactedText, login.ToString());
        Assert.Equal($"login={DatabaseLogin.RedactedText}", $"login={login}");
        Assert.Throws<NotSupportedException>(() => JsonSerializer.Serialize(login));
        Assert.Throws<NotSupportedException>(() => JsonSerializer.Serialize(new { login }));
        Assert.Throws<NotSupportedException>(() => JsonSerializer.Deserialize<DatabaseLogin>("{}"));

        var logger = new CapturingLogger<LoginTests>();
        logger.LogInformation("resolved {Login}", login);
        var exception = new InvalidOperationException("boom");
        exception.Data["login"] = login;
        logger.LogError(exception, "failed {Login}", login);
        var everything = string.Join('\n', logger.Lines) + exception.Data["login"] + login.GetType().GetCustomAttribute<System.Diagnostics.DebuggerDisplayAttribute>()!.Value;
        Assert.DoesNotContain(Marker, everything, StringComparison.Ordinal);
        Assert.DoesNotContain(User, everything, StringComparison.Ordinal);
    }

    /// <summary>A login is a sealed class (not a record) and exposes no public member that returns the password as a string (R36).</summary>
    [Fact]
    public void LoginIsASealedClassWithNoPasswordString()
    {
        var type = typeof(DatabaseLogin);
        Assert.True(type.IsSealed && type.IsClass);
        Assert.Null(type.GetMethod("<Clone>$"));
        Assert.Null(type.GetMethod("PrintMembers", BindingFlags.NonPublic | BindingFlags.Instance));
        Assert.False(type.GetCustomAttributes(typeof(SerializableAttribute), true).Any());
        var stringMembers = type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => (m is PropertyInfo p && p.PropertyType == typeof(string)) || (m is MethodInfo mi && mi.ReturnType == typeof(string) && !mi.IsSpecialName))
            .Select(m => m.Name).OrderBy(n => n).ToArray();
        Assert.Equal(new[] { "BoundServer", "CredentialVersion", "ToString", "UserName" }, stringMembers);
    }

    /// <summary>The password is available only to the consumer as a span, and Dispose zeroes the buffer (R36).</summary>
    [Fact]
    public void PasswordIsZeroedOnDispose()
    {
        var login = DatabaseLogin.SqlPassword(User, Marker, "v1");
        var seen = login.UsePassword(p => new string(p));
        Assert.Equal(Marker, seen);
        Assert.Equal(Marker.Length, login.PasswordLength);

        // Capture the internal buffer through reflection to prove it is zeroed (a test-only look; production has no accessor).
        var buffer = (char[])typeof(DatabaseLogin).GetField("_password", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(login)!;
        login.Dispose();

        Assert.All(buffer, c => Assert.Equal('\0', c));
        Assert.Throws<ObjectDisposedException>(() => login.UsePassword(p => p.Length));
    }

    /// <summary>An integrated-security login holds no user and no password.</summary>
    [Fact]
    public void IntegratedLoginHasNoSecret()
    {
        using var login = DatabaseLogin.IntegratedSecurity();

        Assert.Equal((DatabaseLoginKind.IntegratedSecurity, 0, null), (login.Kind, login.PasswordLength, login.UserName));
    }

    /// <summary>Integrated security is refused for every environment name except exactly Development, even with the opt-in set (R35).</summary>
    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("development")]
    [InlineData("DEVELOPMENT")]
    [InlineData("")]
    [InlineData(null)]
    public async Task RefusedOutsideDevelopment(string? environment)
    {
        var logger = new CapturingLogger<IntegratedSecurityLoginSource>();
        var source = new IntegratedSecurityLoginSource(new RelationalEnvironment(environment!), Options.Create(new RelationalEngineOptions { AllowIntegratedSecurity = true }), logger);

        var result = await source.ResolveAsync(Request(), default);

        Assert.False(result.IsOk);
        Assert.Equal(RelationalErrorCodes.LoginSourceUnavailable, result.RefusalCode);
        Assert.Contains(logger.Lines, l => l.Contains("relational.login.refused", StringComparison.Ordinal));
    }

    /// <summary>Development without the opt-in is refused too; Development with the opt-in returns a login and warns once (R35, E3).</summary>
    [Fact]
    public async Task DevelopmentNeedsTheOptIn_AndWarnsOnFirstUse()
    {
        var logger = new CapturingLogger<IntegratedSecurityLoginSource>();
        var off = new IntegratedSecurityLoginSource(new RelationalEnvironment("Development"), Options.Create(new RelationalEngineOptions()), logger);
        var on = new IntegratedSecurityLoginSource(new RelationalEnvironment("Development"), Options.Create(new RelationalEngineOptions { AllowIntegratedSecurity = true }), logger);

        Assert.Equal(RelationalErrorCodes.LoginSourceUnavailable, (await off.ResolveAsync(Request(), default)).RefusalCode);
        var first = await on.ResolveAsync(Request(), default);
        var second = await on.ResolveAsync(Request(), default);

        Assert.True(first.IsOk && second.IsOk);
        Assert.Equal(DatabaseLoginKind.IntegratedSecurity, first.Login!.Kind);
        Assert.Equal(1, logger.Lines.Count(l => l.Contains("not read-only", StringComparison.Ordinal)));
        first.Login.Dispose();
        second.Login.Dispose();
    }

    /// <summary>The host refuses to start when the opt-in is enabled outside Development (R35).</summary>
    [Fact]
    public async Task HostRefusesToStartWhenEnabledOutsideDevelopment()
    {
        var bad = new RelationalEngineStartupCheck(new RelationalEnvironment("Production"), Options.Create(new RelationalEngineOptions { AllowIntegratedSecurity = true }));
        var fine = new RelationalEngineStartupCheck(new RelationalEnvironment("Production"), Options.Create(new RelationalEngineOptions()));
        var dev = new RelationalEngineStartupCheck(new RelationalEnvironment("Development"), Options.Create(new RelationalEngineOptions { AllowIntegratedSecurity = true }));

        await Assert.ThrowsAsync<InvalidOperationException>(() => bad.StartAsync(default));
        await fine.StartAsync(default);
        await dev.StartAsync(default);
    }

    private static DatabaseLoginRequest Request() => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new DatabaseLoginPurpose.ConnectionTest(Guid.NewGuid()));
}
