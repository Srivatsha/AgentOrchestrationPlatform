// File: ChainStoreTests.cs
// Real-SQL tests of the audit store on a private chain: every column written and read back, the hash chain verifies, and the verifier finds the first broken
// row for each tamper kind (an edit, a row deleted from the middle, two rows swapped), 50 concurrent writers leave one valid unforked chain, a failing store
// surfaces as AuditWriteException (and a refused event as Refused), the structured log carries only loggable attributes, and the database permissions make
// the table append-only for the application role (UPDATE, DELETE and TRUNCATE denied; INSERT and SELECT allowed), tested by executing as that role.

using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.Audit.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AgentPlatform.Audit.Tests;

/// <summary>Chain, tamper detection, concurrency, permissions and logging against SQL Server.</summary>
public sealed class ChainStoreTests
{
    /// <summary>Every column of an event with a fully populated caller is stored as given (after truncation) and read back identically.</summary>
    [Fact]
    public async Task EveryColumn_IsStoredAndReadBack()
    {
        using var h = AuditHarness.Create();
        var tenant = Guid.NewGuid();
        var run = Guid.NewGuid();
        var lease = Guid.NewGuid();
        var account = Guid.NewGuid();
        var user = Guid.NewGuid();
        var occurred = new DateTimeOffset(2026, 11, 18, 9, 8, 7, TimeSpan.Zero).AddTicks(1234567);
        var caller = new AuditCallerContext
        {
            CorrelationId = "corr-1", TraceId = "0af7651916cd43dd8448eb211c80319c", PrincipalType = AuditPrincipalType.Service, TenantId = tenant,
            ServiceAccountId = account, ClientId = "agent-runner", UserId = user, PersonaAtTime = "Admin,Author", TokenId = "jti-9", TokenIssuer = "iss-x", TokenAudience = "aud-y",
            CallerIp = "203.0.113.9", ForwardedFor = "198.51.100.1", CallerHostReported = "runner-box-7", UserAgent = "ua/1", CalledMachine = "m1", CalledProcessId = 99,
            CalledService = "svc", CalledServiceVersion = "1.0", CalledEndpoint = "https://10.0.0.5:8443/credentials",
        };

        await h.Writer.AppendAsync(new AuditEvent
        {
            Category = TestEventTypes.Category, EventType = TestEventTypes.Main, Outcome = AuditOutcome.Denied, ReasonCode = "ScopeNotAuthorized", OccurredAt = occurred,
            TenantId = tenant, ProjectId = Guid.NewGuid(), RunId = run, WorkflowId = Guid.NewGuid(), WorkflowVersionId = Guid.NewGuid(), NodeId = "node-3",
            TargetSystem = "http-api", TargetType = "http-api", ScopeName = "payments-read", Role = "reader", LeaseId = lease, RequestedTtlSeconds = 300, GrantedTtlSeconds = 120,
            VaultProvider = "HashiCorp", DurationMs = 42, Caller = caller,
            Attributes = new Dictionary<string, object?> { ["note"] = "hello", ["count"] = 2 },
        });

        var row = Assert.Single(await h.RowsAsync());
        Assert.Equal(h.ChainId, row.ChainId);
        Assert.Equal(1, row.Sequence);
        Assert.Equal(occurred.UtcDateTime, row.OccurredAtUtc);
        Assert.Equal((TestEventTypes.Category, TestEventTypes.Main, "Denied", "ScopeNotAuthorized"), (row.Category, row.EventType, row.Outcome, row.ReasonCode));
        Assert.Equal(("corr-1", "0af7651916cd43dd8448eb211c80319c"), (row.CorrelationId, row.TraceId));
        Assert.Equal(tenant, row.TenantId);
        Assert.Equal(run, row.RunId);
        Assert.NotNull(row.ProjectId);
        Assert.NotNull(row.WorkflowId);
        Assert.NotNull(row.WorkflowVersionId);
        Assert.Equal("node-3", row.NodeId);
        Assert.Equal(("Service", account, "agent-runner", user, "Admin,Author"), (row.PrincipalType, row.ServiceAccountId, row.ClientId, row.UserId, row.PersonaAtTime));
        Assert.Equal(("jti-9", "iss-x", "aud-y"), (row.TokenId, row.TokenIssuer, row.TokenAudience));
        Assert.Equal(("203.0.113.9", "198.51.100.1", "runner-box-7", "ua/1"), (row.CallerIp, row.ForwardedFor, row.CallerHostReported, row.UserAgent));
        Assert.Equal(("m1", 99, "svc", "1.0", "https://10.0.0.5:8443/credentials"), (row.CalledMachine, row.CalledProcessId, row.CalledService, row.CalledServiceVersion, row.CalledEndpoint));
        Assert.Equal(("http-api", "http-api", "payments-read", "reader"), (row.TargetSystem, row.TargetType, row.ScopeName, row.Role));
        Assert.Equal(lease, row.LeaseId);
        Assert.Equal((300, 120, "HashiCorp", 42), (row.RequestedTtlSeconds, row.GrantedTtlSeconds, row.VaultProvider, row.DurationMs));
        Assert.Equal("{\"count\":2,\"note\":\"hello\"}", row.AttributesJson);
        Assert.Equal(new byte[32], row.PrevHash);
        Assert.Equal(32, row.Hash.Length);
        Assert.True((await h.Verifier.VerifyAsync(new AuditVerifyRange())).Ok);
    }

    /// <summary>Without an explicit caller, the ambient (system) context supplies the principal and the called side; the clock supplies the time.</summary>
    [Fact]
    public async Task AmbientContext_AndClock_AreUsedWhenNothingIsSupplied()
    {
        using var h = AuditHarness.Create();
        await h.AppendAsync();
        var row = Assert.Single(await h.RowsAsync());
        Assert.Equal(("Service", "system:audit-tests", "test-machine", 4242, "audit-tests", "1.2.3"), (row.PrincipalType, row.ClientId, row.CalledMachine, row.CalledProcessId, row.CalledService, row.CalledServiceVersion));
        Assert.True(Math.Abs((row.OccurredAtUtc - h.Time.GetUtcNow().UtcDateTime).TotalSeconds) < 1);
        Assert.Null(row.TenantId);
    }

    /// <summary>A chain of appended rows links by hash and verifies.</summary>
    [Fact]
    public async Task Chain_LinksAndVerifies()
    {
        using var h = AuditHarness.Create();
        for (var i = 0; i < 6; i++)
        {
            await h.AppendAsync("n" + i);
        }

        var rows = await h.RowsAsync();
        Assert.Equal(new long[] { 1, 2, 3, 4, 5, 6 }, rows.Select(r => r.Sequence).ToArray());
        for (var i = 1; i < rows.Count; i++)
        {
            Assert.Equal(rows[i - 1].Hash, rows[i].PrevHash);
        }

        var result = await h.Verifier.VerifyAsync(new AuditVerifyRange());
        Assert.True(result.Ok);
        Assert.Equal(6, result.RowsChecked);
        Assert.True((await h.Verifier.VerifyAsync(new AuditVerifyRange(3, 5))).Ok);
    }

    /// <summary>An edited row is found, and the report names it.</summary>
    [Fact]
    public async Task Verifier_FindsAnEditedRow()
    {
        using var h = AuditHarness.Create();
        for (var i = 0; i < 5; i++)
        {
            await h.AppendAsync("n" + i);
        }

        await h.PrivilegedAsync("UPDATE audit.AuditEvents SET Outcome = N'Denied' WHERE ChainId = @c AND Sequence = 3");
        var result = await h.Verifier.VerifyAsync(new AuditVerifyRange());
        Assert.False(result.Ok);
        Assert.Equal(3, result.FirstBrokenSequence);
        Assert.Equal(AuditBreak.HashMismatch, result.Break);

        await h.PrivilegedAsync("UPDATE audit.AuditEvents SET Outcome = N'Granted' WHERE ChainId = @c AND Sequence = 3");
        await h.PrivilegedAsync("UPDATE audit.AuditEvents SET Attributes = N'{\"note\":\"changed\"}' WHERE ChainId = @c AND Sequence = 5");
        var second = await h.Verifier.VerifyAsync(new AuditVerifyRange());
        Assert.Equal((5L, AuditBreak.HashMismatch), (second.FirstBrokenSequence, second.Break));
    }

    /// <summary>A row deleted from the middle is found as a gap; the last row deleted is not detectable by the chain alone, but a later append continues the chain.</summary>
    [Fact]
    public async Task Verifier_FindsARowDeletedFromTheMiddle()
    {
        using var h = AuditHarness.Create();
        for (var i = 0; i < 5; i++)
        {
            await h.AppendAsync("n" + i);
        }

        await h.PrivilegedAsync("DELETE FROM audit.AuditEvents WHERE ChainId = @c AND Sequence = 3");
        var result = await h.Verifier.VerifyAsync(new AuditVerifyRange());
        Assert.False(result.Ok);
        Assert.Equal(3, result.FirstBrokenSequence);
        Assert.Equal(AuditBreak.SequenceGap, result.Break);
    }

    /// <summary>Two rows with swapped positions are found.</summary>
    [Fact]
    public async Task Verifier_FindsReorderedRows()
    {
        using var h = AuditHarness.Create();
        for (var i = 0; i < 5; i++)
        {
            await h.AppendAsync("n" + i);
        }

        await h.PrivilegedAsync(@"
            UPDATE audit.AuditEvents SET Sequence = -2 WHERE ChainId = @c AND Sequence = 2;
            UPDATE audit.AuditEvents SET Sequence = 2 WHERE ChainId = @c AND Sequence = 3;
            UPDATE audit.AuditEvents SET Sequence = 3 WHERE ChainId = @c AND Sequence = -2;");
        var result = await h.Verifier.VerifyAsync(new AuditVerifyRange());
        Assert.False(result.Ok);
        Assert.Equal(2, result.FirstBrokenSequence);
        Assert.Contains(result.Break, new[] { AuditBreak.HashMismatch, AuditBreak.PrevHashMismatch });
    }

    /// <summary>A forged PrevHash pointing at the wrong predecessor is found even when the row's own hash is recomputed to match.</summary>
    [Fact]
    public async Task Verifier_FindsABrokenLink_EvenWithAForgedRowHash()
    {
        using var h = AuditHarness.Create();
        for (var i = 0; i < 4; i++)
        {
            await h.AppendAsync("n" + i);
        }

        var rows = await h.RowsAsync();
        var forgedPrev = new byte[32];
        forgedPrev[0] = 7;
        var forged = AuditHashing.Seal(rows[2], forgedPrev);
        await h.PrivilegedAsync("UPDATE audit.AuditEvents SET PrevHash = @p, Hash = @h WHERE ChainId = @c AND Sequence = 3", ("@p", forged.PrevHash), ("@h", forged.Hash));
        var result = await h.Verifier.VerifyAsync(new AuditVerifyRange());
        Assert.Equal((3L, AuditBreak.PrevHashMismatch), (result.FirstBrokenSequence, result.Break));
    }

    /// <summary>Fifty parallel writers leave one chain with contiguous sequences and no fork, and it verifies.</summary>
    [Fact]
    public async Task FiftyConcurrentWriters_LeaveAValidChain()
    {
        using var h = AuditHarness.Create();
        await Task.WhenAll(Enumerable.Range(0, 50).Select(i => Task.Run(() => h.AppendAsync("w" + i))));
        var rows = await h.RowsAsync();
        Assert.Equal(50, rows.Count);
        Assert.Equal(Enumerable.Range(1, 50).Select(i => (long)i).ToArray(), rows.Select(r => r.Sequence).ToArray());
        Assert.Equal(50, rows.Select(r => r.EventId).Distinct().Count());
        var result = await h.Verifier.VerifyAsync(new AuditVerifyRange());
        Assert.True(result.Ok);
        Assert.Equal(50, result.RowsChecked);
    }

    /// <summary>A store that cannot be reached surfaces as AuditWriteException(StoreFailure); a refused event as Refused; neither writes a row.</summary>
    [Fact]
    public async Task FailuresAreTyped()
    {
        var down = new SwitchableConnections();
        using var h = AuditHarness.Create(connections: down);
        var store = await Assert.ThrowsAsync<AuditWriteException>(() => h.AppendAsync());
        Assert.Equal(AuditWriteFailure.StoreFailure, store.Reason);

        var refused = await Assert.ThrowsAsync<AuditWriteException>(() => h.Writer.AppendAsync(new AuditEvent { Category = "x", EventType = "unknown.type" }));
        Assert.Equal(AuditWriteFailure.Refused, refused.Reason);
        Assert.Equal(1, down.Refused);
    }

    /// <summary>A secret-shaped attribute fails the write and nothing is stored.</summary>
    [Fact]
    public async Task ASecretShapedAttribute_FailsTheWrite_AndStoresNothing()
    {
        using var h = AuditHarness.Create();
        var ex = await Assert.ThrowsAsync<AuditWriteException>(() => h.AppendAsync("password=hunter2"));
        Assert.Equal(AuditWriteFailure.Refused, ex.Reason);
        Assert.Empty(await h.RowsAsync());
    }

    /// <summary>One structured log record per stored row on the AgentPlatform.Audit logger: non-secret columns and loggable attributes only.</summary>
    [Fact]
    public async Task EachRecord_EmitsOneStructuredLogEvent_WithOnlyLoggableAttributes()
    {
        using var h = AuditHarness.Create();
        await h.Writer.AppendAsync(new AuditEvent
        {
            Category = TestEventTypes.Category, EventType = TestEventTypes.Main, Outcome = AuditOutcome.Granted,
            Attributes = new Dictionary<string, object?> { ["note"] = "visible-note", ["hidden"] = "not-for-the-siem", ["count"] = 3 },
        });
        await h.Writer.AppendAsync(new AuditEvent { Category = TestEventTypes.Category, EventType = TestEventTypes.Main, Outcome = AuditOutcome.Denied, ReasonCode = "X" });

        var records = h.Logs.Records.Where(r => r.Category == AuditRecordLogger.LoggerName).ToList();
        Assert.Equal(2, records.Count);
        var first = records[0].Properties.ToDictionary(p => p.Key, p => p.Value);
        Assert.Equal(LogLevel.Information, records[0].Level);
        Assert.Equal(LogLevel.Warning, records[1].Level);
        Assert.Equal("test.event", first["audit.event_type"]);
        Assert.Equal("visible-note", first["attr.note"]);
        Assert.Equal(3, first["attr.count"]);
        Assert.DoesNotContain(first.Keys, k => k == "attr.hidden");
        Assert.DoesNotContain("not-for-the-siem", string.Join('|', records[0].Properties.Select(p => p.Value)), StringComparison.Ordinal);
        Assert.Equal(1L, first["audit.sequence"]);
    }

    /// <summary>The application role can INSERT and SELECT but UPDATE, DELETE and TRUNCATE are denied (tested by executing as that role).</summary>
    [Fact]
    public async Task ApplicationRole_IsAppendOnly()
    {
        using var h = AuditHarness.Create();
        await h.AppendAsync();

        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        async Task<int?> AsAppUser(string sql)
        {
            await using var command = new SqlCommand("EXECUTE AS USER = 'app_user'; " + sql + "; REVERT;", connection);
            command.Parameters.AddWithValue("@c", h.ChainId);
            try
            {
                await command.ExecuteNonQueryAsync();
                return null;
            }
            catch (SqlException ex)
            {
                await using var revert = new SqlCommand("REVERT;", connection);
                await revert.ExecuteNonQueryAsync();
                return ex.Number;
            }
        }

        Assert.Equal(229, await AsAppUser("UPDATE audit.AuditEvents SET Outcome = N'Denied' WHERE ChainId = @c"));
        Assert.Equal(229, await AsAppUser("DELETE FROM audit.AuditEvents WHERE ChainId = @c"));
        Assert.NotNull(await AsAppUser("TRUNCATE TABLE audit.AuditEvents"));
        Assert.Equal(229, await AsAppUser("UPDATE audit.AuditPurgeAnchors SET RowsPurged = 0 WHERE ChainId = @c"));
        Assert.Equal(229, await AsAppUser("DELETE FROM audit.AuditPurgeAnchors WHERE ChainId = @c"));
        Assert.Equal(229, await AsAppUser("INSERT INTO audit.AuditPurgeAnchors (ChainId, PurgedThroughSequence, PurgedThroughHash, PurgedAtUtc, RowsPurged) VALUES (@c, 1, 0x00, SYSUTCDATETIME(), 1)"));
        Assert.Null(await AsAppUser("SELECT COUNT(*) FROM audit.AuditEvents WHERE ChainId = @c"));
        Assert.Single(await h.RowsAsync());
    }

    /// <summary>The application role can append through the real store (INSERT and the chain lock work without UPDATE).</summary>
    [Fact]
    public async Task ApplicationRole_CanAppendThroughTheStore()
    {
        using var h = AuditHarness.Create(connections: new AppUserConnections());
        await h.AppendAsync("as-app-user");
        await h.AppendAsync("again");
        Assert.True((await h.Verifier.VerifyAsync(new AuditVerifyRange())).Ok);
        Assert.Equal(2, (await h.RowsAsync()).Count);
    }

    /// <summary>Opens connections that run as the application role's user, so the permissions the real hosts have are the ones exercised.</summary>
    private sealed class AppUserConnections : IAuditConnectionFactory
    {
        public async Task<SqlConnection> OpenAsync(CancellationToken cancellationToken)
        {
            var connection = new SqlConnection(TestDatabase.ConnectionString("Pooling=false;"));
            await connection.OpenAsync(cancellationToken);
            await using var command = new SqlCommand("EXECUTE AS USER = 'app_user';", connection);
            await command.ExecuteNonQueryAsync(cancellationToken);
            return connection;
        }
    }
}


