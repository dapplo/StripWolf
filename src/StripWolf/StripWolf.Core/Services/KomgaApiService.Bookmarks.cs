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
using System.Net.Http.Headers;
using System.Text.Json;
using StripWolf.Core.Data;

namespace StripWolf.Core.Services;

/// <summary>
/// The user's own bookmarks on pages on a StripWolf Server (feature <see cref="StripWolfFeatures.PageBookmarks"/>,
/// docs/stripwolf-api.md of StripWolf Server, "Page bookmarks"). Pages are 1-based there.
/// </summary>
public partial class KomgaApiService
{
    private const string BookmarksPath = "api/stripwolf/v1/bookmarks";

    /// <summary>Books per request of <see cref="GetAllPageBookmarksAsync"/></summary>
    private const int BookmarkedBooksPageSize = 200;

    /// <summary>Whether the server keeps page bookmarks; false for Komga and an older StripWolf Server</summary>
    public async Task<bool> SupportsPageBookmarksAsync(CancellationToken cancellationToken = default) =>
        await GetStripWolfCapabilitiesAsync(cancellationToken) is { } capabilities && capabilities.HasFeature(StripWolfFeatures.PageBookmarks);

    /// <summary><c>GET books/{id}/bookmarks</c>: the bookmarks of one book. Connection errors and refusals are thrown.</summary>
    /// <returns>Null when the server has no such book</returns>
    public async Task<IReadOnlyList<PageBookmarkDto>?> GetPageBookmarksAsync(string bookId, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        using var response = await _httpClient!.GetAsync($"api/stripwolf/v1/books/{Uri.EscapeDataString(bookId)}/bookmarks", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonSerializer.DeserializeAsync(stream, ContractsJson.Default.ListPageBookmarkDto, cancellationToken) ?? [];
    }

    /// <summary><c>GET bookmarks</c>: every book with bookmarks. Connection errors and refusals are thrown.</summary>
    /// <returns>The bookmarks by book id</returns>
    public async Task<Dictionary<string, IReadOnlyList<PageBookmarkDto>>> GetAllPageBookmarksAsync(CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        var bookmarks = new Dictionary<string, IReadOnlyList<PageBookmarkDto>>(StringComparer.Ordinal);
        for (var number = 0; ; number++)
        {
            using var response = await _httpClient!.GetAsync($"{BookmarksPath}?page={number}&size={BookmarkedBooksPageSize}", HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var page = await JsonSerializer.DeserializeAsync(stream, ContractsJson.Default.KomgaPageBookmarkedBookDto, cancellationToken);
            foreach (var entry in page?.Content ?? [])
            {
                bookmarks[entry.Book.Id] = entry.Bookmarks;
            }

            if (page is null || page.Last || page.Content.Count == 0)
            {
                return bookmarks;
            }
        }
    }

    /// <summary>
    /// <c>PUT bookmarks</c>: changes made on this device, at most <see cref="PageBookmarkLimits.BatchMaxItems"/>. Connection errors and
    /// refusals are thrown.
    /// </summary>
    /// <returns>One result per change, in the same order</returns>
    public async Task<IReadOnlyList<PageBookmarkBatchResultDto>> PutPageBookmarksAsync(IReadOnlyList<PageBookmarkBatchItemDto> items, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        using var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(new PageBookmarkBatchRequestDto(items), StripWolfJsonContext.Default.PageBookmarkBatchRequestDto));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var response = await _httpClient!.PutAsync(BookmarksPath, content, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var results = (await JsonSerializer.DeserializeAsync(stream, ContractsJson.Default.PageBookmarkBatchResponseDto, cancellationToken))?.Results;
        return results?.Count == items.Count ? results : throw new JsonException("The server answered the bookmarks with the wrong number of results");
    }
}
