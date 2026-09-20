// File: VaultHttpSecretBackendTests.cs
// HONEST SCOPE NOTE (restated from VaultHttpSecretBackend.cs's own header): these tests mock
// the HTTP transport with a hand-written HttpMessageHandler - they prove this adapter sends
// the request shape and parses the response shape it claims to, and nothing more. They are NOT
// integration tests against a live Vault server (none is reachable from this machine) and must
// never be cited as proof this adapter works against real Vault.

namespace AgentPlatform.CredentialBroker.Tests;

using System.Net;
using System.Net.Http.Json;

using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Infrastructure.ExternalServices;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

/// <summary>Unit (not integration - see this file's header) tests of <see cref="VaultHttpSecretBackend"/> against a mocked HTTP transport.</summary>
public sealed class VaultHttpSecretBackendTests
{
    private static readonly CredentialScope TestScope = new("Salesforce", "read-only");

    /// <summary>The adapter sends the expected Vault issuance request shape and parses a successful response, clamping to the caller's requested TTL.</summary>
    [Fact]
    public async Task IssueAsync_ParsesVaultLeaseResponse_AndClampsToRequestedTtl()
    {
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("v1/database/creds/read-only", request.RequestUri!.PathAndQuery.TrimStart('/'));

            // Vault grants a longer lease (7200s) than the caller requested (60s) - the adapter
            // must clamp down to what was actually requested, not what Vault happened to grant.
            var body = """{ "lease_id": "database/creds/read-only/abcd1234", "lease_duration": 7200 }""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
        });

        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://vault.test/") };
        var backend = new VaultHttpSecretBackend(httpClient, NullLogger<VaultHttpSecretBackend>.Instance);

        var lease = await backend.IssueAsync(TestScope, TimeSpan.FromSeconds(60));

        Assert.Equal("database/creds/read-only/abcd1234", lease.BackendLeaseId);
        Assert.Equal(TimeSpan.FromSeconds(60), lease.ExpiresAt - lease.IssuedAt);
        Assert.Null(lease.RunId); // never associated by the backend itself - see CredentialLease.cs's header
    }

    /// <summary>A non-success Vault response fails closed with a real exception rather than fabricating a lease.</summary>
    [Fact]
    public async Task IssueAsync_VaultReturnsFailureStatus_ThrowsAndDoesNotFabricateALease()
    {
        var handler = new StubHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.Forbidden));
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://vault.test/") };
        var backend = new VaultHttpSecretBackend(httpClient, NullLogger<VaultHttpSecretBackend>.Instance);

        await Assert.ThrowsAsync<HttpRequestException>(() => backend.IssueAsync(TestScope, TimeSpan.FromSeconds(60)));
    }

    /// <summary>The adapter POSTs the lease's BackendLeaseId (not the Broker's own LeaseId) to Vault's revoke endpoint.</summary>
    [Fact]
    public async Task RevokeAsync_PostsBackendLeaseId_ToVaultRevokeEndpoint()
    {
        HttpRequestMessage? capturedRequest = null;
        string? capturedBody = null;
        var handler = new StubHttpMessageHandler((request, content) =>
        {
            capturedRequest = request;
            capturedBody = content;
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });

        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://vault.test/") };
        var backend = new VaultHttpSecretBackend(httpClient, NullLogger<VaultHttpSecretBackend>.Instance);

        var lease = new AgentPlatform.CredentialBroker.Domain.Entities.CredentialLease(
            Guid.NewGuid(), TestScope, "database/creds/read-only/abcd1234", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5));

        await backend.RevokeAsync(lease);

        Assert.Equal("v1/sys/leases/revoke", capturedRequest!.RequestUri!.PathAndQuery.TrimStart('/'));
        Assert.Contains("database/creds/read-only/abcd1234", capturedBody);
    }

    /// <summary>A minimal, hand-rolled HttpMessageHandler that hands request handling to a delegate - avoids pulling in a mocking library for three tests.</summary>
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string?, HttpResponseMessage> _responder;

        /// <summary>Creates the stub handler with the given response-producing delegate.</summary>
        /// <param name="responder">Given the request and its body text (or null), returns the response to hand back.</param>
        public StubHttpMessageHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> responder) => _responder = responder;

        /// <summary>Reads the request body (if any) and delegates to <see cref="_responder"/> for the response.</summary>
        /// <param name="request">The outgoing request.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string? content = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return _responder(request, content);
        }
    }
}
