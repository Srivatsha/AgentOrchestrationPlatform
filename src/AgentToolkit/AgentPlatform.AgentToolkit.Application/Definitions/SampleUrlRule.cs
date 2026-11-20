// File: SampleUrlRule.cs
// Splits the URL a user pastes as a wizard SAMPLE REQUEST into the path-and-query under the revision's base URL (connection-wizard.md section 5.4, control W15).
// The sample must live UNDER the base URL: same scheme, same host and port, and a path that is the base path or below it; no userinfo, no fragment, no dot segment. What is
// returned is the path and query RELATIVE to the base URL, which then passes TestRequestPathRule like any test request path. Anything else gives null, and the caller refuses with
// SAMPLE_URL_NOT_UNDER_BASE_URL. The method never throws and never echoes the URL.

namespace AgentPlatform.AgentToolkit.Application.Definitions;

/// <summary>Splits a pasted sample URL against a base URL.</summary>
public static class SampleUrlRule
{
    /// <summary>The stable code of a sample URL that is not under the base URL.</summary>
    public const string NotUnderBaseUrlCode = "SAMPLE_URL_NOT_UNDER_BASE_URL";

    /// <summary>Returns the path and optional query of <paramref name="sampleUrl"/> relative to <paramref name="baseUrl"/>, or null when it is not under it.</summary>
    /// <param name="sampleUrl">The pasted URL.</param>
    /// <param name="baseUrl">The revision's base URL (already validated by the base URL rule).</param>
    /// <returns>For example <c>/vendors?page=1</c>; null when the URL is malformed or elsewhere.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Reject empty, over-long, whitespace, control characters, "@", "#" and raw dot segments (the URI parser would otherwise collapse them silently).
    /// 2. Require an absolute http(s) URI with no userinfo and the same scheme, host (ordinal, case-insensitive on the A-label) and port as the base URL.
    /// 3. Require the path to equal the base path or continue it at a segment boundary; return the remainder with the query.
    /// </remarks>
    public static string? Split(string? sampleUrl, string baseUrl)
    {
        if (string.IsNullOrWhiteSpace(sampleUrl) || sampleUrl.Length > 2048 + TestRequestPathRule.MaxLength
            || sampleUrl.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '@' or '#' or '\\'))
        {
            return null;
        }

        var withoutQuery = sampleUrl.Contains('?') ? sampleUrl[..sampleUrl.IndexOf('?')] : sampleUrl;
        if (withoutQuery.Contains("/./", StringComparison.Ordinal) || withoutQuery.Contains("/../", StringComparison.Ordinal)
            || withoutQuery.EndsWith("/.", StringComparison.Ordinal) || withoutQuery.EndsWith("/..", StringComparison.Ordinal))
        {
            return null;
        }

        if (!Uri.TryCreate(sampleUrl, UriKind.Absolute, out var sample) || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri))
        {
            return null;
        }

        if (sample.UserInfo.Length > 0 || sample.Fragment.Length > 0
            || !string.Equals(sample.Scheme, baseUri.Scheme, StringComparison.Ordinal)
            || !string.Equals(sample.IdnHost, baseUri.IdnHost, StringComparison.OrdinalIgnoreCase)
            || sample.Port != baseUri.Port)
        {
            return null;
        }

        var basePath = baseUri.AbsolutePath.TrimEnd('/');
        var samplePath = sample.AbsolutePath;
        if (!(string.Equals(samplePath, basePath, StringComparison.Ordinal) || (basePath.Length == 0 && samplePath.StartsWith('/')) || samplePath.StartsWith(basePath + "/", StringComparison.Ordinal)))
        {
            return null;
        }

        var relative = samplePath[basePath.Length..];
        if (relative.Length == 0)
        {
            relative = "/";
        }

        return relative + sample.Query;
    }
}
