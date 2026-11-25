// File: ImapAdapterTests.cs
// [IMAP] and unit tests of the MailKit IMAP adapter: operator lists (EI-C07), address validation and DNS rebinding (EI-C06), TLS and the Development pin (EI-C08),
// no plaintext credential ever (EI-C09), ambient-identity mechanisms removed (EI-C10) and idempotent server marks that never touch \Seen (EI-C32).
// GreenMail runs in Docker (TestSupport/GreenMail.cs); when it cannot, [IMAP] tests report Skipped with the reason.

using System.Net;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using AgentPlatform.EmailIntake.MailKit;
using Xunit;

namespace AgentPlatform.EmailIntake.Tests;

/// <summary>Shared builders of adapter tests.</summary>
internal static class Adapter
{
    /// <summary>Options for the loopback test server (loopback itself is allowed by the environment name Development, not by a list; the retired server and port lists no longer exist).</summary>
    public static EmailIntakeOptions Options(string? pin, params int[] ports)
    {
        var options = new EmailIntakeOptions();
        options.Development.AllowLoopback = true;
        options.Development.PinnedSpkiSha256 = pin;
        return options;
    }

    /// <summary>A policy for an environment.</summary>
    public static MailboxTargetPolicy Policy(EmailIntakeOptions options, string environment = "Development") => new(options, environment);

    /// <summary>The GreenMail IMAPS target.</summary>
    public static MailboxTarget Target(string server = "127.0.0.1", int? port = null, string security = MailboxSecurityModes.ImplicitTls) =>
        new(MailboxProtocols.Imap, server, port ?? GreenMailServer.ImapsPort, security, null);

    /// <summary>The main user's credential.</summary>
    public static MailboxCredential Credential(string? user = null, string? password = null) =>
        new(new Dictionary<string, string> { ["username"] = user ?? GreenMailServer.User, ["password"] = password ?? GreenMailServer.MarkerPassword });

    /// <summary>Connects to GreenMail with the pin.</summary>
    public static Task<IMailboxClient> ConnectAsync() =>
        new ImapMailboxClientFactory(Policy(Options(GreenMailServer.LeafSpkiSha256()))).ConnectAsync(Target(), Credential(), CancellationToken.None);
}

/// <summary>EI-C07 (reduced 2026-11-20): the fixed server rules; the operator server and port lists are retired.</summary>
public sealed class MailboxTargetPolicyTests
{
    /// <summary>There is no list: any ordinary, private or intranet server is accepted on a valid port with a matching security mode; metadata and link-local are refused always; loopback only in Development.</summary>
    [Fact]
    public void NoListExists_FixedRulesApply()
    {
        var production = Adapter.Policy(new EmailIntakeOptions(), "Production");
        Assert.Null(production.CheckServer("IMAP.supplier.example.", 993, MailboxSecurityModes.ImplicitTls));
        Assert.Null(production.CheckServer("203.0.113.9", 993, MailboxSecurityModes.ImplicitTls));
        Assert.Null(production.CheckServer("10.2.3.4", 2993, MailboxSecurityModes.ImplicitTls));
        Assert.Null(production.CheckServer("mailhost", 993, MailboxSecurityModes.ImplicitTls));
        Assert.Equal(MailboxErrorCodes.ServerNotAllowed, production.CheckServer("169.254.169.254", 993, MailboxSecurityModes.ImplicitTls));
        Assert.Equal(MailboxErrorCodes.ServerNotAllowed, production.CheckServer("fe80::1", 993, MailboxSecurityModes.ImplicitTls));
        Assert.Equal(MailboxErrorCodes.ServerNotAllowed, production.CheckServer("localhost", 993, MailboxSecurityModes.ImplicitTls));
        Assert.Equal(MailboxErrorCodes.ServerNotAllowed, production.CheckServer("127.0.0.1", 993, MailboxSecurityModes.ImplicitTls));
        Assert.Null(Adapter.Policy(new EmailIntakeOptions(), "Development").CheckServer("127.0.0.1", 6893, MailboxSecurityModes.ImplicitTls));
    }

    /// <summary>The retired keys change nothing: the same decisions with or without them (they no longer exist as options).</summary>
    [Fact]
    public void RetiredKeysAreListedAndInert()
    {
        Assert.Contains("EmailIntake:AllowedServers", EmailIntakeOptions.RetiredKeys);
        Assert.Contains("EmailIntake:AllowedPorts", EmailIntakeOptions.RetiredKeys);
    }

    /// <summary>EI-C07: 993 with STARTTLS, 143 with implicit TLS, an unknown security mode and a port outside 1 to 65535 are refused.</summary>
    [Fact]
    public void SecurityModeAndPort_Refused()
    {
        var policy = Adapter.Policy(new EmailIntakeOptions(), "Production");
        Assert.Equal(MailboxErrorCodes.ServerNotAllowed, policy.CheckServer("imap.supplier.example", 993, MailboxSecurityModes.StartTls));
        Assert.Equal(MailboxErrorCodes.ServerNotAllowed, policy.CheckServer("imap.supplier.example", 143, MailboxSecurityModes.ImplicitTls));
        Assert.Equal(MailboxErrorCodes.ServerNotAllowed, policy.CheckServer("imap.supplier.example", 993, "none"));
        Assert.Equal(MailboxErrorCodes.ServerNotAllowed, policy.CheckServer("imap.supplier.example", 70000, MailboxSecurityModes.ImplicitTls));
        Assert.Null(policy.CheckServer("imap.supplier.example", 143, MailboxSecurityModes.StartTls));
    }

    /// <summary>SE-D08 and SE-D05: the platform's own endpoints are refused for a mailbox too: by name and port, by an IP literal of a named endpoint on that port, and by resolved address at connect time.</summary>
    [Fact]
    public void PlatformEndpoints_Refused()
    {
        var endpoints = new AgentPlatform.CredentialHosts.Domain.PlatformEndpointSet(new[] { "platform-db.corp.example:993" });
        endpoints.UpdateResolvedAddresses(new (IPAddress, int?)[] { (IPAddress.Parse("10.20.30.40"), 993) });
        var policy = new MailboxTargetPolicy(new EmailIntakeOptions(), "Production", endpoints);

        Assert.Equal(MailboxErrorCodes.ServerNotAllowed, policy.CheckServer("platform-db.corp.example", 993, MailboxSecurityModes.ImplicitTls));
        Assert.Equal(MailboxErrorCodes.ServerNotAllowed, policy.CheckServer("10.20.30.40", 993, MailboxSecurityModes.ImplicitTls));
        Assert.Null(policy.CheckServer("10.20.30.40", 2993, MailboxSecurityModes.ImplicitTls));
        Assert.False(policy.IsAddressAllowed(IPAddress.Parse("10.20.30.40"), 993));
        Assert.True(policy.IsAddressAllowed(IPAddress.Parse("10.20.30.40"), 2993));
    }
}

/// <summary>EI-C06, EI-C10: the connector.</summary>
public sealed class MailboxConnectorTests
{
    /// <summary>EI-C06: a loopback literal outside Development is refused by the name-level fixed protection (SERVER_NOT_ALLOWED, before any lookup), and a resolved metadata or
    /// link-local address is refused anywhere (ADDRESS_NOT_ALLOWED), both before any connection; private answers are allowed.</summary>
    [Fact]
    public async Task PrivateAddress_Refused()
    {
        var production = new ImapMailboxClientFactory(Adapter.Policy(Adapter.Options(null), "Production"));
        var ex = await Assert.ThrowsAsync<MailboxException>(() => production.ConnectAsync(Adapter.Target(), Adapter.Credential(), CancellationToken.None));
        Assert.Equal(MailboxErrorCodes.ServerNotAllowed, ex.Code);
        var privateDns = new ImapMailboxClientFactory(Adapter.Policy(Adapter.Options(null)), (_, _) => Task.FromResult(new[] { IPAddress.Parse("169.254.169.254") }));
        ex = await Assert.ThrowsAsync<MailboxException>(() => privateDns.ConnectAsync(Adapter.Target("mail.test"), Adapter.Credential(), CancellationToken.None));
        Assert.Equal(MailboxErrorCodes.AddressNotAllowed, ex.Code);
    }

    /// <summary>SE-D05: an alias name (mail.test) that resolves to a platform endpoint's published address is refused ADDRESS_NOT_ALLOWED at connect time, before any connection.</summary>
    [Fact]
    public async Task AliasOfPlatformEndpoint_RefusedAtConnect()
    {
        var endpoints = new AgentPlatform.CredentialHosts.Domain.PlatformEndpointSet(new[] { "platform-api.corp.example:6893" });
        endpoints.UpdateResolvedAddresses(new (IPAddress, int?)[] { (IPAddress.Parse("10.20.30.40"), 6893) });
        var factory = new ImapMailboxClientFactory(new MailboxTargetPolicy(Adapter.Options(null), "Production", endpoints), (_, _) => Task.FromResult(new[] { IPAddress.Parse("10.20.30.40") }));

        var ex = await Assert.ThrowsAsync<MailboxException>(() => factory.ConnectAsync(Adapter.Target("mail.test", 6893), Adapter.Credential(), CancellationToken.None));

        Assert.Equal(MailboxErrorCodes.AddressNotAllowed, ex.Code);
    }

    /// <summary>EI-C06: the name is resolved once; a mixed public/metadata answer is refused; the socket goes to the validated address (MailKit never resolves again).</summary>
    [ImapFact]
    public async Task RebindingName_UsesValidatedIpOnly()
    {
        var calls = 0;
        var mixed = new ImapMailboxClientFactory(Adapter.Policy(Adapter.Options(null)), (_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(new[] { IPAddress.Parse("203.0.113.7"), IPAddress.Parse("169.254.169.254") });
        });
        var ex = await Assert.ThrowsAsync<MailboxException>(() => mixed.ConnectAsync(Adapter.Target("mail.test"), Adapter.Credential(), CancellationToken.None));
        Assert.Equal(MailboxErrorCodes.AddressNotAllowed, ex.Code);
        Assert.Equal(1, calls);

        calls = 0;
        var pinned = new ImapMailboxClientFactory(Adapter.Policy(Adapter.Options(GreenMailServer.LeafSpkiSha256())), (_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(new[] { IPAddress.Loopback });
        });
        await using var client = await pinned.ConnectAsync(Adapter.Target("mail.test"), Adapter.Credential(), CancellationToken.None);
        Assert.Equal(1, calls);
        Assert.Contains("INBOX", await client.ListFoldersAsync(10, CancellationToken.None));
    }

    /// <summary>EI-C10: against a server advertising NTLM and GSSAPI, the client never tries them (only a safe mechanism or LOGIN is attempted, and fails).</summary>
    [Fact]
    public async Task AmbientIdentityMechanismsRemoved()
    {
        using var cert = FakeImapServer.CreateCertificate();
        using var fake = new FakeImapServer("IMAP4rev1 AUTH=NTLM AUTH=GSSAPI AUTH=KERBEROS AUTH=ANONYMOUS AUTH=PLAIN", cert);
        var options = Adapter.Options(MailboxTlsPolicy.SpkiSha256(cert), fake.Port);
        var ex = await Assert.ThrowsAsync<MailboxException>(() => new ImapMailboxClientFactory(Adapter.Policy(options)).ConnectAsync(Adapter.Target(port: fake.Port), Adapter.Credential(), CancellationToken.None));
        Assert.Equal(MailboxErrorCodes.AuthFailed, ex.Code);
        Assert.DoesNotContain("NTLM", fake.Received, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("GSSAPI", fake.Received, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("KERBEROS", fake.Received, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ANONYMOUS", fake.Received, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>EI-C08, EI-C09: TLS.</summary>
public sealed class MailboxTlsTests
{
    /// <summary>EI-C08: GreenMail's self-signed certificate without a pin is refused (TLS_FAILED), so no credential is sent.</summary>
    [ImapFact]
    public async Task SelfSignedWithoutPin_Refused()
    {
        var ex = await Assert.ThrowsAsync<MailboxException>(() => new ImapMailboxClientFactory(Adapter.Policy(Adapter.Options(null))).ConnectAsync(Adapter.Target(), Adapter.Credential(), CancellationToken.None));
        Assert.Equal(MailboxErrorCodes.TlsFailed, ex.Code);
    }

    /// <summary>EI-C08: the matching pin in Development for a loopback server is accepted.</summary>
    [ImapFact]
    public async Task PinMatches_Development_Loopback_Allowed()
    {
        await using var client = await Adapter.ConnectAsync();
        var state = await client.OpenFolderAsync("INBOX", CancellationToken.None);
        Assert.True(state.UidValidity > 0);
    }

    /// <summary>EI-C08: a wrong pin is refused.</summary>
    [ImapFact]
    public async Task WrongPin_Refused()
    {
        var ex = await Assert.ThrowsAsync<MailboxException>(() => new ImapMailboxClientFactory(Adapter.Policy(Adapter.Options(new string('0', 64)))).ConnectAsync(Adapter.Target(), Adapter.Credential(), CancellationToken.None));
        Assert.Equal(MailboxErrorCodes.TlsFailed, ex.Code);
    }

    /// <summary>EI-C08: the pin never applies to a non-loopback address, nor outside Development (exactly "Development").</summary>
    [Fact]
    public void PinIgnored_NonLoopback()
    {
        var options = Adapter.Options("ab");
        Assert.False(Adapter.Policy(options).PinApplies(IPAddress.Parse("203.0.113.5")));
        Assert.True(Adapter.Policy(options).PinApplies(IPAddress.Loopback));
        Assert.False(Adapter.Policy(options, "Production").PinApplies(IPAddress.Loopback));
        Assert.False(Adapter.Policy(options, "development").PinApplies(IPAddress.Loopback));
    }

    /// <summary>EI-C08, EI-C09: STARTTLS mode against a server that does not offer STARTTLS fails before any LOGIN or AUTHENTICATE is sent.</summary>
    [Fact]
    public async Task StartTlsNotOffered_Refused()
    {
        using var fake = new FakeImapServer("IMAP4rev1 AUTH=PLAIN", null);
        var options = Adapter.Options(null, fake.Port);
        var ex = await Assert.ThrowsAsync<MailboxException>(() => new ImapMailboxClientFactory(Adapter.Policy(options)).ConnectAsync(Adapter.Target(port: fake.Port, security: MailboxSecurityModes.StartTls), Adapter.Credential(), CancellationToken.None));
        Assert.Equal(MailboxErrorCodes.TlsFailed, ex.Code);
        Assert.DoesNotContain("LOGIN", fake.Received, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AUTHENTICATE", fake.Received, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(GreenMailServer.MarkerPassword, fake.Received, StringComparison.Ordinal);
    }

    /// <summary>EI-C09: implicit-TLS mode against a plaintext listener never sends the credential (the listener records every byte).</summary>
    [Fact]
    public async Task PlaintextPort_NeverSendsCredential()
    {
        using var fake = new FakeImapServer("IMAP4rev1 AUTH=PLAIN LOGINDISABLED", null);
        var options = Adapter.Options(null, fake.Port);
        var ex = await Assert.ThrowsAsync<MailboxException>(() => new ImapMailboxClientFactory(Adapter.Policy(options)).ConnectAsync(Adapter.Target(port: fake.Port), Adapter.Credential(), CancellationToken.None));
        Assert.Contains(ex.Code, new[] { MailboxErrorCodes.TlsFailed, MailboxErrorCodes.ConnectFailed, MailboxErrorCodes.ProtocolError, MailboxErrorCodes.Timeout });
        Assert.DoesNotContain("LOGIN", fake.Received, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(GreenMailServer.MarkerPassword, fake.Received, StringComparison.Ordinal);
    }
}

/// <summary>EI-C32: server marks.</summary>
[Collection("GreenMailMailbox")]
public sealed class ServerMarkTests
{
    /// <summary>EI-C32: marking twice is not an error, the keyword is set, and the message no longer lists as new.</summary>
    [ImapFact]
    public async Task MarkRepeated_NoError()
    {
        using var raw = new RawImap(GreenMailServer.User, GreenMailServer.MarkerPassword);
        raw.Clear("INBOX");
        raw.Append("INBOX", MailMessages.Mixed("a@supplier.example", "mark", "x", Array.Empty<(string, string, byte[])>()));
        await using var client = await Adapter.ConnectAsync();
        await client.OpenFolderAsync("INBOX", CancellationToken.None);
        var message = Assert.Single(await client.ListNewAsync(0, 10, CancellationToken.None));
        await client.MarkAsync(message, MailboxMarkKind.Processed, null, CancellationToken.None);
        await client.MarkAsync(message, MailboxMarkKind.Processed, null, CancellationToken.None);
        Assert.Empty(await client.ListNewAsync(0, 10, CancellationToken.None));
        Assert.Contains(IntakeKeywords.Processed, string.Join(" ", raw.Flags("INBOX")), StringComparison.Ordinal);
    }

    /// <summary>EI-C32: mark then move; a retry of the same mark after the move is not an error and does not duplicate the message.</summary>
    [ImapFact]
    public async Task MoveThenRetry_NoDuplicate()
    {
        using var raw = new RawImap(GreenMailServer.User, GreenMailServer.MarkerPassword);
        raw.Command("CREATE \"Processed\"");
        raw.Clear("INBOX");
        raw.Clear("Processed");
        raw.Append("INBOX", MailMessages.Mixed("a@supplier.example", "move", "x", Array.Empty<(string, string, byte[])>()));
        await using var client = await Adapter.ConnectAsync();
        await client.OpenFolderAsync("INBOX", CancellationToken.None);
        var message = Assert.Single(await client.ListNewAsync(0, 10, CancellationToken.None));
        await client.MarkAsync(message, MailboxMarkKind.Processed, "Processed", CancellationToken.None);
        await client.MarkAsync(message, MailboxMarkKind.Processed, "Processed", CancellationToken.None);
        Assert.Equal(0, raw.Count("INBOX") - raw.Flags("INBOX").Count(l => l.Contains("\\Deleted", StringComparison.Ordinal)));
        Assert.Equal(1, raw.Count("Processed"));
    }

    /// <summary>EI-C32: listing, downloading and marking never set \Seen (BODY.PEEK).</summary>
    [ImapFact]
    public async Task SeenFlagUnchanged()
    {
        using var raw = new RawImap(GreenMailServer.User, GreenMailServer.MarkerPassword);
        raw.Clear("INBOX");
        raw.Append("INBOX", MailMessages.Mixed("a@supplier.example", "seen", "x", Array.Empty<(string, string, byte[])>()));
        await using var client = await Adapter.ConnectAsync();
        await client.OpenFolderAsync("INBOX", CancellationToken.None);
        var message = Assert.Single(await client.ListNewAsync(0, 10, CancellationToken.None));
        Assert.NotNull(await client.FetchRawAsync(message, 1024 * 1024, CancellationToken.None));
        Assert.Null(await client.FetchRawAsync(message, 10, CancellationToken.None)); // over the cap: nothing returned
        await client.MarkAsync(message, MailboxMarkKind.Processed, null, CancellationToken.None);
        Assert.DoesNotContain("\\Seen", string.Join(" ", raw.Flags("INBOX")), StringComparison.Ordinal);
    }
}

/// <summary>Serialises tests that share the main GreenMail mailbox.</summary>
[CollectionDefinition("GreenMailMailbox", DisableParallelization = true)]
public sealed class GreenMailMailboxCollection : ICollectionFixture<IntakeCleanup>
{
}
