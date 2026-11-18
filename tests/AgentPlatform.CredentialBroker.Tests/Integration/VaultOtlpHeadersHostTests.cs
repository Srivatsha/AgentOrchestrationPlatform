// File: VaultOtlpHeadersHostTests.cs
// build-vault-secrets VS-04: the real Credential Broker host reads the OTLP headers from the secrets seam BEFORE telemetry binds its options.
// AddPlatformTelemetry snapshots ObservabilityOptions while registering, and the exporter is configured from that snapshot, so the proof is the
// value-free startup diagnostic built from the SAME snapshot: with a plain-http remote endpoint and the insecure opt-in it says whether OTLP
// headers were configured ("No headers are configured." versus "Configured OTLP headers are NOT sent over plain http."). The headers exist only
// in the vault stand-in (the Development secret store); with the old order (telemetry first) the snapshot would have none. The header value is
// a sentinel that must not appear in any log. Nothing is exported anywhere.

using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace AgentPlatform.CredentialBroker.Tests.Integration;

/// <summary>Host test of the vault overlay and telemetry ordering on the Credential Broker.</summary>
public sealed class VaultOtlpHeadersHostTests
{
    /// <summary>Builds the Broker host with the Development secret store and an insecure remote OTLP endpoint.</summary>
    /// <param name="capture">Collects the host's log lines.</param>
    /// <param name="vaultHeaders">The OTLP headers held in the vault stand-in, or null for none.</param>
    /// <returns>The factory.</returns>
    private static WebApplicationFactory<Program> Host(SentinelCapture capture, string? vaultHeaders)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:CredentialBrokerDatabase", TestDatabase.ConnectionString());
            builder.UseSetting("Secrets:Provider", "Development");
            if (vaultHeaders is not null)
            {
                builder.UseSetting("Secrets:Development:observability/otlp-headers", vaultHeaders);
            }

            builder.UseSetting("Observability:Exporter", "Otlp");
            builder.UseSetting("Observability:Otlp:Endpoint", "http://otlp.example.test:4318");
            builder.UseSetting("Observability:Otlp:AllowInsecureEndpoint", "true");
            builder.ConfigureServices(capture.Attach);
        });
    }

    /// <summary>A vault-held OTLP header is in the options telemetry bound at registration (the diagnostic reports headers as configured).</summary>
    [Fact]
    public async Task VaultHeldOtlpHeaders_AreInTheOptionsTelemetryBinds()
    {
        const string sentinel = "VAULT-HELD-SENTINEL-1";
        using var capture = new SentinelCapture();
        using var factory = Host(capture, "api_key=" + sentinel);
        using var client = factory.CreateClient();
        await client.GetAsync("/not-a-route");
        await Task.Delay(300);

        var text = capture.AllText();
        Assert.Contains("Configured OTLP headers are NOT sent over plain http.", text);
        Assert.DoesNotContain("No headers are configured.", text);
        Assert.DoesNotContain(sentinel, text);
    }

    /// <summary>Control: with nothing in the vault the same host reports no headers, so the line above really depends on the vault value.</summary>
    [Fact]
    public async Task WithNothingInTheVault_NoHeadersAreConfigured()
    {
        using var capture = new SentinelCapture();
        using var factory = Host(capture, null);
        using var client = factory.CreateClient();
        await client.GetAsync("/not-a-route");
        await Task.Delay(300);

        Assert.Contains("No headers are configured.", capture.AllText());
    }
}
