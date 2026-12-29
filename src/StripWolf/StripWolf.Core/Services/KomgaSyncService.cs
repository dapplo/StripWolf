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

using StripWolf.Core.Data;
using StripWolf.Core.Models;
using StripWolf.Core.Models.Komga;

namespace StripWolf.Core.Services;

/// <summary>
/// What the reader shows changed: the ids of the comics before and after (null: the reader was, or is now, closed)
/// </summary>
public sealed record ReaderComicChange(int? PreviousComicId, int? ComicId);

/// <summary>
/// Service for synchronizing reading progress with Komga
/// </summary>
public class KomgaSyncService
{
    private readonly LibraryService _libraryService;
    private readonly KomgaApiServiceFactory _komgaApiServiceFactory;
    private readonly SettingsService _settingsService;
    private readonly DatabaseService _databaseService;
    private readonly PageBookmarkService _pageBookmarkService;
    private readonly ReadingMarkService _readingMarkService;
    private readonly SemaphoreSlim _syncAllSemaphore = new(1, 1);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, SemaphoreSlim> _comicSemaphores = new();

    /// <summary>
    /// A full sync lists the books of all series with downloaded Komga comics (a few requests, one per comic on servers
    /// older than Komga 1.19). It is requested on every return to the app and by the library maintenance; within this
    /// interval after the last one those requests are skipped.
    /// </summary>
    internal static readonly TimeSpan SyncAllMinimumInterval = TimeSpan.FromMinutes(15);

    /// <summary>
    /// After the connection came back the books are listed again (see <see cref="SyncAfterReconnectAsync"/>), unless the
    /// last full sync was less than this ago: a connection which drops and returns repeatedly doesn't list them each time.
    /// </summary>
    internal static readonly TimeSpan ReconnectSyncMinimumInterval = TimeSpan.FromMinutes(1);
    private DateTime _lastSyncAllUtc = DateTime.MinValue;
    private int _readerComicId;

    /// <summary>
    /// The comic which is open in the reader (null when the reader is closed). The reader syncs that comic itself;
    /// the full sync works on copies from the database and could push an older page of it while it is being read.
    /// </summary>
    public int? ReaderComicId
    {
        get
        {
            var id = Volatile.Read(ref _readerComicId);
            return id == 0 ? null : id;
        }
        set
        {
            var previous = Interlocked.Exchange(ref _readerComicId, value ?? 0);
            if (previous != (value ?? 0))
            {
                ReaderComicChanged?.Invoke(this, new ReaderComicChange(previous == 0 ? null : previous, value));
            }
        }
    }

    /// <summary>
    /// Another comic was opened in the reader, or the reader was closed
    /// </summary>
    public event EventHandler<ReaderComicChange>? ReaderComicChanged;

    /// <summary>
    /// A full sync ran (not raised for the skipped ones, see <see cref="SyncAllMinimumInterval"/>)
    /// </summary>
    public event EventHandler? SyncAllFinished;

    public KomgaSyncService(
        LibraryService libraryService,
        KomgaApiServiceFactory komgaApiServiceFactory,
        SettingsService settingsService,
        DatabaseService databaseService,
        PageBookmarkService pageBookmarkService,
        ReadingMarkService readingMarkService)
    {
        _libraryService = libraryService;
        _komgaApiServiceFactory = komgaApiServiceFactory;
        _settingsService = settingsService;
        _databaseService = databaseService;
        _pageBookmarkService = pageBookmarkService;
        _readingMarkService = readingMarkService;
    }

    private SemaphoreSlim GetComicSemaphore(int comicId)
    {
        return _comicSemaphores.GetOrAdd(comicId, _ => new SemaphoreSlim(1, 1));
    }

    private async Task QueueCurrentProgressAsync(Comic comic)
    {
        if (string.IsNullOrEmpty(comic.RemoteBookId) || !comic.CanSendReadingProgress)
        {
            return;
        }

        await _databaseService.SavePendingReadProgressAsync(
            comic.Id,
            comic.RemoteBookId,
            comic.ServerId,
            comic.CurrentPage,
            comic.IsCompleted,
            AsUtc(comic.ReadProgressLastModified) ?? DateTime.UtcNow);

        comic.SyncState = RemoteSyncState.Pending;
    }

    /// <summary>
    /// Timestamps are written as UTC, but sqlite-net reads DateTime values back with DateTimeKind.Unspecified.
    /// ToUniversalTime() treats Unspecified as local time, which shifted the local timestamp by the UTC offset and
    /// broke the "which side is newer" comparison with Komga outside of UTC.
    /// </summary>
    private static DateTime? AsUtc(DateTime? value)
    {
        if (value is not { } dateTime)
        {
            return null;
        }

        return dateTime.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(dateTime, DateTimeKind.Utc)
            : dateTime.ToUniversalTime();
    }

    private async Task<bool> TryPushPendingReadProgressAsync(Comic comic, KomgaServer? configuredServer = null, KomgaApiService? configuredApiService = null)
    {
        var pendingReadProgress = await _databaseService.GetPendingReadProgressAsync(comic.Id);
        if (pendingReadProgress is null || string.IsNullOrWhiteSpace(pendingReadProgress.BookId))
        {
            return true;
        }

        var server = configuredServer;
        if (server is null || pendingReadProgress.ServerId.HasValue && server.Id != pendingReadProgress.ServerId.Value)
        {
            var settings = _settingsService.LoadSettings();
            server = settings.Servers.FirstOrDefault(s => s.Id == (pendingReadProgress.ServerId ?? comic.ServerId));
        }

        if (server is null)
        {
            comic.SyncState = RemoteSyncState.ServerNotFound;
            return false;
        }

        var komgaApiService = configuredApiService ?? _komgaApiServiceFactory.GetForServer(server);
        var pushed = await komgaApiService.UpdateReadProgressAsync(
            pendingReadProgress.BookId,
            pendingReadProgress.Page + 1,
            pendingReadProgress.IsCompleted);

        if (!pushed)
        {
            // Keep the pending progress so it is retried later. Before, the result was ignored: the pending entry
            // was deleted and "Synced to Komga" was shown even for a 401/403/500 response.
            comic.SyncState = RemoteSyncState.Failed;
            return false;
        }

        // The reader may have queued a newer page while the request was running: keep that one for the next push
        var stillPending = await _databaseService.GetPendingReadProgressAsync(comic.Id);
        if (stillPending is not null && (stillPending.Page != pendingReadProgress.Page || stillPending.IsCompleted != pendingReadProgress.IsCompleted))
        {
            comic.SyncState = RemoteSyncState.Pending;
            return true;
        }

        await _databaseService.DeletePendingReadProgressAsync(comic.Id);
        comic.SyncState = RemoteSyncState.Synced;
        return true;
    }

    /// <summary>
    /// Synchronizes the reading progress of a single comic with Komga.
    /// </summary>
    public async Task SyncComicReadProgressAsync(Comic comic)
    {
        if (comic.Source != ComicSource.Server || string.IsNullOrEmpty(comic.RemoteBookId) || !comic.ServerId.HasValue)
        {
            return;
        }

        var settings = _settingsService.LoadSettings();
        if (!settings.SyncReadProgress)
        {
            return;
        }

        var semaphore = GetComicSemaphore(comic.Id);
        await semaphore.WaitAsync();

        try
        {
            // Find the specific server for this comic
            var server = settings.Servers.FirstOrDefault(s => s.Id == comic.ServerId.Value);
            if (server == null)
            {
                comic.SyncState = RemoteSyncState.ServerNotFound;
                return;
            }

            var komgaApiService = _komgaApiServiceFactory.GetForServer(server);

            // A replaced file: the pending progress belongs to the old version, it stays queued
            if (!comic.RemoteFileReplaced && !await TryPushPendingReadProgressAsync(comic, server, komgaApiService))
            {
                return;
            }

            var book = await komgaApiService.GetBookAsync(comic.RemoteBookId);
            if (book is null)
            {
                return;
            }

            await SyncWithBookAsync(comic, book, server, komgaApiService);
        }
        catch (OperationCanceledException)
        {
            Logger.Info($"Komga sync cancelled for comic '{comic.Title}' (Komga ID: {comic.RemoteBookId})");
        }
        catch (HttpRequestException ex)
        {
            comic.SyncState = RemoteSyncState.NetworkError;
            Logger.Error($"Komga sync network error for comic '{comic.Title}' (Komga ID: {comic.RemoteBookId})", ex);
        }
        catch (Exception ex)
        {
            comic.SyncState = RemoteSyncState.Failed;
            Logger.Error($"Komga sync failed for comic '{comic.Title}' (Komga ID: {comic.RemoteBookId})", ex);
        }
        finally
        {
            semaphore.Release();
        }
    }

    /// <summary>
    /// Synchronizes reading progress for all comics in the library that come from Komga.
    /// </summary>
    /// <param name="force">False: skipped when the last full sync was less than <see cref="SyncAllMinimumInterval"/> ago</param>
    public async Task SyncAllComicsAsync(bool force = false)
    {
        var settings = _settingsService.LoadSettings();
        if (!settings.SyncReadProgress)
        {
            return;
        }

        if (!await _syncAllSemaphore.WaitAsync(0))
        {
            return;
        }

        var hasRun = false;
        try
        {
            if (!force && DateTime.UtcNow - _lastSyncAllUtc < SyncAllMinimumInterval)
            {
                return;
            }
            _lastSyncAllUtc = DateTime.UtcNow;
            hasRun = true;

            var komgaComics = (await _libraryService.GetAllComicsAsync())
                .Where(c => c.Source == ComicSource.Server && !string.IsNullOrEmpty(c.RemoteBookId) && c.ServerId.HasValue)
                .GroupBy(c => c.ServerId!.Value)
                .ToList();

            if (komgaComics.Count == 0) return;

            // Defer library changed notifications to avoid flickering while syncing many comics
            using var deferredScope = _libraryService.DeferLibraryChanged();

            foreach (var serverGroup in komgaComics)
            {
                var serverId = serverGroup.Key;
                var server = settings.Servers.FirstOrDefault(s => s.Id == serverId);

                if (server == null)
                {
                    foreach (var comic in serverGroup)
                    {
                        comic.SyncState = RemoteSyncState.ServerNotFound;
                    }
                    continue;
                }

                var komgaApiService = _komgaApiServiceFactory.GetForServer(server);

                // StripWolf Server: only what changed since the last sync (its change log); Komga, and a StripWolf Server
                // without the sync feature, list the books of the series as before
                if (await TrySyncWithChangeLogAsync(server, komgaApiService, serverGroup.ToList()))
                {
                    continue;
                }

                await SyncByListingAsync(server, komgaApiService, serverGroup.ToList());
            }
        }
        catch
        {
            // Silently fail global sync
        }
        finally
        {
            _syncAllSemaphore.Release();
        }

        if (hasRun)
        {
            // After the reading progress: reading ends marks
            await _readingMarkService.SyncAllAsync();
            SyncAllFinished?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Entities per <c>GET api/stripwolf/v1/sync</c> page (the server's default)
    /// </summary>
    internal const int SyncPageLimit = 500;

    /// <summary>
    /// Pages of changes read in one sync at most: a client that was away for long gets the rest at the next sync
    /// </summary>
    internal const int MaxSyncPages = 200;

    /// <summary>
    /// The full sync of a StripWolf Server with the <see cref="StripWolfFeatures.Sync"/> feature, by its change log:
    /// <list type="number">
    /// <item>The queued reading progress is sent first (batched), so the changes pulled afterwards can't undo it.</item>
    /// <item>Without a stored cursor (first sync, other address or account, or the server asked for a resync) the cursor is
    /// taken from the first page of a full pass (<c>GET sync?limit=1</c>; the cursor is the change log position at the start
    /// of the pass, so everything that changes afterwards comes with <c>since</c>), then the downloaded comics are compared
    /// by listing as for Komga. The full pass itself is not read: it holds the whole catalogue, StripWolf only needs the books
    /// it downloaded.</item>
    /// <item>With a cursor only the changes since then are read (<c>GET sync?since=</c>, usually one small request instead
    /// of listing every series), and only the downloaded comics among the changed books and read progress are compared.</item>
    /// </list>
    /// Komga is never asked for any of this: it has no change log, its comics are listed as before.
    /// </summary>
    /// <returns>False when the server isn't stored as a StripWolf Server with the sync feature, or refused the sync:
    /// the comics are then listed as for Komga</returns>
    private async Task<bool> TrySyncWithChangeLogAsync(KomgaServer server, KomgaApiService komgaApiService, List<Comic> comics)
    {
        CapabilitiesDto? capabilities;
        try
        {
            capabilities = await komgaApiService.GetStripWolfCapabilitiesAsync();
        }
        catch (Exception ex)
        {
            Logger.Info($"Reading the capabilities of StripWolf Server '{server.Name}' failed: {ex.Message}");
            return false;
        }

        if (capabilities is null || !capabilities.HasFeature(StripWolfFeatures.Sync))
        {
            return false;
        }

        try
        {
            var pending = (await _databaseService.GetAllPendingReadProgressAsync())
                .Where(pendingReadProgress => pendingReadProgress.ServerId == server.Id && pendingReadProgress.ComicId != ReaderComicId)
                .ToList();
            if (pending.Count > 0)
            {
                await FlushServerAsync(server, komgaApiService, pending);
            }
            await SendBookmarksAsync(server, komgaApiService);

            var serverKey = GetSyncServerKey(server);
            var state = await _databaseService.GetStripWolfSyncStateAsync(server.Id);
            if (state is not null && string.Equals(state.ServerKey, serverKey, StringComparison.Ordinal))
            {
                var askedAt = DateTime.UtcNow;
                var changes = await ReadChangesAsync(komgaApiService, state.Cursor);
                if (changes is null)
                {
                    return false;
                }

                if (!changes.Value.Resync)
                {
                    await ApplyChangesAsync(server, komgaApiService, comics, changes.Value);
                    await ApplyBookmarksAsync(comics, changes.Value.Bookmarks, askedAt);
                    // Downloaded since the last sync, or before the app knew bookmarks: the change log has nothing about them
                    if (!await LoadBookmarksAsync(server, komgaApiService, comics.Where(comic => !comic.ServerBookmarksLoaded)))
                    {
                        return true;
                    }
                    await _databaseService.SaveStripWolfSyncStateAsync(server.Id, serverKey, changes.Value.Cursor);
                    return true;
                }

                Logger.Info($"StripWolf Server '{server.Name}' asked for a full sync");
            }

            await _databaseService.DeleteStripWolfSyncStateAsync(server.Id);
            var start = await komgaApiService.GetSyncAsync(null, null, 1);
            if (start is null || start.Resync)
            {
                return false;
            }

            if (await SyncByListingAsync(server, komgaApiService, comics) && await LoadBookmarksAsync(server, komgaApiService, comics))
            {
                await _databaseService.SaveStripWolfSyncStateAsync(server.Id, serverKey, start.Cursor);
            }
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            foreach (var comic in comics)
            {
                comic.SyncState = RemoteSyncState.NetworkError;
            }
            Logger.Info($"StripWolf Server sync of '{server.Name}' stopped after a connection error: {ex.Message}");
            return true;
        }
    }

    /// <summary>
    /// The changes since a cursor, merged over all pages: the newest state of each book and read progress
    /// </summary>
    internal readonly record struct SyncChanges(
        long Cursor,
        bool Resync,
        Dictionary<string, KomgaBook> Books,
        Dictionary<string, KomgaReadProgress?> ReadProgress,
        Dictionary<string, IReadOnlyList<PageBookmarkDto>> Bookmarks);

    /// <returns>The changes, null when the server refused the sync</returns>
    private static async Task<SyncChanges?> ReadChangesAsync(KomgaApiService komgaApiService, long since)
    {
        var books = new Dictionary<string, KomgaBook>(StringComparer.Ordinal);
        var readProgress = new Dictionary<string, KomgaReadProgress?>(StringComparer.Ordinal);
        var bookmarks = new Dictionary<string, IReadOnlyList<PageBookmarkDto>>(StringComparer.Ordinal);
        var cursor = since;
        for (var page = 0; page < MaxSyncPages; page++)
        {
            var response = await komgaApiService.GetSyncAsync(cursor, null, SyncPageLimit);
            if (response is null)
            {
                return null;
            }

            if (response.Resync)
            {
                return new SyncChanges(response.Cursor, true, books, readProgress, bookmarks);
            }

            // Later pages are newer: their state wins
            foreach (var book in response.Books ?? [])
            {
                if (!string.IsNullOrEmpty(book.Id))
                {
                    books[book.Id] = StripWolfServerMapper.ToBook(book);
                    readProgress.Remove(book.Id);
                }
            }

            foreach (var entry in response.ReadProgress ?? [])
            {
                if (!string.IsNullOrEmpty(entry.BookId) && entry.Progress is not null)
                {
                    readProgress[entry.BookId] = StripWolfServerMapper.ToReadProgress(entry.Progress);
                }
            }

            foreach (var bookId in response.Deleted?.ReadProgress ?? [])
            {
                if (!string.IsNullOrEmpty(bookId))
                {
                    readProgress[bookId] = null;
                }
            }

            foreach (var entry in response.Bookmarks ?? [])
            {
                if (!string.IsNullOrEmpty(entry.BookId))
                {
                    bookmarks[entry.BookId] = entry.Bookmarks;
                }
            }

            cursor = response.Cursor;
            if (!response.HasMore)
            {
                break;
            }
        }

        return new SyncChanges(cursor, false, books, readProgress, bookmarks);
    }

    /// <summary>
    /// Sends the bookmarks set on this device. A refusal doesn't stop the sync of the reading progress, a lost connection does.
    /// </summary>
    private async Task SendBookmarksAsync(KomgaServer server, KomgaApiService komgaApiService)
    {
        try
        {
            await _pageBookmarkService.SendAsync(server, komgaApiService);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or HttpRequestException { StatusCode: not null })
        {
            Logger.Warning($"StripWolf Server '{server.Name}' did not take the bookmarks: {ex.Message}");
        }
    }

    /// <summary>
    /// Takes over the changed bookmarks of the downloaded comics. Also of the comic open in the reader, which shows them at once.
    /// </summary>
    private async Task ApplyBookmarksAsync(List<Comic> comics, Dictionary<string, IReadOnlyList<PageBookmarkDto>> bookmarks, DateTime askedAt)
    {
        foreach (var comic in comics)
        {
            if (!string.IsNullOrEmpty(comic.RemoteBookId) && bookmarks.TryGetValue(comic.RemoteBookId, out var changed))
            {
                await _pageBookmarkService.ApplyAsync(comic, changed, askedAt);
            }
        }
    }

    /// <summary>
    /// Reads all bookmarks for comics whose bookmarks were never read from the server
    /// </summary>
    /// <returns>False when the server refused it: the sync starts at the same place next time</returns>
    private async Task<bool> LoadBookmarksAsync(KomgaServer server, KomgaApiService komgaApiService, IEnumerable<Comic> comics)
    {
        try
        {
            await _pageBookmarkService.LoadAsync(komgaApiService, comics.Where(comic => !comic.RemoteFileReplaced).ToList());
            return true;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or HttpRequestException { StatusCode: not null })
        {
            Logger.Warning($"StripWolf Server '{server.Name}' did not send the bookmarks: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Compares the downloaded comics among the changes with the local progress (the others didn't change on the server, and
    /// what changed locally was queued and sent before)
    /// </summary>
    private async Task ApplyChangesAsync(KomgaServer server, KomgaApiService komgaApiService, List<Comic> comics, SyncChanges changes)
    {
        foreach (var comic in comics)
        {
            if (comic.Id == ReaderComicId || string.IsNullOrEmpty(comic.RemoteBookId))
            {
                continue;
            }

            var hasBook = changes.Books.TryGetValue(comic.RemoteBookId, out var book);
            var hasProgress = changes.ReadProgress.TryGetValue(comic.RemoteBookId, out var progress);
            if (!hasBook && !hasProgress)
            {
                continue;
            }

            if (hasBook && hasProgress)
            {
                // The book's own progress may be older than a progress change on a later page
                book!.ReadProgress = progress;
            }

            await SyncComicWithChangeAsync(comic, server, komgaApiService, book, progress);
        }
    }

    /// <summary>
    /// Compares one comic with a change of the change log: a changed book (file, metadata and progress), or only a changed
    /// progress (<paramref name="book"/> null)
    /// </summary>
    private async Task SyncComicWithChangeAsync(Comic comic, KomgaServer server, KomgaApiService komgaApiService, KomgaBook? book, KomgaReadProgress? progress)
    {
        var semaphore = GetComicSemaphore(comic.Id);
        await semaphore.WaitAsync();
        try
        {
            // The comic may have changed since the list was loaded (see SyncComicReadProgressInternalAsync)
            var current = await _libraryService.GetComicAsync(comic.Id);
            if (current is null || current.Source != ComicSource.Server || !string.Equals(current.RemoteBookId, comic.RemoteBookId, StringComparison.Ordinal))
            {
                return;
            }

            if (!current.RemoteFileReplaced && await _databaseService.GetPendingReadProgressAsync(current.Id) is not null)
            {
                // Read again after the queue was sent: the newer local change is sent with the next push
                return;
            }

            if (book is not null)
            {
                await SyncWithBookAsync(current, book, server, komgaApiService);
            }
            else if (!current.RemoteFileReplaced)
            {
                await SyncWithServerProgressAsync(current, progress, server, komgaApiService);
            }
        }
        catch (Exception ex) when (ex is not (HttpRequestException or TaskCanceledException))
        {
            comic.SyncState = RemoteSyncState.Failed;
            Logger.Error($"StripWolf Server sync failed for comic '{comic.Title}' (Komga ID: {comic.RemoteBookId})", ex);
        }
        finally
        {
            semaphore.Release();
        }
    }

    /// <summary>
    /// The address and account a sync cursor belongs to (the API key only as a hash: it is a secret)
    /// </summary>
    internal static string GetSyncServerKey(KomgaServer server)
    {
        var apiKeyHash = string.IsNullOrEmpty(server.ApiKey)
            ? string.Empty
            : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(server.ApiKey)))[..16];
        return $"{server.BaseUrl.Trim().TrimEnd('/')}|{server.Username}|{apiKeyHash}";
    }

    /// <summary>
    /// The full sync of one server by listing: the books of the series of the downloaded comics (a few POST api/v1/books/list
    /// requests, one request per comic on servers older than Komga 1.19), each compared with the local progress.
    /// </summary>
    /// <returns>False when it stopped after a connection error</returns>
    private async Task<bool> SyncByListingAsync(KomgaServer server, KomgaApiService komgaApiService, List<Comic> comics)
    {
        Dictionary<string, KomgaBook>? books;
        try
        {
            books = await GetBooksBatchedAsync(comics, komgaApiService);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is { } statusCode && (int)statusCode < 500)
        {
            // The server rejects the search (e.g. 400): fall back to one request per comic
            Logger.Warning($"Komga full sync of server '{server.Name}' could not list the books ({(int)statusCode}), syncing them one by one");
            books = null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // Server unreachable: the per comic requests would fail the same way, try again at the next full sync
            foreach (var comic in comics)
            {
                comic.SyncState = RemoteSyncState.NetworkError;
            }
            Logger.Info($"Komga full sync of server '{server.Name}' stopped after a connection error: {ex.Message}");
            return false;
        }
        catch (Exception ex)
        {
            // E.g. a server which rejects the search: fall back to one request per comic
            Logger.Warning($"Komga full sync of server '{server.Name}' could not list the books, syncing them one by one: {ex.Message}");
            books = null;
        }

        foreach (var comic in comics)
        {
            if (comic.Id == ReaderComicId)
            {
                continue;
            }

            KomgaBook? book = null;
            books?.TryGetValue(comic.RemoteBookId!, out book);

            // Server unreachable or refusing us: the other comics of this server would fail the same way,
            // each after a timeout of up to two minutes. Try again at the next full sync.
            if (!await SyncComicReadProgressInternalAsync(comic, server, komgaApiService, book))
            {
                Logger.Info($"Komga full sync of server '{server.Name}' stopped after a connection error");
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Compares the local reading progress with the book from Komga and updates the older side.
    /// When the file on the server was replaced the progress is not synced: the page numbers of the local copy may not
    /// match the new file, and Komga resets the progress when the page count changes after the new file is analyzed,
    /// pushing the old page back would be wrong.
    /// </summary>
    private async Task SyncWithBookAsync(Comic comic, KomgaBook book, KomgaServer server, KomgaApiService komgaApiService)
    {
        if (await CheckFileReplacedAsync(comic, book))
        {
            return;
        }

        await SyncWithServerProgressAsync(comic, book.ReadProgress, server, komgaApiService);
    }

    /// <summary>
    /// Compares the local reading progress with the server's (null: unread there) and updates the older side
    /// </summary>
    private async Task SyncWithServerProgressAsync(Comic comic, KomgaReadProgress? serverProgress, KomgaServer server, KomgaApiService komgaApiService)
    {
        if (serverProgress is null)
        {
            // If local has progress, push to Komga
            if (comic.CurrentPage > 0 || comic.IsCompleted)
            {
                await QueueCurrentProgressAsync(comic);
                await TryPushPendingReadProgressAsync(comic, server, komgaApiService);
            }
            return;
        }

        var komgaProgress = serverProgress;
        var komgaLastModified = komgaProgress.LastModified.ToUniversalTime();
        var localLastModified = AsUtc(comic.ReadProgressLastModified) ?? DateTime.MinValue;

        // Use a small epsilon for comparison to avoid issues with precision or clock skew
        var diff = komgaLastModified - localLastModified;
        if (diff.TotalSeconds > 2)
        {
            // Komga is newer, update local
            await AdoptServerProgressAsync(comic, komgaProgress);
        }
        else if (diff.TotalSeconds < -2)
        {
            // Local is newer, update Komga
            await QueueCurrentProgressAsync(comic);
            await TryPushPendingReadProgressAsync(comic, server, komgaApiService);
        }
        else
        {
            comic.SyncState = RemoteSyncState.InSync;
        }
    }

    /// <summary>
    /// Takes over the (newer) reading progress of the server: Komga pages are 1-based, StripWolf pages 0-based.
    /// </summary>
    private async Task AdoptServerProgressAsync(Comic comic, KomgaReadProgress progress)
    {
        var newPage = Math.Max(0, progress.Page - 1);
        var newCompleted = progress.Completed;

        // Update local database and memory object via LibraryService
        await _libraryService.UpdateReadingProgressAsync(comic, newPage, progress.LastModified.ToUniversalTime(), newCompleted);

        // Ensure UI properties are updated if this instance is bound
        comic.CurrentPage = newPage;
        comic.IsCompleted = newCompleted;

        comic.SyncState = RemoteSyncState.UpdatedFromServer;
    }

    /// <summary>
    /// Detects a replaced book file (see <see cref="KomgaFileChange"/>) and stores the result
    /// </summary>
    /// <returns>True when the file was replaced, the reading progress is then not synced</returns>
    private async Task<bool> CheckFileReplacedAsync(Comic comic, KomgaBook book)
    {
        var replaced = KomgaFileChange.IsReplaced(comic, book);
        if (replaced == true)
        {
            if (!comic.RemoteFileReplaced)
            {
                comic.RemoteFileReplaced = true;
                await _libraryService.SaveKomgaFileStateAsync(comic, notifyLibraryChanged: true);
                Logger.Info($"Komga book file of '{comic.Title}' (Komga ID: {comic.RemoteBookId}) was replaced on the server, reading progress is not synced until it is downloaded again");
            }
            return true;
        }

        if (comic.RemoteFileReplaced)
        {
            // Flagged before, but now the same as the downloaded file again (e.g. the replacement was undone)
            if (replaced != false)
            {
                return true;
            }
            comic.RemoteFileReplaced = false;
            KomgaFileChange.UpdateKnownState(comic, book, replaced);
            await _libraryService.SaveKomgaFileStateAsync(comic, notifyLibraryChanged: true);
            return false;
        }

        if (KomgaFileChange.UpdateKnownState(comic, book, replaced))
        {
            await _libraryService.SaveKomgaFileStateAsync(comic, notifyLibraryChanged: false);
        }
        return false;
    }

    /// <summary>
    /// Gets the Komga books of the downloaded comics of one server with a few POST api/v1/books/list requests (by series,
    /// Komga has no condition for book ids). Comics without series id, or whose book isn't found that way, are synced
    /// with GET api/v1/books/{id} as before.
    /// </summary>
    /// <returns>The books by id, null when the server is older than Komga 1.19.0 (one request per comic then)</returns>
    private static async Task<Dictionary<string, KomgaBook>?> GetBooksBatchedAsync(IReadOnlyCollection<Comic> comics, KomgaApiService komgaApiService)
    {
        var seriesIds = comics
            .Select(comic => comic.RemoteSeriesId)
            .Where(seriesId => !string.IsNullOrEmpty(seriesId))
            .Select(seriesId => seriesId!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (seriesIds.Count == 0)
        {
            return null;
        }

        return await komgaApiService.GetBooksOfSeriesAsync(seriesIds);
    }

    /// <summary>
    /// Internal sync logic for a specific server API service.
    /// </summary>
    /// <param name="prefetchedBook">The book from the batched list, null to request it</param>
    /// <returns>False when the server could not be reached (or refused the request), the full sync stops for that server</returns>
    private async Task<bool> SyncComicReadProgressInternalAsync(Comic comic, KomgaServer server, KomgaApiService komgaApiService, KomgaBook? prefetchedBook = null)
    {
        var semaphore = GetComicSemaphore(comic.Id);
        await semaphore.WaitAsync();

        try
        {
            // The comics were loaded when the full sync started, with many comics that can be minutes ago: compare the
            // current state, otherwise an older local page could be pushed (and then pulled back as the newest).
            var current = await _libraryService.GetComicAsync(comic.Id);
            if (current is null || current.Source != ComicSource.Server || string.IsNullOrEmpty(current.RemoteBookId))
            {
                return true;
            }
            comic = current;

            var book = prefetchedBook;
            if (book is not null && !string.Equals(book.Id, comic.RemoteBookId, StringComparison.Ordinal))
            {
                book = null;
            }

            if (!comic.RemoteFileReplaced && await _databaseService.GetPendingReadProgressAsync(comic.Id) is not null)
            {
                if (!await TryPushPendingReadProgressAsync(comic, server, komgaApiService))
                {
                    return true;
                }

                // The listed book has the progress from before the push
                book = null;
            }

            book ??= await komgaApiService.GetBookAsync(comic.RemoteBookId!);
            if (book is null)
            {
                return true;
            }

            await SyncWithBookAsync(comic, book, server, komgaApiService);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            comic.SyncState = RemoteSyncState.NetworkError;
            Logger.Error($"Komga internal sync could not reach the server for comic '{comic.Title}' (Komga ID: {comic.RemoteBookId})", ex);
            return false;
        }
        catch (Exception ex)
        {
            comic.SyncState = RemoteSyncState.Failed;
            Logger.Error($"Komga internal sync failed for comic '{comic.Title}' (Komga ID: {comic.RemoteBookId})", ex);
            return true;
        }
        finally
        {
            semaphore.Release();
        }
    }

    /// <summary>
    /// Sends the queued reading progress of all comics to the servers. Komga gets one request per comic (it has no bulk
    /// call for the read progress); a StripWolf Server with the read progress batch feature gets the whole queue in a few
    /// <c>PUT api/stripwolf/v1/read-progress</c> requests (see <see cref="FlushBatchedAsync"/>), and the per comic requests
    /// when the batch fails. Nothing is listed or pulled, when nothing is queued no request is made (the first flush per
    /// server and app run asks the server once whether it is a StripWolf Server).
    /// The comic open in the reader is skipped: the reader syncs it itself.
    /// </summary>
    /// <returns>The number of comics whose progress was sent</returns>
    public async Task<int> FlushPendingReadProgressAsync()
    {
        var settings = _settingsService.LoadSettings();
        if (!settings.SyncReadProgress)
        {
            return 0;
        }

        await _pageBookmarkService.SendAllAsync();

        var pushedCount = 0;
        var pendingByServer = (await _databaseService.GetAllPendingReadProgressAsync())
            .Where(pendingReadProgress => pendingReadProgress.ComicId != ReaderComicId)
            .GroupBy(pendingReadProgress => pendingReadProgress.ServerId);
        foreach (var serverGroup in pendingByServer)
        {
            var server = settings.Servers.FirstOrDefault(s => s.Id == serverGroup.Key);
            if (server is null)
            {
                continue;
            }

            var komgaApiService = _komgaApiServiceFactory.GetForServer(server);
            pushedCount += await FlushServerAsync(server, komgaApiService, serverGroup.ToList());
        }

        if (pushedCount > 0)
        {
            Logger.Info($"Komga: sent the queued reading progress of {pushedCount} comic(s)");
        }
        return pushedCount;
    }

    /// <summary>
    /// Sends the queued reading progress of one server: batched on a StripWolf Server, else (and for what the batch didn't
    /// take) one request per comic.
    /// </summary>
    /// <returns>The number of comics whose progress was sent</returns>
    private async Task<int> FlushServerAsync(KomgaServer server, KomgaApiService komgaApiService, List<PendingReadProgress> pending)
    {
        var (pushedCount, remaining) = await FlushBatchedAsync(server, komgaApiService, pending);
        foreach (var pendingReadProgress in remaining)
        {
            var comic = await _libraryService.GetComicAsync(pendingReadProgress.ComicId);
            if (comic is null || comic.Source != ComicSource.Server || comic.RemoteFileReplaced)
            {
                // A replaced file: the queued progress belongs to the old version, it stays queued
                continue;
            }

            var semaphore = GetComicSemaphore(comic.Id);
            await semaphore.WaitAsync();
            try
            {
                if (!await TryPushPendingReadProgressAsync(comic, server, komgaApiService))
                {
                    // The server refuses or doesn't answer: the other comics would fail the same way
                    Logger.Info($"Komga: sending the queued reading progress to server '{server.Name}' stopped after a failed request");
                    break;
                }
                pushedCount++;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                Logger.Info($"Komga: sending the queued reading progress to server '{server.Name}' stopped after a connection error: {ex.Message}");
                break;
            }
            catch (Exception ex)
            {
                Logger.Error($"Komga: sending the queued reading progress of '{comic.Title}' (Komga ID: {comic.RemoteBookId}) failed", ex);
            }
            finally
            {
                semaphore.Release();
            }
        }

        return pushedCount;
    }

    /// <summary>
    /// Sends the queued reading progress of one server in <c>PUT api/stripwolf/v1/read-progress</c> batches, when the server
    /// is a StripWolf Server with the <see cref="StripWolfFeatures.ReadProgressBatch"/> feature. Each item carries
    /// the time of the change, the server keeps the newer side ("last writer wins"). The results:
    /// <list type="bullet">
    /// <item><c>applied</c>: the entry leaves the queue</item>
    /// <item><c>stale</c>: the server has a newer change, the entry leaves the queue and the server's progress is taken over
    /// (like the per comic sync does when Komga is newer)</item>
    /// <item><c>notFound</c>/<c>invalid</c>: the server will never take this change (the per comic request would be refused
    /// every time), the entry leaves the queue and the comic shows the failure</item>
    /// </list>
    /// An entry the reader changed while the batch was underway stays queued for the next push.
    /// </summary>
    /// <returns>The number of comics whose progress was stored by the server, and the entries still to send one by one:
    /// all of them for Komga, the rest after a failed batch</returns>
    private async Task<(int PushedCount, List<PendingReadProgress> Remaining)> FlushBatchedAsync(
        KomgaServer server, KomgaApiService komgaApiService, List<PendingReadProgress> pending)
    {
        if (pending.Count == 0)
        {
            return (0, pending);
        }

        CapabilitiesDto? capabilities;
        try
        {
            capabilities = await komgaApiService.GetStripWolfCapabilitiesAsync();
        }
        catch (Exception ex)
        {
            Logger.Info($"Reading the capabilities of StripWolf Server '{server.Name}' failed: {ex.Message}");
            return (0, pending);
        }

        if (capabilities is null || !capabilities.HasFeature(StripWolfFeatures.ReadProgressBatch))
        {
            return (0, pending);
        }

        // The same entries the per comic path sends: a replaced file's progress belongs to the old version, it stays queued
        var entries = new List<(PendingReadProgress Pending, Comic Comic)>();
        foreach (var pendingReadProgress in pending)
        {
            var comic = await _libraryService.GetComicAsync(pendingReadProgress.ComicId);
            if (comic is not null && comic.Source == ComicSource.Server && !comic.RemoteFileReplaced)
            {
                entries.Add((pendingReadProgress, comic));
            }
        }

        var pushedCount = 0;
        var maxItems = capabilities.ReadProgressBatchMaxItems();
        using var deferredScope = _libraryService.DeferLibraryChanged();
        for (var offset = 0; offset < entries.Count; offset += maxItems)
        {
            var chunk = entries.Skip(offset).Take(maxItems).ToList();
            ReadProgressBatchResponseDto? response;
            try
            {
                response = await komgaApiService.PutReadProgressBatchAsync(chunk.Select(entry => ToBatchItem(entry.Pending)).ToList());
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                Logger.Info($"StripWolf Server '{server.Name}': the reading progress batch failed, sending it one by one: {ex.Message}");
                response = null;
            }

            if (response?.Results is not { } results
                || results.Where((result, index) => !string.Equals(result.BookId, chunk[index].Pending.BookId, StringComparison.Ordinal)).Any())
            {
                // Fall back to the per comic requests for this chunk and everything after it
                return (pushedCount, entries.Skip(offset).Select(entry => entry.Pending).ToList());
            }

            for (var index = 0; index < chunk.Count; index++)
            {
                try
                {
                    if (await ApplyBatchResultAsync(chunk[index].Pending, chunk[index].Comic, results[index]))
                    {
                        pushedCount++;
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error($"StripWolf Server '{server.Name}': the batch result of '{chunk[index].Comic.Title}' (Komga ID: {chunk[index].Comic.RemoteBookId}) could not be applied", ex);
                }
            }
        }

        return (pushedCount, []);
    }

    private static ReadProgressBatchItemDto ToBatchItem(PendingReadProgress pendingReadProgress)
    {
        return new ReadProgressBatchItemDto(
            pendingReadProgress.BookId,
            // Exactly one of page (1-based) and completed
            Page: pendingReadProgress.IsCompleted ? null : pendingReadProgress.Page + 1,
            Completed: pendingReadProgress.IsCompleted ? true : null,
            Timestamp: AsUtc(pendingReadProgress.ReadProgressLastModifiedUtc)!.Value);
    }

    /// <summary>
    /// Applies one result of a read progress batch, see <see cref="FlushBatchedAsync"/>
    /// </summary>
    /// <returns>True when the server stored the change</returns>
    private async Task<bool> ApplyBatchResultAsync(PendingReadProgress sent, Comic comic, ReadProgressBatchResultDto result)
    {
        var semaphore = GetComicSemaphore(comic.Id);
        await semaphore.WaitAsync();
        try
        {
            // The reader may have queued a newer page while the request was running: that one stays for the next push
            var stillPending = await _databaseService.GetPendingReadProgressAsync(comic.Id);
            var unchanged = stillPending is not null
                            && stillPending.Page == sent.Page
                            && stillPending.IsCompleted == sent.IsCompleted
                            && stillPending.ReadProgressLastModifiedUtc == sent.ReadProgressLastModifiedUtc;

            switch (result.Status)
            {
                case ReadProgressBatchStatus.Applied:
                    if (unchanged)
                    {
                        await _databaseService.DeletePendingReadProgressAsync(comic.Id);
                        comic.SyncState = RemoteSyncState.Synced;
                    }
                    else
                    {
                        comic.SyncState = RemoteSyncState.Pending;
                    }
                    return true;

                case ReadProgressBatchStatus.Stale:
                    if (!unchanged)
                    {
                        comic.SyncState = RemoteSyncState.Pending;
                        return false;
                    }

                    await _databaseService.DeletePendingReadProgressAsync(comic.Id);
                    if (result.Current is { } current)
                    {
                        await AdoptServerProgressAsync(comic, new KomgaReadProgress { Page = current.Page, Completed = current.Completed, LastModified = current.LastModified });
                    }
                    else
                    {
                        // The progress was removed on the server (marked unread) after this change was made
                        await _libraryService.UpdateReadingProgressAsync(comic, 0, DateTime.UtcNow, false);
                        comic.CurrentPage = 0;
                        comic.IsCompleted = false;
                        comic.SyncState = RemoteSyncState.UpdatedFromServer;
                    }
                    return false;

                case ReadProgressBatchStatus.NotFound:
                case ReadProgressBatchStatus.Invalid:
                    // Sending it again would be refused the same way: drop it instead of retrying forever
                    if (unchanged)
                    {
                        await _databaseService.DeletePendingReadProgressAsync(comic.Id);
                    }
                    comic.SyncState = RemoteSyncState.Failed;
                    Logger.Warning($"StripWolf Server refused the reading progress of '{comic.Title}' (Komga ID: {comic.RemoteBookId}): {result.Status}");
                    return false;

                default:
                    // A status this version doesn't know: keep the change queued
                    comic.SyncState = RemoteSyncState.Failed;
                    Logger.Warning($"StripWolf Server answered the reading progress of '{comic.Title}' (Komga ID: {comic.RemoteBookId}) with the unknown status '{result.Status}'");
                    return false;
            }
        }
        finally
        {
            semaphore.Release();
        }
    }

    /// <summary>
    /// The internet connection came back: first the queued reading progress is sent (it waited for the connection),
    /// then the books are listed by series to pick up what was read on other devices meanwhile. The listing is skipped
    /// when the last full sync was less than <see cref="ReconnectSyncMinimumInterval"/> ago.
    /// </summary>
    public async Task SyncAfterReconnectAsync()
    {
        try
        {
            await FlushPendingReadProgressAsync();
        }
        catch (Exception ex)
        {
            Logger.Error("Komga: sending the queued reading progress after the connection came back failed", ex);
        }

        var force = DateTime.UtcNow - _lastSyncAllUtc >= ReconnectSyncMinimumInterval;
        await SyncAllComicsAsync(force);
    }

    /// <summary>
    /// Pushes the current reading progress to Komga without full sync.
    /// Useful for periodic updates during reading.
    /// </summary>
    public async Task PushProgressToKomgaAsync(Comic comic)
    {
        if (comic.Source != ComicSource.Server || string.IsNullOrEmpty(comic.RemoteBookId) || !comic.ServerId.HasValue)
        {
            return;
        }

        var settings = _settingsService.LoadSettings();
        if (!settings.SyncReadProgress)
        {
            return;
        }

        // Find the specific server for this comic
        var server = settings.Servers.FirstOrDefault(s => s.Id == comic.ServerId.Value);
        if (server == null)
        {
            return;
        }

        if (comic.RemoteFileReplaced)
        {
            // The local copy is an older version of the book, its page numbers may not match the file on the server
            return;
        }

        try
        {
            await QueueCurrentProgressAsync(comic);
            await TryPushPendingReadProgressAsync(comic, server);
        }
        catch (HttpRequestException ex)
        {
            comic.SyncState = RemoteSyncState.Pending;
            Logger.Error($"Push progress to Komga network error for comic '{comic.Title}' (Komga ID: {comic.RemoteBookId})", ex);
        }
        catch (Exception ex)
        {
            comic.SyncState = RemoteSyncState.Pending;
            Logger.Error($"Push progress to Komga failed for comic '{comic.Title}' (Komga ID: {comic.RemoteBookId})", ex);
        }
    }
}
