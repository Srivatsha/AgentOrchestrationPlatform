// File: SetProviderKeyHttpRequestTests.cs
// Unit test (build-llm-provider-settings, revision cycle 1): the PUT body type that carries a provider key
// must never print it, so a stray log line or exception text that formats the request cannot leak the key.

using AgentPlatform.WebApiGateway.Api.Contracts;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Unit;

public sealed class SetProviderKeyHttpRequestTests
{
    private const string FakeKey = "sk-test-request-body-0123456789";

    /// <summary>ToString and string interpolation print a redacted placeholder, never the key or any part of it.</summary>
    [Fact]
    public void ToString_RedactsTheKey()
    {
        var request = new SetProviderKeyHttpRequest(FakeKey);

        var text = request.ToString();
        var interpolated = $"{request}";

        Assert.DoesNotContain(FakeKey, text);
        Assert.DoesNotContain("0123456789", text);
        Assert.Contains("redacted", text);
        Assert.Equal(text, interpolated);
        Assert.Contains("(none)", new SetProviderKeyHttpRequest(null).ToString());
    }

    /// <summary>The key is still readable by the controller (redaction affects printing only).</summary>
    [Fact]
    public void ApiKey_StillAvailableToTheController()
    {
        Assert.Equal(FakeKey, new SetProviderKeyHttpRequest(FakeKey).ApiKey);
    }
}
