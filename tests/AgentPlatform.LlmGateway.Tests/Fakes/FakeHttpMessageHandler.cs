// File: FakeHttpMessageHandler.cs
// A minimal, hand-written HttpMessageHandler test double used by every provider-adapter unit test
// (Anthropic, OpenAI, Vault) to assert exactly what request shape an adapter sends and to return a
// canned response, without any real network call - this is the "mocked HttpMessageHandler"
// referenced throughout this component's honest verification-status comments.

using System.Net;

namespace AgentPlatform.LlmGateway.Tests.Fakes;

/// <summary>
/// Captures the last request it received and returns a caller-supplied response, or throws a
/// caller-supplied exception, standing in for a real network call in adapter unit tests.
/// </summary>
public sealed class FakeHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

    /// <summary>The most recent request this handler received, captured for assertions.</summary>
    public HttpRequestMessage? LastRequest { get; private set; }

    /// <summary>The most recent request's body content, read and cached synchronously so assertions can inspect it after the request stream is otherwise disposed.</summary>
    public string? LastRequestBody { get; private set; }

    /// <summary>Creates the handler over a response-producing function.</summary>
    /// <param name="respond">Given the captured request, returns the response to hand back (or throws, to simulate a network fault).</param>
    public FakeHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

    /// <summary>Convenience factory for the common case of a fixed status code and JSON body.</summary>
    /// <param name="statusCode">The status code to return.</param>
    /// <param name="jsonBody">The response body content (already-serialized JSON), or null for an empty body.</param>
    public static FakeHttpMessageHandler WithFixedResponse(HttpStatusCode statusCode, string? jsonBody) =>
        new(_ => new HttpResponseMessage(statusCode)
        {
            Content = jsonBody is null ? null : new StringContent(jsonBody, System.Text.Encoding.UTF8, "application/json")
        });

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Capture the request and its body content for later assertions.
    /// 2. Invoke the caller-supplied response function and return its result.
    /// </remarks>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        LastRequest = request;
        LastRequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return _respond(request);
    }
}
