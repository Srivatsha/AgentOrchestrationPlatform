// File: LinkLoginCheckServiceTests.cs
// The Runner-side link login check (build-project-connections-b, slice L2; owner revision 2026-11-27: a project link's login must meet the same read-only rule as the connection's own login), with the
// real service over the scripted provider, readers and recorder (no database): the check runs ONLY the write-rights probe with the purpose LinkLoginCheck, completes with the warning codes and the
// evidence hash of (the LINK pair, the Active destination it connected to) only when both pins agree, records LOGIN_RIGHTS_UNKNOWN for a probe that did not answer, fails a connection that did not
// open with its code and no hash, writes the REQUIRED audit record before returning (AUDIT_UNAVAILABLE and no evidence when that fails), and never connects for a job that is not eligible.
// Also the shared pure decision (LoginWriteRights): can-write codes, the verdict table, parity with the engine's warning code constants.

using AgentPlatform.RelationalEngine.Application.Details;
using AgentPlatform.RelationalEngine.Application.Discovery;
using AgentPlatform.RelationalEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Usage;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.Tests.TestSupport;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Application;

/// <summary>Link login check service and the shared write-rights decision.</summary>
public sealed class LinkLoginCheckServiceTests
{
    private const string LinkType = "Relational";
    private const string LinkScope = "link-login";

    /// <summary>A link target reader answering each call with the next scripted answer (the last repeats); a null entry is "not eligible".</summary>
    private sealed class ScriptedLinks : ILinkLoginCheckTargetReader
    {
        private readonly Queue<LinkLoginCheckTarget?> _answers;
        private LinkLoginCheckTarget? _last;

        /// <summary>Creates the reader.</summary>
        /// <param name="answers">The answers, one per call.</param>
        public ScriptedLinks(params LinkLoginCheckTarget?[] answers) => _answers = new Queue<LinkLoginCheckTarget?>(answers);

        /// <summary>Calls received.</summary>
        public int Calls { get; private set; }

        /// <inheritdoc/>
        public Task<LinkLoginCheckTarget?> FindAsync(Guid tenantId, Guid connectionId, Guid revisionId, Guid jobId, CancellationToken cancellationToken)
        {
            Calls++;
            if (_answers.Count > 0)
            {
                _last = _answers.Dequeue();
            }

            return Task.FromResult(_last);
        }
    }

    /// <summary>A login target reader answering each call with the next scripted answer (the last repeats).</summary>
    private sealed class ScriptedLogins : IRelationalLoginTargetReader
    {
        private readonly Queue<RelationalLoginTarget?> _answers;
        private RelationalLoginTarget? _last;

        /// <summary>Creates the reader.</summary>
        /// <param name="answers">The answers, one per call.</param>
        public ScriptedLogins(params RelationalLoginTarget?[] answers) => _answers = new Queue<RelationalLoginTarget?>(answers);

        /// <inheritdoc/>
        public Task<RelationalLoginTarget?> FindAsync(Guid tenantId, Guid connectionId, Guid revisionId, CancellationToken cancellationToken)
        {
            if (_answers.Count > 0)
            {
                _last = _answers.Dequeue();
            }

            return Task.FromResult(_last);
        }
    }

    /// <summary>Everything one scenario needs.</summary>
    private sealed record Scenario(RelationalLinkLoginCheckService Service, RelationalJobTarget Job, EngineRig Rig, ConnectionDetailsView Details, Guid LinkId, Guid LinkRevisionId);

    /// <summary>The details the rig's connection uses (server, port, database).</summary>
    private sealed record ConnectionDetailsView(string Server, int Port, string Database);

    /// <summary>Test helper: builds a scenario; the readers default to agreeing answers and can be replaced.</summary>
    private static Scenario Build(Action<EngineRig>? arrange = null, Func<Scenario0, ILinkLoginCheckTargetReader?>? links = null, Func<Scenario0, IRelationalLoginTargetReader?>? logins = null, bool noReaders = false)
    {
        var rig = new EngineRig();
        arrange?.Invoke(rig);
        var details = rig.Details.Rows[(rig.TenantA, rig.ConnectionId, rig.RevisionId)];
        var linkId = Guid.NewGuid();
        var linkRevisionId = Guid.NewGuid();
        var job = new RelationalJobTarget(rig.TenantA, rig.ConnectionId, rig.RevisionId, Guid.NewGuid(), Guid.NewGuid(), RelationalJobKinds.LinkLoginCheck, linkRevisionId);
        var zero = new Scenario0(linkId, linkRevisionId, details.Server, details.Port);
        var linkReader = noReaders ? null : links is null ? new ScriptedLinks(new LinkLoginCheckTarget(linkId, linkRevisionId, LinkType, LinkScope)) : links(zero);
        var loginReader = noReaders ? null : logins is null ? new ScriptedLogins(new RelationalLoginTarget("Active", "Relational", "db-read", details.Server, details.Port)) : logins(zero);
        var resolver = new RelationalConnectionResolver(rig.Details, rig.Logins, rig.Policy);
        var service = new RelationalLinkLoginCheckService(resolver, new RelationalProviderRegistry(new[] { rig.Provider }), rig.Recorder, loginReader, linkReader);
        return new Scenario(service, job, rig, new ConnectionDetailsView(details.Server, details.Port, details.Database), linkId, linkRevisionId);
    }

    /// <summary>The ids a scenario's readers are built from.</summary>
    private sealed record Scenario0(Guid LinkId, Guid LinkRevisionId, string Server, int Port);

    /// <summary>A passing check: only the write-rights probe ran (one provider call, no data statement), the login was requested for purpose LinkLoginCheck with the job id, the warnings and the hash of (LINK pair, Active destination) are returned, and the audit record carries fixed fields only.</summary>
    [Fact]
    public async Task Check_RunsOnlyTheWriteRightsProbe_AndReturnsWarningsAndTheLinkPairHash()
    {
        var s = Build(r => r.Provider.Warnings = new[] { WriteRightWarnings.LoginCanWrite, WriteRightWarnings.LoginCanAlter });

        var result = await s.Service.CheckAsync(s.Job, default);

        Assert.True(result.IsOk);
        Assert.Equal(new[] { "LOGIN_CAN_WRITE", "LOGIN_CAN_ALTER" }, result.WarningCodes);
        Assert.Equal(WriteRightsTarget.Hash(LinkType, LinkScope, s.Details.Server, s.Details.Port, s.Details.Database), result.TestedTargetSha256);
        Assert.NotEqual(WriteRightsTarget.Hash("Relational", "db-read", s.Details.Server, s.Details.Port, s.Details.Database), result.TestedTargetSha256); // the connection's own pair is not the evidence
        Assert.Equal(1, s.Rig.Provider.Calls);
        Assert.Empty(s.Rig.Provider.QueryTests);
        Assert.Empty(s.Rig.Provider.Reads);
        var login = Assert.Single(s.Rig.Logins.Requests);
        Assert.Equal(new DatabaseLoginPurpose.LinkLoginCheck(s.Job.JobId), login.Purpose);
        Assert.Equal(s.Job.RevisionId, login.RevisionId);
        var record = Assert.Single(s.Rig.Recorder.Records);
        Assert.Equal((RelationalAuditActions.LinkLoginChecked, "OK", s.Job.JobId, s.LinkId, s.LinkRevisionId, s.Job.RequestedBy, true, s.Job.ConnectionId, s.Job.RevisionId),
            (record.Action, record.Outcome, record.JobId, record.LinkId, record.LinkRevisionId, record.UserId, record.LoginCanWrite, record.ConnectionId, record.RevisionId));
        Assert.Null(record.QueryTextSha256);
        Assert.Null(record.RowCount);
    }

    /// <summary>A read-only login: no warnings, hash set, loginCanWrite false in the audit.</summary>
    [Fact]
    public async Task Check_ReadOnlyLogin_HasNoWarnings_AndAuditSaysCannotWrite()
    {
        var s = Build();

        var result = await s.Service.CheckAsync(s.Job, default);

        Assert.True(result.IsOk);
        Assert.Empty(result.WarningCodes);
        Assert.NotNull(result.TestedTargetSha256);
        Assert.False(Assert.Single(s.Rig.Recorder.Records).LoginCanWrite);
    }

    /// <summary>SE-B11 pinning: the hash is NULL (never evidence) when the Active destination changed between the two reads, the link's pair changed, or either read vanished; the check itself still reports its result.</summary>
    [Fact]
    public async Task Check_HashIsNull_WhenTheTargetChangedBetweenThePins()
    {
        LinkLoginCheckTarget Link(Scenario0 z, string scope = LinkScope) => new(z.LinkId, z.LinkRevisionId, LinkType, scope);
        RelationalLoginTarget Login(Scenario0 z, string? server = null, int? port = null, string status = "Active") => new(status, "Relational", "db-read", server ?? z.Server, port ?? z.Port);

        var moved = Build(logins: z => new ScriptedLogins(Login(z), Login(z, server: "other.example.test")));
        var portMoved = Build(logins: z => new ScriptedLogins(Login(z), Login(z, port: z.Port + 1)));
        var superseded = Build(logins: z => new ScriptedLogins(Login(z), Login(z, status: "Superseded")));
        var vanishedLogin = Build(logins: z => new ScriptedLogins(Login(z), null));
        var pairSwapped = Build(links: z => new ScriptedLinks(Link(z), Link(z, "other-login")));
        var linkGone = Build(links: z => new ScriptedLinks(Link(z), null));

        foreach (var scenario in new[] { moved, portMoved, superseded, vanishedLogin, pairSwapped, linkGone })
        {
            var result = await scenario.Service.CheckAsync(scenario.Job, default);
            Assert.True(result.IsOk);
            Assert.Null(result.TestedTargetSha256);
        }
    }

    /// <summary>R3: a SQL login whose delivered lease names the pinned link revision and scope gives a hash; another scope, another link revision or no report gives NULL (the check result is unchanged).</summary>
    [Fact]
    public async Task Check_HashIsNull_UnlessTheDeliveredLeaseNamesTheSameLinkRevisionAndScope()
    {
        var matching = Build();
        matching.Rig.Logins.LoginFactory = () => DatabaseLogin.SqlPassword("u", "p", "v1", null, null, LinkScope, matching.LinkRevisionId);
        var otherScope = Build();
        otherScope.Rig.Logins.LoginFactory = () => DatabaseLogin.SqlPassword("u", "p", "v1", null, null, "db-read", otherScope.LinkRevisionId);
        var otherRevision = Build();
        otherRevision.Rig.Logins.LoginFactory = () => DatabaseLogin.SqlPassword("u", "p", "v1", null, null, LinkScope, Guid.NewGuid());
        var noReport = Build();
        noReport.Rig.Logins.LoginFactory = () => DatabaseLogin.SqlPassword("u", "p", "v1");

        Assert.NotNull((await matching.Service.CheckAsync(matching.Job, default)).TestedTargetSha256);
        foreach (var scenario in new[] { otherScope, otherRevision, noReport })
        {
            var result = await scenario.Service.CheckAsync(scenario.Job, default);
            Assert.True(result.IsOk);
            Assert.Null(result.TestedTargetSha256);
        }
    }

    /// <summary>A probe that did not answer after the connection opened is LOGIN_RIGHTS_UNKNOWN (never "no warnings"); the hash is still set (the connection is good), and the audit does not claim cannot-write.</summary>
    [Fact]
    public async Task Check_ProbeFailure_IsLoginRightsUnknown()
    {
        var s = Build(r => r.Provider.WriteProbeError = RelationalErrorCodes.DbQueryFailed);

        var result = await s.Service.CheckAsync(s.Job, default);

        Assert.True(result.IsOk);
        Assert.Equal(new[] { WriteRightWarnings.LoginRightsUnknown }, result.WarningCodes);
        Assert.NotNull(result.TestedTargetSha256);
        Assert.Null(Assert.Single(s.Rig.Recorder.Records).LoginCanWrite);
        Assert.Equal(LoginRightsVerdict.Unchecked, LoginWriteRights.Judge("Completed", result.ResultCode, string.Join(',', result.WarningCodes), result.TestedTargetSha256, result.TestedTargetSha256!));
    }

    /// <summary>A connection that did not open (login rejected, unreachable, a mismatched database) fails with that code, no warnings and no hash.</summary>
    [Theory]
    [InlineData(RelationalErrorCodes.DbLoginFailed)]
    [InlineData(RelationalErrorCodes.DbUnreachable)]
    [InlineData(RelationalErrorCodes.DatabaseMismatch)]
    [InlineData(RelationalErrorCodes.DbTimeout)]
    public async Task Check_ConnectionFailure_HasItsCode_NoWarnings_NoHash(string code)
    {
        var s = Build(r => r.Provider.WriteProbeError = code);

        var result = await s.Service.CheckAsync(s.Job, default);

        Assert.False(result.IsOk);
        Assert.Equal(code, result.ResultCode);
        Assert.Empty(result.WarningCodes);
        Assert.Null(result.TestedTargetSha256);
        Assert.Equal(code, Assert.Single(s.Rig.Recorder.Records).Outcome);
    }

    /// <summary>R32: a platform-target or login-binding refusal is one generic SERVER_NOT_ALLOWED in the result, while the audit record keeps the real code.</summary>
    [Fact]
    public async Task Check_TargetRefusal_IsGenericInTheResult_AndRealInTheAudit()
    {
        var s = Build(r => r.Provider.WriteProbeError = RelationalErrorCodes.TargetIsPlatform);

        var result = await s.Service.CheckAsync(s.Job, default);

        Assert.Equal(RelationalErrorCodes.ServerNotAllowed, result.ResultCode);
        Assert.Null(result.TestedTargetSha256);
        Assert.Equal(RelationalErrorCodes.TargetIsPlatform, Assert.Single(s.Rig.Recorder.Records).Outcome);
    }

    /// <summary>SE-B09 pattern: when the REQUIRED audit record cannot be written the result is AUDIT_UNAVAILABLE with no warnings and no hash, so no evidence exists without a record.</summary>
    [Fact]
    public async Task Check_AuditWriteFailure_IsAuditUnavailable_WithNoEvidence()
    {
        var s = Build(r => r.Provider.Warnings = new[] { WriteRightWarnings.LoginCanWrite });
        s.Rig.Recorder.Throw = true;

        var result = await s.Service.CheckAsync(s.Job, default);

        Assert.Equal(RelationalErrorCodes.AuditUnavailable, result.ResultCode);
        Assert.Empty(result.WarningCodes);
        Assert.Null(result.TestedTargetSha256);
        Assert.False(result.IsOk);
    }

    /// <summary>The audit record is written BEFORE the result is returned (and so before the store completes the job).</summary>
    [Fact]
    public async Task Check_WritesTheAuditRecord_BeforeReturning()
    {
        var s = Build();
        var recordedBeforeReturn = false;
        s.Rig.Recorder.OnRecord = _ => recordedBeforeReturn = true;

        var pending = s.Service.CheckAsync(s.Job, default);
        var result = await pending;

        Assert.True(recordedBeforeReturn);
        Assert.True(result.IsOk);
    }

    /// <summary>A job that is not eligible never connects: no link target, a login target that is not the Active revision, a link revision different from the job row's, or a host with no readers is LINK_LOGIN_NOT_AVAILABLE; no login is requested and the provider is never called; the refusal is still audited.</summary>
    [Fact]
    public async Task Check_IneligibleJob_NeverConnects()
    {
        var noLink = Build(links: _ => new ScriptedLinks((LinkLoginCheckTarget?)null));
        var draftRevision = Build(logins: z => new ScriptedLogins(new RelationalLoginTarget("Draft", "Relational", "db-read", z.Server, z.Port)));
        var noLogin = Build(logins: _ => new ScriptedLogins((RelationalLoginTarget?)null));
        var otherLinkRevision = Build(links: z => new ScriptedLinks(new LinkLoginCheckTarget(z.LinkId, Guid.NewGuid(), LinkType, LinkScope)));
        var noReaders = Build(noReaders: true);

        foreach (var scenario in new[] { noLink, draftRevision, noLogin, otherLinkRevision, noReaders })
        {
            var result = await scenario.Service.CheckAsync(scenario.Job, default);

            Assert.Equal(RelationalErrorCodes.LinkLoginNotAvailable, result.ResultCode);
            Assert.Empty(result.WarningCodes);
            Assert.Null(result.TestedTargetSha256);
            Assert.Empty(scenario.Rig.Logins.Requests);
            Assert.Equal(0, scenario.Rig.Provider.Calls);
            Assert.Equal(RelationalErrorCodes.LinkLoginNotAvailable, Assert.Single(scenario.Rig.Recorder.Records).Outcome);
        }
    }

    /// <summary>A login source refusal (for example the Broker denied the lease) is its code, with no probe and no hash.</summary>
    [Fact]
    public async Task Check_LoginRefusal_IsItsCode_AndNothingConnects()
    {
        var s = Build(r => r.Logins.RefuseWith = RelationalErrorCodes.LoginNotInVault);

        var result = await s.Service.CheckAsync(s.Job, default);

        Assert.Equal(RelationalErrorCodes.LoginNotInVault, result.ResultCode);
        Assert.Equal(0, s.Rig.Provider.Calls);
        Assert.Null(result.TestedTargetSha256);
    }

    /// <summary>The descriptor routes a link login check to the service, and answers ENGINE_NOT_AVAILABLE when none is composed.</summary>
    [Fact]
    public async Task Descriptor_RoutesToTheService_OrIsNotAvailable()
    {
        var s = Build();
        var resolver = new RelationalConnectionResolver(s.Rig.Details, s.Rig.Logins, s.Rig.Policy);
        var providers = new RelationalProviderRegistry(new[] { s.Rig.Provider });
        var test = new RelationalConnectionTestService(resolver, providers, s.Rig.Recorder);
        var discover = new RelationalDiscoveryService(resolver, providers, s.Rig.Recorder);
        var routed = new AgentPlatform.RelationalEngine.Application.Wizard.SqlServerConnectionEngineDescriptor(test, discover, null, s.Service);
        var bare = new AgentPlatform.RelationalEngine.Application.Wizard.SqlServerConnectionEngineDescriptor(test, discover);

        Assert.True((await routed.LinkLoginCheckAsync(s.Job, default)).IsOk);
        Assert.Equal(RelationalErrorCodes.EngineNotAvailable, (await bare.LinkLoginCheckAsync(s.Job, default)).ResultCode);
    }

    /// <summary>The shared decision: the four can-write codes, the unknown marker is not a can-write code, splitting a stored list.</summary>
    [Fact]
    public void LoginWriteRights_CanWrite_IsTheFourCodes()
    {
        Assert.True(LoginWriteRights.CanWrite(new[] { "LOGIN_CAN_WRITE" }));
        Assert.True(LoginWriteRights.CanWrite(new[] { "LOGIN_CAN_ALTER" }));
        Assert.True(LoginWriteRights.CanWrite(new[] { "LOGIN_CAN_EXECUTE" }));
        Assert.True(LoginWriteRights.CanWrite(new[] { "LOGIN_IS_SYSADMIN" }));
        Assert.False(LoginWriteRights.CanWrite(new[] { "LOGIN_RIGHTS_UNKNOWN", "LOGIN_CAN_REACH_OTHER_DATABASES" }));
        Assert.False(LoginWriteRights.CanWrite(Array.Empty<string>()));
        Assert.Equal(new[] { "A", "B" }, LoginWriteRights.Split(" A, B ,,"));
        Assert.Empty(LoginWriteRights.Split(null));
    }

    /// <summary>Parity: the Domain constants equal the engine's WriteRightWarnings constants, so the two cannot drift.</summary>
    [Fact]
    public void LoginWriteRights_Constants_MatchTheEngineWarningCodes()
    {
        Assert.Equal(WriteRightWarnings.LoginCanWrite, LoginWriteRights.CanWriteCode);
        Assert.Equal(WriteRightWarnings.LoginCanAlter, LoginWriteRights.CanAlterCode);
        Assert.Equal(WriteRightWarnings.LoginCanExecute, LoginWriteRights.CanExecuteCode);
        Assert.Equal(WriteRightWarnings.LoginIsSysadmin, LoginWriteRights.IsSysadminCode);
        Assert.Equal(WriteRightWarnings.LoginRightsUnknown, LoginWriteRights.RightsUnknownCode);
    }

    /// <summary>The verdict table: only a Completed OK check of exactly the expected target counts; can-write wins over unknown; a mismatched hash, a failed or unfinished job, or a missing hash is NoEvidence.</summary>
    [Theory]
    [InlineData("Completed", "OK", "LOGIN_CAN_WRITE", "h1", "h1", LoginRightsVerdict.CanWrite)]
    [InlineData("Completed", "OK", "LOGIN_IS_SYSADMIN,LOGIN_CAN_ALTER", "h1", "h1", LoginRightsVerdict.CanWrite)]
    [InlineData("Completed", "OK", "LOGIN_RIGHTS_UNKNOWN,LOGIN_CAN_WRITE", "h1", "h1", LoginRightsVerdict.CanWrite)]
    [InlineData("Completed", "OK", "LOGIN_RIGHTS_UNKNOWN", "h1", "h1", LoginRightsVerdict.Unchecked)]
    [InlineData("Completed", "OK", null, "h1", "h1", LoginRightsVerdict.ReadOnly)]
    [InlineData("Completed", "OK", "LOGIN_CAN_REACH_OTHER_DATABASES", "h1", "h1", LoginRightsVerdict.ReadOnly)]
    [InlineData("Completed", "OK", "LOGIN_CAN_WRITE", "h1", "h2", LoginRightsVerdict.NoEvidence)]
    [InlineData("Completed", "OK", "LOGIN_CAN_WRITE", null, "h1", LoginRightsVerdict.NoEvidence)]
    [InlineData("Failed", "DB_LOGIN_FAILED", "LOGIN_CAN_WRITE", "h1", "h1", LoginRightsVerdict.NoEvidence)]
    [InlineData("Running", null, null, "h1", "h1", LoginRightsVerdict.NoEvidence)]
    [InlineData("Completed", "DB_QUERY_FAILED", null, "h1", "h1", LoginRightsVerdict.NoEvidence)]
    public void LoginWriteRights_Judge_Table(string status, string? outcome, string? warnings, string? stored, string expected, LoginRightsVerdict verdict) =>
        Assert.Equal(verdict, LoginWriteRights.Judge(status, outcome, warnings, stored, expected));
}
