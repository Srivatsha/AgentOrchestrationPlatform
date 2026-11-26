// File: IntakeHarness.cs
// [DB] and [IMAP] harness of the email intake cycle tests: seeds a tenant, two users (author and approver), a project, a mailbox connection whose ACTIVE revision
// points at the tests' GreenMail container (127.0.0.1:6894, implicit TLS) and an intake, in the database named by AGENTPLATFORM_TEST_DATABASE; builds the real
// EmailIntakeCycleService over the real SQL stores, the real MailKit adapter and parser, and fakes for the edges that belong to other components (the Broker
// credential source, the artifact store, the audit writer, the rate limiter) so every test can count leases, revokes and audit records. A capturing logger
// provider records every log line at every level (EI-C12, EI-C44).

using System.Collections.Concurrent;
using System.Data;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using AgentPlatform.EmailIntake.Infrastructure;
using AgentPlatform.EmailIntake.MailKit;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.EmailIntake.Tests;

/// <summary>Seeds rows and runs cycles.</summary>
public sealed class IntakeHarness
{
    private IntakeHarness(Guid tenantId, Guid projectId, Guid connectionId, Guid intakeId, Guid authorId)
    {
        TenantId = tenantId;
        ProjectId = projectId;
        ConnectionId = connectionId;
        IntakeId = intakeId;
        AuthorId = authorId;
    }

    /// <summary>The tenant.</summary>
    public Guid TenantId { get; }

    /// <summary>The project.</summary>
    public Guid ProjectId { get; }

    /// <summary>The connection.</summary>
    public Guid ConnectionId { get; }

    /// <summary>The intake.</summary>
    public Guid IntakeId { get; }

    /// <summary>The author user.</summary>
    public Guid AuthorId { get; }

    /// <summary>The fake credential source.</summary>
    public FakeCredentialSource Credentials { get; } = new();

    /// <summary>The in-memory artifact store.</summary>
    public MemoryArtifactWriter Artifacts { get; } = new();

    /// <summary>The recording audit.</summary>
    public RecordingAudit Audit { get; } = new();

    /// <summary>The captured logs.</summary>
    public CapturingLoggerProvider Logs { get; } = new();

    /// <summary>The rate limiter (allows everything unless replaced).</summary>
    public IIntakeRateLimiter RateLimiter { get; set; } = new AllowAllRateLimiter();

    /// <summary>The parser (the real one unless replaced).</summary>
    public IMailParser Parser { get; set; } = new MimeKitMailParser();

    /// <summary>The connection string.</summary>
    public static string ConnectionString => TestDatabase.ConnectionString();

    /// <summary>Seeds a tenant, users, project, connection (Active revision with mailbox details) and an intake.</summary>
    /// <param name="processedAction">Keyword or Move.</param>
    /// <param name="server">The server name stored in the details.</param>
    /// <param name="settings">Optional settings changes.</param>
    /// <returns>The harness.</returns>
    /// <remarks>
    /// Steps: tenant; author and approver users; project; connector definition; connection; Draft revision by the author with the Mailbox scope; mailbox
    /// details; activation by the approver (two-person rule); the connection's ActiveRevisionId; (build-project-connections) the project's link to the connection, requested by the author and
    /// approved by the approver unless <paramref name="linked"/> is false; the intake (Running, target a queue of the project).
    /// </remarks>
    public static async Task<IntakeHarness> SeedAsync(string processedAction = IntakeProcessedActions.Keyword, string server = "127.0.0.1", Action<SqlCommand>? settings = null, bool linked = true)
    {
        var tenant = Guid.NewGuid();
        var author = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var project = Guid.NewGuid();
        var definition = Guid.NewGuid();
        var connection = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var intake = Guid.NewGuid();
        var queue = Guid.NewGuid();
        await ExecAsync(@"
INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion) VALUES (@T, CONCAT(N'EmailIntakeTests ', @T), N'US');
INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName) VALUES (@A, CONCAT(@A, N'@example.test'), CONCAT(N'sub-', @A), N'Author');
INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName) VALUES (@B, CONCAT(@B, N'@example.test'), CONCAT(N'sub-', @B), N'Approver');
INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, N'Intake project', 1, @A);
INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, CONCAT(N'mb-', LOWER(LEFT(CONVERT(NVARCHAR(36), @D), 8))), N'Mailbox', N'imap', N'Mailbox', N'mailbox', @A);
INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, CONCAT(N'AP inbox ', LEFT(CONVERT(NVARCHAR(36), @C), 8)), @A);
INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy)
VALUES (@R, @C, @T, 1, N'Draft', CONCAT(N'imaps://', @Server, N':6894'), N'Mailbox', N'mailbox-intake', @A);
INSERT INTO connectors.MailboxConnectionDetails (TenantId, ConnectionId, RevisionId, Protocol, ServerName, Port, SecurityMode) VALUES (@T, @C, @R, N'imap', @Server, 6894, N'implicitTls');
UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @B, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R;
UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C;
IF @Link = 1
BEGIN
    INSERT INTO connectors.ProjectConnectionLinks (LinkId, TenantId, ConnectionId, ProjectId, Origin, CreatedBy) VALUES (@L, @T, @C, @P, N'Requested', @A);
    INSERT INTO connectors.ProjectConnectionLinkRevisions (RevisionId, LinkId, TenantId, RevisionNumber, ChangeKind, Status, DataScope, RequestedBy) VALUES (@LR, @L, @T, 1, N'Create', N'Pending', N'All', @A);
    UPDATE connectors.ProjectConnectionLinkRevisions SET Status = N'Approved', DecidedBy = @B, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @LR;
    UPDATE connectors.ProjectConnectionLinks SET ApprovedRevisionId = @LR WHERE LinkId = @L;
END
INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name) VALUES (@Q, @T, @P, CONCAT(N'Invoices ', LEFT(CONVERT(NVARCHAR(36), @Q), 8)));
INSERT INTO intake.Intakes (IntakeId, TenantId, ProjectId, ConnectionId, Name, Status, Folder, ProcessedAction, MoveFolder, PollIntervalSeconds, MaxMessagesPerCycle, TargetKind, TargetQueueId, CreatedBy)
VALUES (@I, @T, @P, @C, N'AP intake', N'Running', N'INBOX', @Action, CASE WHEN @Action = N'Move' THEN N'Processed' END, 60, 50, N'Queue', @Q, @A);",
            command =>
            {
                command.Parameters.Add("@T", SqlDbType.UniqueIdentifier).Value = tenant;
                command.Parameters.Add("@A", SqlDbType.UniqueIdentifier).Value = author;
                command.Parameters.Add("@B", SqlDbType.UniqueIdentifier).Value = approver;
                command.Parameters.Add("@P", SqlDbType.UniqueIdentifier).Value = project;
                command.Parameters.Add("@D", SqlDbType.UniqueIdentifier).Value = definition;
                command.Parameters.Add("@C", SqlDbType.UniqueIdentifier).Value = connection;
                command.Parameters.Add("@R", SqlDbType.UniqueIdentifier).Value = revision;
                command.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = intake;
                command.Parameters.Add("@Q", SqlDbType.UniqueIdentifier).Value = queue;
                command.Parameters.Add("@L", SqlDbType.UniqueIdentifier).Value = Guid.NewGuid();
                command.Parameters.Add("@LR", SqlDbType.UniqueIdentifier).Value = Guid.NewGuid();
                command.Parameters.Add("@Link", SqlDbType.Bit).Value = linked;
                command.Parameters.Add("@Server", SqlDbType.NVarChar, 253).Value = server;
                command.Parameters.Add("@Action", SqlDbType.NVarChar, 20).Value = processedAction;
            }).ConfigureAwait(false);
        var harness = new IntakeHarness(tenant, project, connection, intake, author);
        if (settings is not null)
        {
            await ExecAsync("UPDATE intake.Intakes SET UpdatedAt = SYSUTCDATETIME() WHERE IntakeId = @I;", c =>
            {
                c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = intake;
                settings(c);
            }).ConfigureAwait(false);
        }

        return harness;
    }

    /// <summary>Runs one SQL batch.</summary>
    public static async Task ExecAsync(string sql, Action<SqlCommand>? parameters = null)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        parameters?.Invoke(command);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    /// <summary>Runs a scalar query.</summary>
    public static async Task<T> ScalarAsync<T>(string sql, Action<SqlCommand>? parameters = null)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        parameters?.Invoke(command);
        return (T)Convert.ChangeType((await command.ExecuteScalarAsync().ConfigureAwait(false))!, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Counts this intake's messages in a state (all states when null).</summary>
    public Task<int> CountAsync(string? state = null) => ScalarAsync<int>(
        "SELECT COUNT(*) FROM intake.Messages WHERE IntakeId = @I AND (@S IS NULL OR State = @S);",
        c =>
        {
            c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = IntakeId;
            c.Parameters.Add("@S", SqlDbType.NVarChar, 20).Value = (object?)state ?? DBNull.Value;
        });

    /// <summary>The options used by the cycle (loopback allowed in Development, the GreenMail pin).</summary>
    public static EmailIntakeOptions Options()
    {
        var options = Adapter.Options(GreenMailServer.LeafSpkiSha256());
        return options;
    }

    /// <summary>A logger writing into this harness's capturing provider (every level).</summary>
    /// <typeparam name="T">The category.</typeparam>
    /// <returns>The logger.</returns>
    public ILogger<T> LoggerFor<T>() => LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(Logs)).CreateLogger<T>();

    /// <summary>Re-reads the intake.</summary>
    public async Task<RunnerIntake> IntakeAsync() => (await new SqlIntakeRunnerStore(() => ConnectionString).FindAsync(TenantId, IntakeId, CancellationToken.None).ConfigureAwait(false))!;

    /// <summary>Builds a cycle service over the real stores and adapter.</summary>
    /// <param name="options">Options (defaults when null).</param>
    /// <param name="messages">A message store override (crash simulation), or null.</param>
    /// <param name="artifacts">An artifact writer override (the REAL artifact store, RealArtifactStore), or null for the in-memory one.</param>
    /// <returns>The service.</returns>
    /// <param name="mailboxes">A mailbox client factory override (a stub mailbox), or null for the real IMAP adapter.</param>
    /// <param name="audit">An audit override (the real intake audit writer), or null for the recording one.</param>
    /// <param name="credentials">A credential source override, or null for the fake one.</param>
    public EmailIntakeCycleService Cycle(EmailIntakeOptions? options = null, IIntakeMessageStore? messages = null, IIntakeArtifactWriter? artifacts = null, IMailboxClientFactory? mailboxes = null, IIntakeAudit? audit = null, IIntakeCredentialSource? credentials = null)
    {
        options ??= Options();
        var factory = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Trace).AddProvider(Logs));
        return new EmailIntakeCycleService(
            new SqlIntakeRunnerStore(() => ConnectionString),
            messages ?? new SqlIntakeMessageStore(() => ConnectionString),
            credentials ?? Credentials,
            new IMailboxClientFactory[] { mailboxes ?? new ImapMailboxClientFactory(Adapter.Policy(options)) },
            Parser,
            artifacts ?? Artifacts,
            RateLimiter,
            audit ?? Audit,
            options,
            factory.CreateLogger<EmailIntakeCycleService>());
    }

    /// <summary>Runs one cycle with a lease that is always held (or the given check).</summary>
    public async Task<(string Code, IntakeCycleCounts Counts)> RunAsync(Func<CancellationToken, Task<bool>>? lease = null, EmailIntakeCycleService? cycle = null) =>
        await (cycle ?? Cycle()).RunCycleAsync(await IntakeAsync().ConfigureAwait(false), lease ?? (_ => Task.FromResult(true)), CancellationToken.None).ConfigureAwait(false);
}

/// <summary>A fake Broker credential source: returns the GreenMail login, counts leases and revokes.</summary>
public sealed class FakeCredentialSource : IIntakeCredentialSource
{
    private int _acquired;
    private int _revoked;

    /// <summary>Leases handed out.</summary>
    public int Acquired => _acquired;

    /// <summary>Leases revoked.</summary>
    public int Revoked => _revoked;

    /// <summary>When set, the next requests are refused with this code.</summary>
    public string? RefuseWith { get; set; }

    /// <summary>The password to deliver (the marker by default).</summary>
    public string Password { get; set; } = GreenMailServer.MarkerPassword;

    /// <summary>The requests seen.</summary>
    public ConcurrentQueue<IntakeCredentialRequest> Requests { get; } = new();

    /// <inheritdoc/>
    public Task<IntakeCredentialResult> AcquireAsync(IntakeCredentialRequest request, CancellationToken cancellationToken)
    {
        Requests.Enqueue(request);
        if (RefuseWith is { } code)
        {
            return Task.FromResult(new IntakeCredentialResult(null, code));
        }

        Interlocked.Increment(ref _acquired);
        return Task.FromResult(new IntakeCredentialResult(new Lease(this, Password), null));
    }

    private sealed class Lease : IIntakeCredentialLease
    {
        private readonly FakeCredentialSource _owner;

        public Lease(FakeCredentialSource owner, string password)
        {
            _owner = owner;
            Credential = new MailboxCredential(new Dictionary<string, string> { ["username"] = GreenMailServer.User, ["password"] = password });
        }

        public MailboxCredential Credential { get; }

        public ValueTask DisposeAsync()
        {
            Credential.Dispose();
            Interlocked.Increment(ref _owner._revoked);
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>An in-memory attachment store.</summary>
public sealed class MemoryArtifactWriter : IIntakeArtifactWriter
{
    /// <summary>The stored attachments.</summary>
    public ConcurrentDictionary<Guid, (Guid MessageId, string ContentType, byte[] Content)> Stored { get; } = new();

    /// <summary>When set, writes are refused with this code.</summary>
    public string? RefuseWith { get; set; }

    /// <inheritdoc/>
    public Task<IntakeArtifactResult> WriteAsync(Guid tenantId, Guid projectId, Guid messageId, string contentType, byte[] content, CancellationToken cancellationToken)
    {
        if (RefuseWith is { } code)
        {
            return Task.FromResult(new IntakeArtifactResult(null, code));
        }

        var id = Guid.NewGuid();
        Stored[id] = (messageId, contentType, content);
        return Task.FromResult(new IntakeArtifactResult(id, null));
    }
}

/// <summary>Records audit events; can fail required writes.</summary>
public sealed class RecordingAudit : IIntakeAudit
{
    /// <summary>The records.</summary>
    public ConcurrentQueue<IntakeAuditRecord> Records { get; } = new();

    /// <summary>When true, a required write throws.</summary>
    public bool FailRequired { get; set; }

    /// <inheritdoc/>
    public Task WriteAsync(IntakeAuditRecord record, bool required, CancellationToken cancellationToken)
    {
        if (required && FailRequired)
        {
            throw new InvalidOperationException("audit store down");
        }

        Records.Enqueue(record);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task WriteCoalescedAsync(IntakeAuditRecord record, string key, CancellationToken cancellationToken)
    {
        Records.Enqueue(record);
        return Task.CompletedTask;
    }
}

/// <summary>Allows everything.</summary>
public sealed class AllowAllRateLimiter : IIntakeRateLimiter
{
    /// <inheritdoc/>
    public Task<bool> TryConsumeAsync(Guid tenantId, long bytes, CancellationToken cancellationToken) => Task.FromResult(true);
}

/// <summary>Captures every log line at every level.</summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    /// <summary>The lines (formatted message plus exception text).</summary>
    public ConcurrentQueue<string> Lines { get; } = new();

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName) => new Logger(this);

    /// <inheritdoc/>
    public void Dispose()
    {
    }

    private sealed class Logger : ILogger
    {
        private readonly CapturingLoggerProvider _owner;

        public Logger(CapturingLoggerProvider owner) => _owner = owner;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _owner.Lines.Enqueue(formatter(state, exception) + " " + exception);
    }
}
