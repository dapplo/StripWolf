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
/// Sends the Komga API requests of <see cref="KomgaApiService"/> to the StripWolf API; only used for a server stored as a
/// StripWolf Server (<see cref="Models.ServerType.StripWolf"/>).
/// <para>
/// StripWolf Server keeps <c>/api/v1</c> and <c>/api/v2</c> strictly Komga compatible; everything StripWolf adds (thumbnail ids,
/// ComicInfo data, page types, the StripWolf roles and search conditions) is only served under <c>/api/stripwolf/v1</c>, which
/// mirrors every Komga endpoint: <c>/api/v1/X</c> and <c>/api/v2/X</c> are <c>/api/stripwolf/v1/X</c> there.
/// </para>
/// </summary>
internal sealed class StripWolfApiRouter : DelegatingHandler
{
    internal const string StripWolfApiPath = "api/stripwolf/v1/";
    private static readonly string[] KomgaApiPaths = ["api/v1/", "api/v2/"];

    private readonly string _basePath;

    /// <param name="basePath">The absolute path of the server's base address, ending with '/'</param>
    /// <param name="innerHandler">The handler that sends the requests</param>
    public StripWolfApiRouter(string basePath, HttpMessageHandler innerHandler) : base(innerHandler)
    {
        _basePath = basePath.EndsWith('/') ? basePath : basePath + "/";
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri;
        if (uri is { IsAbsoluteUri: true } && TryGetKomgaApiRest(uri.AbsolutePath, out var rest))
        {
            // Built as a string: the path and query are already escaped and must stay exactly as they are
            request.RequestUri = new Uri(uri.GetLeftPart(UriPartial.Authority) + _basePath + StripWolfApiPath + rest + uri.Query);
        }

        return base.SendAsync(request, cancellationToken);
    }

    /// <summary>
    /// The part after <c>api/v1/</c> or <c>api/v2/</c> of a path below the server's base address (still escaped).
    /// </summary>
    private bool TryGetKomgaApiRest(string absolutePath, out string rest)
    {
        if (absolutePath.StartsWith(_basePath, StringComparison.Ordinal))
        {
            var relative = absolutePath.AsSpan(_basePath.Length);
            foreach (var komgaApiPath in KomgaApiPaths)
            {
                if (relative.StartsWith(komgaApiPath, StringComparison.Ordinal))
                {
                    rest = relative[komgaApiPath.Length..].ToString();
                    return true;
                }
            }
        }

        rest = string.Empty;
        return false;
    }
}
