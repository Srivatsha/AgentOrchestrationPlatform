// File: FakeHttpMessageHandler.cs
// A minimal, real HttpMessageHandler (not a mocking-framework proxy) that returns whatever
// response/exception a test configures - used to test HttpApiConnector's status-code and
// transport-failure classification logic in isolation from any real network call or the SSRF
// connect callback, which is proven separately and for real in OutboundUrlAllowlistPolicyTests
// and HttpApiConnectorContractTests.

namespace AgentPlatform.AgentToolkit.Tests.TestDoubles;

/// <summary>An <see cref="HttpMessageHandler"/> whose response (or thrown exception) is supplied by the test.</summary>
public sealed class FakeHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

    /// <summary>Constructs the handler with the function that produces (or throws) the response for every request sent through it.</summary>
    /// <param name="responder">Produces the response, or throws, for each request.</param>
    public FakeHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
    {
        _responder = responder;
    }

    /// <summary>Invokes the configured responder instead of performing any real I/O.</summary>
    /// <param name="request">The outgoing request (inspected by tests via the responder closure, if needed).</param>
    /// <param name="cancellationToken">Propagated to the responder.</param>
    /// <returns>Whatever the configured responder returns.</returns>
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        _responder(request, cancellationToken);
}
