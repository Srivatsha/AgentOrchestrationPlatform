// File: ArtifactTestSupport.cs
// Shared arrange helpers of the artifact store tests: plain SQL against the test database named by AGENTPLATFORM_TEST_DATABASE (every
// test holds Test Settings (and Test Isolation as the other tenant) through TestTenantHold, whose purge removes the artifacts, runs and workflows it made; nothing inserts
// a tenant or a user: queue step 16, owner 2026-11-29), a random key ring per run (no key material is committed anywhere, C52) and a
// full real stack over a temporary Local folder: real SQL stores, real encryption, real Local backend.

using System.Security.Cryptography;
using AgentPlatform.Artifacts.Application;
using AgentPlatform.Artifacts.Application.Crypto;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Application.Services;
using AgentPlatform.Artifacts.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentPlatform.Artifacts.Tests;

/// <summary>A tenant, project, user and run created by plain SQL.</summary>
/// <param name="TenantId">The tenant.</param>
/// <param name="ProjectId">The project.</param>
/// <param name="UserId">The user.</param>
/// <param name="RunId">The run.</param>
internal sealed record ArtifactScope(Guid TenantId, Guid ProjectId, Guid UserId, Guid RunId);

/// <summary>The real stack over a temporary folder.</summary>
internal sealed class ArtifactStack : IDisposable
{
    /// <summary>The temporary root folder.</summary>
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "artifact-tests-" + Guid.NewGuid().ToString("N"));

    /// <summary>The Local backend.</summary>
    public IArtifactStore Store { get; }

    /// <summary>The SQL metadata store.</summary>
    public SqlArtifactMetadataStore Metadata { get; } = new(ArtifactTestSupport.ConnectionString);

    /// <summary>The key ring.</summary>
    public KeyRing Ring { get; }

    /// <summary>The limits (tests lower them).</summary>
    public ArtifactLimits Limits { get; } = new();

    /// <summary>The clock (tests move it).</summary>
    public TimeProvider Time { get; set; } = TimeProvider.System;

    /// <summary>Creates the stack with a ring holding the given keys.</summary>
    /// <param name="ring">The ring; a fresh random one when null.</param>
    /// <param name="store">The backend; a Local store over a temp folder when null.</param>
    public ArtifactStack(KeyRing? ring = null, IArtifactStore? store = null)
    {
        Ring = ring ?? ArtifactTestSupport.NewRing("k1").Ring;
        Store = store ?? new LocalArtifactStore(Root);
    }

    /// <summary>A writer over this stack's current parts.</summary>
    public ArtifactWriter Writer(IArtifactStore? store = null) => new(store ?? Store, Metadata, Ring, Limits, Time, NullLogger<ArtifactWriter>.Instance);

    /// <summary>A content reader over this stack.</summary>
    public ArtifactContentReader Reader() => new(Store, Metadata, Ring, Time);

    /// <summary>A purge service over this stack.</summary>
    public ArtifactPurgeService Purge() => new(Store, Metadata, Time, NullLogger<ArtifactPurgeService>.Instance);

    /// <summary>Deletes the temporary folder.</summary>
    public void Dispose()
    {
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }
}

/// <summary>SQL and key helpers.</summary>
internal static class ArtifactTestSupport
{
    /// <summary>The connection string of the test database.</summary>
    public static string ConnectionString { get; } = TestDatabase.ConnectionString();

    /// <summary>Makes a random ring with the given key ids (the first is active) and returns the base64 keys too.</summary>
    /// <param name="ids">The key ids.</param>
    /// <returns>The ring and the base64 text per id.</returns>
    public static (KeyRing Ring, Dictionary<string, string?> Base64) NewRing(params string[] ids)
    {
        var base64 = ids.ToDictionary(id => id, id => (string?)Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), StringComparer.Ordinal);
        return (KeyRing.Create(base64, ids[0]), base64);
    }

    /// <summary>Runs a statement.</summary>
    /// <param name="sql">The parameterised statement.</param>
    /// <param name="parameters">Name and value pairs.</param>
    public static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Runs a query and returns the first value as text.</summary>
    /// <param name="sql">The parameterised query.</param>
    /// <param name="parameters">Name and value pairs.</param>
    /// <returns>The value text.</returns>
    public static async Task<string?> ScalarAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Picks the held tenant (Test Settings, or Test Isolation for the other tenant) and one of its fixed users, and creates a project, workflow, version and run in it.</summary>
    /// <param name="other">True for the other tenant of a cross-tenant check.</param>
    /// <returns>The scope.</returns>
    public static async Task<ArtifactScope> NewScopeAsync(bool other = false)
    {
        var tenantId = other ? FixedTestData.TestIsolation : FixedTestData.TestSettings;
        var userId = TestTenantHold.For(tenantId).NextUser(tenantId);
        var projectId = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, @N, 1, @U);", ("@P", projectId), ("@T", tenantId), ("@N", FixedTestData.UniqueName("art-proj")), ("@U", userId));
        return new ArtifactScope(tenantId, projectId, userId, await NewRunAsync(tenantId, userId));
    }

    /// <summary>Creates another run in a tenant.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">The workflow author.</param>
    /// <returns>The run id.</returns>
    public static async Task<Guid> NewRunAsync(Guid tenantId, Guid userId)
    {
        var workflowId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        await ExecAsync("INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy) VALUES (@W, @T, @N, @U);", ("@W", workflowId), ("@T", tenantId), ("@N", "wf-" + workflowId.ToString("N")), ("@U", userId));
        await ExecAsync("INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId) VALUES (@V, @W, 1, '{}', 0x00, 'Draft', @U);", ("@V", versionId), ("@W", workflowId), ("@U", userId));
        await ExecAsync("INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, Status, DtfInstanceId, StartedAt) VALUES (@R, @T, @V, 'Running', @D, SYSUTCDATETIME());", ("@R", runId), ("@T", tenantId), ("@V", versionId), ("@D", "art-test-" + runId.ToString("N")));
        return runId;
    }

    /// <summary>A write request for the scope with a JSON document holding a marker.</summary>
    /// <param name="scope">The scope.</param>
    /// <param name="marker">Text inside the document, to prove no plaintext reaches storage.</param>
    /// <param name="records">Record count.</param>
    /// <returns>The request.</returns>
    public static ArtifactWriteRequest Request(ArtifactScope scope, string marker = "marker", int records = 3) =>
        new(scope.TenantId, scope.ProjectId, scope.RunId, Guid.NewGuid(), null, records,
            System.Text.Encoding.UTF8.GetBytes("{\"columns\":[],\"records\":[{\"v\":\"" + marker + "\"}],\"truncated\":false}"));
}
