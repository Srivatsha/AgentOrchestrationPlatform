// File: Program.cs. IMAPS front for the AP demo lab mail server. DEVELOPMENT ONLY.
// smtp4dev serves IMAP in plaintext only, and email intake refuses plaintext IMAP (EI-C09). This small process listens on a loopback
// TLS port (default 6628), terminates TLS with a lab certificate, and relays bytes to the mail server's plaintext IMAP port on
// loopback (default 6626). The certificate is generated once into demo-lab/.local/imaps (git-ignored; never committed). The pin
// printed at start (SHA-256 of the SubjectPublicKeyInfo, lower-case hex) is what the Runner's EmailIntake:Development:PinnedSpkiSha256 takes.
// Safety: binds to 127.0.0.1 only; refuses to run when ASPNETCORE_ENVIRONMENT/DOTNET_ENVIRONMENT is Production; relays only to loopback.
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace AgentPlatform.DemoLab.ImapsProxy;

/// <summary>Entry point of the lab IMAPS proxy.</summary>
public static class Program
{
    /// <summary>
    /// Runs the proxy until the process is stopped.
    /// Steps: refuse Production; read ports and the certificate folder from the environment; load or create the certificate;
    /// write the pin file; accept loopback TCP clients; for each, handshake TLS (server side) and relay both directions to the upstream.
    /// </summary>
    public static async Task<int> Main()
    {
        var env = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production";
        if (!env.Equals("Development", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("The lab IMAPS proxy runs only in Development; set ASPNETCORE_ENVIRONMENT=Development.");
            return 2;
        }

        var listenPort = ReadPort("DEMOLAB_IMAPS_PORT", 6628);
        var upstreamPort = ReadPort("DEMOLAB_IMAP_PORT", 6626);
        var dir = Environment.GetEnvironmentVariable("DEMOLAB_IMAPS_DIR");
        if (string.IsNullOrWhiteSpace(dir))
        {
            Console.Error.WriteLine("DEMOLAB_IMAPS_DIR (the certificate folder) is not set.");
            return 2;
        }

        using var certificate = LoadOrCreateCertificate(dir);
        var pin = Convert.ToHexString(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo())).ToLowerInvariant();
        File.WriteAllText(Path.Combine(dir, "pin.txt"), pin);

        var listener = new TcpListener(IPAddress.Loopback, listenPort);
        listener.Start();
        Console.WriteLine($"IMAPS proxy listening on 127.0.0.1:{listenPort}, relaying to 127.0.0.1:{upstreamPort}. Pin (SPKI SHA-256): {pin}");
        while (true)
        {
            var client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
            _ = Task.Run(() => HandleAsync(client, certificate, upstreamPort));
        }
    }

    /// <summary>
    /// Relays one client. Steps: connect upstream (plain, loopback); TLS server handshake with the lab certificate; copy both directions until either closes; dispose both.
    /// </summary>
    private static async Task HandleAsync(TcpClient client, X509Certificate2 certificate, int upstreamPort)
    {
        using var c = client;
        try
        {
            using var upstream = new TcpClient();
            await upstream.ConnectAsync(IPAddress.Loopback, upstreamPort).ConfigureAwait(false);
            using var ssl = new SslStream(c.GetStream(), false);
            await ssl.AuthenticateAsServerAsync(certificate, false, SslProtocols.Tls12 | SslProtocols.Tls13, false).ConfigureAwait(false);
            var plain = upstream.GetStream();
            var up = ssl.CopyToAsync(plain);
            var down = plain.CopyToAsync(ssl);
            await Task.WhenAny(up, down).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A client that fails the handshake or drops is not an error for a lab proxy.
        }
    }

    /// <summary>
    /// Loads cert.pfx from the folder, or creates it. Steps: when both cert.pfx and pfx-password.txt exist, load them;
    /// otherwise make a random password, an RSA 2048 key and a self-signed certificate (CN=localhost; SAN localhost and 127.0.0.1; one year), write both files.
    /// </summary>
    private static X509Certificate2 LoadOrCreateCertificate(string dir)
    {
        Directory.CreateDirectory(dir);
        var pfx = Path.Combine(dir, "cert.pfx");
        var pwFile = Path.Combine(dir, "pfx-password.txt");
        if (File.Exists(pfx) && File.Exists(pwFile))
        {
            return new X509Certificate2(pfx, File.ReadAllText(pwFile).Trim(), X509KeyStorageFlags.DefaultKeySet);
        }

        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)).Replace('+', 'x').Replace('/', 'x').Replace('=', 'x');
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        File.WriteAllBytes(pfx, created.Export(X509ContentType.Pfx, password));
        File.WriteAllText(pwFile, password);
        return new X509Certificate2(pfx, password, X509KeyStorageFlags.DefaultKeySet);
    }

    /// <summary>Reads a TCP port from an environment variable; returns the default when unset; throws on a bad value.</summary>
    private static int ReadPort(string name, int fallback)
    {
        var v = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(v)) return fallback;
        if (!int.TryParse(v, out var p) || p < 1024 || p > 65535) throw new InvalidOperationException($"{name} is not a valid port.");
        return p;
    }
}
