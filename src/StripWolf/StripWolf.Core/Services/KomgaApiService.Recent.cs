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

using System.Net.Http.Headers;
using System.Text.Json;
using StripWolf.Core.Data;
using StripWolf.Core.Models.Komga;

namespace StripWolf.Core.Services;

/// <summary>
/// The recent lists of a StripWolf Server (feature <see cref="StripWolfFeatures.RecentLists"/>, docs/stripwolf-api.md of StripWolf
/// Server, "Recent lists"): what was added since the user last marked it as seen, newest first
/// </summary>
public partial class KomgaApiService
{
    private const string RecentPath = "api/stripwolf/v1/recent";

    /// <summary>Whether the server keeps recent lists per user; false for Komga and an older StripWolf Server</summary>
    public async Task<bool> SupportsRecentListsAsync(CancellationToken cancellationToken = default) =>
        await GetStripWolfCapabilitiesAsync(cancellationToken) is { } capabilities && capabilities.HasFeature(StripWolfFeatures.RecentLists);

    /// <summary>
    /// <c>GET api/stripwolf/v1/recent</c>: from when on the lists show books and series. Ask for it before loading the lists: its
    /// <see cref="RecentStateDto.Now"/> is what <see cref="SetRecentSeenAsync"/> takes. Connection errors and refusals are thrown.
    /// </summary>
    public async Task<RecentStateDto> GetRecentStateAsync(CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        using var response = await _httpClient!.GetAsync(RecentPath, cancellationToken);
        return await ReadRecentStateAsync(response, cancellationToken);
    }

    /// <summary>
    /// <c>PUT api/stripwolf/v1/recent/seen</c>: the user has seen what came up to <paramref name="until"/>, on every device; an earlier
    /// time than before takes a mark back, null (<c>DELETE</c>) takes back the first one. Connection errors and refusals are thrown.
    /// </summary>
    /// <returns>The state from now on</returns>
    public async Task<RecentStateDto> SetRecentSeenAsync(DateTimeOffset? until, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        using var request = new HttpRequestMessage(until is null ? HttpMethod.Delete : HttpMethod.Put, RecentPath + "/seen");
        if (until is { } moment)
        {
            request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(new RecentSeenDto(moment), ContractsJson.Default.RecentSeenDto));
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        using var response = await _httpClient!.SendAsync(request, cancellationToken);
        return await ReadRecentStateAsync(response, cancellationToken);
    }

    /// <summary><c>GET api/stripwolf/v1/books/new</c>: the books added since the user's mark, newest first. Errors are thrown.</summary>
    public async Task<KomgaPage<KomgaBook>> GetNewBooksAsync(int page, int size, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        using var response = await _httpClient!.GetAsync($"api/stripwolf/v1/books/new?page={page}&size={size}", HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonSerializer.DeserializeAsync(stream, StripWolfJsonContext.Default.KomgaPageKomgaBook, cancellationToken) ?? new KomgaPage<KomgaBook>();
    }

    /// <summary><c>GET api/stripwolf/v1/series/new</c>: the series added since the user's mark, newest first. Errors are thrown.</summary>
    public async Task<KomgaPage<KomgaSeries>> GetNewSeriesAsync(int page, int size, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        using var response = await _httpClient!.GetAsync($"api/stripwolf/v1/series/new?page={page}&size={size}", HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonSerializer.DeserializeAsync(stream, StripWolfJsonContext.Default.KomgaPageKomgaSeries, cancellationToken) ?? new KomgaPage<KomgaSeries>();
    }

    private static async Task<RecentStateDto> ReadRecentStateAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonSerializer.DeserializeAsync(stream, ContractsJson.Default.RecentStateDto, cancellationToken)
               ?? throw new JsonException("The server sent no recent state");
    }
}
