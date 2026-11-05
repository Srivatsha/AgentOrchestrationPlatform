// File: HttpApiConnectorClassificationTests.cs
// Proves HttpApiConnector's error-classification logic (this chunk's Definition of Done:
// "Error classification (Transient / TargetRejected / Timeout) is correct and tested") across
// every status/transport-failure case, using a fake HttpMessageHandler rather than real network
// calls - deterministic and independent of any real target's availability. The success path and
// the real SSRF-allowlist path are covered separately, for real, in HttpApiConnectorContractTests.

using System.Net;
using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Services;
using AgentPlatform.AgentToolkit.Domain.Enums;
using AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;
using AgentPlatform.AgentToolkit.Infrastructure.Options;
using AgentPlatform.AgentToolkit.Infrastructure.Sessions;
using AgentPlatform.AgentToolkit.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.ExternalServices;

/// <summary>Tests HttpApiConnector's HTTP status-code and transport-failure classification logic using a fake handler, independent of real network behavior.</summary>
public sealed class HttpApiConnectorClassificationTests
{
    /// <summary>Builds a real, connected <see cref="HttpApiConnector"/> whose HttpClient is backed by a fake handler that always allows the target and produces the given response/exception.</summary>
    /// <param name="responder">Produces the response (or throws) for every request the connector sends.</param>
    /// <returns>A connector already past <c>ConnectAsync</c>, ready for <c>InvokeAsync</c>.</returns>
    private static async Task<HttpApiConnector> BuildConnectedConnectorAsync(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
    {
        var connector = new HttpApiConnector(
            new FakeHttpClientFactory(new FakeHttpMessageHandler(responder)),
            new AllowAllOutboundUrlPolicy(),
            new DefaultOutputSummarizer(),
            Options.Create(new AgentToolkitOptions()),
            NullLogger<HttpApiConnector>.Instance);

        var session = new StaticSessionHandle(Guid.NewGuid(), "HttpApi", isActive: true, connection: new HttpConnectionInfo(null, null));
        await connector.ConnectAsync(session, CancellationToken.None);
        return connector;
    }

    /// <summary>Builds a fixed, valid tool invocation request for use by every test below.</summary>
    /// <returns>A request whose target/allowlist status is irrelevant, since <see cref="AllowAllOutboundUrlPolicy"/> always allows it.</returns>
    private static ToolInvocationRequest MakeRequest() =>
        new(Guid.NewGuid(), "n1", """{"method":"GET","url":"https://example.invalid/anything"}""");

    /// <summary>A URL that isn't absolute may still hold a bound secret, and this error text reaches engine history and the run timeline, so it must not echo the URL.</summary>
    [Fact]
    public async Task InvokeAsync_NonAbsoluteUrl_DoesNotEchoTheUrlInItsError()
    {
        var connector = await BuildConnectedConnectorAsync((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));

        var result = await connector.InvokeAsync(
            new ToolInvocationRequest(Guid.NewGuid(), "n1", """{"method":"GET","url":"relative/path?key=SECRETKEY"}"""),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ConnectorErrorCategory.TargetRejected, result.ErrorCategory);
        Assert.DoesNotContain("SECRETKEY", result.ErrorMessage);
    }

    /// <summary>A 5xx response or a 429 (rate-limited) must classify as Transient — likely to succeed on retry.</summary>
    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData((HttpStatusCode)429)]
    public async Task InvokeAsync_ServerErrorOrRateLimited_ClassifiesAsTransient(HttpStatusCode statusCode)
    {
        var connector = await BuildConnectedConnectorAsync((_, _) => Task.FromResult(new HttpResponseMessage(statusCode)));

        var result = await connector.InvokeAsync(MakeRequest(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ConnectorErrorCategory.Transient, result.ErrorCategory);
    }

    /// <summary>A non-timeout 4xx response must classify as TargetRejected — the request itself, not the target's availability, is the problem.</summary>
    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task InvokeAsync_ClientError_ClassifiesAsTargetRejected(HttpStatusCode statusCode)
    {
        var connector = await BuildConnectedConnectorAsync((_, _) => Task.FromResult(new HttpResponseMessage(statusCode)));

        var result = await connector.InvokeAsync(MakeRequest(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ConnectorErrorCategory.TargetRejected, result.ErrorCategory);
    }

    /// <summary>A 408 (Request Timeout) status code must classify as Timeout, distinct from a generic 4xx.</summary>
    [Fact]
    public async Task InvokeAsync_RequestTimeoutStatusCode_ClassifiesAsTimeout()
    {
        var connector = await BuildConnectedConnectorAsync((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)408)));

        var result = await connector.InvokeAsync(MakeRequest(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ConnectorErrorCategory.Timeout, result.ErrorCategory);
    }

    /// <summary>A <see cref="TaskCanceledException"/> not caused by the caller's own cancellation token must classify as Timeout (HttpClient's own configured timeout elapsing).</summary>
    [Fact]
    public async Task InvokeAsync_ClientSideCancellationNotRequestedByCaller_ClassifiesAsTimeout()
    {
        // TaskCanceledException surfaces from HttpClient when ITS OWN configured Timeout elapses,
        // distinct from the caller passing an already-cancelled token (ct.IsCancellationRequested
        // stays false in that case) - HttpApiConnector's catch clause distinguishes exactly this.
        var connector = await BuildConnectedConnectorAsync((_, _) => throw new TaskCanceledException("simulated client timeout"));

        var result = await connector.InvokeAsync(MakeRequest(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ConnectorErrorCategory.Timeout, result.ErrorCategory);
    }

    /// <summary>A transport-level <see cref="HttpRequestException"/> (connection reset, DNS failure, etc.) must classify as Transient.</summary>
    [Fact]
    public async Task InvokeAsync_HttpRequestException_ClassifiesAsTransient()
    {
        var connector = await BuildConnectedConnectorAsync((_, _) => throw new HttpRequestException("simulated connection reset"));

        var result = await connector.InvokeAsync(MakeRequest(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ConnectorErrorCategory.Transient, result.ErrorCategory);
    }

    /// <summary>A 200 response returns success with the body embedded in the structured output.</summary>
    [Fact]
    public async Task InvokeAsync_SuccessStatusCode_ReturnsSuccessAndTrimmedOutput()
    {
        var connector = await BuildConnectedConnectorAsync((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true}") }));

        var result = await connector.InvokeAsync(MakeRequest(), CancellationToken.None);

        Assert.True(result.Success);
        Assert.Contains("\"statusCode\":200", result.OutputJson);
        Assert.False(result.WasTruncated);
    }

    /// <summary>A response body exceeding the configured budget is trimmed by the shared <see cref="DefaultOutputSummarizer"/> before being returned.</summary>
    [Fact]
    public async Task InvokeAsync_LargeResponseBody_IsTruncatedByTheSharedSummarizer()
    {
        var largeBody = new string('x', 10_000);
        var connector = await BuildConnectedConnectorAsync((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(largeBody) }));

        var result = await connector.InvokeAsync(MakeRequest(), CancellationToken.None);

        Assert.True(result.Success);
        Assert.True(result.WasTruncated);
        Assert.True(result.OutputJson!.Length < largeBody.Length);
    }

    /// <summary>
    /// Regression test for the security-agent review's Host-header-bypass finding: a caller
    /// cannot use tool-call arguments to override the request's Host, Authorization, or other
    /// connection-level headers — the outgoing request must reflect only what the connector
    /// itself set (the URI's own host, the session's own Authorization value), never a
    /// caller-supplied override that could redirect the request to a co-located internal
    /// virtual host or smuggle in a second, attacker-chosen credential.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_DisallowedCallerHeaders_AreIgnored_NotSentOnTheWire()
    {
        HttpRequestMessage? capturedRequest = null;
        var connector = await BuildConnectedConnectorAsync((request, _) =>
        {
            capturedRequest = request;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        });

        var requestWithDisallowedHeaders = new ToolInvocationRequest(
            Guid.NewGuid(), "n1",
            """{"method":"GET","url":"https://example.invalid/anything","headers":{"Host":"internal-admin.example.corp","Authorization":"Bearer attacker-supplied-token","X-Custom":"fine"}}""");

        var result = await connector.InvokeAsync(requestWithDisallowedHeaders, CancellationToken.None);

        Assert.True(result.Success);
        Assert.NotNull(capturedRequest);
        Assert.False(capturedRequest!.Headers.Contains("Host"));
        Assert.False(capturedRequest.Headers.TryGetValues("Authorization", out var authValues) && authValues.Contains("Bearer attacker-supplied-token"));
        Assert.True(capturedRequest.Headers.TryGetValues("X-Custom", out var customValues) && customValues.Contains("fine"));
    }
}
