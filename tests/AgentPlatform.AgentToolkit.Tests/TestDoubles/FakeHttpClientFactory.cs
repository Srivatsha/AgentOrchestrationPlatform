// File: FakeHttpClientFactory.cs
// A minimal, real IHttpClientFactory (not a mocking-framework proxy) that always returns an
// HttpClient built on a supplied FakeHttpMessageHandler, regardless of the requested client name
// - sufficient for tests that construct HttpApiConnector directly rather than through DI.

namespace AgentPlatform.AgentToolkit.Tests.TestDoubles;

/// <summary>An <see cref="IHttpClientFactory"/> that always hands back an <see cref="HttpClient"/> wrapping a fixed handler.</summary>
public sealed class FakeHttpClientFactory : IHttpClientFactory
{
    private readonly HttpMessageHandler _handler;

    /// <summary>Constructs the factory with the handler every produced client will use.</summary>
    /// <param name="handler">The handler to wrap in every <see cref="HttpClient"/> this factory produces.</param>
    public FakeHttpClientFactory(HttpMessageHandler handler)
    {
        _handler = handler;
    }

    /// <summary>Returns a new <see cref="HttpClient"/> wrapping the fixed handler, ignoring <paramref name="name"/>.</summary>
    /// <param name="name">Ignored — this fake serves every named client identically.</param>
    /// <returns>A new <see cref="HttpClient"/> instance.</returns>
    public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
}
