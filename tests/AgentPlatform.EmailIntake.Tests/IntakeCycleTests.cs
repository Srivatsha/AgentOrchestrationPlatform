// File: IntakeCycleTests.cs
// [IMAP][DB] tests of the intake cycle against GreenMail and the real SQL stores: exactly once across restarts, two Runners and lease loss (EI-C29, EI-C30,
// EI-C34, EI-C49), revoke on every path (EI-C13), attachment allow-list and caps (EI-C22, EI-C25), duplicates (EI-C31), poison (EI-C35), UIDVALIDITY reset (EI-C33),
// connection no longer Active (EI-C04), the tenant rate limit (EI-C41), the marker password in no sink (EI-C12), audit content (EI-C43) and log content (EI-C44).

using System.Data;
using System.Text;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using AgentPlatform.EmailIntake.Infrastructure;
using AgentPlatform.EmailIntake.MailKit;
using Xunit;

namespace AgentPlatform.EmailIntake.Tests;

/// <summary>Shared helpers of the cycle tests.</summary>
internal static class Mailbox
{
    /// <summary>The marker sender address (scanned for in sinks that must not hold it).</summary>
    public const string MarkerSender = "ap-marker-7731@supplier.example";

    /// <summary>The marker subject.</summary>
    public const string MarkerSubject = "Invoice MARKER-SUBJECT-5521";

    /// <summary>The marker filename.</summary>
    public const string MarkerFile = "marker-file-8812.pdf";

    /// <summary>Empties INBOX and Processed and appends messages.</summary>
    public static void Reset(params string[] messages)
    {
        using var raw = new RawImap(GreenMailServer.User, GreenMailServer.MarkerPassword);
        raw.Command("CREATE \"Processed\"");
        raw.Clear("INBOX");
        raw.Clear("Processed");
        foreach (var m in messages)
        {
            raw.Append("INBOX", m);
        }
    }

    /// <summary>An invoice-like message with one PDF.</summary>
    public static string Invoice(int n, string? messageId = null) => MailMessages.Mixed(
        "ap" + n + "@supplier.example", "Invoice " + n, "Please pay invoice " + n, new[] { ("invoice-" + n + ".pdf", "application/pdf", Pdf(n)) }, messageId);

    /// <summary>A small distinct PDF.</summary>
    public static byte[] Pdf(int n) => Encoding.ASCII.GetBytes("%PDF-1.4\n% invoice " + n + "\n1 0 obj<<>>endobj\ntrailer<<>>\n%%EOF\n");
}

/// <summary>EI-C29, EI-C30, EI-C34, EI-C49: exactly once.</summary>
[Collection("GreenMailMailbox")]
public sealed class ExactlyOnceTests
{
    /// <summary>EI-C34, QA-L1: two Runners on the same intake (both believing they hold the lease), released together by a barrier at their first lease check, store each
    /// of 30 messages exactly once, with exactly 30 artifacts written (no attempt wrote an attachment for a message the other one stored).</summary>
    [ImapFact]
    public async Task TwoRunners_OneItemPerMessage()
    {
        Mailbox.Reset(Enumerable.Range(1, 30).Select(i => Mailbox.Invoice(i)).ToArray());
        var harness = await IntakeHarness.SeedAsync();
        var gate = new AsyncGate(2);
        var a = harness.RunAsync(GatedOnce(gate));
        var b = harness.RunAsync(GatedOnce(gate));
        await Task.WhenAll(a, b);
        await harness.RunAsync();
        Assert.Equal(30, await harness.CountAsync(IntakeMessageStates.Stored));
        Assert.Equal(30, await harness.CountAsync());
        Assert.Equal(30, harness.Artifacts.Stored.Values.Select(v => v.MessageId).Distinct().Count());
        Assert.Equal(30, harness.Artifacts.Stored.Count);
    }

    /// <summary>EI-C30, EI-C34, QA-L2: a Runner killed mid-cycle (claimed, nothing committed) is followed by a restart that stores each message once; exactly ONE orphan
    /// artifact (the crashed attempt's attachment, unreferenced, purged after 24 h by EI-R09) exists.</summary>
    [ImapFact]
    public async Task KillMidCycle_RestartCreatesNoDuplicate()
    {
        Mailbox.Reset(Mailbox.Invoice(1), Mailbox.Invoice(2), Mailbox.Invoice(3));
        var harness = await IntakeHarness.SeedAsync();
        var crashing = new CrashingMessageStore(new SqlIntakeMessageStore(() => IntakeHarness.ConnectionString), crashOnCommit: 2);
        await harness.RunAsync(cycle: harness.Cycle(messages: crashing));
        Assert.Equal(1, await harness.CountAsync(IntakeMessageStates.Stored));
        Assert.Equal(1, await harness.CountAsync(IntakeMessageStates.Claimed));

        // The crashed claim is stale only after five minutes: age it, as a restart five minutes later would see it.
        await IntakeHarness.ExecAsync("UPDATE intake.Messages SET ClaimedAt = DATEADD(MINUTE, -6, ClaimedAt) WHERE IntakeId = @I AND State = N'Claimed';", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId);
        await harness.RunAsync();
        Assert.Equal(3, await harness.CountAsync(IntakeMessageStates.Stored));
        Assert.Equal(3, await harness.CountAsync());
        Assert.Equal((4, 3, 1), await Orphans.CountAsync(harness));
    }

    /// <summary>EI-C34, QA-L3: the lease lost after the first message: nothing more is committed or marked and NO artifact is written after the loss; the next holder
    /// finishes without duplicates.</summary>
    [ImapFact]
    public async Task LeaseLossMidCycle_NoDuplicate()
    {
        Mailbox.Reset(Mailbox.Invoice(1), Mailbox.Invoice(2), Mailbox.Invoice(3));
        var harness = await IntakeHarness.SeedAsync();
        var checks = 0;
        var artifactsAtLoss = -1;
        var (code, counts) = await harness.RunAsync(_ =>
        {
            var held = Interlocked.Increment(ref checks) <= 4;
            if (!held && artifactsAtLoss < 0)
            {
                artifactsAtLoss = harness.Artifacts.Stored.Count;
            }

            return Task.FromResult(held);
        });
        Assert.Equal("LEASE_LOST", code);
        Assert.True(counts.Stored < 3);
        Assert.Equal(artifactsAtLoss, harness.Artifacts.Stored.Count);
        Assert.Equal(1, harness.Credentials.Revoked);
        await IntakeHarness.ExecAsync("UPDATE intake.Messages SET ClaimedAt = DATEADD(MINUTE, -6, ClaimedAt) WHERE IntakeId = @I AND State = N'Claimed';", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId);
        await harness.RunAsync();
        Assert.Equal(3, await harness.CountAsync(IntakeMessageStates.Stored));
        Assert.Equal(3, await harness.CountAsync());
    }

    /// <summary>EI-C49: demo-lab style invoices become one stored message each, with the attachment stored and the payload marked untrusted; the server keyword is set.</summary>
    [ImapFact]
    public async Task EmailIntakeEndToEndTests_DemoLabStyleInvoices_OneItemEach()
    {
        Mailbox.Reset(Enumerable.Range(1, 5).Select(i => Mailbox.Invoice(i)).ToArray());
        var harness = await IntakeHarness.SeedAsync();
        await harness.RunAsync();
        await harness.RunAsync();
        Assert.Equal(5, await harness.CountAsync(IntakeMessageStates.Stored));
        Assert.Equal(5, harness.Artifacts.Stored.Count);
        Assert.All(harness.Artifacts.Stored.Values, v => Assert.Equal("application/pdf", v.ContentType));
        var payload = await IntakeHarness.ScalarAsync<string>("SELECT TOP 1 PayloadJson FROM intake.Messages WHERE IntakeId = @I;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId);
        Assert.Contains("\"untrusted\":true", payload, StringComparison.Ordinal);
        using var raw = new RawImap(GreenMailServer.User, GreenMailServer.MarkerPassword);
        Assert.Equal(5, raw.Flags("INBOX").Count(l => l.Contains(IntakeKeywords.Processed, StringComparison.Ordinal)));
    }

    /// <summary>EI-C32, QA-H3 (Keyword mode): the commit succeeds, then the process dies before the server mark (the store goes dead and the cycle is cancelled). The restart
    /// marks the message once: one Stored row, ServerMarkedAt set, the keyword on the server, and no second artifact.</summary>
    [ImapFact]
    public async Task CrashAfterCommitBeforeMark_RestartMarksOnceNoDuplicate()
    {
        Mailbox.Reset(Mailbox.Invoice(1));
        var harness = await IntakeHarness.SeedAsync();
        await CrashAfterCommitAsync(harness);
        using (var raw = new RawImap(GreenMailServer.User, GreenMailServer.MarkerPassword))
        {
            Assert.DoesNotContain(IntakeKeywords.Processed, string.Join(" ", raw.Flags("INBOX")), StringComparison.Ordinal);
        }

        var (code, _) = await harness.RunAsync();

        Assert.Equal("OK", code);
        Assert.Equal(1, await harness.CountAsync(IntakeMessageStates.Stored));
        Assert.Equal(1, await harness.CountAsync());
        Assert.Equal(1, await IntakeHarness.ScalarAsync<int>("SELECT COUNT(*) FROM intake.Messages WHERE IntakeId = @I AND ServerMarkedAt IS NOT NULL;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId));
        Assert.Single(harness.Artifacts.Stored);
        using var after = new RawImap(GreenMailServer.User, GreenMailServer.MarkerPassword);
        Assert.Equal(1, after.Flags("INBOX").Count(l => l.Contains(IntakeKeywords.Processed, StringComparison.Ordinal)));
    }

    /// <summary>EI-C32, QA-H3 (Move mode): the same crash; the restart moves the message to the processed folder once (INBOX empty, one message there) and records
    /// ServerMarkedAt; one Stored row, one artifact.</summary>
    [ImapFact]
    public async Task CrashAfterCommitBeforeMark_MoveMode_RestartMovesOnce()
    {
        Mailbox.Reset(Mailbox.Invoice(1));
        var harness = await IntakeHarness.SeedAsync(IntakeProcessedActions.Move);
        await CrashAfterCommitAsync(harness);
        using (var raw = new RawImap(GreenMailServer.User, GreenMailServer.MarkerPassword))
        {
            Assert.Equal((1, 0), (raw.Count("INBOX"), raw.Count("Processed")));
        }

        var (code, _) = await harness.RunAsync();

        Assert.Equal("OK", code);
        Assert.Equal(1, await harness.CountAsync(IntakeMessageStates.Stored));
        Assert.Equal(1, await harness.CountAsync());
        Assert.Equal(1, await IntakeHarness.ScalarAsync<int>("SELECT COUNT(*) FROM intake.Messages WHERE IntakeId = @I AND ServerMarkedAt IS NOT NULL;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId));
        Assert.Single(harness.Artifacts.Stored);
        using var after = new RawImap(GreenMailServer.User, GreenMailServer.MarkerPassword);
        Assert.Equal((0, 1), (after.Count("INBOX"), after.Count("Processed")));
    }

    /// <summary>QA-N3 (EI-C36 with EI-C29): the Runner's cycle and the Platform API's dispatcher run AT THE SAME TIME on 20 GreenMail invoices (dispatcher passes keep
    /// running while the cycle stores and marks): every message ends Delivered exactly once, with exactly one queue item per message (20 items in the queue), 20 rows
    /// marked on the server (ServerMarkedAt), 20 server keywords and 20 artifacts.</summary>
    [ImapFact]
    public async Task CycleAndDispatcher_Concurrent_EachMessageDeliveredOnce()
    {
        Mailbox.Reset(Enumerable.Range(1, 20).Select(i => Mailbox.Invoice(i)).ToArray());
        var harness = await IntakeHarness.SeedAsync();
        var dispatcher = Dispatch.Service(store: new OneIntakeDispatchStore(harness.IntakeId));
        var cycleDone = 0;
        var passes = 0;
        var cycle = Task.Run(async () =>
        {
            try
            {
                await harness.RunAsync();
                await harness.RunAsync();
            }
            finally
            {
                Volatile.Write(ref cycleDone, 1);
            }
        });
        var dispatching = Task.Run(async () =>
        {
            while (Volatile.Read(ref cycleDone) == 0)
            {
                await dispatcher.PassAsync();
                passes++;
                await Task.Delay(10);
            }
        });

        await Task.WhenAll(cycle, dispatching);
        await dispatcher.PassAsync();

        Assert.True(passes > 0);
        Assert.Equal(20, await harness.CountAsync(IntakeMessageStates.Delivered));
        Assert.Equal(20, await harness.CountAsync());
        Assert.Equal(20, await IntakeHarness.ScalarAsync<int>(@"
SELECT COUNT(*) FROM intake.Messages m
WHERE m.IntakeId = @I AND (SELECT COUNT(*) FROM queues.QueueItems q WHERE q.Reference = CONCAT(N'email:', LOWER(CONVERT(NVARCHAR(36), m.MessageId)))) = 1
  AND m.QueueItemId = (SELECT q.ItemId FROM queues.QueueItems q WHERE q.Reference = CONCAT(N'email:', LOWER(CONVERT(NVARCHAR(36), m.MessageId))));", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId));
        Assert.Equal(20, await IntakeHarness.ScalarAsync<int>("SELECT COUNT(*) FROM queues.QueueItems q JOIN intake.Intakes i ON i.TargetQueueId = q.QueueId WHERE i.IntakeId = @I;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId));
        Assert.Equal(20, await IntakeHarness.ScalarAsync<int>("SELECT COUNT(*) FROM intake.Messages WHERE IntakeId = @I AND ServerMarkedAt IS NOT NULL;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId));
        Assert.Equal(20, harness.Artifacts.Stored.Count);
        using var raw = new RawImap(GreenMailServer.User, GreenMailServer.MarkerPassword);
        Assert.Equal(20, raw.Flags("INBOX").Count(l => l.Contains(IntakeKeywords.Processed, StringComparison.Ordinal)));
    }

    /// <summary>A lease check that waits at the gate on its first call (per runner), then always holds.</summary>
    internal static Func<CancellationToken, Task<bool>> GatedOnce(AsyncGate gate)
    {
        var first = 1;
        return async _ =>
        {
            if (Interlocked.Exchange(ref first, 0) == 1)
            {
                await gate.ArriveAsync();
            }

            return true;
        };
    }

    /// <summary>Runs a cycle whose store dies right after the first successful commit and whose token is cancelled then (the process "dies" before the server mark).</summary>
    private static async Task CrashAfterCommitAsync(IntakeHarness harness)
    {
        using var cancel = new CancellationTokenSource();
        var dying = new DieAfterCommitStore(new SqlIntakeMessageStore(() => IntakeHarness.ConnectionString), cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await harness.Cycle(messages: dying).RunCycleAsync(await harness.IntakeAsync(), _ => Task.FromResult(true), cancel.Token));
        Assert.Equal(1, await harness.CountAsync(IntakeMessageStates.Stored));
        Assert.Equal(0, await IntakeHarness.ScalarAsync<int>("SELECT COUNT(*) FROM intake.Messages WHERE IntakeId = @I AND ServerMarkedAt IS NOT NULL;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId));
    }
}

/// <summary>Counts a harness's artifacts: written, referenced by an attachment row, and orphaned (written but unreferenced).</summary>
internal static class Orphans
{
    /// <summary>(written, referenced, orphans) for the harness's in-memory artifact writer.</summary>
    public static async Task<(int Written, int Referenced, int Orphans)> CountAsync(IntakeHarness harness)
    {
        var referenced = await IntakeHarness.ScalarAsync<string>(
            "SELECT ISNULL(STRING_AGG(CONVERT(NVARCHAR(36), a.ArtifactId), N','), N'') FROM intake.MessageAttachments a JOIN intake.Messages m ON m.MessageId = a.MessageId WHERE m.IntakeId = @I;",
            c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId);
        var ids = referenced.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Guid.Parse).ToHashSet();
        var written = harness.Artifacts.Stored.Keys.ToList();
        return (written.Count, written.Count(ids.Contains), written.Count(id => !ids.Contains(id)));
    }
}

/// <summary>EI-C29: the claim store.</summary>
[Collection("GreenMailMailbox")]
public sealed class IntakeMessageStoreTests
{
    /// <summary>EI-C29: two claims of the same identity: the second sees Busy (a fresh claim) and gets no token.</summary>
    [Fact]
    public async Task DuplicateClaim_SecondLoses()
    {
        var harness = await IntakeHarness.SeedAsync();
        var store = new SqlIntakeMessageStore(() => IntakeHarness.ConnectionString);
        var key = new IntakeMessageKey(harness.TenantId, harness.ProjectId, harness.IntakeId, 7, 42, null);
        var first = await store.ClaimAsync(key, Guid.NewGuid(), CancellationToken.None);
        var second = await store.ClaimAsync(key, Guid.NewGuid(), CancellationToken.None);
        Assert.Equal(ClaimKind.Claimed, first.Kind);
        Assert.Equal(ClaimKind.Busy, second.Kind);
        Assert.Equal(first.MessageId, second.MessageId);
    }

    /// <summary>EI-C29, QA-M3: two claims of the same PROVIDER id (the Graph identity, UX_IntakeMessages_Provider): the second sees Busy and gets the same row; another
    /// provider id gets its own row.</summary>
    [Fact]
    public async Task DuplicateClaim_ProviderId_SecondLoses()
    {
        var harness = await IntakeHarness.SeedAsync();
        var store = new SqlIntakeMessageStore(() => IntakeHarness.ConnectionString);
        var key = new IntakeMessageKey(harness.TenantId, harness.ProjectId, harness.IntakeId, 0, 0, "AAMkAG-provider-" + Guid.NewGuid().ToString("N"));
        var first = await store.ClaimAsync(key, Guid.NewGuid(), CancellationToken.None);
        var second = await store.ClaimAsync(key, Guid.NewGuid(), CancellationToken.None);
        var other = await store.ClaimAsync(key with { ProviderMessageId = key.ProviderMessageId + "-b" }, Guid.NewGuid(), CancellationToken.None);
        Assert.Equal(ClaimKind.Claimed, first.Kind);
        Assert.Equal(ClaimKind.Busy, second.Kind);
        Assert.Equal(first.MessageId, second.MessageId);
        Assert.Equal(ClaimKind.Claimed, other.Kind);
        Assert.NotEqual(first.MessageId, other.MessageId);
    }

    /// <summary>EI-C29: a transition with a stale token moves nothing; after a takeover only the new token works.</summary>
    [Fact]
    public async Task StaleTokenTransition_RowcountZero()
    {
        var harness = await IntakeHarness.SeedAsync();
        var store = new SqlIntakeMessageStore(() => IntakeHarness.ConnectionString);
        var key = new IntakeMessageKey(harness.TenantId, harness.ProjectId, harness.IntakeId, 7, 43, null);
        var oldToken = Guid.NewGuid();
        var claim = await store.ClaimAsync(key, oldToken, CancellationToken.None);
        await store.ReleaseClaimAsync(claim.MessageId, oldToken, CancellationToken.None);
        var newToken = Guid.NewGuid();
        var takeover = await store.ClaimAsync(key, newToken, CancellationToken.None);
        Assert.Equal(ClaimKind.TakenOver, takeover.Kind);
        Assert.Equal(2, takeover.Attempts);
        Assert.False(await store.SettleAsync(claim.MessageId, oldToken, harness.IntakeId, 43, IntakeMessageStates.Refused, IntakeReasonCodes.ParseFailed, null, null, 1, null, CancellationToken.None));
        Assert.True(await store.SettleAsync(claim.MessageId, newToken, harness.IntakeId, 43, IntakeMessageStates.Refused, IntakeReasonCodes.ParseFailed, null, null, 1, null, CancellationToken.None));
        var settled = await store.ClaimAsync(key, Guid.NewGuid(), CancellationToken.None);
        Assert.Equal(ClaimKind.Settled, settled.Kind);
    }
}

/// <summary>EI-C13, EI-C30: commit and revoke.</summary>
[Collection("GreenMailMailbox")]
public sealed class IntakeCycleTests
{
    /// <summary>EI-C30, QA-L2: a crash between claim and commit leaves nothing committed; the takeover processes the message once; exactly one orphan artifact (the
    /// crashed attempt's) and one referenced.</summary>
    [ImapFact]
    public async Task CrashBeforeCommit_ReprocessedOnce()
    {
        Mailbox.Reset(Mailbox.Invoice(1));
        var harness = await IntakeHarness.SeedAsync();
        await harness.RunAsync(cycle: harness.Cycle(messages: new CrashingMessageStore(new SqlIntakeMessageStore(() => IntakeHarness.ConnectionString), crashOnCommit: 1)));
        Assert.Equal(0, await harness.CountAsync(IntakeMessageStates.Stored));
        await IntakeHarness.ExecAsync("UPDATE intake.Messages SET ClaimedAt = DATEADD(MINUTE, -6, ClaimedAt) WHERE IntakeId = @I;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId);
        await harness.RunAsync();
        Assert.Equal(1, await harness.CountAsync(IntakeMessageStates.Stored));
        Assert.Equal(1, await harness.CountAsync());
        Assert.Equal((2, 1, 1), await Orphans.CountAsync(harness));
    }

    /// <summary>EI-C30: the lease lost exactly at commit time: the row stays Claimed, no audit "accepted" is written, nothing is marked.</summary>
    [ImapFact]
    public async Task LeaseLostBeforeCommit_NothingCommitted()
    {
        Mailbox.Reset(Mailbox.Invoice(1));
        var harness = await IntakeHarness.SeedAsync();
        var checks = 0;

        // Checks: before the message (1), then inside the commit transaction (2) -> lost.
        var (code, _) = await harness.RunAsync(_ => Task.FromResult(Interlocked.Increment(ref checks) < 2));
        Assert.Equal("LEASE_LOST", code);
        Assert.Equal(0, await harness.CountAsync(IntakeMessageStates.Stored));
        Assert.DoesNotContain(harness.Audit.Records, r => r.EventType == IntakeAuditEvents.MessageAccepted);
        using var raw = new RawImap(GreenMailServer.User, GreenMailServer.MarkerPassword);
        Assert.DoesNotContain(IntakeKeywords.Processed, string.Join(" ", raw.Flags("INBOX")), StringComparison.Ordinal);
    }

    /// <summary>EI-C13: the lease is revoked after a successful cycle, a failing cycle (bad password), a cancelled cycle and a lease-loss cycle.</summary>
    [ImapFact]
    public async Task LeaseRevoked_OnSuccessFailureCancelAndLeaseLoss()
    {
        Mailbox.Reset(Mailbox.Invoice(1), Mailbox.Invoice(2));
        var harness = await IntakeHarness.SeedAsync();
        await harness.RunAsync();
        Assert.Equal(harness.Credentials.Acquired, harness.Credentials.Revoked);

        harness.Credentials.Password = "wrong-password";
        var (failedCode, _) = await harness.RunAsync();
        Assert.Equal(MailboxErrorCodes.AuthFailed, failedCode);
        Assert.Equal(harness.Credentials.Acquired, harness.Credentials.Revoked);

        harness.Credentials.Password = GreenMailServer.MarkerPassword;
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await harness.Cycle().RunCycleAsync(await harness.IntakeAsync(), _ => Task.FromResult(true), cancel.Token));
        Assert.Equal(harness.Credentials.Acquired, harness.Credentials.Revoked);

        Mailbox.Reset(Mailbox.Invoice(3));
        await harness.RunAsync(_ => Task.FromResult(false));
        Assert.Equal(harness.Credentials.Acquired, harness.Credentials.Revoked);
        Assert.True(harness.Credentials.Acquired >= 3);
    }

    /// <summary>EI-C14 (cycle side): a failed required "accepted" audit write commits nothing (the transaction rolls back) and the lease is still revoked.</summary>
    [ImapFact]
    public async Task AuditWriteFails_NothingCommittedAndRevoked()
    {
        Mailbox.Reset(Mailbox.Invoice(1));
        var harness = await IntakeHarness.SeedAsync();
        harness.Audit.FailRequired = true;
        await harness.RunAsync();
        Assert.Equal(0, await harness.CountAsync(IntakeMessageStates.Stored));
        Assert.Equal(harness.Credentials.Acquired, harness.Credentials.Revoked);
    }
}

/// <summary>EI-C22, EI-C25: attachments through a real mailbox.</summary>
[Collection("GreenMailMailbox")]
public sealed class AttachmentIntakeTests
{
    /// <summary>EI-C25: a 16 MiB attachment is refused, the message is still stored with the valid PDF, and refusedAttachments lists it.</summary>
    [ImapFact]
    public async Task Oversize_Refused_MessageStillProcessed()
    {
        var big = new byte[16 * 1024 * 1024];
        AttachmentClassifierTests.Pdf.CopyTo(big, 0);
        Mailbox.Reset(MailMessages.Mixed("ap@supplier.example", "Big scan", "see attached", new[] { ("scan.pdf", "application/pdf", big), ("invoice.pdf", "application/pdf", Mailbox.Pdf(1)) }));
        var harness = await IntakeHarness.SeedAsync();
        await harness.RunAsync();
        Assert.Equal(1, await harness.CountAsync(IntakeMessageStates.Stored));
        Assert.Single(harness.Artifacts.Stored);
        var payload = await IntakeHarness.ScalarAsync<string>("SELECT PayloadJson FROM intake.Messages WHERE IntakeId = @I;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId);
        Assert.Contains(AttachmentRefusalCodes.AttachmentTooLarge, payload, StringComparison.Ordinal);
        Assert.Contains(harness.Audit.Records, r => r.EventType == IntakeAuditEvents.AttachmentRefused && r.ReasonCode == AttachmentRefusalCodes.AttachmentTooLarge);
    }

    /// <summary>EI-C25: the 21st acceptable attachment is refused TOO_MANY_ATTACHMENTS; an executable renamed .pdf is refused (EI-C22).</summary>
    [ImapFact]
    public async Task TwentyFirst_Refused()
    {
        var parts = Enumerable.Range(1, 21).Select(i => ("p" + i + ".pdf", "application/pdf", Mailbox.Pdf(i))).ToList();
        parts.Add(("totally-an-invoice.pdf", "application/pdf", AttachmentClassifierTests.Exe));
        Mailbox.Reset(MailMessages.Mixed("ap@supplier.example", "Many", "x", parts));
        var harness = await IntakeHarness.SeedAsync();
        await harness.RunAsync();
        Assert.Equal(20, harness.Artifacts.Stored.Count);
        var payload = await IntakeHarness.ScalarAsync<string>("SELECT PayloadJson FROM intake.Messages WHERE IntakeId = @I;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId);
        Assert.Contains(AttachmentRefusalCodes.TooManyAttachments, payload, StringComparison.Ordinal);
        Assert.Contains(AttachmentRefusalCodes.TypeNotAllowed, payload, StringComparison.Ordinal);
    }

    /// <summary>EI-C22, QA-M1: an intake whose AllowedKinds is "pdf": the PDF is stored, the PNG of the same message is refused TYPE_NOT_ALLOWED (in the payload and the
    /// audit) and never written to the artifact store; the message is still Stored.</summary>
    [ImapFact]
    public async Task IntakeAllowList_PdfOnly_PngRefused()
    {
        Mailbox.Reset(MailMessages.Mixed("ap@supplier.example", "Invoice and scan", "x", new[] { ("invoice.pdf", "application/pdf", Mailbox.Pdf(1)), ("scan.png", "image/png", AttachmentClassifierTests.Png) }));
        var harness = await IntakeHarness.SeedAsync();
        await IntakeHarness.ExecAsync("UPDATE intake.Intakes SET AllowedKinds = N'pdf' WHERE IntakeId = @I;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId);
        await harness.RunAsync();
        Assert.Equal(1, await harness.CountAsync(IntakeMessageStates.Stored));
        var stored = Assert.Single(harness.Artifacts.Stored.Values);
        Assert.Equal("application/pdf", stored.ContentType);
        var payload = await IntakeHarness.ScalarAsync<string>("SELECT PayloadJson FROM intake.Messages WHERE IntakeId = @I;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId);
        Assert.Contains(AttachmentRefusalCodes.TypeNotAllowed, payload, StringComparison.Ordinal);
        Assert.Contains(harness.Audit.Records, r => r.EventType == IntakeAuditEvents.AttachmentRefused && r.ReasonCode == AttachmentRefusalCodes.TypeNotAllowed && (string?)r.Attributes["extension"] == "png");
    }

    /// <summary>EI-C18 (message level): a message larger than MaxMessageBytes is refused without download and marked $SwyftRefused.</summary>
    [ImapFact]
    public async Task OversizeMessage_RefusedAndMarked()
    {
        Mailbox.Reset(MailMessages.Mixed("ap@supplier.example", "Huge", "x", new[] { ("a.pdf", "application/pdf", new byte[300_000]) }));
        var harness = await IntakeHarness.SeedAsync();
        var options = IntakeHarness.Options();
        options.MaxMessageBytes = 100_000;
        await harness.RunAsync(cycle: harness.Cycle(options));
        Assert.Equal(1, await harness.CountAsync(IntakeMessageStates.Refused));
        using var raw = new RawImap(GreenMailServer.User, GreenMailServer.MarkerPassword);
        Assert.Contains(IntakeKeywords.Refused, string.Join(" ", raw.Flags("INBOX")), StringComparison.Ordinal);
    }
}

/// <summary>EI-C31: duplicates.</summary>
[Collection("GreenMailMailbox")]
public sealed class IntakeDeduplicatorTests
{
    /// <summary>EI-C31: the same raw content twice: the second is Skipped DUPLICATE_CONTENT.</summary>
    [ImapFact]
    public async Task SameContent_Skipped()
    {
        var message = Mailbox.Invoice(1, "<same@test.local>");
        Mailbox.Reset(message, message);
        var harness = await IntakeHarness.SeedAsync();
        await harness.RunAsync();
        Assert.Equal(1, await harness.CountAsync(IntakeMessageStates.Stored));
        Assert.Equal(1, await harness.CountAsync(IntakeMessageStates.Skipped));
    }

    /// <summary>EI-C31: the same Message-ID with different content is processed and flagged possibleDuplicate, never dropped.</summary>
    [ImapFact]
    public async Task SameMessageIdDifferentContent_ProcessedAndFlagged()
    {
        Mailbox.Reset(Mailbox.Invoice(1, "<dup@test.local>"), Mailbox.Invoice(2, "<dup@test.local>"));
        var harness = await IntakeHarness.SeedAsync();
        await harness.RunAsync();
        Assert.Equal(2, await harness.CountAsync(IntakeMessageStates.Stored));
        var flagged = await IntakeHarness.ScalarAsync<int>("SELECT COUNT(*) FROM intake.Messages WHERE IntakeId = @I AND JSON_VALUE(PayloadJson, '$.possibleDuplicate') = 'true';", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId);
        Assert.Equal(1, flagged);
    }
}

/// <summary>EI-C35: poison messages.</summary>
[Collection("GreenMailMailbox")]
public sealed class PoisonMessageTests
{
    /// <summary>EI-C35, QA-L4: a message that crashes the parser is retried: after cycle 3 it is still Claimed (released, three attempts), after cycle 4 it is Refused POISON
    /// and marked; the other message was Stored in the first cycle.</summary>
    [ImapFact]
    public async Task ParserCrashMessage_SkippedAfterThreeAttempts_OthersFlow()
    {
        Mailbox.Reset(MailMessages.Mixed("x@supplier.example", "CRASH-ME", "x", Array.Empty<(string, string, byte[])>()), Mailbox.Invoice(2));
        var harness = await IntakeHarness.SeedAsync();
        harness.Parser = new CrashingParser(new MimeKitMailParser());
        var poisonState = () => IntakeHarness.ScalarAsync<string>(
            "SELECT CONCAT(State, N':', Attempts) FROM intake.Messages WHERE IntakeId = @I AND State <> N'Stored';", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId);
        await harness.RunAsync();
        Assert.Equal(1, await harness.CountAsync(IntakeMessageStates.Stored));
        await harness.RunAsync();
        await harness.RunAsync();
        Assert.Equal("Claimed:3", await poisonState());
        await harness.RunAsync();
        Assert.Equal("Refused:4", await poisonState());

        Assert.Equal(1, await harness.CountAsync(IntakeMessageStates.Stored));
        var reason = await IntakeHarness.ScalarAsync<string>("SELECT ReasonCode FROM intake.Messages WHERE IntakeId = @I AND State = N'Refused';", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId);
        Assert.Equal(IntakeReasonCodes.Poison, reason);
        using var raw = new RawImap(GreenMailServer.User, GreenMailServer.MarkerPassword);
        Assert.Contains(IntakeKeywords.Refused, string.Join(" ", raw.Flags("INBOX")), StringComparison.Ordinal);
    }
}

/// <summary>EI-C33: UIDVALIDITY.</summary>
[Collection("GreenMailMailbox")]
public sealed class UidValidityTests
{
    /// <summary>EI-C33: the folder recreated with the same (unflagged) messages: the reset is audited and content hashes prevent duplicate items.</summary>
    [ImapFact]
    public async Task Reset_NoDuplicateItems()
    {
        var messages = new[] { Mailbox.Invoice(1), Mailbox.Invoice(2) };
        using (var raw = new RawImap(GreenMailServer.User, GreenMailServer.MarkerPassword))
        {
            raw.Command("DELETE \"Invoices\"");
            raw.Command("CREATE \"Invoices\"");
            foreach (var m in messages)
            {
                raw.Append("Invoices", m);
            }
        }

        var harness = await IntakeHarness.SeedAsync();
        await IntakeHarness.ExecAsync("UPDATE intake.Intakes SET Folder = N'Invoices' WHERE IntakeId = @I;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId);
        await harness.RunAsync();
        Assert.Equal(2, await harness.CountAsync(IntakeMessageStates.Stored));
        using (var raw = new RawImap(GreenMailServer.User, GreenMailServer.MarkerPassword))
        {
            raw.Command("DELETE \"Invoices\"");
            raw.Command("CREATE \"Invoices\"");
            foreach (var m in messages)
            {
                raw.Append("Invoices", m);
            }
        }

        await harness.RunAsync();
        Assert.Equal(2, await harness.CountAsync(IntakeMessageStates.Stored));
        Assert.Equal(2, await harness.CountAsync(IntakeMessageStates.Skipped));
        Assert.Contains(harness.Audit.Records, r => r.EventType == IntakeAuditEvents.UidValidityChanged);
    }
}

/// <summary>EI-C04: lifecycle checks in the cycle.</summary>
[Collection("GreenMailMailbox")]
public sealed class IntakeLifecycleCycleTests
{
    /// <summary>EI-C04: the connection archived: the intake is paused CONNECTION_NOT_ACTIVE and no credential is requested.</summary>
    [Fact]
    public async Task Cycle_ConnectionArchived_PausesAndSendsNothing()
    {
        var harness = await IntakeHarness.SeedAsync();
        await IntakeHarness.ExecAsync("UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = CreatedBy WHERE ConnectionId = @C;", c => c.Parameters.Add("@C", SqlDbType.UniqueIdentifier).Value = harness.ConnectionId);
        var (code, _) = await harness.Cycle(new EmailIntakeOptions()).RunCycleAsync(await harness.IntakeAsync(), _ => Task.FromResult(true), CancellationToken.None);
        Assert.Equal(IntakeReasonCodes.ConnectionNotActive, code);
        Assert.Empty(harness.Credentials.Requests);
        Assert.Equal(IntakeStatuses.Paused, (await harness.IntakeAsync()).Status);
    }
}

/// <summary>EI-C41: tenant limits.</summary>
[Collection("GreenMailMailbox")]
public sealed class IntakeRateLimitTests
{
    /// <summary>EI-C41, QA-M4: over the tenant's messages per minute (a frozen clock, so the minute cannot roll over mid-test), the rest stay on the server unclaimed (no
    /// loss), with one coalesced audit.</summary>
    [ImapFact]
    public async Task OverTenantLimit_LeavesMessagesOnServer()
    {
        Mailbox.Reset(Enumerable.Range(1, 5).Select(i => Mailbox.Invoice(i)).ToArray());
        var harness = await IntakeHarness.SeedAsync();
        var options = IntakeHarness.Options();
        options.TenantMessagesPerMinute = 2;
        harness.RateLimiter = new SqlIntakeRateLimiter(() => IntakeHarness.ConnectionString, options, new FrozenTimeProvider(MidMinute()));
        var (code, _) = await harness.RunAsync(cycle: harness.Cycle(options));
        Assert.Equal("RATE_LIMITED", code);
        Assert.Equal(2, await harness.CountAsync());
        using var raw = new RawImap(GreenMailServer.User, GreenMailServer.MarkerPassword);
        Assert.Equal(3, raw.Flags("INBOX").Count(l => !l.Contains(IntakeKeywords.Processed, StringComparison.Ordinal)));
        Assert.Single(harness.Audit.Records, r => r.EventType == IntakeAuditEvents.RateLimited);
    }

    /// <summary>EI-C41, QA-M4: the limit is shared across intakes of the same tenant (SQL counters, a frozen clock), another tenant is unaffected, and the next minute
    /// (the clock moved by the test, not by the wall) grants again.</summary>
    [Fact]
    public async Task LimitShared_AcrossIntakesOfTenant()
    {
        var clock = new FrozenTimeProvider(MidMinute());
        var options = new EmailIntakeOptions { TenantMessagesPerMinute = 3 };
        var limiter = new SqlIntakeRateLimiter(() => IntakeHarness.ConnectionString, options, clock);
        var tenant = Guid.NewGuid();
        var granted = 0;
        for (var i = 0; i < 5; i++)
        {
            granted += await limiter.TryConsumeAsync(tenant, 10, CancellationToken.None) ? 1 : 0;
        }

        Assert.Equal(3, granted);
        Assert.True(await limiter.TryConsumeAsync(Guid.NewGuid(), 10, CancellationToken.None));
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(await limiter.TryConsumeAsync(tenant, 10, CancellationToken.None));
        var bytesLimiter = new SqlIntakeRateLimiter(() => IntakeHarness.ConnectionString, new EmailIntakeOptions { TenantBytesPerHour = 100 }, new FrozenTimeProvider(MidMinute()));
        var other = Guid.NewGuid();
        Assert.True(await bytesLimiter.TryConsumeAsync(other, 60, CancellationToken.None));
        Assert.False(await bytesLimiter.TryConsumeAsync(other, 60, CancellationToken.None));
    }

    /// <summary>QA-N4 (EI-C41): with a limit of 3 per minute, 20 concurrent consumes for one tenant, released together by a gate before the first insert of the window,
    /// grant exactly 3 and none throws (the per-tenant application lock serialises the first insert of a window: no duplicate-key race, no over-grant).</summary>
    [Fact]
    public async Task ConcurrentConsume_NeverOverGrants()
    {
        var limiter = new SqlIntakeRateLimiter(() => IntakeHarness.ConnectionString, new EmailIntakeOptions { TenantMessagesPerMinute = 3 }, new FrozenTimeProvider(MidMinute()));
        var tenant = Guid.NewGuid();
        var gate = new AsyncGate(20);
        var calls = Enumerable.Range(0, 20).Select(_ => Task.Run(async () =>
        {
            await gate.ArriveAsync();
            return await limiter.TryConsumeAsync(tenant, 10, CancellationToken.None);
        })).ToArray();

        var results = await Task.WhenAll(calls);

        Assert.Equal(3, results.Count(r => r));
        Assert.Equal(1, await IntakeHarness.ScalarAsync<int>("SELECT COUNT(*) FROM intake.TenantRateCounters WHERE TenantId = @T AND WindowKind = N'minute';", c => c.Parameters.Add("@T", SqlDbType.UniqueIdentifier).Value = tenant));
        Assert.Equal(3, await IntakeHarness.ScalarAsync<int>("SELECT Messages FROM intake.TenantRateCounters WHERE TenantId = @T AND WindowKind = N'minute';", c => c.Parameters.Add("@T", SqlDbType.UniqueIdentifier).Value = tenant));
    }

    /// <summary>EI-C41, EI-R07: two cycles over the tenant limit within one window write ONE intake.rate-limited row through the REAL intake audit writer and the platform's
    /// coalescing writer (the second occurrence is counted for the window summary, not written).</summary>
    [ImapFact]
    public async Task CoalescedAudit()
    {
        Mailbox.Reset(Mailbox.Invoice(1), Mailbox.Invoice(2), Mailbox.Invoice(3));
        var harness = await IntakeHarness.SeedAsync();
        var clock = new FrozenTimeProvider(MidMinute());
        var options = IntakeHarness.Options();
        options.TenantMessagesPerMinute = 1;
        harness.RateLimiter = new SqlIntakeRateLimiter(() => IntakeHarness.ConnectionString, options, clock);
        var written = new CapturingAuditWriter();
        var coalescing = new AgentPlatform.Audit.Application.AuditCoalescingWriter(
            written, new AgentPlatform.Audit.Application.AuditOptions { CoalesceWindowSeconds = 600 }, clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AgentPlatform.Audit.Application.AuditCoalescingWriter>.Instance, new FixedCallerContext());
        var audit = new IntakeAuditWriter(
            written, new AgentPlatform.Audit.Application.AuditCallerContextBuilder(new AgentPlatform.Audit.Application.AuditServiceInfo("test", 1, "email-intake-tests", "1")), "agent-runner",
            Microsoft.Extensions.Logging.Abstractions.NullLogger<IntakeAuditWriter>.Instance, coalescing);

        var (first, _) = await harness.RunAsync(cycle: harness.Cycle(options, audit: audit));
        var (second, _) = await harness.RunAsync(cycle: harness.Cycle(options, audit: audit));

        Assert.Equal(("RATE_LIMITED", "RATE_LIMITED"), (first, second));
        Assert.Single(written.Events, e => e.EventType == IntakeAuditEvents.RateLimited);
    }

    /// <summary>The middle of the current minute (a frozen clock never crosses a minute or hour boundary by itself).</summary>
    private static DateTimeOffset MidMinute()
    {
        var now = DateTimeOffset.UtcNow;
        return new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 30, TimeSpan.Zero);
    }

    /// <summary>Captures appended platform audit events.</summary>
    private sealed class CapturingAuditWriter : AgentPlatform.Audit.Application.IAuditWriter
    {
        public System.Collections.Concurrent.ConcurrentQueue<AgentPlatform.Audit.Domain.AuditEvent> Events { get; } = new();

        public Task AppendAsync(AgentPlatform.Audit.Domain.AuditEvent auditEvent, CancellationToken cancellationToken = default)
        {
            Events.Enqueue(auditEvent);
            return Task.CompletedTask;
        }
    }

    /// <summary>A fixed ambient caller context.</summary>
    private sealed class FixedCallerContext : AgentPlatform.Audit.Application.IAuditCallerContextAccessor
    {
        public AgentPlatform.Audit.Domain.AuditCallerContext Current { get; } = new();

        public IDisposable Use(AgentPlatform.Audit.Domain.AuditCallerContext context) => new Nothing();

        private sealed class Nothing : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}

/// <summary>EI-C12, EI-C43, EI-C44: sinks.</summary>
[Collection("GreenMailMailbox")]
public sealed class IntakeSinkTests
{
    /// <summary>EI-C12, EI-C43, EI-C44: after a full cycle and a failing cycle, the marker password, sender address, subject and filename appear in no log line
    /// (all levels), no audit record, and no intake row except the erasable SenderAddress and the payload (address and subject are the queue item's data).</summary>
    [ImapFact]
    public async Task IntakeSecretSinkTests_MarkerPasswordNowhere()
    {
        Mailbox.Reset(MailMessages.Mixed(Mailbox.MarkerSender, Mailbox.MarkerSubject, "body", new[] { (Mailbox.MarkerFile, "application/pdf", Mailbox.Pdf(9)) }));
        var harness = await IntakeHarness.SeedAsync();
        using var store = new RealArtifactStore();
        await harness.RunAsync(cycle: harness.Cycle(artifacts: store.Writer));
        harness.Credentials.Password = GreenMailServer.MarkerPassword + "-wrong";
        await harness.RunAsync(cycle: harness.Cycle(artifacts: store.Writer));
        Assert.Equal(1, await harness.CountAsync(IntakeMessageStates.Stored));

        // The stored message goes on to the queue (the dispatcher over its real store, logging into the same capturing provider: QA-L5), so the queue item is a sink too.
        await Dispatch.Service(store: new OneIntakeDispatchStore(harness.IntakeId), logger: harness.LoggerFor<IntakeDispatcherService>()).PassAsync();
        Assert.Equal(1, await harness.CountAsync(IntakeMessageStates.Delivered));
        var logs = string.Join("\n", harness.Logs.Lines);
        var audit = string.Join("\n", harness.Audit.Records.Select(r => r.EventType + " " + r.ReasonCode + " " + string.Join(",", r.Attributes.Select(a => a.Key + "=" + a.Value))));
        foreach (var marker in new[] { GreenMailServer.MarkerPassword, Mailbox.MarkerSender, Mailbox.MarkerSubject, Mailbox.MarkerFile, "INBOX" })
        {
            Assert.DoesNotContain(marker, logs, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(marker, audit, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("supplier.example", audit, StringComparison.Ordinal);
        var rows = await IntakeHarness.ScalarAsync<string>(@"
SELECT CONCAT((SELECT * FROM intake.Messages WHERE IntakeId = @I FOR JSON PATH), (SELECT c.* FROM intake.IntakeCycles c WHERE c.IntakeId = @I FOR JSON PATH),
              (SELECT a.* FROM intake.MessageAttachments a JOIN intake.Messages m ON m.MessageId = a.MessageId WHERE m.IntakeId = @I FOR JSON PATH))",
            c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId);
        Assert.DoesNotContain(GreenMailServer.MarkerPassword, rows, StringComparison.Ordinal);

        // The other sinks (EI-C12 extended): the queue item content, the artifact rows, the stored artifact bytes and their decrypted content, the DTF history and payloads.
        var queueAndArtifacts = await IntakeHarness.ScalarAsync<string>(@"
SELECT CONCAT((SELECT q.* FROM queues.QueueItems q JOIN intake.Messages m ON m.QueueItemId = q.ItemId WHERE m.IntakeId = @I FOR JSON PATH),
              (SELECT a.ArtifactId, a.TenantId, a.ProjectId, a.IntakeMessageId, a.ContentType, a.State FROM artifacts.Artifacts a JOIN intake.Messages m ON m.MessageId = a.IntakeMessageId WHERE m.IntakeId = @I FOR JSON PATH))",
            c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId);
        Assert.Contains("untrusted", queueAndArtifacts, StringComparison.Ordinal);
        var artifactId = await IntakeHarness.ScalarAsync<Guid>(
            "SELECT a.ArtifactId FROM artifacts.Artifacts a JOIN intake.Messages m ON m.MessageId = a.IntakeMessageId WHERE m.IntakeId = @I;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = harness.IntakeId);
        var plaintext = System.Text.Encoding.Latin1.GetString(await store.Reader.ReadPlaintextAsync((await store.Reader.FindReadableAsync(harness.TenantId, artifactId, CancellationToken.None))!, CancellationToken.None));
        var dtf = await IntakeHarness.ScalarAsync<string>(@"
IF OBJECT_ID(N'dt.History') IS NULL SELECT N'' ELSE
SELECT CONCAT((SELECT TOP (5000) * FROM dt.History ORDER BY 1 DESC FOR JSON PATH), (SELECT TOP (5000) * FROM dt.Payloads ORDER BY 1 DESC FOR JSON PATH));");
        foreach (var sink in new[] { queueAndArtifacts, store.StoredBytesText(), plaintext, dtf ?? string.Empty })
        {
            Assert.DoesNotContain(GreenMailServer.MarkerPassword, sink, StringComparison.Ordinal);
        }
    }

    /// <summary>EI-C43: every intake audit record carries only attributes the catalog allows for its event type (no address, subject, filename attribute exists).</summary>
    [ImapFact]
    public async Task IntakeAuditTests_EveryEventWritten_NoPersonalDataOrSecret()
    {
        Mailbox.Reset(MailMessages.Mixed(Mailbox.MarkerSender, Mailbox.MarkerSubject, "body", new[] { (Mailbox.MarkerFile, "application/pdf", Mailbox.Pdf(9)), ("x.exe", "application/octet-stream", AttachmentClassifierTests.Exe) }));
        var harness = await IntakeHarness.SeedAsync();
        await harness.RunAsync();
        var types = harness.Audit.Records.Select(r => r.EventType).ToHashSet();
        Assert.Contains(IntakeAuditEvents.MessageAccepted, types);
        Assert.Contains(IntakeAuditEvents.AttachmentRefused, types);
        Assert.Contains(IntakeAuditEvents.CycleCompleted, types);
        var catalog = new AgentPlatform.Audit.Domain.AuditEventTypeCatalog();
        foreach (var definition in new IntakeAuditEventTypes().Definitions)
        {
            catalog.Register(definition);
        }

        foreach (var record in harness.Audit.Records)
        {
            var allowed = catalog.All.Single(d => d.EventType == record.EventType).Attributes.Select(a => a.Name).ToHashSet();
            Assert.All(record.Attributes.Where(a => a.Value is not null), a => Assert.Contains(a.Key, allowed));
            Assert.All(record.Attributes.Values.OfType<string>(), v => Assert.DoesNotContain("@", v, StringComparison.Ordinal));
        }
    }
}

/// <summary>A message store that "kills the process" at the Nth commit: that commit and EVERY later call throw, so nothing more is released, settled or committed.</summary>
internal sealed class CrashingMessageStore : IIntakeMessageStore
{
    private readonly IIntakeMessageStore _inner;
    private readonly int _crashOnCommit;
    private int _commits;
    private volatile bool _dead;

    public CrashingMessageStore(IIntakeMessageStore inner, int crashOnCommit)
    {
        _inner = inner;
        _crashOnCommit = crashOnCommit;
    }

    public Task<ClaimResult> ClaimAsync(IntakeMessageKey key, Guid claimToken, CancellationToken cancellationToken) => Alive(() => _inner.ClaimAsync(key, claimToken, cancellationToken));

    public Task<bool> HasStoredContentAsync(Guid intakeId, string contentSha256, Guid excludingMessageId, CancellationToken cancellationToken) => Alive(() => _inner.HasStoredContentAsync(intakeId, contentSha256, excludingMessageId, cancellationToken));

    public Task<bool> HasMessageIdHeaderAsync(Guid intakeId, string messageIdHeaderSha256, Guid excludingMessageId, CancellationToken cancellationToken) => Alive(() => _inner.HasMessageIdHeaderAsync(intakeId, messageIdHeaderSha256, excludingMessageId, cancellationToken));

    public Task<bool> CommitStoredAsync(StoredCommit commit, Func<CancellationToken, Task<bool>> leaseStillHeld, Func<CancellationToken, Task> writeAuditBeforeCommit, CancellationToken cancellationToken)
    {
        if (Interlocked.Increment(ref _commits) == _crashOnCommit)
        {
            _dead = true;
        }

        return Alive(() => _inner.CommitStoredAsync(commit, leaseStillHeld, writeAuditBeforeCommit, cancellationToken));
    }

    public Task<bool> SettleAsync(Guid messageId, Guid claimToken, Guid intakeId, long uid, string state, string reason, string? contentSha256, string? senderDomain, long sizeBytes, DateTimeOffset? receivedAt, CancellationToken cancellationToken) =>
        Alive(() => _inner.SettleAsync(messageId, claimToken, intakeId, uid, state, reason, contentSha256, senderDomain, sizeBytes, receivedAt, cancellationToken));

    public Task ReleaseClaimAsync(Guid messageId, Guid claimToken, CancellationToken cancellationToken) => Alive(async () =>
    {
        await _inner.ReleaseClaimAsync(messageId, claimToken, cancellationToken).ConfigureAwait(false);
        return true;
    });

    public Task AbandonClaimAsync(Guid messageId, Guid claimToken, CancellationToken cancellationToken) => Alive(async () =>
    {
        await _inner.AbandonClaimAsync(messageId, claimToken, cancellationToken).ConfigureAwait(false);
        return true;
    });

    public Task MarkServerDoneAsync(Guid messageId, CancellationToken cancellationToken) => Alive(async () =>
    {
        await _inner.MarkServerDoneAsync(messageId, cancellationToken).ConfigureAwait(false);
        return true;
    });

    public Task<IReadOnlyList<UnmarkedMessage>> ListUnmarkedAsync(Guid intakeId, long uidValidity, int take, CancellationToken cancellationToken) => Alive(() => _inner.ListUnmarkedAsync(intakeId, uidValidity, take, cancellationToken));

    private Task<T> Alive<T>(Func<Task<T>> call) => _dead ? Task.FromException<T>(new SimulatedCrashException()) : call();
}

/// <summary>A message store whose first successful commit is followed at once by a "process death": the cycle's token is cancelled (so the server mark is never sent) and
/// every later call throws (so nothing more is recorded).</summary>
internal sealed class DieAfterCommitStore : IIntakeMessageStore
{
    private readonly IIntakeMessageStore _inner;
    private readonly CancellationTokenSource _process;
    private volatile bool _dead;

    public DieAfterCommitStore(IIntakeMessageStore inner, CancellationTokenSource process)
    {
        _inner = inner;
        _process = process;
    }

    public Task<ClaimResult> ClaimAsync(IntakeMessageKey key, Guid claimToken, CancellationToken cancellationToken) => Alive(() => _inner.ClaimAsync(key, claimToken, cancellationToken));

    public Task<bool> HasStoredContentAsync(Guid intakeId, string contentSha256, Guid excludingMessageId, CancellationToken cancellationToken) => Alive(() => _inner.HasStoredContentAsync(intakeId, contentSha256, excludingMessageId, cancellationToken));

    public Task<bool> HasMessageIdHeaderAsync(Guid intakeId, string messageIdHeaderSha256, Guid excludingMessageId, CancellationToken cancellationToken) => Alive(() => _inner.HasMessageIdHeaderAsync(intakeId, messageIdHeaderSha256, excludingMessageId, cancellationToken));

    public async Task<bool> CommitStoredAsync(StoredCommit commit, Func<CancellationToken, Task<bool>> leaseStillHeld, Func<CancellationToken, Task> writeAuditBeforeCommit, CancellationToken cancellationToken)
    {
        var committed = await Alive(() => _inner.CommitStoredAsync(commit, leaseStillHeld, writeAuditBeforeCommit, cancellationToken));
        if (committed)
        {
            _dead = true;
            _process.Cancel();
        }

        return committed;
    }

    public Task<bool> SettleAsync(Guid messageId, Guid claimToken, Guid intakeId, long uid, string state, string reason, string? contentSha256, string? senderDomain, long sizeBytes, DateTimeOffset? receivedAt, CancellationToken cancellationToken) =>
        Alive(() => _inner.SettleAsync(messageId, claimToken, intakeId, uid, state, reason, contentSha256, senderDomain, sizeBytes, receivedAt, cancellationToken));

    public Task ReleaseClaimAsync(Guid messageId, Guid claimToken, CancellationToken cancellationToken) => Alive(async () =>
    {
        await _inner.ReleaseClaimAsync(messageId, claimToken, cancellationToken).ConfigureAwait(false);
        return true;
    });

    public Task AbandonClaimAsync(Guid messageId, Guid claimToken, CancellationToken cancellationToken) => Alive(async () =>
    {
        await _inner.AbandonClaimAsync(messageId, claimToken, cancellationToken).ConfigureAwait(false);
        return true;
    });

    public Task MarkServerDoneAsync(Guid messageId, CancellationToken cancellationToken) => Alive(async () =>
    {
        await _inner.MarkServerDoneAsync(messageId, cancellationToken).ConfigureAwait(false);
        return true;
    });

    public Task<IReadOnlyList<UnmarkedMessage>> ListUnmarkedAsync(Guid intakeId, long uidValidity, int take, CancellationToken cancellationToken) => Alive(() => _inner.ListUnmarkedAsync(intakeId, uidValidity, take, cancellationToken));

    private Task<T> Alive<T>(Func<Task<T>> call) => _dead ? Task.FromException<T>(new SimulatedCrashException()) : call();
}

/// <summary>A simulated process crash.</summary>
internal sealed class SimulatedCrashException : Exception
{
}

/// <summary>A parser that throws for a message whose subject is CRASH-ME.</summary>
internal sealed class CrashingParser : IMailParser
{
    private readonly IMailParser _inner;

    public CrashingParser(IMailParser inner) => _inner = inner;

    public async Task<MailParseResult> ParseAsync(byte[] raw, CancellationToken cancellationToken)
    {
        var result = await _inner.ParseAsync(raw, cancellationToken).ConfigureAwait(false);
        if (result.Mail?.Subject == "CRASH-ME")
        {
            throw new InvalidOperationException("parser crash");
        }

        return result;
    }
}
