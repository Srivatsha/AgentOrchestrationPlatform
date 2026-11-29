// File: ProbeModels.cs
// The input shapes of the run-less PROBE lease (build-connector-credentials part 3): a request names ONE thing, the connection test id. The tenant is the
// caller's validated token tenant; the target type and scope name are read from the claimed test's connection revision, never from the request.

namespace AgentPlatform.CredentialBroker.Application.Models;

using AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>A request for a probe lease: the connection test and the authenticated caller. Nothing else is accepted from the wire.</summary>
/// <param name="ConnectionTestId">The claimed connection test the credential is for, or null when the request is for a relational job (exactly one of the two ids is set).</param>
/// <param name="Caller">The authenticated service caller (client id and token tenant).</param>
/// <param name="RelationalJobId">The claimed relational Test or Introspection job the credential is for (build-connection-wizard W31), or null.</param>
/// <param name="IntakeCycleId">The email intake cycle the credential is for (build-email-intake EI-C05), or null.</param>
/// <param name="MailboxJobId">The mailbox Test or Discover job the credential is for (build-email-intake EI-C03), or null.</param>
public sealed record ProbeRequest(Guid? ConnectionTestId, BrokerCaller Caller, Guid? RelationalJobId = null, Guid? IntakeCycleId = null, Guid? MailboxJobId = null);

/// <summary>What the Broker reads about an email intake cycle or a mailbox job (build-email-intake EI-C05): rows only, never the request.</summary>
/// <param name="OwnerId">The cycle or job id.</param>
/// <param name="TenantId">The owner row's tenant.</param>
/// <param name="Status">The cycle or job status (Running when claimed).</param>
/// <param name="CreatedAt">When the cycle started or the job was requested.</param>
/// <param name="IntakeStatus">The intake's status (cycles only), or null.</param>
/// <param name="RevisionStatus">The revision status (the connection's ACTIVE revision for a cycle; the job's revision for a job).</param>
/// <param name="RevisionIsActivePointer">True when the revision is the connection's ActiveRevisionId.</param>
/// <param name="ConnectionArchived">True when the connection is archived.</param>
/// <param name="TargetType">The revision's credential target type.</param>
/// <param name="ScopeName">The revision's credential scope.</param>
/// <param name="Protocol">imap or graph (from the mailbox details).</param>
/// <param name="ServerName">The IMAP server, or null.</param>
/// <param name="ServerPort">The port, or null.</param>
/// <param name="RevisionId">The revision the host policy decides on.</param>
/// <param name="ConnectionId">build-project-connections D4: the intake's connection (cycles only); with <paramref name="ProjectId"/> it selects the link whose login a cycle lease issues.</param>
/// <param name="ProjectId">build-project-connections D4: the intake's project (cycles only), read from the intake row, never from the request.</param>
/// <param name="JobKind">build-send-email-step: the mailbox job's kind (Test, Discover or SendTest); null for a cycle.</param>
/// <param name="SmtpServer">build-send-email-step: a SendTest job's approved SMTP server snapshot, else null.</param>
/// <param name="SmtpPort">build-send-email-step: a SendTest job's approved SMTP port snapshot, else null.</param>
public sealed record ProbeIntakeSnapshot(
    Guid OwnerId, Guid TenantId, string Status, DateTimeOffset CreatedAt, string? IntakeStatus, string RevisionStatus, bool RevisionIsActivePointer, bool ConnectionArchived,
    string? TargetType, string? ScopeName, string? Protocol, string? ServerName, int? ServerPort, Guid? RevisionId = null, Guid? ConnectionId = null, Guid? ProjectId = null,
    string? JobKind = null, string? SmtpServer = null, int? SmtpPort = null);

/// <summary>
/// What the Broker reads about a relational job from <c>connectors.RelationalIntrospectionJobs</c> joined to its revision and that revision's <c>connectors.RelationalConnectionDetails</c>
/// (build-connection-wizard W31). Read-only; the Broker never writes the job row.
/// </summary>
/// <param name="JobId">The job.</param>
/// <param name="TenantId">The row's tenant.</param>
/// <param name="Status">Pending, Running, Completed, Failed or Expired (only Running is eligible).</param>
/// <param name="JobKind">Test or Introspection.</param>
/// <param name="RevisionStatus">The revision's status (Active or Draft are eligible).</param>
/// <param name="TargetType">The revision's credential target type (must be Relational), or null.</param>
/// <param name="ScopeName">The revision's credential scope name, or null.</param>
/// <param name="ServerName">The details' server (the destination the host policy decides on), or null when the revision has no details.</param>
/// <param name="ServerPort">The details' port, or null.</param>
/// <param name="RevisionId">The job's connection revision.</param>
/// <param name="Link">build-project-connections-b L2: what the Broker read about the job's link revision (LinkLoginCheck jobs only); null for every other kind.</param>
public sealed record ProbeRelationalJobSnapshot(
    Guid JobId, Guid TenantId, string Status, string JobKind, string RevisionStatus, string? TargetType, string? ScopeName, string? ServerName, int? ServerPort, Guid? RevisionId = null,
    LinkLoginCheckFacts? Link = null);

/// <summary>
/// build-project-connections-b L2: the rows behind a LinkLoginCheck job's authorization, read by the Broker itself (never from the request): the job's connection and whether the job's revision is that
/// connection's Active pointer, and the job's link revision with its link and frozen pair.
/// </summary>
/// <param name="JobConnectionId">The job's connection.</param>
/// <param name="RevisionIsActivePointer">True when the job's revision is the connection's ActiveRevisionId.</param>
/// <param name="ConnectionArchived">True when the connection is archived.</param>
/// <param name="LinkRevisionId">The job's link revision, or null when the job has none.</param>
/// <param name="LinkTenantId">The link revision's tenant (must equal the job's), or null when there is no link revision.</param>
/// <param name="LinkConnectionId">The connection the link revision's link belongs to (must equal the job's), or null.</param>
/// <param name="LinkRevisionStatus">The link revision's status (Pending or Approved are eligible), or null.</param>
/// <param name="LinkRemoved">True when the link is removed.</param>
/// <param name="LinkTargetType">The link revision's frozen credential target type, or null when it has no pair.</param>
/// <param name="LinkScopeName">The link revision's frozen credential scope name, or null.</param>
/// <param name="LinkId">The link the link revision belongs to, or null.</param>
public sealed record LinkLoginCheckFacts(
    Guid JobConnectionId, bool RevisionIsActivePointer, bool ConnectionArchived, Guid? LinkRevisionId, Guid? LinkTenantId, Guid? LinkConnectionId,
    string? LinkRevisionStatus, bool LinkRemoved, string? LinkTargetType, string? LinkScopeName, Guid? LinkId = null);

/// <summary>
/// What the Broker reads about a connection test from <c>connectors.ConnectionTests</c> joined to its revision: enough to decide whether a probe lease may be
/// issued and for which scope. Read-only; the Broker never writes the test row.
/// </summary>
/// <param name="TestId">The test.</param>
/// <param name="TenantId">The row's tenant.</param>
/// <param name="Status">Pending, Running, Completed or Expired (only Running is eligible).</param>
/// <param name="RevisionStatus">The tested revision's status: Active, or Draft (a Draft is eligible only after submission, only for its own destination, and only while no Active revision of the tenant binds the scope to another destination; D1).</param>
/// <param name="TargetType">The revision's credential target type, or null when it has none.</param>
/// <param name="ScopeName">The revision's credential scope name, or null when it has none.</param>
/// <param name="Kind">Reachability, TestRequest or SampleRequest (the row's kind; anything else is refused).</param>
/// <param name="RequestMethod">GET or HEAD, or null (null counts as GET for a Reachability test); anything else is refused.</param>
/// <param name="RevisionBaseUrl">The revision's own base URL, read by the Broker from the revision row (never from the request): the host the credential would be sent to.</param>
public sealed record ProbeTestSnapshot(
    Guid TestId, Guid TenantId, string Status, string RevisionStatus, string? TargetType, string? ScopeName,
    string Kind = "Reachability", string? RequestMethod = null, string? RevisionBaseUrl = null, Guid? RevisionId = null);
