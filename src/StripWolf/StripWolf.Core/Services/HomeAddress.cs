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

namespace StripWolf.Core.Services;

/// <summary>
/// The address of a StripWolf Server in the home network, as a person types it
/// </summary>
public static class HomeAddress
{
    /// <summary>
    /// The port StripWolf Server listens on when nothing else is configured
    /// </summary>
    private const int DefaultPort = 25600;
    private const string UnknownScheme = "home://";

    /// <summary>
    /// Reads <c>192.168.1.20:8342</c>, <c>nas</c> or <c>http://nas:8342</c> as the https address the app uses: the server
    /// answers TLS on its plain HTTP port too, and the app sends its API key over nothing else (see <see cref="HomeAddressHandler"/>).
    /// </summary>
    public static bool TryNormalize(string? input, out string address)
    {
        address = string.Empty;
        var text = input?.Trim() ?? string.Empty;
        // Without a scheme it gets one that has no default port, so a port that was typed can be told from none
        if (!Uri.TryCreate(text.Contains("://", StringComparison.Ordinal) ? text : UnknownScheme + text, UriKind.Absolute, out var typed)
            || (typed.Scheme != Uri.UriSchemeHttp && typed.Scheme != Uri.UriSchemeHttps && !typed.AbsoluteUri.StartsWith(UnknownScheme, StringComparison.Ordinal))
            || typed.Host.Length == 0 || typed.UserInfo.Length > 0 || typed.Query.Length > 0 || typed.Fragment.Length > 0)
        {
            return false;
        }

        var port = typed.Port >= 0 ? typed.Port : DefaultPort;
        return PairingAddress.TryNormalize($"https://{typed.Host}:{port}{typed.AbsolutePath}", out address, out _);
    }
}
