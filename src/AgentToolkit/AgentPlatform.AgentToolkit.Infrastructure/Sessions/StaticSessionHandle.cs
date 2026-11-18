// File: StaticSessionHandle.cs
// A minimal, real ISessionHandle implementation backed by fields fixed at construction time -
// not a mock/test-double framework object. Used by (a) this component's own contract-test suite
// to exercise ConnectAsync/InvokeAsync/DisconnectAsync against a real session shape without
// build-agent-runtime existing yet, and (b) Studio's future dry-run feature, which has no real
// Runtime session at all and needs some concrete ISessionHandle to hand a simulated connector.

using AgentPlatform.AgentToolkit.Application.Interfaces;

namespace AgentPlatform.AgentToolkit.Infrastructure.Sessions;

/// <summary>A fixed-value <see cref="ISessionHandle"/> - the connection payload and active flag are set once at construction and never change.</summary>
public sealed class StaticSessionHandle : ISessionHandle
{
    private readonly object? _connection;

    /// <inheritdoc />
    public Guid RunId { get; }

    /// <inheritdoc />
    public string TargetType { get; }

    /// <inheritdoc />
    public bool IsActive { get; }

    /// <summary>Constructs a session handle with fixed values.</summary>
    /// <param name="runId">The run this session belongs to.</param>
    /// <param name="targetType">The target type this session was opened against.</param>
    /// <param name="isActive">Whether the session should report itself as usable.</param>
    /// <param name="connection">The connector-technology-specific connection payload (e.g. an <c>HttpConnectionInfo</c>), or null if none.</param>
    public StaticSessionHandle(Guid runId, string targetType, bool isActive, object? connection)
    {
        RunId = runId;
        TargetType = targetType;
        IsActive = isActive;
        _connection = connection;
    }

    /// <summary>Returns the fixed connection payload if it matches the requested type.</summary>
    /// <typeparam name="TConnection">The connection payload type the caller expects.</typeparam>
    /// <returns>The payload cast to <typeparamref name="TConnection"/>, or null if absent or of a different type.</returns>
    public TConnection? GetConnection<TConnection>() where TConnection : class => _connection as TConnection;
}
