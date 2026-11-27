// File: RelationalErrorCodes.cs
// The stable error and refusal codes of the Relational engine with their FIXED model-safe text (threat model R10, R13, R26, R27, R32).
// A code never carries a value: no SQL text, parameter value, object name, login name, server name or driver message ever reaches the model, a log
// line, a span or the DTF history. MessageFor is the only source of text for a code; an unknown code gets the generic query-failed text.

namespace AgentPlatform.RelationalEngine.Domain;

/// <summary>The codes the engine returns and records.</summary>
public static class RelationalErrorCodes
{
    /// <summary>The connection is missing, foreign, archived, or its revision has no details: one answer for all of them (R27).</summary>
    public const string ConnectionNotFound = "CONNECTION_NOT_FOUND";

    /// <summary>The engine or provider is not registered in this process (C7).</summary>
    public const string EngineNotAvailable = "ENGINE_NOT_AVAILABLE";

    /// <summary>The definition failed re-validation, its hash, or names an operation of another kind (C25, C32, R13).</summary>
    public const string DefinitionInvalid = "DEFINITION_INVALID";

    /// <summary>The pinned definition version is not Published or Deprecated.</summary>
    public const string DefinitionNotPublished = "DEFINITION_VERSION_NOT_PUBLISHED";

    /// <summary>The arguments do not satisfy the operation's declaration (R5, R7, R8, R9, R26).</summary>
    public const string InvalidArguments = "invalid_arguments";

    /// <summary>A read-table column, filter column or order column is not in the published declaration (R8).</summary>
    public const string ColumnNotDeclared = "COLUMN_NOT_DECLARED";

    /// <summary>A template failed the read-only validator (R1-R6).</summary>
    public const string QueryNotReadOnly = "QUERY_NOT_READ_ONLY";

    /// <summary>The validator is not available in this process, so approved queries fail closed.</summary>
    public const string ValidatorUnavailable = "VALIDATOR_UNAVAILABLE";

    /// <summary>The server or port is not on the operator allow-list, or the details broke a shape rule (R30, R33).</summary>
    public const string ServerNotAllowed = "SERVER_NOT_ALLOWED";

    /// <summary>A resolved address is in an always-refused range (R30).</summary>
    public const string AddressNotAllowed = "ADDRESS_NOT_ALLOWED";

    /// <summary>The TLS policy of the details is not allowed in this environment (R34).</summary>
    public const string TlsNotAllowed = "TLS_NOT_ALLOWED";

    /// <summary>The login source has no login for this connection.</summary>
    public const string LoginNotConfigured = "LOGIN_NOT_CONFIGURED";

    /// <summary>The login source is not usable here (integrated security outside Development, Broker unavailable) (R35).</summary>
    public const string LoginSourceUnavailable = "LOGIN_SOURCE_UNAVAILABLE";

    /// <summary>The login source refused the request.</summary>
    public const string LoginRefused = "LOGIN_REFUSED";

    /// <summary>build-project-connections: the Credential Broker refused the login because the run's project has no approved link to the connection. The Runner turns it into the plain link refusal.</summary>
    public const string ProjectNotLinked = "PROJECT_NOT_LINKED";

    /// <summary>build-project-connections: the Broker refused because the project's link does not allow the operation.</summary>
    public const string OperationNotAllowed = "OPERATION_NOT_ALLOWED";

    /// <summary>build-project-connections: the Broker refused because the project's login for the connection cannot be used (replaced, or not allowed for this project).</summary>
    public const string LinkLoginInvalid = "LINK_LOGIN_INVALID";

    /// <summary>build-project-connections R3-B5: the Broker refused because the project's login is not in the vault yet (every policy check passed). The Runner turns it into the plain refusal that names the login and the vault entry.</summary>
    public const string LoginNotInVault = "LOGIN_NOT_IN_VAULT";

    /// <summary>The Broker delivered a secret that is not exactly a SQL username and password (usually a Broker on the in-memory store with no dev logins). The audit reason stays SecretShapeInvalid.</summary>
    public const string LoginNotSqlPassword = "LOGIN_NOT_SQL_PASSWORD";

    /// <summary>The login was rejected by the database (R10).</summary>
    public const string DbLoginFailed = "DB_LOGIN_FAILED";

    /// <summary>The database server could not be reached (R10).</summary>
    public const string DbUnreachable = "DB_UNREACHABLE";

    /// <summary>The TLS handshake failed (R10, R34).</summary>
    public const string DbTlsFailed = "DB_TLS_FAILED";

    /// <summary>The command or the wall-clock deadline timed out (R10, R21).</summary>
    public const string DbTimeout = "DB_TIMEOUT";

    /// <summary>The login lacks a permission (R10).</summary>
    public const string DbPermissionDenied = "DB_PERMISSION_DENIED";

    /// <summary>A referenced object does not exist (R10).</summary>
    public const string DbObjectNotFound = "DB_OBJECT_NOT_FOUND";

    /// <summary>A value could not be converted (R10).</summary>
    public const string DbConversionFailed = "DB_CONVERSION_FAILED";

    /// <summary>A transient server error (deadlock, failover); a retry can help (R10, R49).</summary>
    public const string DbTransient = "DB_TRANSIENT";

    /// <summary>Any other query failure (R10).</summary>
    public const string DbQueryFailed = "DB_QUERY_FAILED";

    /// <summary>The connected database is not the configured one (R38).</summary>
    public const string DatabaseMismatch = "DATABASE_MISMATCH";

    /// <summary>The result columns differ from the declaration (R15).</summary>
    public const string ResultShapeChanged = "RESULT_SHAPE_CHANGED";

    /// <summary>A column has a type the engine will not read (R16).</summary>
    public const string UnsupportedColumnType = "UNSUPPORTED_COLUMN_TYPE";

    /// <summary>The declared object or columns drifted since publish (R8).</summary>
    public const string SchemaDrift = "SCHEMA_DRIFT";

    /// <summary>Too many concurrent calls on one connection (R23).</summary>
    public const string ConnectionBusy = "CONNECTION_BUSY";

    /// <summary>The usage record could not be written, so the result was withheld (R47).</summary>
    public const string UsageRecordFailed = "USAGE_RECORD_FAILED";

    /// <summary>The provider is registered but has no implementation yet.</summary>
    public const string ProviderNotImplemented = "PROVIDER_NOT_IMPLEMENTED";

    /// <summary>DNS did not answer for the configured host (R32).</summary>
    public const string DnsFailed = "DNS_FAILED";

    /// <summary>The target database is one of the platform's own databases, decided by the server's identity after login (S1, W35).</summary>
    public const string TargetIsPlatform = "TARGET_IS_PLATFORM";

    /// <summary>The platform fingerprint could not be read, so every relational connection is refused until it can (S1, fail closed).</summary>
    public const string PlatformIdentityUnavailable = "PLATFORM_IDENTITY_UNAVAILABLE";

    /// <summary>The post-login identity query failed or returned no row, so the connection was refused (S1).</summary>
    public const string PlatformIdentityCheckFailed = "PLATFORM_IDENTITY_CHECK_FAILED";

    /// <summary>The login was bound to a different server than the details name (W32).</summary>
    public const string LoginHostMismatch = "LOGIN_HOST_MISMATCH";

    /// <summary>The server refused the statement because its estimated cost is above the query cost limit (S3, error 8649).</summary>
    public const string DbQueryTooExpensive = "DB_QUERY_TOO_EXPENSIVE";

    /// <summary>SE-B12: a name the statement reads resolves to something that is not a table or a view (for example a synonym, which can point to another database or a linked server).</summary>
    public const string ObjectTypeNotAllowed = "OBJECT_TYPE_NOT_ALLOWED";

    /// <summary>SE-B07: a query test job has no payload row, so nothing was run.</summary>
    public const string QueryTestPayloadMissing = "QUERY_TEST_PAYLOAD_MISSING";

    /// <summary>SE-B07: a query test payload failed its integrity check (tenant or text hash) or its declarations or sample values do not parse, so nothing was run.</summary>
    public const string QueryTestPayloadInvalid = "QUERY_TEST_PAYLOAD_INVALID";

    /// <summary>SE-B09: the required audit record of a query test could not be written, so no result was stored.</summary>
    public const string AuditUnavailable = "AUDIT_UNAVAILABLE";

    /// <summary>build-project-connections-b L2 (defence in depth): the newest completed write-rights check of this project link's login, for the connection's Active destination, says the login can change data. The step is refused before any login is requested.</summary>
    public const string WritableLoginNotAllowed = "WRITABLE_LOGIN_NOT_ALLOWED";

    /// <summary>build-project-connections-b L2: a link login check job could not run because the login it names is no longer available to check (the link was removed, the revision is not Pending or Approved, it has no login, or the connection's Active revision moved). Nothing connected.</summary>
    public const string LinkLoginNotAvailable = "LINK_LOGIN_NOT_AVAILABLE";

    /// <summary>Gets the fixed model-safe text of a code.</summary>
    /// <param name="code">A code from this class.</param>
    /// <returns>Fixed text; never a value.</returns>
    public static string MessageFor(string code) => code switch
    {
        ConnectionNotFound => "This tool's database connection was not found, so nothing was run.",
        EngineNotAvailable => "The relational engine is not available on this runner, so nothing was run.",
        DefinitionInvalid => "This tool's connector definition failed its integrity check, so nothing was run.",
        DefinitionNotPublished => "This tool's connector definition version is not published, so nothing was run.",
        InvalidArguments => "The arguments do not match what this operation declares.",
        ColumnNotDeclared => "A column named in the call is not declared by this operation.",
        QueryNotReadOnly => "The approved query is not a single read-only statement, so nothing was run.",
        ValidatorUnavailable => "The read-only statement validator is not available, so nothing was run.",
        ServerNotAllowed => "This connection's database server is not allowed by the platform, so nothing was run.",
        AddressNotAllowed => "This connection's database address is not allowed by the platform, so nothing was run.",
        TlsNotAllowed => "This connection's encryption settings are not allowed here, so nothing was run.",
        LoginNotConfigured => "No SQL login is configured for this connection, so nothing was run. Store the login for its credential scope in the vault (in Development, run dev-services-up: it loads scripts/.logs/dev-logins.json).",
        LoginSourceUnavailable => "The Credential Broker could not supply the SQL login, so nothing was run. It is not reachable, or it rejected the Runner's key: restart dev-services-up so the Broker and the Runner use the same key pair, or check the Broker is running.",
        LoginRefused => "The database login was refused, so nothing was run. Most likely no SQL login is stored for the credential scope (store it in the vault; in Development run dev-services-up). Also check that a Draft was submitted for approval and that this server is the one a second person approved for the scope.",
        ProjectNotLinked => "This project has no approved link to this connection, so nothing was run.",
        OperationNotAllowed => "This project's link to this connection does not allow this operation, so nothing was run.",
        LinkLoginInvalid => "This project's login for this connection cannot be used, so nothing was run.",
        LoginNotInVault => "This project's login for this connection is not in the vault yet, so nothing was run.",
        LoginNotSqlPassword => "The Credential Broker returned a login that is not a SQL username and password (it is probably running without dev logins): restart with dev-services-up, or store username and password for the credential scope in the vault.",
        DbLoginFailed => "The database rejected the login: the user name or password stored for this credential is wrong, or the login may not open this database. Update the stored login.",
        DbUnreachable => "The database server could not be reached. It may be down, or the server name or port may be wrong or blocked.",
        DbTlsFailed => "A secure connection to the database could not be established: the server certificate is not trusted. For a Development server with a self-signed certificate, tick Trust the server certificate on the connection (Development only).",
        DbTimeout => "The database call timed out.",
        DbPermissionDenied => "The database login lacks permission for this operation.",
        DbObjectNotFound => "An object this operation reads was not found in the database.",
        DbConversionFailed => "A value could not be converted to the type the database expects.",
        DbTransient => "The database reported a temporary error; trying again can help.",
        DatabaseMismatch => "The connected database is not the one this connection names, so nothing was run.",
        ResultShapeChanged => "The result columns no longer match what this operation declares, so nothing was returned.",
        UnsupportedColumnType => "A result column has a type this engine does not read, so nothing was returned.",
        SchemaDrift => "The database objects changed since this operation was published, so nothing was read.",
        ConnectionBusy => "Too many calls are running on this connection; try again shortly.",
        UsageRecordFailed => "The usage record could not be written, so the result was withheld.",
        ProviderNotImplemented => "The database provider has no implementation yet, so nothing was run.",
        DnsFailed => "The database host name could not be resolved.",
        TargetIsPlatform => "This connection's database server is not allowed by the platform, so nothing was run.",
        PlatformIdentityUnavailable => "The platform could not verify the database target, so nothing was run.",
        PlatformIdentityCheckFailed => "The platform could not verify the database target, so nothing was run.",
        LoginHostMismatch => "The database login is not valid for this server, so nothing was run.",
        DbQueryTooExpensive => "The database estimated this query as too expensive to run, so nothing was returned.",
        ObjectTypeNotAllowed => "The query reads a name that is not a table or a view (for example a synonym), so nothing was run.",
        QueryTestPayloadMissing => "The test run has no query attached, so nothing was run.",
        QueryTestPayloadInvalid => "The test run failed its integrity check, so nothing was run.",
        AuditUnavailable => "The audit record could not be written, so the result was withheld.",
        WritableLoginNotAllowed => "This project's login can change data. Ask your DBA for a read-only login, then check the login again.",
        LinkLoginNotAvailable => "The login to check is no longer available (the link changed or was removed), so nothing was checked.",
        _ => "The database call failed.",
    };

    /// <summary>Gets whether a failure code is one a retry of the same call can fix (R49: the activity retry policy owns retries).</summary>
    /// <param name="code">A code from this class.</param>
    /// <returns>True for DB_TRANSIENT only.</returns>
    public static bool IsTransient(string code) => string.Equals(code, DbTransient, StringComparison.Ordinal);
}
