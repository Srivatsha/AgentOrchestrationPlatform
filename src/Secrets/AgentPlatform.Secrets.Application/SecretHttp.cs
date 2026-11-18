// File: SecretHttp.cs
// Small shared helpers for the HTTP adapters: one place that turns transport failures and status codes into the typed secret exceptions, so
// the contract (missing = SecretNotFoundException, 401/403 = SecretAccessDeniedException, timeout or 5xx = SecretProviderUnavailableException,
// and NO value, path or key id in any message) is identical across vaults. It knows no vault.

using System.Net;
using AgentPlatform.Secrets.Domain;

namespace AgentPlatform.Secrets.Application;

/// <summary>Shared HTTP plumbing for secret store adapters.</summary>
public static class SecretHttp
{
    /// <summary>The largest response body any adapter will buffer (1 MiB); a secret, a key ring or a version list is far smaller.</summary>
    public const long MaxResponseBytes = 1024 * 1024;

    /// <summary>Sends one request with a timeout, mapping transport failures to <see cref="SecretProviderUnavailableException"/>.</summary>
    /// <param name="client">The adapter's HttpClient (TLS validation is the platform default).</param>
    /// <param name="request">The request (disposed by this method).</param>
    /// <param name="timeout">The per-request timeout.</param>
    /// <param name="ct">The caller's cancellation.</param>
    /// <returns>The response; the caller disposes it.</returns>
    /// <exception cref="SecretProviderUnavailableException">Timeout or a network failure (the inner exception is kept, its text is not copied).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Link the caller's token to a timeout token.
    /// 2. Send, reading headers first; refuse a declared or actual body over <see cref="MaxResponseBytes"/> with the typed exception (VS-14).
    /// 3. A timeout (not the caller's cancellation) or an HttpRequestException becomes the typed exception.
    /// </remarks>
    public static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpRequestMessage request, TimeSpan timeout, CancellationToken ct)
    {
        using (request)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);
            try
            {
                var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
                try
                {
                    if (response.Content.Headers.ContentLength > MaxResponseBytes)
                    {
                        throw new SecretProviderUnavailableException("The secret vault response was too large.");
                    }

                    await response.Content.LoadIntoBufferAsync(MaxResponseBytes).WaitAsync(timeoutCts.Token).ConfigureAwait(false);
                    return response;
                }
                catch
                {
                    response.Dispose();
                    throw;
                }
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                throw new SecretProviderUnavailableException("The secret vault did not answer in time.", ex);
            }
            catch (HttpRequestException ex)
            {
                // Also the failure LoadIntoBufferAsync raises for a body over the cap: the same typed result, no body text copied.
                throw new SecretProviderUnavailableException("The secret vault could not be reached or its response was unusable.", ex);
            }
        }
    }

    /// <summary>Throws the typed exception for a non-success status.</summary>
    /// <param name="status">The vault's HTTP status.</param>
    /// <exception cref="SecretNotFoundException">404.</exception>
    /// <exception cref="SecretAccessDeniedException">401 or 403.</exception>
    /// <exception cref="SecretProviderUnavailableException">Any other non-success status.</exception>
    public static void ThrowForStatus(HttpStatusCode status)
    {
        if ((int)status is >= 200 and < 300)
        {
            return;
        }

        throw status switch
        {
            HttpStatusCode.NotFound => new SecretNotFoundException(),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new SecretAccessDeniedException(),
            _ => new SecretProviderUnavailableException("The secret vault answered with an error."),
        };
    }

    /// <summary>Requires an absolute https address (plain http only to a loopback host), with no credentials in the URL.</summary>
    /// <param name="address">The configured address.</param>
    /// <param name="setting">The configuration key, for the error text.</param>
    /// <returns>The validated URI.</returns>
    /// <exception cref="SecretConfigurationException">Relative, wrong scheme, or embedded credentials.</exception>
    public static Uri RequireSecureAddress(string? address, string setting)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
        {
            throw new SecretConfigurationException($"{setting} must be an absolute https URL (plain http only to a loopback host) with no credentials in it.");
        }

        return uri;
    }
}
