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

using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using StripWolf.Core.Data;
using StripWolf.Core.Models;
using StripWolf.Core.Models.Komga;
using StripWolf.Core.Models.StripWolfApi;
using BookDto = StripWolf.Server.Contracts.Komga.BookDto;
using ReadProgressDto = StripWolf.Server.Contracts.Komga.ReadProgressDto;
using SeriesDto = StripWolf.Server.Contracts.Komga.SeriesDto;

namespace StripWolf.Core.Services;

/// <summary>
/// The local catalogue of a StripWolf Server: a copy of every series and book the user can see, kept on the device so
/// browsing and searching need no request (fast with thousands of comics, and possible without a connection).
/// <list type="bullet">
/// <item>Filled once by a full pass of <c>GET api/stripwolf/v1/sync</c> (pages of whole series and books, resumed where
/// it stopped when the connection is lost), then kept current with <c>GET sync?since=</c>, usually one small request.</item>
/// <item>Only a finished catalogue is used. When the server asks for a resync, the old catalogue stays in use until the new
/// full pass is done; rows that pass didn't deliver are removed then.</item>
/// <item>Only for servers stored as <see cref="ServerType.StripWolf"/>. Komga has no change log: Komga servers never get a
/// catalogue and are browsed live as before.</item>
/// </list>
/// Covers are not part of it: they are loaded for the visible cards by their <c>thumbnailId</c> (cached for good).
/// </summary>
public sealed class StripWolfCatalogueService
{
    /// <summary>
    /// Entities per page of the full pass: a few MB of JSON at most, written in one transaction
    /// </summary>
    internal const int FullPassPageLimit = 1000;

    /// <summary>
    /// Entities per page of changes (the server's default)
    /// </summary>
    internal const int ChangesPageLimit = 500;

    /// <summary>
    /// Pages read in one sync at most (a full pass of 200,000 entities); the rest follows at the next sync
    /// </summary>
    internal const int MaxPages = 200;

    /// <summary>
    /// How often a full pass may start over in one sync after the server asked for a resync during it
    /// </summary>
    private const int MaxRestarts = 2;

    private readonly DatabaseService _databaseService;
    private readonly ConcurrentDictionary<int, SemaphoreSlim> _serverLocks = new();

    public StripWolfCatalogueService(DatabaseService databaseService)
    {
        _databaseService = databaseService;
    }

    /// <summary>
    /// Raised (on a background thread) with the server id after a sync changed the catalogue of that server
    /// </summary>
    public event EventHandler<int>? CatalogueChanged;

    /// <summary>
    /// Whether a finished catalogue of this server (same address and account) is on the device
    /// </summary>
    public async Task<bool> IsAvailableAsync(KomgaServer server)
    {
        var state = await _databaseService.GetStripWolfCatalogueStateAsync(server.Id);
        return IsUsable(state, server);
    }

    private static bool IsUsable(StripWolfCatalogueState? state, KomgaServer server)
    {
        return server.Type == ServerType.StripWolf && state is { IsComplete: true } && string.Equals(state.ServerKey, KomgaSyncService.GetSyncServerKey(server), StringComparison.Ordinal);
    }

    /// <summary>
    /// Brings the catalogue of a server up to date: nothing for Komga (or a StripWolf Server without the sync feature),
    /// a full pass the first time, otherwise the changes since the last sync. A sync already running for the server is
    /// not started twice. Connection errors end the sync; what was stored so far is kept and continued next time.
    /// </summary>
    public async Task<StripWolfCatalogueSyncResult> SyncAsync(KomgaServer server, KomgaApiService komgaApiService, CancellationToken cancellationToken = default)
    {
        if (server.Type != ServerType.StripWolf)
        {
            return StripWolfCatalogueSyncResult.NotSupported;
        }

        CapabilitiesDto? capabilities;
        try
        {
            capabilities = await komgaApiService.GetStripWolfCapabilitiesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return StripWolfCatalogueSyncResult.Failed;
        }

        if (capabilities is null || !capabilities.HasFeature(StripWolfFeatures.Sync))
        {
            return StripWolfCatalogueSyncResult.NotSupported;
        }

        var serverLock = _serverLocks.GetOrAdd(server.Id, _ => new SemaphoreSlim(1, 1));
        if (!await serverLock.WaitAsync(0, cancellationToken))
        {
            return StripWolfCatalogueSyncResult.Busy;
        }

        var changed = false;
        try
        {
            var serverKey = KomgaSyncService.GetSyncServerKey(server);
            var state = await _databaseService.GetStripWolfCatalogueStateAsync(server.Id);
            if (state is not null && !string.Equals(state.ServerKey, serverKey, StringComparison.Ordinal))
            {
                // Another address or account: what the old one could see says nothing about this one
                await _databaseService.DeleteStripWolfCatalogueAsync(server.Id);
                state = null;
                changed = true;
            }

            state ??= new StripWolfCatalogueState { ServerId = server.Id, ServerKey = serverKey };
            var maxLimit = capabilities.Limits?.SyncMaxLimit is > 0 and var limit ? limit : FullPassPageLimit;

            changed |= await UpdateLibrariesAsync(state, komgaApiService);

            if (state.IsComplete && state.Continuation is null)
            {
                var (result, anyChange) = await ReadChangesAsync(state, komgaApiService, Math.Min(ChangesPageLimit, maxLimit), cancellationToken);
                changed |= anyChange;
                if (result != StripWolfCatalogueSyncResult.Resync)
                {
                    return result;
                }

                Logger.Info($"StripWolf Server '{server.Name}' asked for a resync of the catalogue");
                state.Continuation = null;
            }

            var fullPass = await RunFullPassAsync(state, komgaApiService, Math.Min(FullPassPageLimit, maxLimit), cancellationToken);
            if (fullPass != StripWolfCatalogueSyncResult.Updated)
            {
                return fullPass;
            }

            changed = true;
            // Changes made while the pass ran come with the cursor it started at (a resync asked for here waits for the next sync)
            await ReadChangesAsync(state, komgaApiService, Math.Min(ChangesPageLimit, maxLimit), cancellationToken);
            return StripWolfCatalogueSyncResult.Updated;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            Logger.Info($"StripWolf Server catalogue sync of '{server.Name}' stopped: {ex.Message}");
            return StripWolfCatalogueSyncResult.Failed;
        }
        finally
        {
            serverLock.Release();
            if (changed)
            {
                CatalogueChanged?.Invoke(this, server.Id);
            }
        }
    }

    private async Task<bool> UpdateLibrariesAsync(StripWolfCatalogueState state, KomgaApiService komgaApiService)
    {
        List<KomgaLibrary> libraries;
        try
        {
            libraries = await komgaApiService.GetLibrariesAsync();
        }
        catch (HttpRequestException ex)
        {
            Logger.Info($"The libraries for the catalogue could not be read: {ex.Message}");
            return false;
        }

        var json = JsonSerializer.Serialize(libraries, StripWolfJsonContext.Default.ListKomgaLibrary);
        if (string.Equals(json, state.LibrariesJson, StringComparison.Ordinal))
        {
            return false;
        }

        state.LibrariesJson = json;
        await _databaseService.SaveStripWolfCatalogueStateAsync(state);
        return true;
    }

    /// <summary>
    /// The changes since the stored cursor, applied page by page (each page with its cursor in one transaction)
    /// </summary>
    private async Task<(StripWolfCatalogueSyncResult Result, bool Changed)> ReadChangesAsync(
        StripWolfCatalogueState state, KomgaApiService komgaApiService, int limit, CancellationToken cancellationToken)
    {
        var changed = false;
        for (var page = 0; page < MaxPages; page++)
        {
            var response = await komgaApiService.GetSyncAsync(state.Cursor, null, limit, cancellationToken);
            if (response is null)
            {
                return (StripWolfCatalogueSyncResult.Failed, changed);
            }

            if (response.Resync)
            {
                return (StripWolfCatalogueSyncResult.Resync, changed);
            }

            changed |= HasContent(response);
            state.Cursor = response.Cursor;
            await ApplyPageAsync(state, response, removeOlderPasses: false);
            if (!response.HasMore)
            {
                break;
            }
        }

        return (changed ? StripWolfCatalogueSyncResult.Updated : StripWolfCatalogueSyncResult.Unchanged, changed);
    }

    /// <summary>
    /// A full pass, continued from the stored token when the last one was interrupted
    /// </summary>
    private async Task<StripWolfCatalogueSyncResult> RunFullPassAsync(
        StripWolfCatalogueState state, KomgaApiService komgaApiService, int limit, CancellationToken cancellationToken)
    {
        var restarts = 0;
        if (state.Continuation is null)
        {
            StartPass(state);
        }

        for (var page = 0; page < MaxPages; page++)
        {
            var response = state.Continuation is null
                ? await komgaApiService.GetSyncAsync(null, null, limit, cancellationToken)
                : await komgaApiService.GetSyncAsync(null, state.Continuation, limit, cancellationToken);
            if (response is null)
            {
                return StripWolfCatalogueSyncResult.Failed;
            }

            if (response.Resync)
            {
                // The change log was pruned during a very long pass: start it over
                if (++restarts > MaxRestarts)
                {
                    return StripWolfCatalogueSyncResult.Failed;
                }
                StartPass(state);
                continue;
            }

            if (state.Continuation is null)
            {
                state.PassCursor = response.Cursor;
            }

            if (!response.HasMore || string.IsNullOrEmpty(response.Continuation))
            {
                state.Continuation = null;
                state.Cursor = state.PassCursor;
                state.IsComplete = true;
                await ApplyPageAsync(state, response, removeOlderPasses: true);
                return StripWolfCatalogueSyncResult.Updated;
            }

            state.Continuation = response.Continuation;
            await ApplyPageAsync(state, response, removeOlderPasses: false);
        }

        // Very large catalogue: the pass continues at the next sync
        return StripWolfCatalogueSyncResult.Failed;
    }

    private static void StartPass(StripWolfCatalogueState state)
    {
        state.Generation++;
        state.Continuation = null;
        state.PassCursor = 0;
    }

    private static bool HasContent(SyncResponseDto response)
    {
        return response.Series is { Count: > 0 } || response.Books is { Count: > 0 } || response.ReadProgress is { Count: > 0 } ||
               response.Deleted is { } deleted && (deleted.Series is { Count: > 0 } || deleted.Books is { Count: > 0 } || deleted.ReadProgress is { Count: > 0 });
    }

    private async Task ApplyPageAsync(StripWolfCatalogueState state, SyncResponseDto response, bool removeOlderPasses)
    {
        var series = new List<StripWolfCatalogueItem>();
        foreach (var entry in response.Series ?? [])
        {
            if (!string.IsNullOrEmpty(entry.Id))
            {
                series.Add(ToItem(entry));
            }
        }

        var books = new Dictionary<string, BookDto>(StringComparer.Ordinal);
        foreach (var book in response.Books ?? [])
        {
            if (!string.IsNullOrEmpty(book.Id))
            {
                books[book.Id] = book;
            }
        }

        // Read progress changes update the stored book (a book that changed too already carries its progress)
        var progressChanges = new List<(string BookId, ReadProgressDto? Progress)>();
        foreach (var entry in response.ReadProgress ?? [])
        {
            if (!string.IsNullOrEmpty(entry.BookId) && !books.ContainsKey(entry.BookId))
            {
                progressChanges.Add((entry.BookId, entry.Progress));
            }
        }

        foreach (var bookId in response.Deleted?.ReadProgress ?? [])
        {
            if (!string.IsNullOrEmpty(bookId))
            {
                if (books.TryGetValue(bookId, out var changedBook))
                {
                    books[bookId] = changedBook with { ReadProgress = null };
                }
                else
                {
                    progressChanges.Add((bookId, null));
                }
            }
        }

        foreach (var (bookId, progress) in progressChanges)
        {
            var json = await _databaseService.GetStripWolfCatalogueBookAsync(state.ServerId, bookId);
            var stored = json is null ? null : Deserialize(json, CatalogueJsonContext.Default.BookDto);
            if (stored is null)
            {
                continue;
            }

            books[bookId] = stored with { ReadProgress = progress };
        }

        await _databaseService.ApplyStripWolfCatalogueAsync(
            state,
            series,
            books.Values.Select(ToItem).ToList(),
            (response.Deleted?.Series ?? []).Where(id => !string.IsNullOrEmpty(id)).ToList(),
            (response.Deleted?.Books ?? []).Where(id => !string.IsNullOrEmpty(id)).ToList(),
            removeOlderPasses);
    }

    internal static StripWolfCatalogueItem ToItem(SeriesDto series)
    {
        var title = FirstNonEmpty(series.Metadata?.Title, series.Name);
        var sortTitle = FirstNonEmpty(series.Metadata?.TitleSort, title);
        var searchText = new StringBuilder(title).Append(' ').Append(sortTitle).Append(' ').Append(series.Name);
        foreach (var alternateTitle in series.Metadata?.AlternateTitles ?? [])
        {
            searchText.Append(' ').Append(alternateTitle.Title);
        }

        return new StripWolfCatalogueItem(
            series.Id,
            string.Empty,
            series.LibraryId,
            Fold(title),
            Fold(sortTitle),
            0,
            Fold(searchText.ToString()),
            series.Deleted,
            false,
            0,
            series.Created.Ticks,
            series.LastModified.Ticks,
            JsonSerializer.Serialize(series, CatalogueJsonContext.Default.SeriesDto));
    }

    internal static StripWolfCatalogueItem ToItem(BookDto book)
    {
        var title = FirstNonEmpty(book.Metadata?.Title, book.Name);
        var searchText = new StringBuilder(title).Append(' ').Append(book.Name).Append(' ').Append(book.SeriesTitle)
            .Append(' ').Append(book.Metadata?.Number).Append(' ').Append(book.Metadata?.Isbn);
        foreach (var author in book.Metadata?.Authors ?? [])
        {
            searchText.Append(' ').Append(author.Name);
        }

        var progress = book.ReadProgress;
        return new StripWolfCatalogueItem(
            book.Id,
            book.SeriesId,
            book.LibraryId,
            Fold(title),
            Fold(book.SeriesTitle),
            book.Metadata?.NumberSort ?? book.Number,
            Fold(searchText.ToString()),
            book.Deleted,
            progress is { Completed: false },
            progress is null ? 0 : (progress.ReadDate == default ? progress.LastModified : progress.ReadDate).ToUniversalTime().Ticks,
            book.Created.ToUniversalTime().Ticks,
            book.LastModified.ToUniversalTime().Ticks,
            JsonSerializer.Serialize(book, CatalogueJsonContext.Default.BookDto));
    }

    private static string FirstNonEmpty(string? first, string second)
    {
        return string.IsNullOrWhiteSpace(first) ? second : first;
    }

    /// <summary>
    /// Text for comparing and searching: lower case without accents ("Astérix" and "asterix" match), whitespace collapsed
    /// </summary>
    internal static string Fold(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        var lastWasSpace = true;
        foreach (var character in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(character);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
            {
                continue;
            }

            if (char.IsWhiteSpace(character))
            {
                if (!lastWasSpace)
                {
                    builder.Append(' ');
                    lastWasSpace = true;
                }
                continue;
            }

            builder.Append(char.ToLowerInvariant(character));
            lastWasSpace = false;
        }

        return builder.ToString().TrimEnd().Replace("ß", "ss", StringComparison.Ordinal);
    }

    #region Reading the catalogue

    /// <summary>
    /// The libraries as last read from the server, null when unknown
    /// </summary>
    public async Task<List<KomgaLibrary>?> GetLibrariesAsync(int serverId)
    {
        var state = await _databaseService.GetStripWolfCatalogueStateAsync(serverId);
        return string.IsNullOrEmpty(state?.LibrariesJson) ? null : Deserialize(state.LibrariesJson, StripWolfJsonContext.Default.ListKomgaLibrary);
    }

    /// <summary>
    /// A page of the series of a library (all libraries without <paramref name="libraryId"/>), sorted by sort title, filtered by the
    /// first letter of the title ("0-9" for digits) as the series list of the Servers tab does
    /// </summary>
    public async Task<KomgaPage<KomgaSeries>> GetSeriesAsync(int serverId, int page, int size, string? libraryId, string? searchPrefix)
    {
        size = Math.Max(1, size);
        var prefix = searchPrefix == "0-9" ? searchPrefix : Fold(searchPrefix);
        // One more than asked for tells whether this is the last page
        var rows = await _databaseService.GetStripWolfCatalogueSeriesPageAsync(serverId, libraryId, prefix, page * size, size + 1);
        var last = rows.Count <= size;
        return ToPage(rows.Take(size), CatalogueJsonContext.Default.SeriesDto, StripWolfServerMapper.ToSeries, page, size, last);
    }

    public async Task<KomgaSeries?> GetSeriesAsync(int serverId, string seriesId)
    {
        var json = await _databaseService.GetStripWolfCatalogueSeriesAsync(serverId, seriesId);
        return json is not null && Deserialize(json, CatalogueJsonContext.Default.SeriesDto) is { } series ? StripWolfServerMapper.ToSeries(series) : null;
    }

    public async Task<KomgaBook?> GetBookAsync(int serverId, string bookId)
    {
        var json = await _databaseService.GetStripWolfCatalogueBookAsync(serverId, bookId);
        return json is not null && Deserialize(json, CatalogueJsonContext.Default.BookDto) is { } book ? StripWolfServerMapper.ToBook(book) : null;
    }

    /// <summary>
    /// Every book of a series in one page, by number
    /// </summary>
    public async Task<KomgaPage<KomgaBook>> GetBooksForSeriesAsync(int serverId, string seriesId)
    {
        var rows = await _databaseService.GetStripWolfCatalogueBooksOfSeriesAsync(serverId, seriesId);
        return ToPage(rows, CatalogueJsonContext.Default.BookDto, StripWolfServerMapper.ToBook, 0, Math.Max(1, rows.Count), last: true);
    }

    /// <summary>
    /// Series whose titles (also sort and alternate titles) contain every word of the query
    /// </summary>
    public async Task<KomgaPage<KomgaSeries>> SearchSeriesAsync(int serverId, string query, int size)
    {
        var rows = await _databaseService.SearchStripWolfCatalogueAsync(serverId, books: false, SearchWords(query), Math.Max(1, size));
        return ToPage(rows, CatalogueJsonContext.Default.SeriesDto, StripWolfServerMapper.ToSeries, 0, size, last: true);
    }

    /// <summary>
    /// Books whose title, file name, series, number, ISBN or authors contain every word of the query
    /// </summary>
    public async Task<KomgaPage<KomgaBook>> SearchBooksAsync(int serverId, string query, int size)
    {
        var rows = await _databaseService.SearchStripWolfCatalogueAsync(serverId, books: true, SearchWords(query), Math.Max(1, size));
        return ToPage(rows, CatalogueJsonContext.Default.BookDto, StripWolfServerMapper.ToBook, 0, size, last: true);
    }

    public async Task<KomgaPage<KomgaBook>> GetBooksInProgressAsync(int serverId, int size)
    {
        var rows = await _databaseService.GetStripWolfCatalogueBooksInProgressAsync(serverId, Math.Max(1, size));
        return ToPage(rows, CatalogueJsonContext.Default.BookDto, StripWolfServerMapper.ToBook, 0, size, last: true);
    }

    public async Task<KomgaPage<KomgaBook>> GetBooksLatestAsync(int serverId, int size)
    {
        var rows = await _databaseService.GetStripWolfCatalogueLatestAsync(serverId, books: true, Math.Max(1, size));
        return ToPage(rows, CatalogueJsonContext.Default.BookDto, StripWolfServerMapper.ToBook, 0, size, last: true);
    }

    public async Task<KomgaPage<KomgaSeries>> GetSeriesLatestAsync(int serverId, int size)
    {
        var rows = await _databaseService.GetStripWolfCatalogueLatestAsync(serverId, books: false, Math.Max(1, size));
        return ToPage(rows, CatalogueJsonContext.Default.SeriesDto, StripWolfServerMapper.ToSeries, 0, size, last: true);
    }

    internal static List<string> SearchWords(string query)
    {
        return Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).Take(8).ToList();
    }

    private static KomgaPage<T> ToPage<TStored, T>(
        IEnumerable<string> rows, System.Text.Json.Serialization.Metadata.JsonTypeInfo<TStored> typeInfo, Func<TStored, T> map, int page, int size, bool last)
        where TStored : class
    {
        var content = new List<T>();
        foreach (var json in rows)
        {
            if (Deserialize(json, typeInfo) is { } item)
            {
                content.Add(map(item));
            }
        }

        return new KomgaPage<T>
        {
            Content = content,
            Number = page,
            Size = size,
            NumberOfElements = content.Count,
            First = page == 0,
            Last = last,
            Empty = content.Count == 0
        };
    }

    private static T? Deserialize<T>(string json, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize(json, typeInfo);
        }
        catch (JsonException ex)
        {
            Logger.Warning($"A catalogue entry could not be read: {ex.Message}");
            return null;
        }
    }

    #endregion
}

/// <summary>
/// What <see cref="StripWolfCatalogueService.SyncAsync"/> did
/// </summary>
public enum StripWolfCatalogueSyncResult
{
    /// <summary>Komga, or a StripWolf Server without the sync feature: there is no catalogue</summary>
    NotSupported,

    /// <summary>A sync of this server is already running</summary>
    Busy,

    /// <summary>Nothing changed since the last sync</summary>
    Unchanged,

    /// <summary>The catalogue was filled or changed</summary>
    Updated,

    /// <summary>The server asked for a resync (internal: a full pass follows)</summary>
    Resync,

    /// <summary>The connection was lost or the server refused the sync; what was stored so far is kept</summary>
    Failed
}
