// File: DatabaseServerKey.cs
// The canonical key of a database server for the "bound server" assertion (control W32, threat model connection-wizard.md 5.6.1). A vault-delivered SQL login is stamped with the key
// of the server its lease was granted for (DatabaseLogin.BoundServer); the SqlServer adapter recomputes the key from the details it is about to connect to and refuses
// LOGIN_HOST_MISMATCH when they differ. The key is a comparison value only (it is not the host policy, which the login source and the Broker decide with CredentialHostNormalizer).
// Rule: the host part (everything before a Development named-instance backslash), trimmed, lower-cased invariantly, one trailing dot removed, then ":" and the port.

namespace AgentPlatform.RelationalEngine.Domain;

/// <summary>Builds the comparison key of a server and port.</summary>
public static class DatabaseServerKey
{
    /// <summary>Builds the key.</summary>
    /// <param name="server">The configured server (host name or IP literal, optionally with a Development named instance after a backslash).</param>
    /// <param name="port">The configured port.</param>
    /// <returns>The key, for example "sql01.corp.example:1433".</returns>
    /// <remarks>Steps: cut the instance suffix, trim, lower-case, drop one trailing dot, append the port.</remarks>
    public static string For(string server, int port)
    {
        ArgumentNullException.ThrowIfNull(server);
        var backslash = server.IndexOf('\\');
        var host = (backslash >= 0 ? server[..backslash] : server).Trim().ToLowerInvariant();
        if (host.EndsWith('.'))
        {
            host = host[..^1];
        }

        return host + ":" + port.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
