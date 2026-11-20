// File: CredentialHostNormalizer.cs
// The ONE host normaliser (threat model connection-wizard.md section 5.1.2, controls W1 and W2): list entries, URLs (HTTP engine, connection test, browser) and database
// servers all go through it, and every comparison afterwards is ordinal on its output. Pure: no I/O, no third-party library (System.Globalization.IdnMapping only).
//
// What it refuses, and why (each refusal is a fixed reason code and the input text is NEVER echoed into a message or exception):
//   HOST_INVALID          null, empty, over 253 characters, whitespace, control, bidi or zero-width characters, and any of / \ ? # @ % ; , " ' < > [ ] * in a host name
//                         ('%' refuses IPv6 zone ids; brackets are accepted only around an IPv6 literal in URL or entry form).
//   HOST_IDNA_FAILED      IDNA (STD3 rules, no unassigned code points) could not convert the host: no fallback to the raw text.
//   HOST_IP_SHORTHAND     127.1, 0x7f.0.0.1, 2130706433, octal and leading-zero forms: refused, never interpreted (an attacker's alias of a loopback or metadata address).
//   HOST_WILDCARD_INVALID anything wildcard-shaped other than "*." plus a normalised suffix of at least two labels (never for Relational).
//   PORT_INVALID          not an integer from 1 to 65535.

using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace AgentPlatform.CredentialHosts.Domain;

/// <summary>The result of a normalisation: the value, or a stable reason code.</summary>
/// <typeparam name="T">The normalised type.</typeparam>
/// <param name="Value">The normalised value, or null on refusal.</param>
/// <param name="ReasonCode">The fixed refusal code, or null on success.</param>
public sealed record HostParseResult<T>(T? Value, string? ReasonCode) where T : class
{
    /// <summary>True when normalisation succeeded.</summary>
    public bool IsOk => Value is not null;
}

/// <summary>Normalises hosts, URLs, database servers and list entries to one comparable form.</summary>
public static class CredentialHostNormalizer
{
    /// <summary>Target type of an HTTP API connection (default port 443).</summary>
    public const string HttpApiTargetType = "HttpApi";

    /// <summary>Target type of the browser engine (default port 443).</summary>
    public const string BrowserTargetType = "Browser";

    /// <summary>Target type of a relational (SQL) connection (default port 1433, wildcards never allowed).</summary>
    public const string RelationalTargetType = "Relational";

    /// <summary>Target type of a mailbox connection (build-email-intake: IMAP default port 993; Graph uses 443 entries; wildcards never allowed).</summary>
    public const string MailboxTargetType = "Mailbox";

    /// <summary>Refusal code: the host text is not acceptable.</summary>
    public const string HostInvalid = "HOST_INVALID";

    /// <summary>Refusal code: IDNA conversion failed.</summary>
    public const string HostIdnaFailed = "HOST_IDNA_FAILED";

    /// <summary>Refusal code: an IPv4 shorthand or non-canonical form.</summary>
    public const string HostIpShorthand = "HOST_IP_SHORTHAND";

    /// <summary>Refusal code: an invalid or forbidden wildcard.</summary>
    public const string HostWildcardInvalid = "HOST_WILDCARD_INVALID";

    /// <summary>Refusal code: the port is not 1 to 65535.</summary>
    public const string PortInvalid = "PORT_INVALID";

    private const int MaxHostLength = 253;

    private static readonly char[] ForbiddenHostCharacters = { '/', '\\', '?', '#', '@', '%', ';', ',', '"', '\'', '<', '>', '[', ']', '*' };

    /// <summary>The default port of a target type.</summary>
    /// <param name="targetType">The target type.</param>
    /// <returns>443 for HttpApi and Browser, 1433 for Relational, 993 for Mailbox, or null for an unknown target type.</returns>
    public static int? DefaultPort(string? targetType) => targetType switch
    {
        HttpApiTargetType or BrowserTargetType => 443,
        RelationalTargetType => 1433,
        MailboxTargetType => 993,
        _ => null,
    };

    /// <summary>Normalises the destination of a URL (an HTTP request, a page origin).</summary>
    /// <param name="uri">An absolute <c>http</c> or <c>https</c> URI without user information.</param>
    /// <returns>The host and its explicit port (the scheme default when the URL names none), or a reason code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse null, a relative URI, any scheme but http or https, and user information.
    /// 2. Take the host from <see cref="Uri.IdnHost"/> (the Uri class has already turned IPv4 shorthand into a dotted quad) and the port from <see cref="Uri.Port"/>.
    /// 3. Normalise the host text; a single-label host is accepted only as <c>localhost</c>.
    /// </remarks>
    public static HostParseResult<CredentialHost> FromUrl(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri
            || !(uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            || uri.UserInfo.Length > 0)
        {
            return Fail<CredentialHost>(HostInvalid);
        }

        return BuildHost(uri.IdnHost.Trim('[', ']'), uri.Port, allowSingleLabel: false);
    }

    /// <summary>Normalises a database server and port.</summary>
    /// <param name="server">A plain host name or IP literal; in Development a <c>host\instance</c> keeps the host part.</param>
    /// <param name="port">The port (the details form defaults it to 1433).</param>
    /// <returns>The host, or a reason code. IPv4 shorthand (<c>127.1</c>, <c>0x7f.0.0.1</c>, <c>2130706433</c>) is refused, not interpreted.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Check the port. 2. Split off a <c>\instance</c> suffix (instance text must be letters, digits or underscore) and keep the host part.
    /// 3. Normalise the host text; a single label is allowed (intranet SQL host names), the network policy decides whether it is reachable.
    /// </remarks>
    public static HostParseResult<CredentialHost> FromServer(string? server, int port)
    {
        if (!IsValidPort(port))
        {
            return Fail<CredentialHost>(PortInvalid);
        }

        if (string.IsNullOrEmpty(server))
        {
            return Fail<CredentialHost>(HostInvalid);
        }

        var hostPart = server;
        var slash = server.IndexOf('\\');
        if (slash >= 0)
        {
            var instance = server[(slash + 1)..];
            if (slash == 0 || instance.Length is 0 or > 128 || !instance.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            {
                return Fail<CredentialHost>(HostInvalid);
            }

            hostPart = server[..slash];
        }

        return BuildHost(hostPart, port, allowSingleLabel: true);
    }

    /// <summary>Normalises a list entry typed by an Admin.</summary>
    /// <param name="text">The host text with an optional <c>:port</c> (<c>[::1]:9443</c> for IPv6), or <c>*.suffix</c> for a wildcard (HttpApi and Browser only).</param>
    /// <param name="port">An explicit port from a separate field, or null; it must agree with a port inside the text.</param>
    /// <param name="targetType">HttpApi, Browser or Relational (decides the default port and whether wildcards are allowed).</param>
    /// <returns>The normalised pattern, or a reason code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse an unknown target type. Split a trailing <c>:port</c> off the text (bracketed IPv6 handled; an unbracketed text with two or more colons is an IPv6 literal with no port).
    /// 2. Resolve the port (text, field, or the target type's default) and range-check it.
    /// 3. A text containing <c>*</c> must be <c>*.</c> plus a normalised suffix of at least two labels that is not an IP; bare <c>*</c>, <c>*.com</c>, <c>a.*.com</c>, <c>*example.com</c>,
    ///    <c>**.x.y</c> and any Relational wildcard are refused (HOST_WILDCARD_INVALID).
    /// 4. Otherwise normalise as a host name or IP literal.
    /// </remarks>
    public static HostParseResult<CredentialHostPattern> FromEntry(string? text, int? port, string? targetType)
    {
        var defaultPort = DefaultPort(targetType);
        if (defaultPort is null || string.IsNullOrEmpty(text))
        {
            return Fail<CredentialHostPattern>(HostInvalid);
        }

        string hostText;
        string? portText = null;
        if (text[0] == '[')
        {
            var close = text.IndexOf(']');
            if (close < 0)
            {
                return Fail<CredentialHostPattern>(HostInvalid);
            }

            hostText = text[1..close];
            var rest = text[(close + 1)..];
            if (rest.Length > 0)
            {
                if (rest[0] != ':')
                {
                    return Fail<CredentialHostPattern>(HostInvalid);
                }

                portText = rest[1..];
            }
        }
        else
        {
            var colons = text.Count(c => c == ':');
            if (colons == 1)
            {
                var at = text.IndexOf(':');
                hostText = text[..at];
                portText = text[(at + 1)..];
            }
            else
            {
                hostText = text;
            }
        }

        int? embedded = null;
        if (portText is not null)
        {
            if (portText.Length is 0 or > 5 || !portText.All(char.IsAsciiDigit) || !int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
            {
                return Fail<CredentialHostPattern>(PortInvalid);
            }

            embedded = parsed;
        }

        if (embedded is { } e && port is { } p && e != p)
        {
            return Fail<CredentialHostPattern>(PortInvalid);
        }

        var effectivePort = embedded ?? port ?? defaultPort.Value;
        if (!IsValidPort(effectivePort))
        {
            return Fail<CredentialHostPattern>(PortInvalid);
        }

        if (hostText.Contains('*'))
        {
            return BuildWildcard(hostText, effectivePort, targetType!);
        }

        var host = BuildHost(hostText, effectivePort, allowSingleLabel: string.Equals(targetType, RelationalTargetType, StringComparison.OrdinalIgnoreCase));
        return host.IsOk
            ? new HostParseResult<CredentialHostPattern>(new CredentialHostPattern(host.Value!.Name, host.Value.Port, false), null)
            : Fail<CredentialHostPattern>(host.ReasonCode!);
    }

    /// <summary>True when the port is an integer from 1 to 65535.</summary>
    /// <param name="port">The port.</param>
    /// <returns>True when valid.</returns>
    public static bool IsValidPort(int port) => port is >= 1 and <= 65535;

    /// <summary>Builds a wildcard pattern (<c>*.suffix</c>) or refuses it.</summary>
    /// <param name="hostText">Text containing a <c>*</c>.</param>
    /// <param name="port">The effective port.</param>
    /// <param name="targetType">The target type (Relational never allows a wildcard).</param>
    /// <returns>The pattern or HOST_WILDCARD_INVALID.</returns>
    private static HostParseResult<CredentialHostPattern> BuildWildcard(string hostText, int port, string targetType)
    {
        if (string.Equals(targetType, RelationalTargetType, StringComparison.OrdinalIgnoreCase) || string.Equals(targetType, MailboxTargetType, StringComparison.OrdinalIgnoreCase)
            || !hostText.StartsWith("*.", StringComparison.Ordinal)
            || hostText.IndexOf('*', 1) >= 0)
        {
            return Fail<CredentialHostPattern>(HostWildcardInvalid);
        }

        var suffix = hostText[2..];
        var parsed = ParseHost(suffix, allowSingleLabel: false, localhostAllowed: false);
        if (parsed.Name is null || parsed.IsIp || parsed.Name.Split('.').Length < 2 || parsed.Name.Split('.')[^1].All(char.IsAsciiDigit))
        {
            return Fail<CredentialHostPattern>(HostWildcardInvalid);
        }

        return new HostParseResult<CredentialHostPattern>(new CredentialHostPattern("*." + parsed.Name, port, true), null);
    }

    /// <summary>Normalises host text and attaches the port.</summary>
    /// <param name="hostText">The host text.</param>
    /// <param name="port">The port (range-checked here).</param>
    /// <param name="allowSingleLabel">True to accept a single-label host (relational servers).</param>
    /// <returns>The host or a reason code.</returns>
    private static HostParseResult<CredentialHost> BuildHost(string hostText, int port, bool allowSingleLabel)
    {
        if (!IsValidPort(port))
        {
            return Fail<CredentialHost>(PortInvalid);
        }

        var parsed = ParseHost(hostText, allowSingleLabel, localhostAllowed: true);
        return parsed.Name is null
            ? Fail<CredentialHost>(parsed.Reason!)
            : new HostParseResult<CredentialHost>(new CredentialHost(parsed.Name, port, parsed.IsIp), null);
    }

    /// <summary>The one host-text normaliser: character screen, IP literal handling, trailing dot, IDNA, lower-casing and label shape.</summary>
    /// <param name="text">The host text (no port, no brackets).</param>
    /// <param name="allowSingleLabel">True to accept a single-label name.</param>
    /// <param name="localhostAllowed">True to accept the single label <c>localhost</c> even when single labels are otherwise refused.</param>
    /// <returns>The name and whether it is an IP literal, or a reason.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse null, empty, over 253 characters, whitespace, control, bidi, zero-width and the forbidden punctuation.
    /// 2. A text with a colon must be an IPv6 literal (no scope id); an IPv4-mapped address becomes its IPv4 text; the output is the compressed lower-case form.
    /// 3. Remove ONE trailing dot (two are refused). A last label that is all digits, or starts with 0x, must be a canonical dotted quad (four decimal octets, no leading
    ///    zeros), otherwise it is an IPv4 shorthand and refused.
    /// 4. Convert with IdnMapping (STD3 rules, unassigned refused), lower-case, then require ASCII labels of 1 to 63 characters from [a-z0-9-] that do not start or end with a hyphen,
    ///    and at least two labels unless a single label is allowed (or the name is localhost).
    /// </remarks>
    private static (string? Name, bool IsIp, string? Reason) ParseHost(string? text, bool allowSingleLabel, bool localhostAllowed)
    {
        if (string.IsNullOrEmpty(text) || text.Length > MaxHostLength)
        {
            return (null, false, HostInvalid);
        }

        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c) || IsBidiOrZeroWidth(c) || Array.IndexOf(ForbiddenHostCharacters, c) >= 0)
            {
                return (null, false, HostInvalid);
            }
        }

        if (text.Contains(':'))
        {
            if (!IPAddress.TryParse(text, out var v6) || v6.AddressFamily != AddressFamily.InterNetworkV6 || v6.ScopeId != 0)
            {
                return (null, false, HostInvalid);
            }

            return (v6.IsIPv4MappedToIPv6 ? v6.MapToIPv4().ToString() : v6.ToString(), true, null);
        }

        var name = text;
        if (name.EndsWith('.'))
        {
            name = name[..^1];
            if (name.Length == 0 || name.EndsWith('.'))
            {
                return (null, false, HostInvalid);
            }
        }

        var lastLabel = name[(name.LastIndexOf('.') + 1)..];
        if (lastLabel.Length > 0 && (lastLabel.All(char.IsAsciiDigit) || lastLabel.StartsWith("0x", StringComparison.OrdinalIgnoreCase)))
        {
            return IsCanonicalIPv4(name) ? (name, true, null) : (null, false, HostIpShorthand);
        }

        string ascii;
        try
        {
            ascii = new IdnMapping { UseStd3AsciiRules = true, AllowUnassigned = false }.GetAscii(name).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return (null, false, HostIdnaFailed);
        }

        if (ascii.Length is 0 or > MaxHostLength)
        {
            return (null, false, HostIdnaFailed);
        }

        var labels = ascii.Split('.');
        foreach (var label in labels)
        {
            if (label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-' || !label.All(ch => ch is >= 'a' and <= 'z' or >= '0' and <= '9' or '-'))
            {
                return (null, false, HostInvalid);
            }
        }

        if (labels.Length < 2 && !allowSingleLabel && !(localhostAllowed && ascii == "localhost"))
        {
            return (null, false, HostInvalid);
        }

        return (ascii, false, null);
    }

    /// <summary>True for four decimal octets 0 to 255 with no leading zeros.</summary>
    /// <param name="text">The text.</param>
    /// <returns>True when a canonical dotted quad.</returns>
    private static bool IsCanonicalIPv4(string text)
    {
        var parts = text.Split('.');
        if (parts.Length != 4)
        {
            return false;
        }

        foreach (var part in parts)
        {
            if (part.Length is 0 or > 3 || !part.All(char.IsAsciiDigit) || (part.Length > 1 && part[0] == '0')
                || int.Parse(part, NumberStyles.None, CultureInfo.InvariantCulture) > 255)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>True for bidirectional control characters and zero-width characters.</summary>
    /// <param name="c">The character.</param>
    /// <returns>True when it must never appear in a host.</returns>
    private static bool IsBidiOrZeroWidth(char c) =>
        c is '​' or '‌' or '‍' or '‎' or '‏' or '⁠' or '﻿'
        || c is >= '‪' and <= '‮'
        || c is >= '⁦' and <= '⁩';

    /// <summary>Builds a failed result.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="code">The reason code.</param>
    /// <returns>The failure.</returns>
    private static HostParseResult<T> Fail<T>(string code) where T : class => new(null, code);
}
