// File: SqlServerConnectionBuilder.cs
// Builds the SQL Server connection string and credential for one call (threat model R14, R31, R33, R34, R36, R37). The string is assembled with
// SqlConnectionStringBuilder from TYPED fields only; no caller-supplied keyword exists, and the fixed safe keywords are set explicitly every time:
//   Pooling=false, Persist Security Info=false, Enlist=false, MultiSubnetFailover=false, no Failover Partner, no AttachDBFilename, Column Encryption
//   Setting=Disabled, Application Name=AgentPlatform.Relational, ConnectRetryCount=0 (SqlClient retry is off, R49), Connect Timeout 10 s, TCP protocol with an
//   explicit address, ApplicationIntent=ReadOnly when the details say read intent, Encrypt from the details, never an ActiveDirectory authentication mode.
// The engine connects to the validated IP ("tcp:ip,port") with HostNameInCertificate set to the configured host name, so TLS still checks the name and
// SqlClient performs no second lookup (R31). A SQL password NEVER enters the string: it is turned into a read-only SqlCredential (R36). Integrated security
// is used only for an integrated login, which the caller has already restricted to Development (R35).

using System.Net;
using System.Security;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.RelationalEngine.SqlServer;

/// <summary>The connection string and optional credential of one call.</summary>
/// <param name="ConnectionString">The connection string (holds no secret).</param>
/// <param name="Credential">The SQL credential for a SQL login, or null for integrated security.</param>
/// <param name="Secret">The read-only secure string behind the credential, to dispose with the call (null for integrated security).</param>
internal sealed record SqlServerConnectionSettings(string ConnectionString, SqlCredential? Credential, SecureString? Secret);

/// <summary>Builds connection settings from validated details.</summary>
internal static class SqlServerConnectionBuilder
{
    /// <summary>The Application Name every engine connection carries (the live tests use it to find the engine's sessions).</summary>
    public const string ApplicationName = "AgentPlatform.Relational";

    /// <summary>Builds the connection string for a validated address.</summary>
    /// <param name="details">The details of the connection revision (already accepted by the target policy).</param>
    /// <param name="address">The validated address to connect to.</param>
    /// <param name="integratedSecurity">True for a Windows integrated login (Development only, decided by the caller).</param>
    /// <param name="sharedMemory">True for a Development-only LOCAL named instance (every resolved address is loopback): the data source is lpc:host\instance, the machine's shared-memory transport, which never leaves the machine (no network, no SQL Browser, no rebinding window). The caller decides; it is never true outside Development.</param>
    /// <returns>The connection string.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Choose the data source: tcp:address,port, or tcp:address\instance for a Development named instance (SQL Browser, no port).
    /// 2. Set the database, encrypt mode, trust flag and the certificate host name (the configured name, so the pinned IP is still name-checked).
    /// 3. Set every fixed safe keyword explicitly and the read intent; set integrated security or leave credentials to SqlCredential.
    /// </remarks>
    public static string BuildConnectionString(ConnectionDetails details, IPAddress address, bool integratedSecurity, bool sharedMemory = false)
    {
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(address);
        var backslash = details.Server.IndexOf('\\');
        var host = backslash >= 0 ? details.Server[..backslash] : details.Server;
        var instance = backslash >= 0 ? details.Server[(backslash + 1)..] : string.Empty;
        var dataSource = backslash >= 0
            ? (sharedMemory ? $"lpc:{(IPAddress.TryParse(host, out _) ? "localhost" : host)}\\{instance}" : $"tcp:{address}\\{instance}")
            : $"tcp:{address},{details.Port}";
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = dataSource,
            InitialCatalog = details.Database,
            Encrypt = details.Encrypt switch
            {
                EncryptMode.Strict => SqlConnectionEncryptOption.Strict,
                EncryptMode.Mandatory => SqlConnectionEncryptOption.Mandatory,
                _ => SqlConnectionEncryptOption.Optional,
            },
            TrustServerCertificate = details.TrustServerCertificate,
            HostNameInCertificate = host,
            Pooling = false,
            PersistSecurityInfo = false,
            Enlist = false,
            MultiSubnetFailover = false,
            FailoverPartner = string.Empty,
            AttachDBFilename = string.Empty,
            ColumnEncryptionSetting = SqlConnectionColumnEncryptionSetting.Disabled,
            ApplicationName = ApplicationName,
            ConnectRetryCount = 0,
            ConnectTimeout = RelationalLimits.ConnectTimeoutSeconds,
            ApplicationIntent = details.ReadIntent ? ApplicationIntent.ReadOnly : ApplicationIntent.ReadWrite,
            IntegratedSecurity = integratedSecurity,
        };
        return builder.ConnectionString;
    }

    /// <summary>Builds the credential of a SQL login (the password goes only into a read-only SecureString, never into a string).</summary>
    /// <param name="login">The login.</param>
    /// <returns>The credential and its secure string, or nulls for integrated security.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Integrated security has no credential.
    /// 2. Otherwise copy the password characters from the login's pinned buffer into a SecureString inside the consumer delegate, make it read-only, and wrap it in a SqlCredential.
    /// </remarks>
    public static (SqlCredential? Credential, SecureString? Secret) BuildCredential(DatabaseLogin login)
    {
        ArgumentNullException.ThrowIfNull(login);
        if (login.Kind == DatabaseLoginKind.IntegratedSecurity)
        {
            return (null, null);
        }

        var secret = login.UsePassword(password =>
        {
            var secure = new SecureString();
            foreach (var c in password)
            {
                secure.AppendChar(c);
            }

            secure.MakeReadOnly();
            return secure;
        });
        return (new SqlCredential(login.UserName!, secret), secret);
    }

    /// <summary>Builds the full settings for a call.</summary>
    /// <param name="details">The validated details.</param>
    /// <param name="address">The validated address.</param>
    /// <param name="login">The login (integrated or SQL).</param>
    /// <param name="sharedMemory">True for the Development-only local shared-memory transport (see <see cref="BuildConnectionString"/>).</param>
    /// <returns>The connection string, credential and secure string.</returns>
    public static SqlServerConnectionSettings Build(ConnectionDetails details, IPAddress address, DatabaseLogin login, bool sharedMemory = false)
    {
        var integrated = login.Kind == DatabaseLoginKind.IntegratedSecurity;
        var (credential, secret) = BuildCredential(login);
        return new SqlServerConnectionSettings(BuildConnectionString(details, address, integrated, sharedMemory), credential, secret);
    }
}
