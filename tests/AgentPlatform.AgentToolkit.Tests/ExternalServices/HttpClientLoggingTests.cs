// File: HttpClientLoggingTests.cs
// A real leak this suite exists to keep closed: IHttpClientFactory's default logging handlers write
// each full request URL at Info, and a URL can hold a bound secret. Goes through the real AddAgentToolkit
// registration, because that is where the handlers are attached or removed; only the network is faked.

using System.Net;
using AgentPlatform.AgentToolkit.Infrastructure.DependencyInjection;
using AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;
using AgentPlatform.AgentToolkit.Tests.TestDoubles;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.ExternalServices;

/// <summary>Proves the toolkit's HTTP client does not log request URLs.</summary>
public sealed class HttpClientLoggingTests
{
    /// <summary>Collects every formatted log line from every category.</summary>
    private sealed class CapturingLoggerProvider : ILoggerProvider, ILogger
    {
        /// <summary>Everything logged so far.</summary>
        public List<string> Lines { get; } = new();

        /// <inheritdoc />
        public ILogger CreateLogger(string categoryName) => this;

        /// <inheritdoc />
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        /// <inheritdoc />
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <inheritdoc />
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Lines)
            {
                Lines.Add(formatter(state, exception));
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
        }
    }

    /// <summary>At every log level, a request leaves no trace of its path or query.</summary>
    [Fact]
    public async Task ToolkitClient_DoesNotLogTheRequestUrl()
    {
        var capture = new CapturingLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(capture).SetMinimumLevel(LogLevel.Trace));
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:AgentToolkit"] = "Server=.;Database=unused;" })
            .Build();
        services.AddAgentToolkit(configuration);
        services.AddHttpClient(HttpApiConnector.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new FakeHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        await using var provider = services.BuildServiceProvider();

        var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(HttpApiConnector.HttpClientName);
        await client.GetAsync("https://api.example.test/v1/SECRETPATH?key=SECRETKEY");

        var log = string.Join("\n", capture.Lines);
        Assert.DoesNotContain("SECRETPATH", log);
        Assert.DoesNotContain("SECRETKEY", log);
    }
}
