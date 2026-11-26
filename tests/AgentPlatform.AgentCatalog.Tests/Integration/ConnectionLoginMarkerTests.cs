// File: ConnectionLoginMarkerTests.cs
// [DB] build-browser-connection-wizard, revision cycle 1, SE-L01: the "login replaced when, by whom" marker reaches the two places the Console reads it, through the ICredentialLoginMarkerReader seam
// (the SQL reader and the replace flow are proven in the CredentialHosts and WebApiGateway suites): (a) the connection detail, on each revision whose credential pair has a marker, and
// (b) the approval submission view's credential line. A pair with no marker leaves the fields null; with no reader composed nothing changes. The marker holds a time and a display name only.

using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.CredentialHosts.Domain;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectionWizardSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>The replaced-login marker on the connection detail and the approval view.</summary>
public sealed class ConnectionLoginMarkerTests
{
    private sealed class FakeMarkers : ICredentialLoginMarkerReader
    {
        public string Scope = string.Empty;
        public readonly DateTime At = new(2026, 11, 26, 8, 30, 0, DateTimeKind.Utc);

        public Task<CredentialLoginMarker?> FindAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken) =>
            Task.FromResult<CredentialLoginMarker?>(scopeName == Scope ? new CredentialLoginMarker(At, "Dana Replacer") : null);
    }

    /// <summary>The connection detail and the approval credential line carry loginReplacedAt and loginReplacedByName for a marked pair, and null for an unmarked one.</summary>
    [Fact]
    public async Task ReplacedMarker_ReachesTheConnectionDetail_AndTheApprovalCredentialLine()
    {
        var scope = "marked-" + Guid.NewGuid().ToString("N")[..8];
        var markers = new FakeMarkers { Scope = scope };
        Markers = markers;
        try
        {
            var (_, maker, checker) = await NewTenantAsync();
            var plainScope = "plain-" + Guid.NewGuid().ToString("N")[..8];
            await CatalogTestSupport.ExecAsync("INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName) VALUES (N'HttpApi', @A), (N'HttpApi', @B);", ("@A", scope), ("@B", plainScope));
            var saved = await maker.Wizard.SaveDraftAsync(Save(scope: scope), default);
            var unmarked = await maker.Wizard.SaveDraftAsync(Save(scope: plainScope), default);
            var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);

            var detail = await checker.Connections.GetAsync(saved.ConnectionId, default);
            var revision = Assert.Single(detail.Revisions);
            Assert.Equal((markers.At, "Dana Replacer"), (revision.LoginReplacedAt, revision.LoginReplacedByName));

            var plain = Assert.Single((await checker.Connections.GetAsync(unmarked.ConnectionId, default)).Revisions);
            Assert.Equal((null, null), (plain.LoginReplacedAt, plain.LoginReplacedByName));

            var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);
            Assert.Equal((markers.At, "Dana Replacer"), (view.Credential.LoginReplacedAt, view.Credential.LoginReplacedByName));
            Assert.Equal(scope, view.Credential.Scope);
        }
        finally
        {
            Markers = null;
        }
    }

    /// <summary>With no reader composed the fields stay null (nothing else about the view or the detail changes).</summary>
    [Fact]
    public async Task WithoutAReader_TheMarkerFieldsAreNull()
    {
        var (_, maker, checker) = await NewTenantAsync();
        var unread = "unread-" + Guid.NewGuid().ToString("N")[..8];
        await CatalogTestSupport.ExecAsync("INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName) VALUES (N'HttpApi', @A);", ("@A", unread));
        var saved = await maker.Wizard.SaveDraftAsync(Save(scope: unread), default);
        var submission = await maker.Approvals.SubmitAsync(saved.ConnectionId, default);

        var revision = Assert.Single((await checker.Connections.GetAsync(saved.ConnectionId, default)).Revisions);
        var view = await checker.Approvals.GetAsync(submission.SubmissionId, default);

        Assert.Null(revision.LoginReplacedAt);
        Assert.Null(view.Credential.LoginReplacedAt);
        Assert.Null(view.Credential.LoginReplacedByName);
    }
}
