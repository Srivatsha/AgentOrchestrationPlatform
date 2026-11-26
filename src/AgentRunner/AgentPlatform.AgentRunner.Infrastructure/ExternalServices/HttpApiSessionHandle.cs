// File: HttpApiSessionHandle.cs
// The concrete Agent Runtime ISessionHandle for the "HttpApi" target type - this chunk's own new
// ISessionProvider implementation (HttpApiSessionProvider.cs, same file's neighbor), added the
// same OCP way component-technical-specification.md §6 already establishes for TcpSessionHandle/
// "server-tcp": a new target type is a new ISessionProvider + ISessionHandle pair, never a change
// to Agent Runtime's own dispatch code (which this chunk does not, and per the pre-start review's
// Do-not list must not, edit).
//
// Implements IConnectionPayloadCarrier (this file's own small marker interface) so
// ToolkitSessionHandleAdapter.GetConnection<T> (the Toolkit-side of the ISessionHandle seam - see
// that file's own header for the full reconciliation) has a concrete, typed way to read the
// HttpConnectionInfo this handle carries, without reflection and without Agent Runtime's own
// ISessionHandle interface needing a GetConnection<T> member it was never designed with.
namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.Entities;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;
using AgentPlatform.AgentToolkit.Application.Dtos;

/// <summary>A concrete session's attached, connector-technology-specific payload - read by <see cref="ToolkitSessionHandleAdapter"/>.</summary>
public interface IConnectionPayloadCarrier
{
    /// <summary>The attached connection payload (e.g. an <see cref="HttpConnectionInfo"/>), or <c>null</c> if this session carries none.</summary>
    object? ConnectionPayload { get; }
}

/// <summary>Real Agent Runtime <see cref="ISessionHandle"/> for the <c>"HttpApi"</c> target type - no live socket, just the credential-bound connection info a Toolkit HTTP connector rides.</summary>
public sealed class HttpApiSessionHandle : ISessionHandle, IConnectionPayloadCarrier, ICredentialSessionHandle
{
    private readonly AgentSession _session;
    private readonly TimeProvider _timeProvider;

    /// <summary>The credential lease this session is bound to - needed by <see cref="HttpApiSessionProvider.CloseAsync"/> to revoke it.</summary>
    internal CredentialLease Lease { get; }

    /// <summary>The capacity-governor release token this session's <c>OpenAsync</c> call acquired.</summary>
    internal IDisposable CapacitySlot { get; }

    /// <inheritdoc/>
    public Guid LeaseId => Lease.LeaseId;

    /// <inheritdoc/>
    /// <remarks>Held in memory for the life of the session only; the redacted holder never prints a value.</remarks>
    public LeasedSecret? LeasedSecret => Lease.Secret;

    /// <inheritdoc/>
    public Guid? LinkId => Lease.LinkId;

    /// <inheritdoc/>
    public Guid? LinkRevisionId => Lease.LinkRevisionId;

    /// <inheritdoc/>
    public string? IssuedScopeName => Lease.Scope.ScopeName;

    /// <inheritdoc/>
    public SessionId Id => _session.Id;

    /// <inheritdoc/>
    public RunId RunId => _session.RunId;

    /// <inheritdoc/>
    public string TargetType => _session.TargetType;

    /// <inheritdoc/>
    public DateTimeOffset CredentialExpiresAt => _session.CredentialExpiresAt;

    /// <inheritdoc/>
    public bool IsOpen => _session.IsUsable(_timeProvider.GetUtcNow());

    /// <inheritdoc/>
    public object? ConnectionPayload { get; }

    /// <summary>
    /// Creates a handle over an already-opened <see cref="AgentSession"/> and the
    /// <see cref="HttpConnectionInfo"/> the provider resolved for it.
    /// </summary>
    /// <param name="session">The domain session this handle fronts - must already be Open.</param>
    /// <param name="connectionInfo">The base address/authorization payload a Toolkit HTTP connector reads via the adapter.</param>
    /// <param name="lease">The credential lease this session is bound to.</param>
    /// <param name="capacitySlot">The capacity-governor release token this session's OpenAsync call acquired.</param>
    /// <param name="timeProvider">The clock used for the <see cref="IsOpen"/> liveness check.</param>
    public HttpApiSessionHandle(AgentSession session, HttpConnectionInfo connectionInfo, CredentialLease lease, IDisposable capacitySlot, TimeProvider timeProvider)
    {
        _session = session;
        ConnectionPayload = connectionInfo;
        Lease = lease;
        CapacitySlot = capacitySlot;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Deterministically closes this session - called by <see cref="HttpApiSessionProvider.CloseAsync"/>, never anywhere else.
    /// </summary>
    /// <param name="closedAt">When the close happened.</param>
    internal void MarkClosed(DateTimeOffset closedAt)
    {
        _session.MarkClosed(closedAt);
        CapacitySlot.Dispose();
    }

    /// <summary>Same interface signature as every other Agent Runtime target's ISessionHandle - unused by the "HttpApi" target, since the Toolkit's own HttpApiConnector issues requests directly via <see cref="System.Net.Http.IHttpClientFactory"/>, not through this handle (see <see cref="ToolkitSessionHandleAdapter"/>'s header).</summary>
    /// <param name="command">Unused.</param>
    /// <param name="ct">Unused.</param>
    /// <exception cref="NotSupportedException">Always thrown - HTTP-based connectors never call this method.</exception>
    public Task<string> ExecuteCommandAsync(string command, CancellationToken ct) =>
        throw new NotSupportedException("HttpApiSessionHandle carries connection info for a Toolkit HTTP connector; it does not itself execute raw commands.");
}
