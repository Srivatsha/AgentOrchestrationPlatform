// File: LoopbackVault.cs
// A tiny in-process HashiCorp Vault KV v2 server on a loopback port, for tests that start the REAL Platform API host with a vault provider
// (build-vault-secrets). Outside Development a host refuses to start with a secret in configuration, so host-level tests that run in
// Production or Staging (or that feed an artifact or LLM key ring) put those secrets here and point the host at it through the standard
// Secrets:* environment variables, which is exactly the production path: Kubernetes-style login, then KV reads. It serves the login at
// /v1/auth/kubernetes/login and secrets at /v1/secret/data/agentplatform/<logical name>; anything else is 404, a wrong token is 403.
// Like the other process-wide test variables in this repository, the environment is set once per test process and not restored, and the
// values are random per process (the signing key is the public placeholder the Development file already commits) and committed nowhere.

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AgentPlatform.Tests.Shared;

/// <summary>A loopback Vault KV v2 server plus the environment that points a host at it.</summary>
public static class LoopbackVault
{
    private const string Token = "loopback-client-token";
    private static readonly object Gate = new();
    private static readonly Dictionary<string, string> Secrets = new(StringComparer.Ordinal);
    private static HttpListener? _listener;

    /// <summary>The public placeholder user-token signing key Development already commits (never a real secret).</summary>
    public const string PlaceholderUserTokenKey = "PNPKtIDIVW23TIK+jLljecZBt5OAZ5I6OrY/OYwk9Ro=";

    /// <summary>Starts the server once, stores the given secrets (plus defaults for the user-token key and an LLM key ring), and sets the Secrets environment variables.</summary>
    /// <param name="secrets">Logical name and value pairs to serve.</param>
    /// <remarks>
    /// Steps:
    /// 1. Start the listener on the first free loopback port from 62210, once per process.
    /// 2. Add defaults that every host needs when a provider is configured: the user-token signing key and a random LLM provider key ring.
    /// 3. Store the given secrets, overriding the defaults.
    /// 4. Set Secrets__Provider and the HashiCorp settings (Kubernetes auth with a token file) as process environment variables, plus a
    ///    generous Secrets__RequestTimeout (90 seconds) so a loaded machine does not time out the login.
    /// 5. Serve each request on its own task (see Serve).
    /// </remarks>
    public static void Use(params (string Name, string Value)[] secrets)
    {
        lock (Gate)
        {
            if (_listener is null)
            {
                Start();
            }

            Secrets.TryAdd("auth/user-token-signing-key", PlaceholderUserTokenKey);
            Secrets.TryAdd("llm/provider-kek-ring", RingJson("loopback-llm", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))));
            foreach (var (name, value) in secrets)
            {
                Secrets[name] = value;
            }
        }
    }

    /// <summary>Builds the stored JSON of a one-key ring.</summary>
    /// <param name="id">The key id (also the active id).</param>
    /// <param name="base64Key">The base64 of 32 bytes.</param>
    /// <returns>The ring JSON.</returns>
    public static string RingJson(string id, string base64Key) => JsonSerializer.Serialize(new { active = id, keys = new Dictionary<string, string> { [id] = base64Key } });

    private static void Start()
    {
        for (var port = 62210; port < 62260; port++)
        {
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            try
            {
                listener.Start();
            }
            catch (HttpListenerException)
            {
                continue;
            }

            _listener = listener;
            var jwt = Path.Combine(Path.GetTempPath(), "loopback-vault-jwt-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(jwt, "loopback-service-account-jwt");
            Environment.SetEnvironmentVariable("Secrets__Provider", "HashiCorp");
            Environment.SetEnvironmentVariable("Secrets__HashiCorp__Address", $"http://127.0.0.1:{port}");
            Environment.SetEnvironmentVariable("Secrets__HashiCorp__AuthMethod", "Kubernetes");
            Environment.SetEnvironmentVariable("Secrets__HashiCorp__Role", "tests");
            Environment.SetEnvironmentVariable("Secrets__HashiCorp__JwtPath", jwt);
            // The adapter's default per-request timeout is 10 seconds; a cold host build on a loaded machine (JIT, thread-pool starvation while
            // many hosts start) can exceed it, which surfaced as "The secret vault did not answer in time". The maximum the options accept is 120.
            Environment.SetEnvironmentVariable("Secrets__RequestTimeout", "00:01:30");
            _ = Task.Run(() => Serve(listener));
            return;
        }

        throw new InvalidOperationException("No free loopback port (62210 to 62259) for the test vault.");
    }

    private static async Task Serve(HttpListener listener)
    {
        while (listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                return;
            }

            // Each request runs on its own task so one slow or stuck exchange never queues the next login behind it.
            var request = context;
            _ = Task.Run(() => Respond(request));
        }
    }

    /// <summary>Handles one request and always completes and closes its response.</summary>
    /// <param name="context">The accepted request.</param>
    /// <remarks>
    /// Steps:
    /// 1. Run the handler.
    /// 2. On any failure set status 500 (ignoring a response already gone).
    /// 3. Always close the response, swallowing a client that already disconnected.
    /// </remarks>
    private static void Respond(HttpListenerContext context)
    {
        try
        {
            Handle(context);
        }
        catch (Exception)
        {
            try
            {
                context.Response.StatusCode = 500;
            }
            catch (Exception)
            {
                // the response was already started or closed
            }
        }
        finally
        {
            try
            {
                context.Response.Close();
            }
            catch (Exception)
            {
                // the client disconnected
            }
        }
    }

    private static void Handle(HttpListenerContext context)
    {
        var path = context.Request.Url!.AbsolutePath;
        if (path == "/v1/auth/kubernetes/login")
        {
            Write(context, 200, $"{{\"auth\":{{\"client_token\":\"{Token}\",\"lease_duration\":3600}}}}");
            return;
        }

        if (context.Request.Headers["X-Vault-Token"] != Token)
        {
            context.Response.StatusCode = 403;
            return;
        }

        const string prefix = "/v1/secret/data/agentplatform/";
        if (path.StartsWith(prefix, StringComparison.Ordinal))
        {
            string? value;
            lock (Gate)
            {
                Secrets.TryGetValue(path[prefix.Length..], out value);
            }

            if (value is null)
            {
                context.Response.StatusCode = 404;
                return;
            }

            Write(context, 200, JsonSerializer.Serialize(new { data = new { data = new { value }, metadata = new { version = 1, created_time = "2026-11-18T10:00:00Z" } } }));
            return;
        }

        context.Response.StatusCode = 404;
    }

    private static void Write(HttpListenerContext context, int status, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        context.Response.OutputStream.Write(bytes, 0, bytes.Length);
    }
}
