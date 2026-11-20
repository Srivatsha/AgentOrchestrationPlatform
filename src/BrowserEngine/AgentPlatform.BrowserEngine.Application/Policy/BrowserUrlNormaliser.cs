// File: BrowserUrlNormaliser.cs
// URL and host normalisation for the browser path (BE-C08, threat T12). ONE normaliser is used by the navigation pre-checks, the egress proxy and (part 2) the
// secure-text host check, so no two layers can disagree about which host a URL means. Rules:
//   * the host is lower-cased, ONE trailing dot is removed and an internationalised name is converted to its ASCII (punycode) form, so a Cyrillic look-alike of an
//     allowed host is a different host;
//   * a host that is written as an IPv4 address in ANY encoding (decimal 2130706433, octal 0177.0.0.1, hex 0x7f.1, short 127.1) or as an IPv6 literal is parsed as an
//     ADDRESS and never treated as a name; a host whose last label is numeric but does not parse is Invalid (refused), as the WHATWG URL parser treats it;
//   * userinfo (user:pass@host) is refused outright, and only http and https URLs are accepted here (the proxy handles its own CONNECT targets with NormaliseHost).
// Pure: no DNS, no I/O.

using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace AgentPlatform.BrowserEngine.Application.Policy;

/// <summary>What a host string turned out to be.</summary>
public enum HostKind
{
    /// <summary>A registered-name style host (ASCII, lower case).</summary>
    Name = 0,

    /// <summary>An IP address literal, in any encoding.</summary>
    Address = 1,

    /// <summary>Not a usable host (empty, bad characters, a number that does not parse).</summary>
    Invalid = 2,
}

/// <summary>A normalised host.</summary>
/// <param name="Kind">Name, Address or Invalid.</param>
/// <param name="Text">The canonical text: the ASCII lower-case name, or the canonical address text; empty for Invalid.</param>
/// <param name="Address">The parsed address when Kind is Address, else null.</param>
public sealed record NormalisedHost(HostKind Kind, string Text, IPAddress? Address)
{
    /// <summary>The invalid host.</summary>
    public static readonly NormalisedHost Invalid = new(HostKind.Invalid, string.Empty, null);
}

/// <summary>A normalised http or https URL.</summary>
/// <param name="Scheme">http or https.</param>
/// <param name="Host">The normalised host.</param>
/// <param name="Port">The explicit or default port.</param>
public sealed record NormalisedUrl(string Scheme, NormalisedHost Host, int Port);

/// <summary>Normalises hosts and URLs for the outbound decisions.</summary>
public static class BrowserUrlNormaliser
{
    private const int MaxHostLength = 253;

    /// <summary>Normalises a host string (a Uri host, a CONNECT target host or a list entry).</summary>
    /// <param name="host">The host text; an IPv6 literal may carry its brackets.</param>
    /// <returns>The normalised host; Invalid when it cannot be used.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Trim, refuse empty, over-long, or text with characters that can never be in a host (space, slash, at sign, control characters, a colon outside an IPv6 literal).
    /// 2. An IPv6 literal (with or without brackets) is parsed as an address.
    /// 3. Lower-case and remove one trailing dot; convert to ASCII with IDNA (a failure is Invalid).
    /// 4. When the last label is numeric (digits or 0x hex) the host must parse as an IPv4 address in the inet_aton forms, else it is Invalid.
    /// 5. Otherwise it is a name; labels must be 1 to 63 characters of letters, digits, hyphen or underscore.
    /// </remarks>
    public static NormalisedHost NormaliseHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return NormalisedHost.Invalid;
        }

        var text = host.Trim();
        if (text.Length > MaxHostLength + 2 || text.Any(c => c <= ' ' || c == '/' || c == '\\' || c == '@' || c == '?' || c == '#' || c == '%' && !text.Contains(':')))
        {
            return NormalisedHost.Invalid;
        }

        var bare = text.StartsWith('[') && text.EndsWith(']') ? text[1..^1] : text;
        if (bare.Contains(':'))
        {
            return IPAddress.TryParse(bare, out var v6) && v6.AddressFamily == AddressFamily.InterNetworkV6
                ? new NormalisedHost(HostKind.Address, v6.ToString(), v6)
                : NormalisedHost.Invalid;
        }

        bare = bare.ToLowerInvariant();
        if (bare.EndsWith('.'))
        {
            bare = bare[..^1];
        }

        if (bare.Length == 0)
        {
            return NormalisedHost.Invalid;
        }

        string ascii;
        try
        {
            ascii = new IdnMapping { UseStd3AsciiRules = false, AllowUnassigned = false }.GetAscii(bare).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return NormalisedHost.Invalid;
        }

        if (ascii.Length == 0 || ascii.Length > MaxHostLength)
        {
            return NormalisedHost.Invalid;
        }

        var labels = ascii.Split('.');
        if (IsNumericLabel(labels[^1]))
        {
            return TryParseIpv4(labels, out var v4) ? new NormalisedHost(HostKind.Address, v4.ToString(), v4) : NormalisedHost.Invalid;
        }

        foreach (var label in labels)
        {
            if (label.Length is < 1 or > 63 || label.Any(c => !(c is >= 'a' and <= 'z' || c is >= '0' and <= '9' || c == '-' || c == '_')))
            {
                return NormalisedHost.Invalid;
            }
        }

        return new NormalisedHost(HostKind.Name, ascii, null);
    }

    /// <summary>Normalises an absolute http or https URL.</summary>
    /// <param name="url">The URL text.</param>
    /// <param name="normalised">The result when the URL is acceptable.</param>
    /// <returns>True for an absolute http or https URL with no userinfo and a valid host; false otherwise (the caller refuses).</returns>
    public static bool TryNormaliseUrl(string? url, out NormalisedUrl normalised)
    {
        normalised = null!;
        if (string.IsNullOrWhiteSpace(url) || url.Length > 8192 || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!(uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        var host = NormaliseHost(uri.IdnHost);
        if (host.Kind == HostKind.Invalid)
        {
            return false;
        }

        normalised = new NormalisedUrl(uri.Scheme, host, uri.Port);
        return true;
    }

    /// <summary>Tells whether a label is numeric the way a URL parser sees one (all digits, or 0x followed by hex digits).</summary>
    private static bool IsNumericLabel(string label) =>
        label.Length > 0 && (label.All(char.IsAsciiDigit) || (label.Length >= 2 && label.StartsWith("0x", StringComparison.Ordinal) && label[2..].All(char.IsAsciiHexDigit)));

    /// <summary>Parses 1 to 4 numeric labels the inet_aton way: decimal, octal (leading 0) or hex (0x); the last label fills the remaining bytes.</summary>
    private static bool TryParseIpv4(string[] labels, out IPAddress address)
    {
        address = IPAddress.None;
        if (labels.Length is < 1 or > 4)
        {
            return false;
        }

        var values = new ulong[labels.Length];
        for (var i = 0; i < labels.Length; i++)
        {
            if (!TryParseNumber(labels[i], out values[i]))
            {
                return false;
            }
        }

        for (var i = 0; i < values.Length - 1; i++)
        {
            if (values[i] > 255)
            {
                return false;
            }
        }

        var remainingBytes = 5 - labels.Length;
        var limit = remainingBytes == 4 ? uint.MaxValue : (1UL << (8 * remainingBytes)) - 1;
        if (values[^1] > limit)
        {
            return false;
        }

        ulong result = values[^1];
        for (var i = 0; i < values.Length - 1; i++)
        {
            result |= values[i] << (8 * (3 - i));
        }

        address = new IPAddress(new[] { (byte)(result >> 24), (byte)(result >> 16), (byte)(result >> 8), (byte)result });
        return true;
    }

    /// <summary>Parses one inet_aton number: 0x hex, leading-zero octal, else decimal.</summary>
    private static bool TryParseNumber(string text, out ulong value)
    {
        value = 0;
        try
        {
            if (text.StartsWith("0x", StringComparison.Ordinal))
            {
                value = text.Length == 2 ? 0 : Convert.ToUInt64(text[2..], 16);
                return true;
            }

            if (text.Length > 1 && text[0] == '0')
            {
                value = Convert.ToUInt64(text, 8);
                return true;
            }

            return ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
        {
            return false;
        }
    }
}
