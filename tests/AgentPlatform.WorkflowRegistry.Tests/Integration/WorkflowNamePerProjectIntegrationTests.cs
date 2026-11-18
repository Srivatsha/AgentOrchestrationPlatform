// File: WorkflowNamePerProjectIntegrationTests.cs
// Real-SQL tests for per-project workflow name uniqueness (migration 0046). They drive the real
// EfWorkflowDefinitionStore against the real filtered unique indexes, and run the real migration
// script (up twice, down, up again), because uniqueness and reversibility are properties of the
// schema that a fake could not prove. The test class runs serially (assembly parallelism is off),
// so the briefly dropped indexes in the reversibility tests are never seen by another test.

using AgentPlatform.WorkflowRegistry.Application.Validation;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Integration;

/// <summary>Tests for per-project workflow names and for the 0046 migration script.</summary>
public sealed class WorkflowNamePerProjectIntegrationTests : IAsyncLifetime
{
    private static readonly UserId Caller = new(TestSupport.DevUserId);
    private const string Script = "0046_Registry_WorkflowNamesPerProject.sql";

    private readonly List<Guid> _projects = new();
    private readonly List<Guid> _workflows = new();
    private readonly string _suffix = Guid.NewGuid().ToString("N");

    /// <summary>Builds the real store under test.</summary>
    private static EfWorkflowDefinitionStore Store(WorkflowRegistryDbContext db) =>
        new(db, new DefaultGraphStructuralValidator(), TimeProvider.System);

    /// <summary>No shared setup; each test creates its own projects.</summary>
    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>Removes the workflows (no versions are created here) and then the projects.</summary>
    public async Task DisposeAsync()
    {
        await using var db = TestSupport.BuildContext();
        db.WorkflowDefinitions.RemoveRange(db.WorkflowDefinitions.Where(d => _workflows.Contains(d.WorkflowId)));
        await db.SaveChangesAsync();
        await using var conn = new SqlConnection(TestSupport.ConnectionString);
        await conn.OpenAsync();
        foreach (var p in _projects)
        {
            await using var cmd = new SqlCommand("DELETE FROM projects.Projects WHERE ProjectId = @P", conn);
            cmd.Parameters.AddWithValue("@P", p);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    /// <summary>Inserts a project for the dev tenant and tracks it for cleanup.</summary>
    private async Task<Guid> NewProjectAsync()
    {
        var id = Guid.NewGuid();
        await using var conn = new SqlConnection(TestSupport.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new SqlCommand(
            "INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, @N, 1, @U)", conn);
        cmd.Parameters.AddWithValue("@P", id);
        cmd.Parameters.AddWithValue("@T", TestSupport.DevTenantId);
        cmd.Parameters.AddWithValue("@N", $"WN-{id:N}");
        cmd.Parameters.AddWithValue("@U", TestSupport.DevUserId);
        await cmd.ExecuteNonQueryAsync();
        _projects.Add(id);
        return id;
    }

    /// <summary>Creates a workflow through a fresh real store and tracks it for cleanup.</summary>
    private async Task<WorkflowId> CreateAsync(string name, Guid? projectId)
    {
        await using var db = TestSupport.BuildContext();
        var id = await Store(db).CreateAsync(name, null, projectId, Caller);
        _workflows.Add(id.Value);
        return id;
    }

    /// <summary>The same name is allowed in two different projects.</summary>
    [Fact]
    public async Task SameName_AllowedInTwoProjects()
    {
        var a = await NewProjectAsync();
        var b = await NewProjectAsync();
        var name = $"Same-{_suffix}";
        var first = await CreateAsync(name, a);
        var second = await CreateAsync(name, b);
        Assert.NotEqual(first, second);
    }

    /// <summary>A collision inside one project is refused.</summary>
    [Fact]
    public async Task SameName_RefusedInsideOneProject()
    {
        var a = await NewProjectAsync();
        var name = $"Dup-{_suffix}";
        await CreateAsync(name, a);
        await Assert.ThrowsAsync<WorkflowNameAlreadyExistsException>(() => CreateAsync(name, a));
    }

    /// <summary>Workflows with no project stay unique among themselves.</summary>
    [Fact]
    public async Task SameName_RefusedAmongNoProjectWorkflows()
    {
        var name = $"NoProj-{_suffix}";
        await CreateAsync(name, null);
        await Assert.ThrowsAsync<WorkflowNameAlreadyExistsException>(() => CreateAsync(name, null));
    }

    /// <summary>The same name may exist in a project and with no project.</summary>
    [Fact]
    public async Task SameName_AllowedInProjectAndWithNoProject()
    {
        var a = await NewProjectAsync();
        var name = $"Mixed-{_suffix}";
        await CreateAsync(name, null);
        await CreateAsync(name, a);
    }

    /// <summary>A soft-deleted workflow does not block reuse of its name, in a project or without one.</summary>
    [Fact]
    public async Task SoftDeleted_DoesNotBlockNameReuse()
    {
        var a = await NewProjectAsync();
        var name = $"Del-{_suffix}";
        var inProject = await CreateAsync(name, a);
        var noProject = await CreateAsync(name, null);
        await using (var db = TestSupport.BuildContext())
        {
            await Store(db).DeleteAsync(inProject, Caller);
        }
        await using (var db = TestSupport.BuildContext())
        {
            await Store(db).DeleteAsync(noProject, Caller);
        }
        await CreateAsync(name, a);
        await CreateAsync(name, null);
    }

    /// <summary>Rename into a name used in the same project is refused; into a name used only elsewhere is allowed.</summary>
    [Fact]
    public async Task Rename_RefusedInSameProject_AllowedWhenOnlyUsedInAnotherProject()
    {
        var a = await NewProjectAsync();
        var b = await NewProjectAsync();
        var taken = $"Taken-{_suffix}";
        var other = $"Other-{_suffix}";
        await CreateAsync(taken, a);
        await CreateAsync(other, b);
        var mover = await CreateAsync($"Mover-{_suffix}", a);

        await using (var db = TestSupport.BuildContext())
        {
            await Assert.ThrowsAsync<WorkflowNameAlreadyExistsException>(() => Store(db).UpdateAsync(mover, taken, null));
        }
        await using (var db = TestSupport.BuildContext())
        {
            await Store(db).UpdateAsync(mover, other, null);
        }
        await using var check = TestSupport.BuildContext();
        Assert.Equal(other, (await Store(check).GetAsync(mover))!.Name);
    }

    /// <summary>
    /// The oracle is gone: a name that exists only in a project the caller cannot reach has no effect on a create in
    /// another project (the store reports no collision, so nothing about the hidden project can be inferred).
    /// </summary>
    [Fact]
    public async Task HiddenProjectName_DoesNotAffectCreateElsewhere()
    {
        var hidden = await NewProjectAsync();
        var mine = await NewProjectAsync();
        var name = $"Oracle-{_suffix}";
        await CreateAsync(name, hidden);
        await CreateAsync(name, mine);
        await CreateAsync(name, null);
    }
    /// <summary>
    /// Runs n creates of (name, projectId) released together, each on its own DbContext and real store.
    /// Returns the outcomes (an id, or the exception thrown) after tracking successes for cleanup.
    /// </summary>
    private async Task<List<object>> RaceAsync(int n, Func<int, (string Name, Guid? ProjectId)> arg)
    {
        using var barrier = new Barrier(n);
        var tasks = Enumerable.Range(0, n).Select(i => Task.Run(async () =>
        {
            var (name, projectId) = arg(i);
            await using var db = TestSupport.BuildContext();
            barrier.SignalAndWait();
            try { return (object)await Store(db).CreateAsync(name, null, projectId, Caller); }
            catch (Exception ex) { return ex; }
        })).ToArray();
        var results = await Task.WhenAll(tasks);
        foreach (var r in results.OfType<WorkflowId>()) _workflows.Add(r.Value);
        return results.ToList();
    }

    /// <summary>Counts live rows with a name in a project (or with no project).</summary>
    private static async Task<int> LiveRowsAsync(string name, Guid? projectId)
    {
        await using var db = TestSupport.BuildContext();
        return await db.WorkflowDefinitions.CountAsync(d => d.Name == name && d.ProjectId == projectId && d.DeletedAt == null);
    }

    /// <summary>Eight simultaneous creates of one name in one project: exactly one wins, the rest get the name-exists error.</summary>
    [Fact]
    public async Task Create_SameNameSameProject_ConcurrentCalls_ExactlyOneWins()
    {
        var a = await NewProjectAsync();
        var name = $"Race-{_suffix}";
        var results = await RaceAsync(8, _ => (name, a));
        Assert.Equal(1, results.OfType<WorkflowId>().Count());
        Assert.Equal(7, results.OfType<WorkflowNameAlreadyExistsException>().Count());
        Assert.Equal(1, await LiveRowsAsync(name, a));
    }

    /// <summary>Same race with no project (the NoProjectName index).</summary>
    [Fact]
    public async Task Create_SameNameNoProject_ConcurrentCalls_ExactlyOneWins()
    {
        var name = $"RaceNone-{_suffix}";
        var results = await RaceAsync(8, _ => (name, null));
        Assert.Equal(1, results.OfType<WorkflowId>().Count());
        Assert.Equal(7, results.OfType<WorkflowNameAlreadyExistsException>().Count());
        Assert.Equal(1, await LiveRowsAsync(name, null));
    }

    /// <summary>Parallel creates of one name in two projects both succeed.</summary>
    [Fact]
    public async Task Create_SameNameTwoProjects_ConcurrentCalls_BothSucceed()
    {
        var a = await NewProjectAsync();
        var b = await NewProjectAsync();
        var name = $"RaceTwo-{_suffix}";
        var results = await RaceAsync(2, i => (name, i == 0 ? a : b));
        Assert.Equal(2, results.OfType<WorkflowId>().Count());
        Assert.Equal(1, await LiveRowsAsync(name, a));
        Assert.Equal(1, await LiveRowsAsync(name, b));
    }


    /// <summary>Running the whole script body a second time changes nothing and does not fail.</summary>
    [Fact]
    public async Task Migration_IsIdempotent()
    {
        await RunAsync(ReadUp());
        await RunAsync(ReadUp());
        Assert.Equal(new[] { "UQ_WorkflowDefinitions_NoProjectName", "UQ_WorkflowDefinitions_ProjectName" }, await IndexNamesAsync());
    }

    /// <summary>
    /// The documented reverse restores the tenant-wide index, and the script re-applies cleanly afterwards. Runs against a throwaway copy of the
    /// table's shape (same columns, no rows, no indexes) so it never drops the real table's name protection while other tests run, and so it
    /// does not depend on the shared database being free of cross-project duplicates (which the other tests in this suite deliberately create:
    /// the reverse is documented to fail while any exist).
    /// </summary>
    [Fact]
    public async Task Migration_IsReversible_AndReappliable()
    {
        const string real = "registry.WorkflowDefinitions";
        var scratch = "registry.WfNameMig_" + Guid.NewGuid().ToString("N")[..10];
        string Up() => ReadUp().Replace(real, scratch, StringComparison.Ordinal);
        string Down() => ReadDown().Replace(real, scratch, StringComparison.Ordinal);
        async Task<string[]> ScratchIndexesAsync()
        {
            await using var conn = new SqlConnection(TestSupport.ConnectionString);
            await conn.OpenAsync();
            await using var cmd = new SqlCommand(
                "SELECT name FROM sys.indexes WHERE object_id = OBJECT_ID(@T) AND name LIKE 'UQ[_]WorkflowDefinitions[_]%' ORDER BY name", conn);
            cmd.Parameters.AddWithValue("@T", scratch);
            var names = new List<string>();
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) names.Add(r.GetString(0));
            return names.ToArray();
        }

        await RunAsync($"SELECT * INTO {scratch} FROM {real} WHERE 1 = 0;");
        try
        {
            await RunAsync(Up());
            Assert.Equal(new[] { "UQ_WorkflowDefinitions_NoProjectName", "UQ_WorkflowDefinitions_ProjectName" }, await ScratchIndexesAsync());
            await RunAsync(Down());
            Assert.Equal(new[] { "UQ_WorkflowDefinitions_TenantName" }, await ScratchIndexesAsync());
            await RunAsync(Down()); // the reverse is idempotent too
            Assert.Equal(new[] { "UQ_WorkflowDefinitions_TenantName" }, await ScratchIndexesAsync());
            await RunAsync(Up());
            Assert.Equal(new[] { "UQ_WorkflowDefinitions_NoProjectName", "UQ_WorkflowDefinitions_ProjectName" }, await ScratchIndexesAsync());
        }
        finally
        {
            await RunAsync($"DROP TABLE IF EXISTS {scratch};");
        }
    }

    /// <summary>
    /// The reverse refuses (loudly) when the same name now lives in two projects, and leaves the per-project
    /// indexes in place, so a failed reversal never leaves names unprotected.
    /// </summary>
    [Fact]
    public async Task Migration_Reverse_FailsSafelyWhenNamesDuplicateAcrossProjects()
    {
        var a = await NewProjectAsync();
        var b = await NewProjectAsync();
        var name = $"RevDup-{_suffix}";
        await CreateAsync(name, a);
        await CreateAsync(name, b);

        await Assert.ThrowsAsync<SqlException>(() => RunAsync(ReadDown()));
        Assert.Equal(new[] { "UQ_WorkflowDefinitions_NoProjectName", "UQ_WorkflowDefinitions_ProjectName" }, await IndexNamesAsync());
    }

    /// <summary>The EF model names the same indexes as the migration, so the two cannot drift silently.</summary>
    [Fact]
    public void EfModel_DeclaresTheMigrationIndexNames()
    {
        using var db = TestSupport.BuildContext();
        var entity = db.Model.FindEntityType(typeof(AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records.WorkflowDefinitionRecord))!;
        var names = entity.GetIndexes().Where(i => i.IsUnique).Select(i => i.GetDatabaseName()).OrderBy(n => n).ToArray();
        Assert.Equal(new[] { "UQ_WorkflowDefinitions_NoProjectName", "UQ_WorkflowDefinitions_ProjectName" }, names);
    }

    /// <summary>Lists the unique workflow-name indexes currently on registry.WorkflowDefinitions.</summary>
    private static async Task<string[]> IndexNamesAsync()
    {
        await using var conn = new SqlConnection(TestSupport.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new SqlCommand(
            "SELECT name FROM sys.indexes WHERE object_id = OBJECT_ID('registry.WorkflowDefinitions') AND name LIKE 'UQ[_]WorkflowDefinitions[_]%' ORDER BY name", conn);
        var names = new List<string>();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) names.Add(r.GetString(0));
        return names.ToArray();
    }

    /// <summary>Finds the migration script by walking up from the test binaries to the repository root.</summary>
    private static string[] ScriptLines()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var path = Path.Combine(dir.FullName, "src", "DataModel", "AgentPlatform.DataModel.Migrations", "Scripts", "Schema", Script);
            if (File.Exists(path)) return File.ReadAllLines(path);
            dir = dir.Parent;
        }
        throw new FileNotFoundException(Script);
    }

    /// <summary>The executable body of the script (every line that is not a "--DOWN> " reverse line).</summary>
    private static string ReadUp() => string.Join("\n", ScriptLines().Where(l => !l.StartsWith("--DOWN>", StringComparison.Ordinal)));

    /// <summary>The documented reverse script, taken from the header's "--DOWN> " lines.</summary>
    private static string ReadDown() => string.Join("\n",
        ScriptLines().Where(l => l.StartsWith("--DOWN>", StringComparison.Ordinal)).Select(l => l["--DOWN>".Length..].TrimStart()));

    /// <summary>Runs a script batch by batch, splitting on GO lines the way the migration runner does.</summary>
    private static async Task RunAsync(string script)
    {
        await using var conn = new SqlConnection(TestSupport.ConnectionString);
        await conn.OpenAsync();
        var batches = System.Text.RegularExpressions.Regex.Split(script, @"^\s*GO\s*$", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        foreach (var batch in batches.Where(b => !string.IsNullOrWhiteSpace(b)))
        {
            await using var cmd = new SqlCommand(batch, conn);
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
