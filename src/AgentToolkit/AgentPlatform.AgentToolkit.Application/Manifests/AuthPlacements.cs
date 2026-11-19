// File: AuthPlacements.cs
// The vocabulary and the CONTRACT of connector authentication placement (build-connector-credentials part 2): where a leased credential goes on the wire,
// and which named fields of the Credential Broker's lease secret (a flat map of string fields) each placement reads. A manifest holds only the placement;
// the credential itself is leased at run time and never stored in a definition, a tool or a connection.
//
//   manifest auth                                     secret fields read           HttpApi engine
//   ------------------------------------------------  ---------------------------  ----------------------------------------------
//   type apiKey, placement { in: header, name: N }    apiKey (or value)            sets header N to the value
//   type apiKey, placement { in: query,  name: N }    apiKey (or value)            sets query parameter N to the value
//   type bearer                                       token (or value)             Authorization: Bearer <token>
//   type basic                                        username, password           Authorization: Basic base64(username:password)
//   type databaseLogin, placement { in: database-login }
//                                                     username, password           REFUSED: PLACEMENT_NOT_SUPPORTED (no engine for it yet;
//                                                                                  a future relational engine reads these two fields)
//   type oauth2ClientCredentials                      (none defined)               REFUSED: PLACEMENT_NOT_SUPPORTED
//   type none                                         (none)                       no credential is delivered
//
// "(or value)" is the field a plain-text static vault secret arrives as ({"value": text}); a JSON secret names its fields. Field names and the engine's
// refusal text are part of the contract: they never include a value.

namespace AgentPlatform.AgentToolkit.Application.Manifests;

/// <summary>Placement and auth-type constants, and the secret field names each placement reads.</summary>
public static class AuthPlacements
{
    /// <summary>Placement in a request header (apiKey).</summary>
    public const string Header = "header";

    /// <summary>Placement in a query parameter (apiKey).</summary>
    public const string Query = "query";

    /// <summary>Placement as a database login (username and password fields) for a future relational engine; refused by the HTTP engine.</summary>
    public const string DatabaseLogin = "database-login";

    /// <summary>The auth type that implies <see cref="DatabaseLogin"/>.</summary>
    public const string DatabaseLoginType = "databaseLogin";

    /// <summary>Secret field: the API key (apiKey placement).</summary>
    public const string ApiKeyField = "apiKey";

    /// <summary>Secret field: a bearer token.</summary>
    public const string TokenField = "token";

    /// <summary>Secret field: a user name (basic and database-login).</summary>
    public const string UsernameField = "username";

    /// <summary>Secret field: a password (basic and database-login).</summary>
    public const string PasswordField = "password";

    /// <summary>Secret field a plain-text static vault secret arrives as.</summary>
    public const string ValueField = "value";
}
