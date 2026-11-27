// File: CredentialKindRule.cs
// The pure rule of build-project-connections D5: which Credential assets a connection accepts as a project link's login, by KIND. A Credential asset points to a vault entry by (target
// type, scope name); its optional kind (UsernamePassword, Microsoft365App, ApiCredential, or NULL = "not stated") says what sort of login the entry holds. The picker on the Link screen and the
// server-side link request, change and approval all call this one rule, so what is offered is exactly what is accepted. No I/O, no clock, no secret.
//   * the asset's target type must equal the connection's credential target type (the Active revision's, else the one the connection type implies);
//   * Relational and Browser accept UsernamePassword or NULL;
//   * Mailbox with IMAP accepts UsernamePassword or NULL; Mailbox with Graph (Microsoft 365) accepts ONLY Microsoft365App (never a plain password, never NULL);
//   * HttpApi accepts anything except Microsoft365App.

namespace AgentPlatform.CredentialHosts.Domain;

/// <summary>Which Credential assets a connection accepts as a login, by kind.</summary>
public static class CredentialKindRule
{
    /// <summary>The kind of a username and password login (what "Add a login" writes).</summary>
    public const string UsernamePassword = "UsernamePassword";

    /// <summary>The kind of a Microsoft 365 app registration (tenant, client id and secret).</summary>
    public const string Microsoft365App = "Microsoft365App";

    /// <summary>The kind of an API credential (key or token).</summary>
    public const string ApiCredential = "ApiCredential";

    /// <summary>The mailbox protocol value of Microsoft 365 (Graph).</summary>
    public const string GraphProtocol = "graph";

    /// <summary>Tells whether a kind text is one the platform stores.</summary>
    /// <param name="kind">The kind text (exact, case-sensitive: it is also stored behind a CHECK constraint).</param>
    /// <returns>True for UsernamePassword, Microsoft365App and ApiCredential.</returns>
    public static bool IsKnownKind(string? kind) => kind is UsernamePassword or Microsoft365App or ApiCredential;

    /// <summary>Tells whether a connection accepts a Credential asset as its login.</summary>
    /// <param name="connectionTargetType">The connection's credential target type (Active revision's, else the implied one); null or blank means the connection takes no login and nothing is accepted.</param>
    /// <param name="mailboxProtocol">For a Mailbox connection, imap or graph (case-insensitive); otherwise null.</param>
    /// <param name="assetTargetType">The asset's credential target type.</param>
    /// <param name="assetKind">The asset's kind, or null when not stated.</param>
    /// <returns>True when the asset may be the login of a link to the connection.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A connection with no target type takes no login; the asset's target type must equal the connection's (case-insensitive: scope pairs compare that way everywhere).
    /// 2. Mailbox over Graph accepts only Microsoft365App; Mailbox over IMAP, Relational and Browser accept UsernamePassword or NULL.
    /// 3. HttpApi accepts every kind except Microsoft365App (NULL included); any other target type accepts UsernamePassword or NULL.
    /// </remarks>
    public static bool Accepts(string? connectionTargetType, string? mailboxProtocol, string? assetTargetType, string? assetKind)
    {
        if (string.IsNullOrWhiteSpace(connectionTargetType) || string.IsNullOrWhiteSpace(assetTargetType)
            || !string.Equals(connectionTargetType, assetTargetType, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (assetKind is not null && !IsKnownKind(assetKind))
        {
            return false;
        }

        if (string.Equals(connectionTargetType, "Mailbox", StringComparison.OrdinalIgnoreCase))
        {
            return string.Equals(mailboxProtocol, GraphProtocol, StringComparison.OrdinalIgnoreCase)
                ? assetKind == Microsoft365App
                : assetKind is null or UsernamePassword;
        }

        if (string.Equals(connectionTargetType, CredentialHostNormalizer.HttpApiTargetType, StringComparison.OrdinalIgnoreCase))
        {
            return assetKind != Microsoft365App;
        }

        return assetKind is null or UsernamePassword;
    }

    /// <summary>Tells whether a login of the given kind can exist for a target type at all (the check when no connection exists yet, as in the wizard's Sign-in step): Relational and Browser take UsernamePassword; Mailbox takes UsernamePassword or Microsoft365App; HttpApi takes UsernamePassword or ApiCredential.</summary>
    /// <param name="targetType">The credential target type.</param>
    /// <param name="kind">The kind text.</param>
    /// <returns>True when the pair of target type and kind is one the platform knows.</returns>
    public static bool IsKindPossibleFor(string? targetType, string? kind)
    {
        if (!IsKnownKind(kind))
        {
            return false;
        }

        if (string.Equals(targetType, "Mailbox", StringComparison.OrdinalIgnoreCase))
        {
            return kind is UsernamePassword or Microsoft365App;
        }

        if (string.Equals(targetType, CredentialHostNormalizer.HttpApiTargetType, StringComparison.OrdinalIgnoreCase))
        {
            return kind is UsernamePassword or ApiCredential;
        }

        return kind == UsernamePassword && (string.Equals(targetType, "Relational", StringComparison.OrdinalIgnoreCase) || string.Equals(targetType, "Browser", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The names of the secret fields the platform's reader for a kind expects in the vault entry (build-project-connections R3-B1): what the vault team must store. Read from the real readers: IMAP, SQL and website logins read username and password (the Runner's database login source, mailbox credential source and secure-text source); a Microsoft 365 app reads tenantId, clientId and clientSecret (the Graph mailbox client); an API credential is read as apiKey (an HTTP connection's bearer placement reads token and basic placement username and password instead; the connection's authentication placement decides).</summary>
    /// <param name="kind">The kind (null reads as UsernamePassword).</param>
    /// <returns>The field names, in the order to show them.</returns>
    public static IReadOnlyList<string> SecretFields(string? kind) => kind switch
    {
        Microsoft365App => new[] { "tenantId", "clientId", "clientSecret" },
        ApiCredential => new[] { "apiKey" },
        _ => new[] { "username", "password" },
    };

    /// <summary>The credential target type a connection type implies when its Active revision has no pair.</summary>
    /// <param name="typeKey">rest-api, sql-server, browser or mailbox (or another engine name).</param>
    /// <returns>HttpApi, Relational, Browser or Mailbox; null for a type that takes no credential.</returns>
    public static string? ImpliedTargetType(string? typeKey) => typeKey switch
    {
        "rest-api" => CredentialHostNormalizer.HttpApiTargetType,
        "sql-server" => "Relational",
        "browser" => "Browser",
        "mailbox" => "Mailbox",
        _ => null,
    };

    /// <summary>The plain label of a login for the Console: SQL login, Website login, Mailbox login, Microsoft 365 app, API credential or Credential.</summary>
    /// <param name="assetTargetType">The asset's target type.</param>
    /// <param name="assetKind">The asset's kind, or null.</param>
    /// <returns>The label.</returns>
    public static string KindLabel(string? assetTargetType, string? assetKind) => assetKind switch
    {
        Microsoft365App => "Microsoft 365 app",
        ApiCredential => "API credential",
        UsernamePassword => assetTargetType switch
        {
            "Relational" => "SQL login",
            "Browser" => "Website login",
            "Mailbox" => "Mailbox login",
            _ => "Username and password",
        },
        _ => "Credential",
    };

    /// <summary>The kind code a new login for a connection takes: Microsoft365App for a Graph mailbox, ApiCredential for HttpApi, otherwise UsernamePassword.</summary>
    /// <param name="connectionTargetType">The connection's credential target type.</param>
    /// <param name="mailboxProtocol">imap or graph for a mailbox, else null.</param>
    /// <returns>The kind code.</returns>
    public static string OfferedKind(string? connectionTargetType, string? mailboxProtocol) =>
        string.Equals(connectionTargetType, "Mailbox", StringComparison.OrdinalIgnoreCase) && string.Equals(mailboxProtocol, GraphProtocol, StringComparison.OrdinalIgnoreCase)
            ? Microsoft365App
            : string.Equals(connectionTargetType, CredentialHostNormalizer.HttpApiTargetType, StringComparison.OrdinalIgnoreCase)
                ? ApiCredential
                : UsernamePassword;

    /// <summary>The plain sentence that names the kind of login a connection type offers, for "Only X logins are offered, because this is a Y connection".</summary>
    /// <param name="connectionTargetType">The connection's credential target type.</param>
    /// <param name="mailboxProtocol">imap or graph for a mailbox, else null.</param>
    /// <returns>The kind label offered.</returns>
    public static string OfferedLabel(string? connectionTargetType, string? mailboxProtocol) =>
        string.Equals(connectionTargetType, "Mailbox", StringComparison.OrdinalIgnoreCase) && string.Equals(mailboxProtocol, GraphProtocol, StringComparison.OrdinalIgnoreCase)
            ? KindLabel(connectionTargetType, Microsoft365App)
            : string.Equals(connectionTargetType, CredentialHostNormalizer.HttpApiTargetType, StringComparison.OrdinalIgnoreCase)
                ? "API credential"
                : KindLabel(connectionTargetType, UsernamePassword);
}
