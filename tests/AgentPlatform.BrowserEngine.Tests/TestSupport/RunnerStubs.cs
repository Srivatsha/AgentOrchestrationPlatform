// File: RunnerStubs.cs
// Minimal stand-ins for the two seams PinnedToolBinding takes that a browser tool never uses: the connector registry (a browser tool never creates a connector) and the credential-backed
// session provider (a browser tool never opens a Runtime session; its credential comes through the secure-text lease). Any use fails the test loudly.

using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using IRuntimeSessionHandle = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionHandle;

namespace AgentPlatform.BrowserEngine.Tests.TestSupport;

/// <summary>A connector registry that must never be asked for a connector.</summary>
public sealed class UnusedConnectorRegistry : IConnectorRegistry
{
    /// <inheritdoc/>
    public IToolConnector CreateConnector(string connectorType) => throw new InvalidOperationException("A browser tool must never create a connector.");

    /// <inheritdoc/>
    public IReadOnlyCollection<string> GetRegisteredConnectorTypes() => Array.Empty<string>();
}

/// <summary>A session provider that must never be asked to open a session.</summary>
public sealed class UnusedSessionProvider : ISessionProvider
{
    /// <inheritdoc/>
    public string TargetType => "Browser";

    /// <inheritdoc/>
    public Task<IRuntimeSessionHandle> OpenAsync(SessionRequest request, CancellationToken ct) => throw new InvalidOperationException("A browser tool must never open a Runtime session.");

    /// <inheritdoc/>
    public Task CloseAsync(IRuntimeSessionHandle handle) => throw new InvalidOperationException("A browser tool must never close a Runtime session.");
}
