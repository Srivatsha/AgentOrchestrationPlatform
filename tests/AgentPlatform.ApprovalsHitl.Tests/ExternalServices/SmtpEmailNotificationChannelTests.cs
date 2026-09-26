// File: SmtpEmailNotificationChannelTests.cs
// Unit tests for SmtpEmailNotificationChannel against a fake ISmtpMailTransport - see that
// interface's own header and SmtpMailTransport.cs's header for why: no real SMTP relay is
// reachable from this development machine, so the real SmtpMailTransport (a thin, functional
// wrapper over System.Net.Mail.SmtpClient) is not integration-verified here, matching
// build-credential-broker's identical VaultHttpSecretBackendTests precedent. These tests instead
// prove the channel's own logic: it builds a real, well-formed message and correctly maps a
// transport success/failure into NotificationResult - never letting a transport exception escape,
// per INotificationChannel's "never throws" LSP contract.

namespace AgentPlatform.ApprovalsHitl.Tests.ExternalServices;

using System.Net.Mail;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.ApprovalsHitl.Infrastructure.ExternalServices;

using Xunit;

/// <summary>Unit tests for <see cref="SmtpEmailNotificationChannel"/>.</summary>
public sealed class SmtpEmailNotificationChannelTests
{
    /// <summary>A fake transport that records the message it was given and either succeeds or throws, as configured.</summary>
    private sealed class FakeTransport : ISmtpMailTransport
    {
        /// <summary>The most recent message passed to <see cref="SendAsync"/>, for assertions.</summary>
        public MailMessage? LastMessage { get; private set; }

        /// <summary>When set, <see cref="SendAsync"/> throws this instead of succeeding.</summary>
        public Exception? ThrowOnSend { get; set; }

        /// <summary>Records <paramref name="message"/> and either throws <see cref="ThrowOnSend"/> or completes successfully.</summary>
        /// <param name="message">The message to record.</param>
        /// <param name="cancellationToken">Unused; present to satisfy <see cref="ISmtpMailTransport"/>.</param>
        public Task SendAsync(MailMessage message, CancellationToken cancellationToken)
        {
            LastMessage = message;
            if (ThrowOnSend is not null)
            {
                throw ThrowOnSend;
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>Builds a representative <see cref="ApprovalNotification"/> for tests that don't care about its specific field values.</summary>
    private static ApprovalNotification SampleNotification() => new(
        ApprovalTaskId.New(),
        new RunId(Guid.NewGuid()),
        "spend-approval",
        new ResolvedAssignee(new UserId(Guid.NewGuid()), "approver@example.com", "Approver One"),
        DateTimeOffset.UtcNow.AddHours(1));

    /// <summary>A successful transport send maps to a Delivered result, and the message is addressed and worded correctly.</summary>
    [Fact]
    public async Task SendAsync_TransportSucceeds_ReturnsDelivered_AndBuildsCorrectMessage()
    {
        var transport = new FakeTransport();
        var channel = new SmtpEmailNotificationChannel(transport, Options.Create(new SmtpEmailOptions { FromAddress = "approvals@test.local" }), NullLogger<SmtpEmailNotificationChannel>.Instance);
        var notification = SampleNotification();

        var result = await channel.SendAsync(notification, CancellationToken.None);

        Assert.True(result.Success);
        Assert.NotNull(transport.LastMessage);
        Assert.Equal("approvals@test.local", transport.LastMessage!.From!.Address);
        Assert.Equal(notification.Recipient.Email, transport.LastMessage.To[0].Address);
        Assert.Contains(notification.NodeId, transport.LastMessage.Subject);
    }

    /// <summary>A transport exception is caught and mapped to a failed result - never rethrown, per INotificationChannel's contract.</summary>
    [Fact]
    public async Task SendAsync_TransportThrows_ReturnsFailed_NeverThrows()
    {
        var transport = new FakeTransport { ThrowOnSend = new InvalidOperationException("relay unreachable") };
        var channel = new SmtpEmailNotificationChannel(transport, Options.Create(new SmtpEmailOptions()), NullLogger<SmtpEmailNotificationChannel>.Instance);

        var result = await channel.SendAsync(SampleNotification(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("relay unreachable", result.FailureReason);
    }

    /// <summary>The channel reports its own name for hitl.NotificationLog.Channel.</summary>
    [Fact]
    public void ChannelName_IsEmail()
    {
        var channel = new SmtpEmailNotificationChannel(new FakeTransport(), Options.Create(new SmtpEmailOptions()), NullLogger<SmtpEmailNotificationChannel>.Instance);

        Assert.Equal("Email", channel.ChannelName);
    }
}
