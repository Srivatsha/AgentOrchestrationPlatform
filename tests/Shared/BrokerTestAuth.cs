// File: BrokerTestAuth.cs
// Test support shared by every test project that talks to a REAL, separately started Credential Broker process (build-connector-credentials): the Broker now
// authenticates every caller with a Runner-style service token (RS256, the Broker's own audience, a tenant claim, a registered client id). This file gives
// such a test project:
//   * BrokerTestAuth.PublicPem / PrivateKey: a throw-away key pair for the test run; hand PublicPem to the Broker process as ServiceAuth__PublicKeyPem
//     (see BrokerTestAuth.ConfigureBrokerEnvironment) so it trusts tokens signed here, and never anything else;
//   * BrokerTestAuth.MintToken: a service token for a tenant (client id agent-runner, the account migration 0040 and 0048 seed with the lease and revoke
//     permissions);
//   * BrokerTestTokenHandler: an HttpClient handler that adds the token to each Broker request, choosing the tenant the way the real Runner knows it:
//     the run's tenant for POST /credentials (looked up from execution.RunHistory by the request's runId) and the lease's tenant for POST
//     /credentials/revoke (looked up from security.CredentialLeases by the request's leaseId); an unknown run or lease gets a random tenant, so the
//     Broker's own refusal is what the test observes.
// Hand-rolled compact JWT signing (no JWT package needed by the including project). Link this file into a test project instead of copying it.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;

/// <summary>Key pair, token minting and Broker process configuration for tests that call a real Credential Broker.</summary>
internal static class BrokerTestAuth
{
    private static readonly RSA Key = RSA.Create(2048);

    /// <summary>Gets the public key PEM the Broker process is configured with.</summary>
    public static string PublicPem { get; } = Key.ExportSubjectPublicKeyInfoPem();

    /// <summary>Points a Broker process start at this run's public key (ServiceAuth__PublicKeyPem) and nothing else about authentication.</summary>
    /// <param name="environment">The child process environment (ProcessStartInfo.Environment).</param>
    public static void ConfigureBrokerEnvironment(IDictionary<string, string?> environment)
    {
        environment["ServiceAuth__PublicKeyPem"] = PublicPem;
    }

    /// <summary>Mints a two-minute service token for a tenant.</summary>
    /// <param name="tenantId">The tenant claim.</param>
    /// <param name="clientId">The registered service client id.</param>
    /// <returns>The compact JWT.</returns>
    public static string MintToken(Guid tenantId, string clientId = "agent-runner")
    {
        var now = DateTimeOffset.UtcNow;
        var header = Base64Url(Encoding.UTF8.GetBytes("{\"alg\":\"RS256\",\"typ\":\"JWT\"}"));
        var payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["iss"] = "agentplatform-agent-runner",
            ["aud"] = "agentplatform-credential-broker",
            ["sub"] = clientId,
            ["client_id"] = clientId,
            ["tenant_id"] = tenantId.ToString(),
            ["token_use"] = "service",
            ["jti"] = Guid.NewGuid().ToString(),
            ["nbf"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.AddMinutes(2).ToUnixTimeSeconds(),
        }));
        var signature = Key.SignData(Encoding.ASCII.GetBytes(header + "." + payload), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return header + "." + payload + "." + Base64Url(signature);
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>Adds a Broker-audience service token to each request, with the tenant the real Runner would know for that call.</summary>
internal sealed class BrokerTestTokenHandler : DelegatingHandler
{
    /// <summary>Creates the handler over a real network handler.</summary>
    public BrokerTestTokenHandler()
        : base(new HttpClientHandler())
    {
    }

    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var tenant = await ResolveTenantAsync(request, cancellationToken).ConfigureAwait(false);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", BrokerTestAuth.MintToken(tenant));
        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Finds the tenant of the run (lease) the request names; a random tenant when it names none or an unknown one.</summary>
    /// <param name="request">The outgoing request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The tenant to put in the token.</returns>
    private static async Task<Guid> ResolveTenantAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Content is null)
        {
            return Guid.NewGuid();
        }

        await request.Content.LoadIntoBufferAsync().ConfigureAwait(false);
        using var doc = JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        string sql;
        Guid id;
        if (doc.RootElement.TryGetProperty("runId", out var run) && run.TryGetGuid(out var runId) && request.RequestUri!.AbsolutePath == "/credentials")
        {
            sql = "SELECT TenantId FROM execution.RunHistory WHERE RunId = @Id;";
            id = runId;
        }
        else if (doc.RootElement.TryGetProperty("leaseId", out var lease) && lease.TryGetGuid(out var leaseId))
        {
            sql = "SELECT TenantId FROM security.CredentialLeases WHERE LeaseId = @Id;";
            id = leaseId;
        }
        else
        {
            return Guid.NewGuid();
        }

        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@Id", id);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is Guid tenant ? tenant : Guid.NewGuid();
    }
}
