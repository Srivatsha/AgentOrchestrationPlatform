// File: CredentialLoginHost.cs
// The Platform API host's composition of "logins by name" (build-browser-connection-wizard A4/A5; threat note docs/architecture/threat-models/credential-logins.md):
//   * CredentialLogins:Store selection: None (the default; capabilities say canAdd false and POST and PUT answer 501 LOGIN_STORE_NOT_CONFIGURED) or Development (the write-only
//     Development file store shared with the Credential Broker). Development outside the Development environment STOPS THE HOST. Production vault writers (HashiCorp KV, Azure Key Vault,
//     CyberArk Conjur) are a named follow-up and are not in this chunk. Any other value stops the host.
//   * CredentialSecretWriterVault: ICredentialLoginVault over the write-only ICredentialSecretWriter (no read method exists anywhere on this path).
//   * CredentialLoginAuditAdapter: ICredentialLoginAudit over the shared platform audit. The REQUIRED Granted record goes through the audited-endpoint pipeline's own RequireAuditAsync
//     (so it carries the caller, the tenant and the closed attribute list, and a failure becomes 503 with nothing stored); a Denied or Error record is appended directly and marks the
//     request Handled so the pipeline adds nothing more. The records hold ids, the target type and the derived scope name only: never a username, password, vault path or secret name.

using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.Audit.Domain;
using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.Secrets.Adapters.Development;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using AgentPlatform.WebApiGateway.Api.Audit;

namespace AgentPlatform.PlatformApi;

/// <summary>Registers the login vault and the login audit adapter.</summary>
public static class CredentialLoginHost
{
    /// <summary>The configuration key that selects the login store.</summary>
    public const string StoreKey = "CredentialLogins:Store";

    /// <summary>
    /// The configuration key that names the Development login file the WRITER appends to (SE-L04). It is deliberately NOT Secrets:Development:CredentialsFile: that key makes a host's own
    /// platform secret provider able to read the file, and the Platform API must be write-only toward customer logins. The Credential Broker alone is given the other key.
    /// </summary>
    public const string DevelopmentFileKey = "CredentialLogins:Development:File";

    /// <summary>Registers the selected login store and the audit adapter.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Host configuration.</param>
    /// <param name="environment">The host environment.</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <exception cref="InvalidOperationException">The store is Development outside the Development environment, Development without CredentialLogins:Development:File, or an unknown value (the host stops; the message never holds a path).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Read CredentialLogins:Store: empty or None registers the "not configured" vault.
    /// 2. Development: refuse outside the Development environment, require CredentialLogins:Development:File (the writer's own key, SE-L04: never Secrets:Development:CredentialsFile, which would let this host's platform secret provider read the file), register the write-only file store and the vault adapter over it.
    /// 3. Anything else stops the host. Register the audit adapter.
    /// </remarks>
    public static IServiceCollection AddCredentialLoginsHost(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var store = configuration[StoreKey]?.Trim();
        if (string.IsNullOrEmpty(store) || store.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<ICredentialLoginVault, NotConfiguredCredentialLoginVault>();
        }
        else if (store.Equals("Development", StringComparison.OrdinalIgnoreCase))
        {
            if (!environment.IsDevelopment())
            {
                throw new InvalidOperationException("CredentialLogins:Store=Development is allowed only in the Development environment.");
            }

            var file = configuration[DevelopmentFileKey];
            if (string.IsNullOrWhiteSpace(file))
            {
                throw new InvalidOperationException("CredentialLogins:Store=Development needs CredentialLogins:Development:File.");
            }

            services.AddSingleton<ICredentialSecretWriter>(new DevelopmentCredentialFileStore(file, environment.IsDevelopment()));
            services.AddSingleton<ICredentialLoginVault, CredentialSecretWriterVault>();
        }
        else
        {
            throw new InvalidOperationException("CredentialLogins:Store must be None or Development.");
        }

        services.AddScoped<ICredentialLoginAudit, CredentialLoginAuditAdapter>();
        return services;
    }
}

/// <summary>The vault of a platform with no login store: logins cannot be added from the Console.</summary>
public sealed class NotConfiguredCredentialLoginVault : ICredentialLoginVault
{
    /// <inheritdoc/>
    public bool CanStore => false;

    /// <inheritdoc/>
    /// <remarks>Steps: always refuse; the service checks <see cref="CanStore"/> first and answers 501, so this is a defence in depth.</remarks>
    public Task StoreAsync(Guid tenantId, string targetType, string scopeName, LoginCredentials credentials, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("No login store is configured.");
}

/// <summary>Adapts the write-only secret writer to the login service's vault port.</summary>
public sealed class CredentialSecretWriterVault : ICredentialLoginVault
{
    private readonly ICredentialSecretWriter _writer;

    /// <summary>Creates the adapter.</summary>
    /// <param name="writer">The write-only writer.</param>
    public CredentialSecretWriterVault(ICredentialSecretWriter writer)
    {
        _writer = writer;
    }

    /// <inheritdoc/>
    public bool CanStore => true;

    /// <inheritdoc/>
    /// <remarks>Steps: put the username and password into a redacted SecretFields (exactly these two fields) and hand it to the writer, which names the secret with the shared rule.</remarks>
    public Task StoreAsync(Guid tenantId, string targetType, string scopeName, LoginCredentials credentials, CancellationToken cancellationToken) =>
        _writer.StoreAsync(
            tenantId, targetType, scopeName,
            new SecretFields(new Dictionary<string, string> { ["username"] = credentials.Username ?? string.Empty, ["password"] = credentials.Password ?? string.Empty }),
            cancellationToken);
}

/// <summary>Writes the login audit records through the shared platform audit.</summary>
public sealed class CredentialLoginAuditAdapter : ICredentialLoginAudit
{
    private readonly IHttpContextAccessor _http;
    private readonly IAuditWriter _writer;
    private readonly IAuditCallerContextAccessor _context;
    private readonly ILogger<CredentialLoginAuditAdapter> _logger;

    /// <summary>Creates the adapter.</summary>
    /// <param name="http">The current request (for the audited-endpoint facts).</param>
    /// <param name="writer">The shared audit writer.</param>
    /// <param name="context">The ambient caller context (the HTTP request's).</param>
    /// <param name="logger">Logs a failed best-effort write (event type and exception type only).</param>
    public CredentialLoginAuditAdapter(IHttpContextAccessor http, IAuditWriter writer, IAuditCallerContextAccessor context, ILogger<CredentialLoginAuditAdapter> logger)
    {
        _http = http;
        _writer = writer;
        _context = context;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: mark the request Handled without appending anything, so the audited-endpoint pipeline writes no record for it (a refusal beyond the refused-attempt budget, SE-L05).</remarks>
    public void SuppressPipelineRecord()
    {
        if (_http.HttpContext is { } http)
        {
            http.AuditFacts().Handled = true;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Granted (required): set the target type, scope name and asset id as facts and call RequireAuditAsync, which writes the declared event before the effect; a failure propagates.
    /// 2. Denied or Error: append a record with the reason code and the same closed attributes through the shared writer, then mark the request Handled so the pipeline adds no second record. A failed
    ///    write is logged by exception type and the decision stands.
    /// </remarks>
    public async Task RecordAsync(LoginAuditEvent auditEvent, bool required, CancellationToken cancellationToken)
    {
        var http = _http.HttpContext ?? throw new InvalidOperationException("The login audit needs an HTTP request.");
        var type = auditEvent.Action == LoginAuditAction.Stored ? CredentialLoginAuditEventTypes.Stored : CredentialLoginAuditEventTypes.Replaced;
        var attributes = new Dictionary<string, object?>();
        if (auditEvent.TargetType is not null)
        {
            attributes["targetType"] = auditEvent.TargetType;
        }

        if (auditEvent.ScopeName is not null)
        {
            attributes["scopeName"] = auditEvent.ScopeName;
        }

        if (auditEvent.AssetId is { } assetId)
        {
            attributes["assetId"] = assetId;
        }

        if (auditEvent.ActiveConnectionCount is { } activeConnections)
        {
            attributes["activeConnectionCount"] = activeConnections;
        }

        // build-project-connections SE-P12: the project a login was added for or replaced in (an id, never a name), as an attribute and as the typed project column.
        if (auditEvent.ProjectId is { } projectId)
        {
            attributes["projectId"] = projectId;
        }

        if (auditEvent.Outcome == LoginAuditOutcome.Granted)
        {
            var facts = http.AuditFacts();
            foreach (var attribute in attributes)
            {
                facts.Set(attribute.Key, attribute.Value);
            }

            await http.RequireAuditAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        var record = new AuditEvent
        {
            Category = CredentialLoginAuditEventTypes.Category,
            EventType = type,
            Outcome = auditEvent.Outcome == LoginAuditOutcome.Denied ? AuditOutcome.Denied : AuditOutcome.Error,
            ReasonCode = auditEvent.ReasonCode,
            TenantId = auditEvent.TenantId,
            ProjectId = auditEvent.ProjectId,
            Caller = _context.Current,
            Attributes = attributes,
        };
        try
        {
            await _writer.AppendAsync(record, cancellationToken).ConfigureAwait(false);
            http.AuditFacts().Handled = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("The platform audit event {EventType} could not be written ({FailureType}); the decision stands.", type, ex.GetType().Name);
        }
    }
}
