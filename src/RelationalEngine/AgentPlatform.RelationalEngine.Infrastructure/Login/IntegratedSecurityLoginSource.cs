// File: IntegratedSecurityLoginSource.cs
// The ONLY IDatabaseLoginSource this chunk ships (owner scope item 3; threat model R35, R36, E3, section 9.9): Windows integrated security, DEVELOPMENT
// ONLY and OPT-IN. It authenticates as the Runner process's own Windows identity, which is shared by every tenant, so it must never serve a production
// host. It returns a login only when BOTH hold, checked on EVERY call (not only at start):
//   * the host environment name is exactly "Development" (ordinal, case-sensitive: "development", "Staging", "Production" and empty all refuse);
//   * RelationalEngine:AllowIntegratedSecurity is true.
// Otherwise it refuses with LOGIN_SOURCE_UNAVAILABLE and logs a warning with ids only. It never falls through to another source and carries no password.
// The first successful use logs a warning that integrated security is not read-only (the developer's identity is usually a sysadmin, E3).
// RelationalEngineStartupCheck additionally stops the host at start when the opt-in is set outside Development.

using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentPlatform.RelationalEngine.Infrastructure.Login;

/// <summary>The host environment name the engine runs in (Development unlocks local-only behaviour). Defaults to the safe value Production.</summary>
/// <param name="Name">The environment name, compared ordinally.</param>
public sealed record RelationalEnvironment(string Name)
{
    /// <summary>True only for the exact name "Development".</summary>
    public bool IsDevelopment => string.Equals(Name, RelationalConstants.DevelopmentEnvironment, StringComparison.Ordinal);
}

/// <summary>Windows integrated security for local development.</summary>
public sealed class IntegratedSecurityLoginSource : IDatabaseLoginSource
{
    private readonly RelationalEnvironment _environment;
    private readonly RelationalEngineOptions _options;
    private readonly ILogger<IntegratedSecurityLoginSource> _logger;
    private int _warned;

    /// <summary>Creates the source.</summary>
    /// <param name="environment">The host environment.</param>
    /// <param name="options">Operator options (the opt-in flag).</param>
    /// <param name="logger">Logger (ids and codes only).</param>
    public IntegratedSecurityLoginSource(RelationalEnvironment environment, IOptions<RelationalEngineOptions> options, ILogger<IntegratedSecurityLoginSource> logger)
    {
        _environment = environment;
        _options = options.Value;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Refuse with LOGIN_SOURCE_UNAVAILABLE unless the environment is exactly Development AND the opt-in is set (checked per call); log a warning with ids only.
    /// 2. On the first allowed use log the not-read-only warning once.
    /// 3. Return an integrated-security login (no user, no password).
    /// </remarks>
    public Task<DatabaseLoginResult> ResolveAsync(DatabaseLoginRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_environment.IsDevelopment || !_options.AllowIntegratedSecurity)
        {
            _logger.LogWarning(
                "relational.login.refused: integrated security is not available (tenant {TenantId}, connection {ConnectionId}, revision {RevisionId}, code {Code}).",
                request.TenantId, request.ConnectionId, request.RevisionId, RelationalErrorCodes.LoginSourceUnavailable);
            return Task.FromResult(DatabaseLoginResult.Refused(RelationalErrorCodes.LoginSourceUnavailable));
        }

        if (Interlocked.Exchange(ref _warned, 1) == 0)
        {
            _logger.LogWarning("Relational engine uses Windows integrated security (Development only): it authenticates as this process's identity, which is not read-only and must never be used in production.");
        }

        return Task.FromResult(DatabaseLoginResult.Ok(DatabaseLogin.IntegratedSecurity()));
    }
}
