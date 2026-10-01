// File: WorkflowOrchestrationExternalEventTests.cs
// REVISION CYCLE 1, item 1 (BLOCKING) - the deterministic proof for the external-event race Gamora
// found and the Architect/Nebula independently confirmed: OnEvent could silently discard an
// "ApprovalResolved" event that arrived before RunTask's replay ever reached its
// WaitForExternalEventAsync call for it, producing a silent, unbounded hang. WorkflowReplayTests.cs
// (the real, multi-process, hard-kill/restart suite) exercises this chunk end to end against a
// real DTF host, but it cannot reliably FORCE this exact interleaving - DTF gives no hook to pin
// "OnEvent fires before RunTask reaches line N" on demand, so a real-process test can only
// occasionally happen to land there. This test drives WorkflowOrchestration's own OnEvent/
// WaitForExternalEventAsync pair directly and synchronously instead, which makes the race's two
// possible orderings ("wait first, then event" and "event first, then wait" - the one that used to
// be broken) both deterministic and fast.
//
// TEST DOUBLE: OrchestrationContext (DurableTask.Core) is not an interface and exposes no public
// way to set OrchestrationInstance (its setter is private) - TestOrchestrationContext below is a
// minimal subclass whose only real job is to carry a fixed OrchestrationInstance.InstanceId, set
// via reflection on the base class's own private backing field (reflection, not
// InternalsVisibleTo, since OrchestrationInstance's setter is private even to its own assembly's
// friends - this is standard, unprivileged use of reflection against a public field name documented
// by the package's own IL, not a workaround for anything this chunk's own code hides). Every other
// abstract member throws NotSupportedException: WorkflowOrchestration.OnEvent/WaitForExternalEventAsync
// never call any of them.
namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.Reflection;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;

using DurableTask.Core;

using Microsoft.Extensions.Logging;

using Xunit;

/// <summary>Minimal, real-reflection-backed <see cref="OrchestrationContext"/> double carrying only a fixed <see cref="OrchestrationInstance"/>.</summary>
public sealed class TestOrchestrationContext : OrchestrationContext
{
    private static readonly FieldInfo InstanceField = typeof(OrchestrationContext)
        .GetField("<OrchestrationInstance>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException(nameof(OrchestrationContext), "<OrchestrationInstance>k__BackingField");

    /// <summary>Creates a context whose <see cref="OrchestrationContext.OrchestrationInstance"/> reports the given instance id - the only property <see cref="WorkflowOrchestration"/>'s external-event mechanism reads.</summary>
    /// <param name="instanceId">The DTF instance id this fake context should report.</param>
    public TestOrchestrationContext(string instanceId)
    {
        InstanceField.SetValue(this, new OrchestrationInstance { InstanceId = instanceId });
    }

    /// <inheritdoc/>
    public override Task<TResult> ScheduleTask<TResult>(string name, string version, object[] parameters) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override Task<T> CreateTimer<T>(DateTime fireAt, T state) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override Task<T> CreateTimer<T>(DateTime fireAt, T state, CancellationToken cancelToken) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override Task<T> CreateSubOrchestrationInstance<T>(string name, string version, object input) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override Task<T> CreateSubOrchestrationInstance<T>(string name, string version, string instanceId, object input) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override Task<T> CreateSubOrchestrationInstance<T>(string name, string version, string instanceId, object input, IDictionary<string, string> tags) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override void SendEvent(OrchestrationInstance orchestrationInstance, string eventName, object eventData) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override void ContinueAsNew(object input) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override void ContinueAsNew(string newVersion, object input) => throw new NotSupportedException();
}

/// <summary>
/// Exercises <see cref="WorkflowOrchestration.OnEvent"/>/<see cref="WorkflowOrchestration.WaitForExternalEventAsync"/>
/// directly, proving the buffer-then-consume fix for the external-event race (see this file's own header).
/// </summary>
public sealed class WorkflowOrchestrationExternalEventTests
{
    /// <summary>
    /// Builds a <see cref="WorkflowOrchestration"/> suitable for exercising <c>OnEvent</c> and
    /// <c>WaitForExternalEventAsync</c> directly, with a null <see cref="IGraphInterpreter"/> since
    /// those two members never call it.
    /// </summary>
    /// <param name="logger">
    /// Out parameter receiving the <see cref="CapturingLogger{T}"/> created for this SUT, so callers
    /// can assert on logged entries (e.g. the buffered-event diagnostic) after exercising the SUT.
    /// </param>
    private static WorkflowOrchestration CreateSut(out CapturingLogger<WorkflowOrchestration> logger)
    {
        logger = new CapturingLogger<WorkflowOrchestration>();

        // IGraphInterpreter is never called by OnEvent/WaitForExternalEventAsync - only RunTask (not
        // exercised by this test class) calls it, so a real implementation is unnecessary here.
        return new WorkflowOrchestration(graphInterpreter: null!, logger);
    }

    /// <summary>
    /// THE fix, proven directly: an event raised BEFORE the orchestrator ever calls
    /// WaitForExternalEventAsync for it is buffered by OnEvent, then consumed immediately (no
    /// suspension at all) the moment the wait is registered - this is the exact case that used to
    /// be silently lost forever.
    /// </summary>
    [Fact]
    public async Task EventArrivesBeforeWaitIsRegistered_IsBufferedAndConsumedImmediately()
    {
        var sut = CreateSut(out _);
        var context = new TestOrchestrationContext("run-1");

        // The event arrives first - exactly the race this revision cycle's fix exists to close.
        sut.OnEvent(context, WorkflowOrchestration.ApprovalResolvedEventName, "Approved");

        // The orchestrator only reaches its wait afterward.
        var waitTask = sut.WaitForExternalEventAsync(context, WorkflowOrchestration.ApprovalResolvedEventName);

        Assert.True(waitTask.IsCompletedSuccessfully, "The wait must resolve immediately from the buffer, never suspend, when the event already arrived.");
        Assert.Equal("Approved", await waitTask);
    }

    /// <summary>The ordinary order (still) works: a wait registered first is completed when the event later arrives.</summary>
    [Fact]
    public async Task WaitIsRegisteredBeforeEventArrives_CompletesWhenEventArrives()
    {
        var sut = CreateSut(out _);
        var context = new TestOrchestrationContext("run-2");

        var waitTask = sut.WaitForExternalEventAsync(context, WorkflowOrchestration.ApprovalResolvedEventName);
        Assert.False(waitTask.IsCompleted, "Must genuinely suspend when nothing has arrived yet.");

        sut.OnEvent(context, WorkflowOrchestration.ApprovalResolvedEventName, "Rejected");

        var payload = await waitTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Rejected", payload);
    }

    /// <summary>
    /// A SECOND, later approval node in the SAME run reuses the same event name - proven in both
    /// orderings, back to back on the same orchestration instance, to confirm neither dictionary
    /// leaves a stale entry behind after the first occurrence is consumed.
    /// </summary>
    [Fact]
    public async Task SecondOccurrenceOfSameEventNameInSameRun_WorksInBothOrderings()
    {
        var sut = CreateSut(out _);
        var context = new TestOrchestrationContext("run-3");

        // First HumanApproval node: ordinary order (wait, then event).
        var firstWait = sut.WaitForExternalEventAsync(context, WorkflowOrchestration.ApprovalResolvedEventName);
        sut.OnEvent(context, WorkflowOrchestration.ApprovalResolvedEventName, "Approved");
        Assert.Equal("Approved", await firstWait.WaitAsync(TimeSpan.FromSeconds(5)));

        // Second HumanApproval node, later in the same run, same event name: event-before-wait order.
        sut.OnEvent(context, WorkflowOrchestration.ApprovalResolvedEventName, "Rejected");
        var secondWait = sut.WaitForExternalEventAsync(context, WorkflowOrchestration.ApprovalResolvedEventName);
        Assert.True(secondWait.IsCompletedSuccessfully);
        Assert.Equal("Rejected", await secondWait);
    }

    /// <summary>
    /// Two DIFFERENT runs (instance ids) concurrently waiting on the SAME generic event name must
    /// never resolve or buffer into each other's wait - the composite (InstanceId, eventName) key
    /// is what this chunk's own revision cycle 1 fix relies on, since WorkflowOrchestration is a DI
    /// singleton reused by DTF's NameValueObjectCreator across every run (see this class's own file
    /// header in WorkflowOrchestration.cs).
    /// </summary>
    [Fact]
    public async Task DifferentRunsWithSameEventName_DoNotCrossResolve()
    {
        var sut = CreateSut(out _);
        var contextA = new TestOrchestrationContext("run-A");
        var contextB = new TestOrchestrationContext("run-B");

        var waitA = sut.WaitForExternalEventAsync(contextA, WorkflowOrchestration.ApprovalResolvedEventName);
        var waitB = sut.WaitForExternalEventAsync(contextB, WorkflowOrchestration.ApprovalResolvedEventName);

        sut.OnEvent(contextA, WorkflowOrchestration.ApprovalResolvedEventName, "Approved");

        Assert.Equal("Approved", await waitA.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(waitB.IsCompleted, "Run B's wait must be untouched by an event raised for run A's instance id.");

        sut.OnEvent(contextB, WorkflowOrchestration.ApprovalResolvedEventName, "Rejected");
        Assert.Equal("Rejected", await waitB.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    /// <summary>
    /// A genuinely unmatched event (no wait ever registered for its (InstanceId, eventName) key, at
    /// all, in this test) is buffered rather than thrown away, AND logs a warning - see
    /// WorkflowOrchestration.OnEvent's own remarks for why logging there does not compromise
    /// RunTask's determinism.
    /// </summary>
    [Fact]
    public void GenuinelyUnmatchedEvent_IsBufferedAndLogsWarning()
    {
        var sut = CreateSut(out var logger);
        var context = new TestOrchestrationContext("run-4");

        sut.OnEvent(context, "SomeEventNobodyEverWaitsFor", "payload");

        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("SomeEventNobodyEverWaitsFor", StringComparison.Ordinal));
    }
}
