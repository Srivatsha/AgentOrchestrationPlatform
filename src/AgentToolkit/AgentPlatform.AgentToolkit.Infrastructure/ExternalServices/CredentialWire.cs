// File: CredentialWire.cs
// Puts a ConnectorCredential on the wire (build-connector-credentials part 2): the HTTP-typed half of credential delivery, kept in Infrastructure because the
// Toolkit's Application layer holds no HTTP types. The credential reaches the outgoing message only here, at send time, from the redacted holder's Reveal();
// the request description, the URL that was origin-checked and paged, and every log line never contain it.
//
// Placements (see AuthPlacements for the whole contract): an apiKey header is set by name; Basic and Bearer set the Authorization header; a query placement
// is handled by ConnectorCredential.ApplyToUri (the URL the message is created with). A header already on the message with the same name (a manifest static
// header, or Authorization) is replaced: the credential always wins.

using System.Net.Http.Headers;
using System.Text;
using AgentPlatform.AgentToolkit.Application.Definitions;

namespace AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;

/// <summary>Applies a leased credential's header forms to an outgoing request.</summary>
public static class CredentialWire
{
    /// <summary>Adds the credential to the message's headers when its placement is a header form (apiKey header, Basic, Bearer); a query credential changes nothing here.</summary>
    /// <param name="credential">The credential, or null (nothing happens).</param>
    /// <param name="message">The request about to be sent.</param>
    public static void ApplyHeaders(this ConnectorCredential? credential, HttpRequestMessage message)
    {
        if (credential is null)
        {
            return;
        }

        var (first, second) = credential.Reveal();
        switch (credential.Kind)
        {
            case CredentialKind.Header:
                message.Headers.Remove(credential.Name!);
                message.Headers.TryAddWithoutValidation(credential.Name!, first);
                break;
            case CredentialKind.Bearer:
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", first);
                break;
            case CredentialKind.Basic:
                message.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(first + ":" + second)));
                break;
        }
    }
}
