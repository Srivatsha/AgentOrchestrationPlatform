// File: SendEmailBrokerTests.cs
// build-send-email-step: authorization of the one send, with the REAL Broker classes end to end (CredentialBrokerService, PolicyEvaluatorService, ProjectLinkPolicy, CredentialHostPolicy and the pure
// binding rules) over in-memory readers, a fake vault and a recording platform audit trail. Granted: the lease for the email.send operation names the APPROVED SMTP host and port (never the IMAP
// server) and carries the link and its revision. Refused, each with a denied audit record and no secret issued: the run's project is not linked (also the Pending-only and removed-link case: the reader
// returns only an Approved revision), the link has no Send permission (a Selected list never covers email.send), the connection's Active revision has no approved send details, a connection of
// another tenant, a token of another tenant, a binding that does not approve this SMTP destination (the binding rule: only the Active revision's approved SMTP host and port; never a Draft, never the
// IMAP server, never an unapproved revision). Reading mail through the same link is unchanged and needs no Send permission. The two-person rules for the connection revision and the link revision
// (a submitter cannot approve their own) are proved against the real database in the AgentCatalog suite.

namespace AgentPlatform.CredentialBroker.Tests;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Application.Options;
using AgentPlatform.CredentialBroker.Application.Services;
using AgentPlatform.CredentialBroker.Domain.Entities;
using AgentPlatform.CredentialBroker.Domain.Enums;
using AgentPlatform.CredentialBroker.Domain.Exceptions;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Tests.Fakes;
using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

/// <summary>A binding reader whose answer a test sets.</summary>
internal sealed class FakeBindingReader : IRevisionBindingReader
{
    /// <summary>The binding to return (null: unknown revision).</summary>
    public RevisionBinding? Binding { get; set; }

    /// <inheritdoc/>
    public Task<RevisionBinding?> ReadAsync(Guid tenantId, Guid revisionId, CancellationToken cancellationToken) => Task.FromResult(Binding);

    /// <inheritdoc/>
    public Task<bool> IsScopeReferencedAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken) => Task.FromResult(true);
}

/// <summary>The send authorization through the real Broker classes.</summary>
public sealed class SendEmailBrokerTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Project = Guid.NewGuid();
    private static readonly Guid Connection = Guid.NewGuid();
    private static readonly Guid Revision = Guid.NewGuid();
    private static readonly RunId Run = new(Guid.NewGuid());
    private static readonly WorkflowVersionId Version = new(Guid.NewGuid());
    private static readonly CredentialScope ConnectionPair = new("Mailbox", "ap-mailbox");
    private static readonly CredentialHost Imap = CredentialHostNormalizer.FromServer("imap.corp.example", 993).Value!;
    private static readonly CredentialHost Smtp = CredentialHostNormalizer.FromServer("smtp.corp.example", 587).Value!;

    private sealed class Stack
    {
        public FakeRunHistoryReader Runs { get; } = new();
        public FakeCredentialScopeAuthorizationReader Scopes { get; } = new();
        public FakeTenantCredentialQuotaReader Quota { get; } = new();
        public FakeRunLeaseConnectionReader Connections { get; } = new();
        public FakeProjectConnectionLinkReader Links { get; } = new();
        public FakeBindingReader Bindings { get; } = new();
        public FakeSecretBackend Backend { get; } = new();
        public FakeBrokerAuditTrail Trail { get; } = new();
        public CredentialBrokerService Broker { get; private set; } = null!;

        /// <summary>Builds the default allowed world: a Running run in the project, the scope declared, quota left, a sendable connection, an approved link that may send, an approved SMTP destination.</summary>
        public static Stack Allowed(bool allowSend = true)
        {
            var s = new Stack();
            s.Runs.AddRun(new RunSnapshot(Run, new TenantId(Tenant), Version, "Running", Project));
            s.Scopes.Authorize(Version, ConnectionPair);
            s.Quota.SetStatus(new TenantId(Tenant), new TenantCredentialQuotaStatus(MaxLeasesPerHour: 100, CurrentCountInWindow: 0));
            s.Connections.Add(Tenant, new RunLeaseConnection(Connection, "Mailbox", "ap-mailbox", "mailbox:details", "imap.corp.example", 993, Revision, "smtp.corp.example", 587));
            s.Links.Add(Tenant, Connection, Project, new ProjectConnectionLinkFacts(Guid.NewGuid(), Guid.NewGuid(), "All", "Mailbox", "ap-mailbox", true, null, Array.Empty<string>(), allowSend));
            s.Bindings.Binding = new RevisionBinding("Active", "Mailbox", "ap-mailbox", Imap, null, true, new CredentialHost?[] { Imap }, new List<ScopeClaim>(), Smtp);
            return s;
        }

        /// <summary>Builds the real Broker services over in-memory stores and a recording policy.</summary>
        /// <returns>The stack.</returns>
        /// <remarks>
        /// Steps: create the stores and the spy policy, wire the real evaluator, link policy and Broker service over them, return the stack.
        /// </remarks>
        public Stack Build()
        {
            var hosts = new CredentialHostPolicy(Bindings, NullLogger<CredentialHostPolicy>.Instance);
            var evaluator = new PolicyEvaluatorService(
                Runs, Scopes, Quota, hosts, hosts, Connections, new ProjectLinkPolicy(Links, NullLogger<ProjectLinkPolicy>.Instance), TimeProvider.System, NullLogger<PolicyEvaluatorService>.Instance);
            Broker = new CredentialBrokerService(evaluator, Backend, new FakeLeaseStore(), new FakeAuditLogger(), Trail, new CredentialBrokerPolicyOptions(), TimeProvider.System, NullLogger<CredentialBrokerService>.Instance);
            return this;
        }

        /// <summary>Requests a send lease through the real Broker service for the given tenant and operation key.</summary>
        /// <param name="tenant">The tenant.</param>
        /// <param name="operationKey">The operation key.</param>
        /// <param name="connection">The connection.</param>
        /// <returns>The lease.</returns>
        public Task<CredentialLease> SendAsync(Guid? tenant = null, string? operationKey = MailboxOperationKeys.Send, Guid? connection = null) =>
            Broker.RequestAsync(new CredentialRequest(Run, ConnectionPair, new BrokerCaller("agent-runner", new TenantId(tenant ?? Tenant)), null, connection ?? Connection, operationKey));
    }

    /// <summary>Requests a send lease that must be denied and returns the denial.</summary>
    /// <param name="stack">The stack.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="op">The op.</param>
    /// <param name="connection">The connection.</param>
    /// <returns>The exception the Broker raised.</returns>
    private static async Task<CredentialDeniedException> DeniedAsync(Stack stack, Guid? tenant = null, string? op = MailboxOperationKeys.Send, Guid? connection = null)
    {
        var ex = await Assert.ThrowsAsync<CredentialDeniedException>(() => stack.SendAsync(tenant, op, connection));
        Assert.Equal(0, stack.Backend.IssueCallCount);
        return ex;
    }

    /// <summary>The granted send: a lease at the approved SMTP host and port, carrying the link and its revision, with a granted platform audit record and the secret only in the lease.</summary>
    [Fact]
    public async Task Granted_IssuesTheLinkLogin_AtTheApprovedSmtpDestination()
    {
        var stack = Stack.Allowed().Build();
        var lease = await stack.SendAsync();

        Assert.Equal("smtp.corp.example", lease.ApprovedHost);
        Assert.Equal(587, lease.ApprovedPort);
        Assert.NotNull(lease.LinkId);
        Assert.NotNull(lease.LinkRevisionId);
        Assert.NotNull(lease.Secret);
        var granted = Assert.Single(stack.Trail.Entries, e => e.Entry.Kind == BrokerAuditKind.LeaseGranted);
        Assert.Equal(Connection, granted.Entry.ConnectionId);
        Assert.Equal(lease.LinkId, granted.Entry.LinkId);
        Assert.True(granted.Required);
        Assert.DoesNotContain(FakeSecretBackend.SecretValue, System.Text.Json.JsonSerializer.Serialize(granted.Entry), StringComparison.Ordinal);
    }

    /// <summary>The send is decided on the SMTP destination: the policy is asked with purpose MailboxSend for the approved SMTP host, never the IMAP server.</summary>
    [Fact]
    public async Task TheDestinationDecision_IsMailboxSend_OnTheSmtpHost()
    {
        var stack = Stack.Allowed();
        var spy = new List<CredentialHostQuery>();
        var hosts = new SpyPolicy(new CredentialHostPolicy(stack.Bindings, NullLogger<CredentialHostPolicy>.Instance), spy);
        var evaluator = new PolicyEvaluatorService(stack.Runs, stack.Scopes, stack.Quota, hosts, hosts, stack.Connections, new ProjectLinkPolicy(stack.Links, NullLogger<ProjectLinkPolicy>.Instance), TimeProvider.System, NullLogger<PolicyEvaluatorService>.Instance);
        var decision = await evaluator.EvaluateAsync(new CredentialRequest(Run, ConnectionPair, new BrokerCaller("agent-runner", new TenantId(Tenant)), null, Connection, MailboxOperationKeys.Send));

        Assert.Equal(PolicyDecisionResult.Allow, decision.Result);
        var query = Assert.Single(spy);
        Assert.Equal(CredentialHostPurpose.MailboxSend, query.Purpose);
        Assert.Equal("smtp.corp.example", query.Host.Name);
        Assert.Equal(587, query.Host.Port);
        Assert.Equal(Revision, query.RevisionId);
    }

    private sealed class SpyPolicy : ICredentialHostPolicy, ICredentialScopeBindingReader
    {
        private readonly CredentialHostPolicy _inner;
        private readonly List<CredentialHostQuery> _queries;

        /// <summary>Creates the spy.</summary>
        /// <param name="inner">The inner.</param>
        /// <param name="queries">The queries.</param>
        public SpyPolicy(CredentialHostPolicy inner, List<CredentialHostQuery> queries)
        {
            _inner = inner;
            _queries = queries;
        }

        /// <inheritdoc/>
        public Task<CredentialHostDecision> EvaluateAsync(CredentialHostQuery query, CancellationToken cancellationToken)
        {
            _queries.Add(query);
            return _inner.EvaluateAsync(query, cancellationToken);
        }

        /// <inheritdoc/>
        public Task<CredentialScopeBindingState> GetStateAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken) =>
            _inner.GetStateAsync(tenantId, targetType, scopeName, cancellationToken);
    }

    /// <summary>Not linked (also a link whose revision is still Pending or whose link was removed: the reader returns only an Approved revision of a live link): ProjectNotLinked and a denied record.</summary>
    [Fact]
    public async Task NotLinked_IsDenied_AndAudited()
    {
        var empty = new Stack(); // an empty link reader is the "no approved link" answer
        empty.Runs.AddRun(new RunSnapshot(Run, new TenantId(Tenant), Version, "Running", Project));
        empty.Scopes.Authorize(Version, ConnectionPair);
        empty.Quota.SetStatus(new TenantId(Tenant), new TenantCredentialQuotaStatus(100, 0));
        empty.Connections.Add(Tenant, new RunLeaseConnection(Connection, "Mailbox", "ap-mailbox", "mailbox:details", "imap.corp.example", 993, Revision, "smtp.corp.example", 587));
        empty.Bindings.Binding = new RevisionBinding("Active", "Mailbox", "ap-mailbox", Imap, null, true, new CredentialHost?[] { Imap }, new List<ScopeClaim>(), Smtp);
        empty.Build();

        var ex = await DeniedAsync(empty);

        Assert.Equal(CredentialDenyReason.ProjectNotLinked, ex.Reason);
        var denied = Assert.Single(empty.Trail.Entries, e => e.Entry.Kind == BrokerAuditKind.LeaseDenied);
        Assert.Equal(nameof(CredentialDenyReason.ProjectNotLinked), denied.Entry.ReasonCode);
        Assert.Equal(Connection, denied.Entry.ConnectionId);
    }

    /// <summary>A link without the Send permission is SendNotAllowed (also when its Selected list names email.send: a list never covers it), and the denial is audited with the link ids.</summary>
    [Theory]
    [InlineData(false, "All")]
    [InlineData(false, "Selected")]
    public async Task LinkWithoutSendPermission_IsDenied(bool allowSend, string dataScope)
    {
        var stack = Stack.Allowed(allowSend);
        stack.Links.Add(Tenant, Connection, Project, new ProjectConnectionLinkFacts(Guid.NewGuid(), Guid.NewGuid(), dataScope, "Mailbox", "ap-mailbox", true, null, new[] { MailboxOperationKeys.Send }, allowSend));
        stack.Build();

        var ex = await DeniedAsync(stack);

        Assert.Equal(CredentialDenyReason.SendNotAllowed, ex.Reason);
        var denied = Assert.Single(stack.Trail.Entries, e => e.Entry.Kind == BrokerAuditKind.LeaseDenied);
        Assert.Equal(nameof(CredentialDenyReason.SendNotAllowed), denied.Entry.ReasonCode);
        Assert.NotNull(denied.Entry.LinkId);
    }

    /// <summary>The permission is per operation: the same link that may not send still reads mail, and a link that may send does not need a Selected list for it.</summary>
    [Fact]
    public async Task ReadingMail_NeedsNoSendPermission_AndSendNeedsNoList()
    {
        var reading = Stack.Allowed(allowSend: false).Build();
        var lease = await reading.SendAsync(operationKey: null);
        Assert.Equal("imap.corp.example", lease.ApprovedHost);
        Assert.Equal(993, lease.ApprovedPort);

        var sending = Stack.Allowed();
        sending.Links.Add(Tenant, Connection, Project, new ProjectConnectionLinkFacts(Guid.NewGuid(), Guid.NewGuid(), "Selected", "Mailbox", "ap-mailbox", true, null, new[] { "folder.read" }, AllowSend: true));
        Assert.Equal("smtp.corp.example", (await sending.Build().SendAsync()).ApprovedHost);
    }

    /// <summary>A connection whose Active revision has no approved send details is ConnectionNotSendable, before any link or login is looked at.</summary>
    [Fact]
    public async Task ConnectionWithoutApprovedSendDetails_IsDenied()
    {
        var stack = Stack.Allowed();
        stack.Connections.Add(Tenant, new RunLeaseConnection(Connection, "Mailbox", "ap-mailbox", "mailbox:details", "imap.corp.example", 993, Revision));
        stack.Build();

        var ex = await DeniedAsync(stack);

        Assert.Equal(CredentialDenyReason.ConnectionNotSendable, ex.Reason);
        Assert.Equal(nameof(CredentialDenyReason.ConnectionNotSendable), Assert.Single(stack.Trail.Entries, e => e.Entry.Kind == BrokerAuditKind.LeaseDenied).Entry.ReasonCode);
    }

    /// <summary>A connection of another tenant is the single not-found answer; a token of another tenant is TenantMismatch (the run is foreign); both are audited and issue nothing.</summary>
    [Fact]
    public async Task WrongTenant_IsDenied()
    {
        var stack = Stack.Allowed().Build();
        var foreignToken = await DeniedAsync(stack, tenant: Guid.NewGuid());
        Assert.Equal(CredentialDenyReason.TenantMismatch, foreignToken.Reason);

        var foreignConnection = await DeniedAsync(stack, connection: Guid.NewGuid());
        Assert.Equal(CredentialDenyReason.ConnectionScopeMismatch, foreignConnection.Reason);
        Assert.Equal(2, stack.Trail.Entries.Count(e => e.Entry.Kind == BrokerAuditKind.LeaseDenied));
    }

    /// <summary>The binding rule refuses a send to any destination that is not the Active revision's approved SMTP host and port: the Broker derives the host from the row, so the case is a binding whose approved SMTP destination differs, an unapproved (null) one, and a Draft.</summary>
    [Fact]
    public async Task BindingThatDoesNotApproveThisSmtpDestination_IssuesNothing()
    {
        var other = CredentialHostNormalizer.FromServer("smtp.elsewhere.example", 587).Value!;
        var differs = Stack.Allowed();
        differs.Bindings.Binding = new RevisionBinding("Active", "Mailbox", "ap-mailbox", Imap, null, true, new CredentialHost?[] { Imap }, new List<ScopeClaim>(), other);
        var exDiffers = await DeniedAsync(differs.Build());
        Assert.Equal(CredentialDenyReason.HostNotAllowed, exDiffers.Reason);
        Assert.Equal(nameof(CredentialHostRefusal.DestinationMismatch), Assert.Single(differs.Trail.Entries, e => e.Entry.Kind == BrokerAuditKind.LeaseDenied).Entry.HostPolicy);

        var unapproved = Stack.Allowed();
        unapproved.Bindings.Binding = new RevisionBinding("Active", "Mailbox", "ap-mailbox", Imap, null, true, new CredentialHost?[] { Imap }, new List<ScopeClaim>(), null);
        Assert.Equal(CredentialDenyReason.HostNotAllowed, (await DeniedAsync(unapproved.Build())).Reason);

        var draft = Stack.Allowed();
        draft.Bindings.Binding = new RevisionBinding("Draft", "Mailbox", "ap-mailbox", Imap, DateTime.UtcNow, false, Array.Empty<CredentialHost?>(), new List<ScopeClaim>(), Smtp);
        Assert.Equal(CredentialDenyReason.HostNotAllowed, (await DeniedAsync(draft.Build())).Reason);

        var unknown = Stack.Allowed();
        unknown.Bindings.Binding = null;
        Assert.Equal(CredentialDenyReason.HostNotAllowed, (await DeniedAsync(unknown.Build())).Reason);
    }

    /// <summary>The pure binding rule: only the SMTP destination of an Active revision; the IMAP host, another port, a Draft and an unapproved revision are refused for MailboxSend, while the IMAP host still passes for reading.</summary>
    [Fact]
    public void BindingRule_MailboxSend()
    {
        var binding = new RevisionBinding("Active", "Mailbox", "ap-mailbox", Imap, null, true, new CredentialHost?[] { Imap }, new List<ScopeClaim>(), Smtp);
        CredentialHostQuery Q(CredentialHost host, CredentialHostPurpose purpose) => new(Tenant, "Mailbox", "ap-mailbox", host, CredentialRevisionState.Active, purpose, Revision);

        Assert.True(CredentialHostRules.Decide(Q(Smtp, CredentialHostPurpose.MailboxSend), binding).MayDeliver);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, CredentialHostRules.Decide(Q(Imap, CredentialHostPurpose.MailboxSend), binding).Refusal);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, CredentialHostRules.Decide(Q(CredentialHostNormalizer.FromServer("smtp.corp.example", 25).Value!, CredentialHostPurpose.MailboxSend), binding).Refusal);
        Assert.Equal(CredentialHostRefusal.SendNotApproved, CredentialHostRules.Decide(Q(Smtp, CredentialHostPurpose.MailboxSend), binding with { SendDestination = null }).Refusal);
        Assert.Equal(CredentialHostRefusal.RevisionNotUsable, CredentialHostRules.Decide(Q(Smtp, CredentialHostPurpose.MailboxSend), binding with { Status = "Draft" }).Refusal);
        Assert.Equal(CredentialHostRefusal.RevisionNotUsable, CredentialHostRules.Decide(Q(Smtp, CredentialHostPurpose.MailboxSend), binding with { Status = "Superseded" }).Refusal);
        Assert.Equal(CredentialHostRefusal.ScopeInvalid, CredentialHostRules.Decide(Q(Smtp, CredentialHostPurpose.MailboxSend) with { ScopeName = "other-login" }, binding).Refusal);
        Assert.True(CredentialHostRules.Decide(Q(Imap, CredentialHostPurpose.MailboxIntake), binding).MayDeliver);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, CredentialHostRules.Decide(Q(Smtp, CredentialHostPurpose.MailboxIntake), binding).Refusal);
    }

    /// <summary>A run that is not Running, or a scope the workflow never declared, is denied before the link or the destination is looked at.</summary>
    [Fact]
    public async Task RunAndScopeChecksStillApply()
    {
        var finished = Stack.Allowed();
        finished.Runs.AddRun(new RunSnapshot(Run, new TenantId(Tenant), Version, "Completed", Project));
        Assert.Equal(CredentialDenyReason.RunNotActive, (await DeniedAsync(finished.Build())).Reason);

        var undeclared = new Stack();
        undeclared.Runs.AddRun(new RunSnapshot(Run, new TenantId(Tenant), Version, "Running", Project));
        undeclared.Quota.SetStatus(new TenantId(Tenant), new TenantCredentialQuotaStatus(100, 0));
        Assert.Equal(CredentialDenyReason.ScopeNotAuthorized, (await DeniedAsync(undeclared.Build())).Reason);
    }
}
