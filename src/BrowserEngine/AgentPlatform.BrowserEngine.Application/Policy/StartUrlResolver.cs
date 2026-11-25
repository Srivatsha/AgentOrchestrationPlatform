// File: StartUrlResolver.cs
// Owner, 2026-11-25: the model does not need to know a Browser connection's address. open_browser with no url opens the connection's
// start page, and a relative address ("/invoices", "invoices?page=2") is resolved against the start URL. The resolved address is then
// checked by BrowserNavigationRules exactly like an absolute one, so this widens nothing: it only fills in what the connection already says.
// Pure and offline.

namespace AgentPlatform.BrowserEngine.Application.Policy;

/// <summary>Resolves an empty or relative browser address against the connection's start URL.</summary>
public static class StartUrlResolver
{
    /// <summary>True when the address is empty or not an absolute URL (so it should be resolved against the start URL).</summary>
    /// <param name="url">The address the model sent.</param>
    /// <returns>True for empty or relative addresses.</returns>
    public static bool IsRelative(string? url) => string.IsNullOrWhiteSpace(url) || !IsAbsolute(url.Trim());

    /// <summary>An absolute URL with a scheme; a path starting with one "/" is relative even where .NET would read it as a file path (Linux).</summary>
    private static bool IsAbsolute(string url) =>
        !(url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal)) && Uri.TryCreate(url, UriKind.Absolute, out _);

    /// <summary>Returns the address to load.</summary>
    /// <param name="url">The address the model sent (may be empty, relative or absolute).</param>
    /// <param name="startUrl">The connection revision's start URL.</param>
    /// <returns>The start URL for an empty address, the start URL combined with a relative one, or the address unchanged when it is absolute or cannot be combined.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Empty or whitespace: the start URL.
    /// 2. Absolute (any scheme): unchanged, so the navigation rules still refuse about:, file:, data: and other schemes.
    /// 3. Relative and the start URL is absolute: combine them with standard URI resolution.
    /// 4. Anything else: unchanged (the navigation rules refuse it).
    /// </remarks>
    public static string Resolve(string? url, string? startUrl)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return startUrl ?? string.Empty;
        }

        var trimmed = url.Trim();
        if (IsAbsolute(trimmed))
        {
            return trimmed;
        }

        if (Uri.TryCreate(startUrl, UriKind.Absolute, out var start) && Uri.TryCreate(start, trimmed, out var combined))
        {
            return combined.ToString();
        }

        return trimmed;
    }
}
