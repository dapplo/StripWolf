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

using System.Net;
using System.Text.Json;

namespace StripWolf.Core.Services;

public partial class KomgaApiService
{
    /// <summary>
    /// <c>GET api/stripwolf/v1/books/{id}/pages</c> (StripWolf Server): every page with its pixel size, bytes and image type, as the
    /// server analyzed the book. Null when the server refused or has not analyzed the book yet. Connection errors are thrown.
    /// </summary>
    public async Task<IReadOnlyList<StripWolf.Server.Contracts.Komga.PageDto>?> GetStripWolfPagesAsync(string bookId, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        using var response = await _httpClient!.GetAsync($"{StripWolfApiRouter.StripWolfApiPath}books/{Uri.EscapeDataString(bookId)}/pages",
            HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync(stream, StripWolf.Server.Contracts.Json.KomgaJsonContext.Default.ListPageDto, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// <c>GET api/stripwolf/v1/books/{id}/file-state</c> (StripWolf Server): where the book's file lives and what the caller may do with it,
    /// such as replacing it with an upload (<see cref="BookFileStateDto.CanReplace"/>). Null when the server refused or does not know
    /// the book. Connection errors are thrown.
    /// </summary>
    public async Task<BookFileStateDto?> GetBookFileStateAsync(string bookId, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        using var response = await _httpClient!.GetAsync($"{StripWolfApiRouter.StripWolfApiPath}books/{Uri.EscapeDataString(bookId)}/file-state",
            HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync(stream, ContractsJson.Default.BookFileStateDto, cancellationToken).ConfigureAwait(false);
    }
}
