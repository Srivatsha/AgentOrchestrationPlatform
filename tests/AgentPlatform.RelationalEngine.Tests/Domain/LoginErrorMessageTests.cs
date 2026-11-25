// File: LoginErrorMessageTests.cs
// Unit tests of the fixed texts of the login and connection error codes (build-setup-getting-started item 3): each text names the cause and the fix,
// and none carries a secret, a vault path, a key id, a connection string or a token. The codes themselves are unchanged.

using AgentPlatform.RelationalEngine.Domain;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Domain;

/// <summary>Tests of <see cref="RelationalErrorCodes.MessageFor"/> for the setup-related codes.</summary>
public sealed class LoginErrorMessageTests
{
    /// <summary>The codes keep their stable wire values.</summary>
    [Fact]
    public void CodesAreStable()
    {
        Assert.Equal("LOGIN_NOT_CONFIGURED", RelationalErrorCodes.LoginNotConfigured);
        Assert.Equal("LOGIN_SOURCE_UNAVAILABLE", RelationalErrorCodes.LoginSourceUnavailable);
        Assert.Equal("LOGIN_REFUSED", RelationalErrorCodes.LoginRefused);
        Assert.Equal("LOGIN_NOT_SQL_PASSWORD", RelationalErrorCodes.LoginNotSqlPassword);
        Assert.Equal("DB_LOGIN_FAILED", RelationalErrorCodes.DbLoginFailed);
        Assert.Equal("DB_UNREACHABLE", RelationalErrorCodes.DbUnreachable);
        Assert.Equal("DB_TLS_FAILED", RelationalErrorCodes.DbTlsFailed);
    }

    /// <summary>Each setup-related code's text names its cause and points at the fix.</summary>
    [Theory]
    [InlineData(RelationalErrorCodes.LoginNotConfigured, "No SQL login", "dev-services-up")]
    [InlineData(RelationalErrorCodes.LoginSourceUnavailable, "Credential Broker", "restart dev-services-up")]
    [InlineData(RelationalErrorCodes.LoginRefused, "no SQL login is stored", "dev-services-up")]
    [InlineData(RelationalErrorCodes.LoginNotSqlPassword, "not a SQL username and password", "restart with dev-services-up")]
    [InlineData(RelationalErrorCodes.DbLoginFailed, "user name or password", "Update the stored login")]
    [InlineData(RelationalErrorCodes.DbUnreachable, "could not be reached", "server name or port")]
    [InlineData(RelationalErrorCodes.DbTlsFailed, "certificate is not trusted", "Trust the server certificate")]
    public void TextNamesCauseAndFix(string code, string cause, string fix)
    {
        var text = RelationalErrorCodes.MessageFor(code);

        Assert.Contains(cause, text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(fix, text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>No text carries a secret-bearing term (vault path, key id, connection string, token, password value).</summary>
    [Theory]
    [InlineData(RelationalErrorCodes.LoginNotConfigured)]
    [InlineData(RelationalErrorCodes.LoginSourceUnavailable)]
    [InlineData(RelationalErrorCodes.LoginRefused)]
    [InlineData(RelationalErrorCodes.LoginNotSqlPassword)]
    [InlineData(RelationalErrorCodes.DbLoginFailed)]
    [InlineData(RelationalErrorCodes.DbUnreachable)]
    [InlineData(RelationalErrorCodes.DbTlsFailed)]
    public void TextCarriesNoSecretMaterial(string code)
    {
        var text = RelationalErrorCodes.MessageFor(code);

        foreach (var forbidden in new[] { "credentials/", "kid", "Server=", "Password=", "Bearer", "secret/" })
        {
            Assert.DoesNotContain(forbidden, text, StringComparison.Ordinal);
        }
    }
}
