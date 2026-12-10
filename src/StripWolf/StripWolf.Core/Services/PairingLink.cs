// StripWolf - an open source comic book reader
// Copyright (C) 2026 Dapplo - Robin Krom
//
// For more information see: https://github.com/dapplo/StripWolf
// The StripWolf project is hosted on GitHub https://github.com/dapplo/StripWolf
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using System.Diagnostics.CodeAnalysis;

namespace StripWolf.Core.Services;

/// <summary>
/// The rules of StripWolf Server for pairing addresses and codes (docs/stripwolf-api.md, "Pairing"), ported from the
/// server's <c>PairingAddress</c>: everything that comes from a pairing link or is typed for a pairing goes through here.
/// </summary>
public static class PairingRules
{
    /// <summary>
    /// Longest accepted base URL
    /// </summary>
    public const int MaxBaseUrlLength = 512;

    /// <summary>
    /// The 32 characters of short codes: digits and capitals without 0, 1, I and O
    /// </summary>
    public const string ShortCodeAlphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    /// <summary>
    /// Characters of a short code
    /// </summary>
    public const int ShortCodeLength = 8;

    /// <summary>
    /// Characters of the long code in the QR code (256 bits as base64url without padding)
    /// </summary>
    public const int LongCodeLength = 43;

    /// <summary>
    /// Checks a server base URL like the server does: absolute http or https, a host, no user name or password, no query
    /// or fragment, at most <see cref="MaxBaseUrlLength"/> characters. Gives it without a trailing slash (a path such as
    /// <c>/comics</c> is kept). Control characters and white space inside the address are refused as well.
    /// </summary>
    public static bool TryNormalizeBaseUrl(string? input, [NotNullWhen(true)] out string? normalized)
    {
        normalized = null;
        var text = input?.Trim() ?? string.Empty;
        if (text.Length is 0 or > MaxBaseUrlLength)
        {
            return false;
        }

        foreach (var character in text)
        {
            if (char.IsControl(character) || char.IsWhiteSpace(character) || character == '\\')
            {
                return false;
            }
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || uri.Host.Length == 0)
        {
            return false;
        }

        if (uri.UserInfo.Length > 0 || text.Contains('@', StringComparison.Ordinal))
        {
            return false;
        }

        if (text.Contains('?', StringComparison.Ordinal) || text.Contains('#', StringComparison.Ordinal))
        {
            return false;
        }

        normalized = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        return normalized.Length <= MaxBaseUrlLength;
    }

    /// <summary>
    /// Checks a pairing code: the long code of the QR code (43 characters of base64url, taken as it is) or a short code
    /// (8 characters of <see cref="ShortCodeAlphabet"/>; case, spaces and dashes don't matter, it is given as upper case
    /// without separators).
    /// </summary>
    public static bool TryNormalizeCode(string? input, [NotNullWhen(true)] out string? code)
    {
        code = null;
        var text = input?.Trim() ?? string.Empty;
        if (text.Length == LongCodeLength && text.All(IsBase64UrlCharacter))
        {
            code = text;
            return true;
        }

        // A short code as typed: "gvk8 y68r", "GVK8-Y68R". Anything longer than a generously separated short code is no code.
        if (text.Length is 0 or > 2 * ShortCodeLength)
        {
            return false;
        }

        var shortCode = new System.Text.StringBuilder(ShortCodeLength);
        foreach (var character in text)
        {
            if (character is ' ' or '-')
            {
                continue;
            }

            var upper = char.ToUpperInvariant(character);
            if (!ShortCodeAlphabet.Contains(upper, StringComparison.Ordinal) || shortCode.Length == ShortCodeLength)
            {
                return false;
            }
            shortCode.Append(upper);
        }

        if (shortCode.Length != ShortCodeLength)
        {
            return false;
        }

        code = shortCode.ToString();
        return true;
    }

    /// <summary>
    /// True for an http (not https) address: the pairing code and the API key would travel unencrypted.
    /// </summary>
    public static bool IsPlainHttp(string baseUrl)
    {
        return Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp;
    }

    /// <summary>
    /// The host (and port, when it is not the default one) of a base URL, for showing it prominently.
    /// </summary>
    public static string GetDisplayHost(string baseUrl)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri))
        {
            return baseUrl;
        }

        // IdnHost: a homograph (e.g. a Cyrillic "а" in a Latin name) shows up as xn--..., not as the name it imitates
        var host = uri.HostNameType == UriHostNameType.Dns ? uri.IdnHost : uri.Host;
        return uri.IsDefaultPort ? host : $"{host}:{uri.Port}";
    }

    /// <summary>
    /// Whether two base URLs name the same server (normalized, scheme and host are case insensitive).
    /// </summary>
    public static bool IsSameBaseUrl(string? first, string? second)
    {
        if (!TryNormalizeBaseUrl(first, out var normalizedFirst) || !TryNormalizeBaseUrl(second, out var normalizedSecond))
        {
            return false;
        }

        return string.Equals(normalizedFirst, normalizedSecond, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsBase64UrlCharacter(char character)
    {
        return character is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_';
    }
}

/// <summary>
/// A pairing link from a StripWolf Server QR code: <c>stripwolf://pair?url=&lt;percent-encoded base url&gt;&amp;code=&lt;code&gt;</c>.
/// The link is untrusted input (anyone can make a QR code or a web page with such a link): it is parsed strictly, and the
/// app never connects without the user confirming the server address first.
/// </summary>
/// <param name="BaseUrl">The normalized server address</param>
/// <param name="Code">The normalized pairing code</param>
public sealed record PairingLink(string BaseUrl, string Code)
{
    /// <summary>
    /// The URI scheme of StripWolf links
    /// </summary>
    public const string Scheme = "stripwolf";

    /// <summary>
    /// Longest accepted link: the longest base URL, percent-encoded (3 characters each), plus the code and the rest
    /// </summary>
    public const int MaxLength = 2048;

    /// <summary>
    /// True when the text looks like a StripWolf link (<c>stripwolf:...</c>), valid or not. Used to keep such links away from
    /// the file handling.
    /// </summary>
    public static bool IsStripWolfUri(string? text)
    {
        return text is not null && text.TrimStart().StartsWith(Scheme + ":", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Parses a pairing link. Only <c>stripwolf://pair</c> with exactly the parameters <c>url</c> and <c>code</c> (each once,
    /// both valid) is accepted: no user info, port, path, fragment, other parameters, control characters or white space.
    /// </summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out PairingLink? link)
    {
        link = null;
        if (string.IsNullOrEmpty(text) || text.Length > MaxLength)
        {
            return false;
        }

        foreach (var character in text)
        {
            if (char.IsControl(character) || char.IsWhiteSpace(character) || character > '~')
            {
                return false;
            }
        }

        // Parsed by hand: System.Uri accepts (and silently repairs) more than a pairing link may contain
        const string prefix = Scheme + "://pair";
        if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var rest = text[prefix.Length..];
        if (rest.StartsWith('/'))
        {
            // stripwolf://pair/?url=... (some scanners add the slash)
            rest = rest[1..];
        }

        if (!rest.StartsWith('?') || rest.Contains('#', StringComparison.Ordinal))
        {
            return false;
        }

        string? url = null;
        string? code = null;
        foreach (var parameter in rest[1..].Split('&'))
        {
            var separator = parameter.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0)
            {
                return false;
            }

            var name = parameter[..separator];
            string value;
            try
            {
                value = Uri.UnescapeDataString(parameter[(separator + 1)..]);
            }
            catch (Exception)
            {
                return false;
            }

            // Decoded white space or control characters (%0A, %20...): the server never writes them
            if (value.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)))
            {
                return false;
            }

            switch (name)
            {
                case "url" when url is null:
                    url = value;
                    break;
                case "code" when code is null:
                    code = value;
                    break;
                default:
                    // An unknown or repeated parameter
                    return false;
            }
        }

        if (!PairingRules.TryNormalizeBaseUrl(url, out var baseUrl) || !PairingRules.TryNormalizeCode(code, out var normalizedCode))
        {
            return false;
        }

        link = new PairingLink(baseUrl, normalizedCode);
        return true;
    }

    /// <summary>
    /// Never shows the code (it is a secret until it is redeemed)
    /// </summary>
    public override string ToString() => $"PairingLink {{ BaseUrl = {BaseUrl} }}";
}
