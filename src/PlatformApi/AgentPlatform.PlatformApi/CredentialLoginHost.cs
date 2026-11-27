// File: CredentialLoginHost.cs
// The Platform API host's composition of "logins by name" (build-browser-connection-wizard A4/A5; threat note docs/architecture/threat-models/credential-logins.md), REVISED by revision 3 of
// build-project-connections (owner, 2026-11-26: logins come only from the vault; the platform never writes one):
//   * There is NO login vault writer any more: the ICredentialSecretWriter port, the Development file writer composition and the "not configured" vault are gone. The Platform API holds no vault
//     identity for customer logins and never touches a credentials/* entry, not even its metadata (the Credential Broker answers the "is it in the vault?" question through a queue).
//   * CredentialLogins:Store is OBSOLETE: it is ignored (a stale value in an old appsettings file does nothing). CredentialLogins:Development:File is likewise ignored here (the Broker reads the
//     Development file through Secrets:Development:CredentialsFile; a person adds a Development login with scripts/dev-add-vault-login.ps1).
//   * CredentialLogins:VaultEntryForm (Static, the default, or DynamicRole) selects the form of the entry name shown to people (SharedNamingLoginEntryNamer). It is a non-secret setting that MUST match the
//     Credential Broker's backend (a dynamic backend, HashiCorp today, reads a role named t<tenant>_<target>_<scope>; every static backend reads credentials/<tenant>/<target>/<scope>); the deployment docs say so.
//     Any other value stops the host.
//   * CredentialLoginAuditAdapter: ICredentialLoginAudit over the shared platform audit. The REQUIRED Granted record goes through the audited-endpoint pipeline's own RequireAuditAsync
//     (so it carries the caller, the tenant and the closed attribute list, and a failure becomes 503 with nothing created); a Denied or Error record is appended directly and marks the
//     request Handled so the pipeline adds nothing more. The records hold ids, the target type, the derived scope name and the kind only: never a username, password, vault path or secret name.

using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.Audit.Domain;
using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.Secrets.Domain;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.WebApiGateway.Api.Auth;

namespace AgentPlatform.PlatformApi;

/// <summary>Registers the login entry namer and the login audit adapter.</summary>
public static class CredentialLoginHost
{
    /// <summary>The configuration key that selected a login store before revision 3. OBSOLETE: ignored.</summary>
    public const string StoreKey = "CredentialLogins:Store";

    /// <summary>The non-secret setting that selects the form of the vault entry name shown to people (Static or DynamicRole); it must match the Credential Broker's backend.</summary>
    public const string VaultEntryFormKey = VaultEntryForms.SettingKey;

    /// <summary>Registers the entry namer and the audit adapter.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Host configuration.</param>
    /// <param name="environment">The host environment (unused; kept so the call is unchanged).</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <exception cref="InvalidOperationException">CredentialLogins:VaultEntryForm is neither Static nor DynamicRole (the host stops; the message never echoes the value).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Ignore CredentialLogins:Store (obsolete since revision 3).
    /// 2. Parse CredentialLogins:VaultEntryForm (empty is Static) and register the namer over it; anything else stops the host.
    /// 3. Register the audit adapter.
    /// </remarks>
    public static IServiceCollection AddCredentialLoginsHost(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        VaultEntryForm form;
        try
        {
            form = VaultEntryForms.Parse(configuration[VaultEntryFormKey]);
        }
        catch (ArgumentException)
        {
            throw new InvalidOperationException(VaultEntryFormKey + " must be Static or DynamicRole.");
        }

        services.AddSingleton<ILoginEntryNamer>(new SharedNamingLoginEntryNamer(form));
        services.AddScoped<ICredentialLoginAudit, CredentialLoginAuditAdapter>();
        return services;
    }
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
    /// 1. Granted (required): set the target type, scope name, asset id, project id and kind as facts and call RequireAuditAsync, which writes the declared event before the effect; a failure propagates.
    /// 2. Denied or Error: append a record with the reason code and the same closed attributes through the shared writer, then mark the request Handled so the pipeline adds no second record. A failed
    ///    write is logged by exception type and the decision stands.
    /// </remarks>
    public async Task RecordAsync(LoginAuditEvent auditEvent, bool required, CancellationToken cancellationToken)
    {
        var http = _http.HttpContext ?? throw new InvalidOperationException("The login audit needs an HTTP request.");
        var type = auditEvent.Action == LoginAuditAction.VaultCheckRequested ? CredentialLoginAuditEventTypes.VaultCheckRequested : CredentialLoginAuditEventTypes.Created;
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

        if (auditEvent.Kind is not null)
        {
            attributes["kind"] = auditEvent.Kind;
        }

        // build-project-connections SE-P12: the project a login was created for (an id, never a name), as an attribute and as the typed project column.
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
