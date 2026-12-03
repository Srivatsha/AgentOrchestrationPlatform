// File: CatalogTracking.cs
// Records the agents and tools the catalog tests create through the real writers (and the ones a test inserts by SQL), so they can be removed BY ID when the test process
// ends (queue step 16, owner decision 2026-11-29: tests share the fixed Test Main tenant and Acme Corp, never create tenants, and clean up after themselves).
// A recorder is a thin decorator around the REAL writer: every call is forwarded unchanged and only the id a Create call returns is remembered, so nothing the tests prove
// about the services changes. Removal at process exit deletes drafts (agent version links, agent versions, template tool links, the agent; tool versions, the tool), one
// transaction per row; a published version is protected by an immutability trigger and refuses the delete, which is expected: those rows carry "tst-" names, so
// scripts/dev-cleanup-test-data.ps1 removes them from the three fixed test tenants after an hour. Nothing here touches a tenant, user or role.
// The recorder also lets a test world (the template tests) ask "which agents did this world create", instead of counting a shared tenant.

using System.Collections.Concurrent;

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Remembers the ids of agents and tools created through the decorated writers; a child recorder also tells its parent.</summary>
internal sealed class CatalogRecorder
{
    private static readonly CatalogRecorder ProcessWide = StartProcessWide();

    private readonly ConcurrentQueue<Guid> _agents = new();

    private readonly ConcurrentQueue<Guid> _tools = new();

    private readonly CatalogRecorder? _parent;

    /// <summary>Creates a recorder that forwards what it learns to <paramref name="parent"/> (null for the process-wide one).</summary>
    /// <param name="parent">The recorder that also records every id, or null.</param>
    private CatalogRecorder(CatalogRecorder? parent) => _parent = parent;

    /// <summary>The recorder every actor reports to; its ids are removed when the test process ends.</summary>
    public static CatalogRecorder Process => ProcessWide;

    /// <summary>Creates a recorder for one test world; its ids are also reported to <see cref="Process"/>.</summary>
    /// <returns>The new recorder.</returns>
    public static CatalogRecorder ForWorld() => new(ProcessWide);

    /// <summary>The agent ids recorded so far.</summary>
    public IReadOnlyCollection<Guid> AgentIds => _agents.ToArray();

    /// <summary>The tool ids recorded so far.</summary>
    public IReadOnlyCollection<Guid> ToolIds => _tools.ToArray();

    /// <summary>Remembers a created agent (and tells the parent).</summary>
    /// <param name="agentId">The agent id.</param>
    public void AgentCreated(Guid agentId)
    {
        _agents.Enqueue(agentId);
        _parent?.AgentCreated(agentId);
    }

    /// <summary>Remembers a created tool (and tells the parent).</summary>
    /// <param name="toolId">The tool id.</param>
    public void ToolCreated(Guid toolId)
    {
        _tools.Enqueue(toolId);
        _parent?.ToolCreated(toolId);
    }

    /// <summary>Creates the process-wide recorder and registers the removal of everything it recorded for when the test process exits.</summary>
    /// <returns>The recorder.</returns>
    /// <remarks>Steps: 1. Create the recorder. 2. On ProcessExit remove the recorded agents, then the recorded tools (an agent's pins refer to tools). 3. Never throw.</remarks>
    private static CatalogRecorder StartProcessWide()
    {
        var recorder = new CatalogRecorder(null);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RemoveAll(recorder);
        return recorder;
    }

    /// <summary>Deletes every recorded agent and tool that has no published version, by id, one transaction each.</summary>
    /// <param name="recorder">The recorder whose ids are removed.</param>
    /// <remarks>Steps: 1. Open one connection to the test database. 2. For each agent delete its version links, versions, template links and the agent. 3. Same for tools. 4. A refusal (published version) rolls that row back and the next one continues.</remarks>
    private static void RemoveAll(CatalogRecorder recorder)
    {
        try
        {
            using var connection = new SqlConnection(CatalogTestSupport.ConnectionString);
            connection.Open();
            foreach (var agentId in recorder.AgentIds.Reverse())
            {
                TryDelete(connection, @"
                    DELETE l FROM agents.AgentVersionTools l JOIN agents.AgentVersions v ON v.AgentVersionId = l.AgentVersionId WHERE v.AgentId = @Id;
                    DELETE c FROM agents.AgentVersionCapabilities c JOIN agents.AgentVersions v ON v.AgentVersionId = c.AgentVersionId WHERE v.AgentId = @Id;
                    DELETE p FROM agents.AgentVersionDelegates p JOIN agents.AgentVersions v ON v.AgentVersionId IN (p.AgentVersionId, p.DelegateAgentVersionId) WHERE v.AgentId = @Id;
                    DELETE c FROM execution.RunAgentCalls c JOIN agents.AgentVersions v ON v.AgentVersionId = c.AgentVersionId WHERE v.AgentId = @Id;
                    DELETE FROM agents.AgentVersions WHERE AgentId = @Id;
                    DELETE FROM agents.AgentTemplateTools WHERE AgentId = @Id;
                    DELETE FROM agents.Agents WHERE AgentId = @Id;", agentId);
            }

            foreach (var toolId in recorder.ToolIds.Reverse())
            {
                TryDelete(connection, @"
                    DELETE FROM agents.AgentTemplateTools WHERE ToolId = @Id;
                    DELETE FROM agents.ToolVersions WHERE ToolId = @Id;
                    DELETE FROM agents.Tools WHERE ToolId = @Id;", toolId);
            }
        }
        catch (SqlException)
        {
            // The database is unreachable at exit; the "tst-" names let the cleanup script find what is left.
        }
    }

    /// <summary>Runs a delete batch in a transaction and rolls it back when SQL Server refuses (a published version, a pin, another row refers to it).</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="sql">The batch; it takes @Id.</param>
    /// <param name="id">The agent or tool id.</param>
    private static void TryDelete(SqlConnection connection, string sql, Guid id)
    {
        using var transaction = connection.BeginTransaction();
        try
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            command.CommandTimeout = 60;
            command.Parameters.AddWithValue("@Id", id);
            command.ExecuteNonQuery();
            transaction.Commit();
        }
        catch (SqlException)
        {
            try
            {
                transaction.Rollback();
            }
            catch (InvalidOperationException)
            {
                // The server already ended the transaction.
            }
        }
    }
}

/// <summary>The real agent writer with every created agent recorded.</summary>
internal sealed class RecordingAgentWriter : IAgentCatalogWriter
{
    private readonly IAgentCatalogWriter _inner;

    private readonly CatalogRecorder _recorder;

    /// <summary>Wraps the real writer.</summary>
    /// <param name="inner">The real writer.</param>
    /// <param name="recorder">Where created ids go.</param>
    public RecordingAgentWriter(IAgentCatalogWriter inner, CatalogRecorder recorder)
    {
        _inner = inner;
        _recorder = recorder;
    }

    /// <summary>Forwards, then records the new agent id.</summary>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The new agent id.</returns>
    public async Task<Guid> CreateAgentAsync(CreateAgentRequest request, CancellationToken cancellationToken)
    {
        var id = await _inner.CreateAgentAsync(request, cancellationToken);
        _recorder.AgentCreated(id);
        return id;
    }

    /// <inheritdoc/>
    public Task<Guid> SaveDraftVersionAsync(Guid agentId, AgentDraft draft, CancellationToken cancellationToken) => _inner.SaveDraftVersionAsync(agentId, draft, cancellationToken);

    /// <inheritdoc/>
    public Task<AgentPublishResult> PublishVersionAsync(Guid agentVersionId, string? expectedRowVersion, CancellationToken cancellationToken) =>
        _inner.PublishVersionAsync(agentVersionId, expectedRowVersion, cancellationToken);

    /// <inheritdoc/>
    public Task RecordTemplateToolsAsync(Guid agentId, IReadOnlyCollection<Guid> toolIds, CancellationToken cancellationToken) =>
        _inner.RecordTemplateToolsAsync(agentId, toolIds, cancellationToken);

    /// <inheritdoc/>
    public Task ArchiveAgentAsync(Guid agentId, CancellationToken cancellationToken) => _inner.ArchiveAgentAsync(agentId, cancellationToken);

    /// <inheritdoc/>
    public Task UpdateAgentAsync(Guid agentId, string? name, string? description, CancellationToken cancellationToken) =>
        _inner.UpdateAgentAsync(agentId, name, description, cancellationToken);
}

/// <summary>The real tool writer with every created tool recorded.</summary>
internal sealed class RecordingToolWriter : IToolCatalogWriter
{
    private readonly IToolCatalogWriter _inner;

    private readonly CatalogRecorder _recorder;

    /// <summary>Wraps the real writer.</summary>
    /// <param name="inner">The real writer.</param>
    /// <param name="recorder">Where created ids go.</param>
    public RecordingToolWriter(IToolCatalogWriter inner, CatalogRecorder recorder)
    {
        _inner = inner;
        _recorder = recorder;
    }

    /// <summary>Forwards, then records the new tool id.</summary>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The new tool id.</returns>
    public async Task<Guid> CreateToolAsync(CreateToolRequest request, CancellationToken cancellationToken)
    {
        var id = await _inner.CreateToolAsync(request, cancellationToken);
        _recorder.ToolCreated(id);
        return id;
    }

    /// <inheritdoc/>
    public Task<Guid> SaveDraftVersionAsync(Guid toolId, ToolDraft draft, CancellationToken cancellationToken) => _inner.SaveDraftVersionAsync(toolId, draft, cancellationToken);

    /// <inheritdoc/>
    public Task PublishVersionAsync(Guid toolVersionId, string? expectedRowVersion, CancellationToken cancellationToken) =>
        _inner.PublishVersionAsync(toolVersionId, expectedRowVersion, cancellationToken);

    /// <inheritdoc/>
    public Task ArchiveToolAsync(Guid toolId, CancellationToken cancellationToken) => _inner.ArchiveToolAsync(toolId, cancellationToken);

    /// <inheritdoc/>
    public Task UnarchiveToolAsync(Guid toolId, CancellationToken cancellationToken) => _inner.UnarchiveToolAsync(toolId, cancellationToken);
}
