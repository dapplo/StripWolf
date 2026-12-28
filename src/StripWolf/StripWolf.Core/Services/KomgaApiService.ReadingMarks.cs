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
using System.Text.Json.Serialization.Metadata;
using StripWolf.Core.Data;
using StripWolf.Core.Models.Komga;

namespace StripWolf.Core.Services;

/// <summary>
/// What the user wants to read, the series they set aside and their reading history on a StripWolf Server (docs/stripwolf-api.md of
/// StripWolf Server, "Want to read and set aside" and "Reading history"). Connection errors and refusals are thrown.
/// </summary>
public partial class KomgaApiService
{
    private const string ReadingMarksPath = "api/stripwolf/v1/reading-marks";
    private const string ReadingHistoryPath = "api/stripwolf/v1/reading-history";

    /// <summary>Whether the server keeps the marks; false for Komga and an older StripWolf Server</summary>
    public async Task<bool> SupportsReadingMarksAsync(CancellationToken cancellationToken = default) =>
        await GetStripWolfCapabilitiesAsync(cancellationToken) is { } capabilities && capabilities.HasFeature(StripWolfFeatures.ReadingMarks);

    /// <summary>Whether the server keeps a reading history; false for Komga and an older StripWolf Server</summary>
    public async Task<bool> SupportsReadingHistoryAsync(CancellationToken cancellationToken = default) =>
        await GetStripWolfCapabilitiesAsync(cancellationToken) is { } capabilities && capabilities.HasFeature(StripWolfFeatures.ReadingHistory);

    /// <summary><c>GET reading-marks</c>: the marks the user has now</summary>
    public async Task<IReadOnlyList<ReadingMarkDto>> GetReadingMarksAsync(CancellationToken cancellationToken = default) =>
        await GetJsonAsync(ReadingMarksPath, ContractsJson.Default.ListReadingMarkDto, cancellationToken) ?? [];

    /// <summary><c>PUT reading-marks</c>: changes made on this device, at most <see cref="ReadingMarks.BatchMaxItems"/></summary>
    public async Task PutReadingMarksAsync(IReadOnlyList<ReadingMarkBatchItemDto> items, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        using var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(new ReadingMarkBatchRequestDto(items), ContractsJson.Default.ReadingMarkBatchRequestDto));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var response = await _httpClient!.PutAsync(ReadingMarksPath, content, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    /// <summary><c>GET books/keep-reading</c>: the books in progress without the series the user set aside</summary>
    public async Task<KomgaPage<KomgaBook>> GetBooksKeepReadingAsync(int size, CancellationToken cancellationToken = default) =>
        await GetJsonAsync($"api/stripwolf/v1/books/keep-reading?page=0&size={size}", StripWolfJsonContext.Default.KomgaPageKomgaBook, cancellationToken) ?? new KomgaPage<KomgaBook>();

    /// <summary><c>GET want-to-read</c>: the books and series the user wants to read, the one marked last first</summary>
    public async Task<(IReadOnlyList<KomgaSeries> Series, IReadOnlyList<KomgaBook> Books)> GetWantToReadAsync(int size, CancellationToken cancellationToken = default)
    {
        var entries = (await GetJsonAsync($"api/stripwolf/v1/want-to-read?page=0&size={size}", ContractsJson.Default.KomgaPageWantToReadDto, cancellationToken))?.Content ?? [];
        return ([.. entries.Where(entry => entry.Series is not null).Select(entry => StripWolfServerMapper.ToSeries(entry.Series!))],
            [.. entries.Where(entry => entry.Book is not null).Select(entry => StripWolfServerMapper.ToBook(entry.Book!))]);
    }

    /// <summary><c>GET reading-history</c>: the newest entries</summary>
    /// <returns>The entries and how many there are in all</returns>
    public async Task<(IReadOnlyList<ReadingHistoryDto> Entries, long Total)> GetReadingHistoryAsync(int size, CancellationToken cancellationToken = default)
    {
        var page = await GetJsonAsync($"{ReadingHistoryPath}?page=0&size={size}", ContractsJson.Default.KomgaPageReadingHistoryDto, cancellationToken);
        return page is null ? ([], 0) : (page.Content, page.TotalElements);
    }

    /// <summary><c>DELETE reading-history</c>: one entry, or all of them with <paramref name="id"/> null</summary>
    public async Task DeleteReadingHistoryAsync(string? id, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        using var response = await _httpClient!.DeleteAsync(id is null ? ReadingHistoryPath : $"{ReadingHistoryPath}/{Uri.EscapeDataString(id)}", cancellationToken);
        if (response.StatusCode != HttpStatusCode.NotFound)
        {
            response.EnsureSuccessStatusCode();
        }
    }

    private async Task<T?> GetJsonAsync<T>(string path, JsonTypeInfo<T> type, CancellationToken cancellationToken)
    {
        EnsureConfigured();
        using var response = await _httpClient!.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonSerializer.DeserializeAsync(stream, type, cancellationToken);
    }
}
