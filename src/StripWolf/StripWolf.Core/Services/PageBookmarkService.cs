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

using System.Text.Json;
using StripWolf.Core.Data;
using StripWolf.Core.Models;

namespace StripWolf.Core.Services;

/// <summary>
/// The reader's own bookmarks on pages. They are stored on this device and work without a server; for the comics of a StripWolf Server
/// they are synced with the server's user, so the browser reader and other devices show the same ones. The newest change of a page wins.
/// Komga has no such bookmarks and is never asked.
/// </summary>
public sealed class PageBookmarkService(DatabaseService databaseService, KomgaApiServiceFactory komgaApiServiceFactory, SettingsService settingsService)
{
    /// <summary>One exchange with a server at a time: an answer must not overwrite what another one just stored</summary>
    private readonly SemaphoreSlim _serverSemaphore = new(1, 1);

    /// <summary>The sync stored other bookmarks for a comic (its id), raised on any thread</summary>
    public event EventHandler<int>? BookmarksChanged;

    /// <summary>The bookmarks of a comic in page order</summary>
    public async Task<IReadOnlyList<PageBookmark>> GetAsync(int comicId) =>
        [.. (await databaseService.GetPageBookmarksAsync(comicId)).Where(bookmark => !bookmark.Deleted).OrderBy(bookmark => bookmark.PageIndex)];

    /// <summary>Sets a bookmark on a page, or changes its note</summary>
    public Task SetAsync(int comicId, int pageIndex, string note = "")
    {
        note = note.Trim();
        return StoreAsync(comicId, pageIndex, note.Length > PageBookmarkLimits.NoteMaxLength ? note[..PageBookmarkLimits.NoteMaxLength] : note, deleted: false);
    }

    /// <summary>Removes the bookmark of a page. It is kept as removed until the server knows.</summary>
    public Task RemoveAsync(int comicId, int pageIndex) => StoreAsync(comicId, pageIndex, string.Empty, deleted: true);

    private Task StoreAsync(int comicId, int pageIndex, string note, bool deleted) => databaseService.SavePageBookmarkAsync(new PageBookmark
    {
        ComicId = comicId,
        PageIndex = pageIndex,
        Note = note,
        ModifiedUtcTicks = DateTime.UtcNow.Ticks,
        Deleted = deleted
    });

    /// <summary>
    /// Sends what changed in one comic and takes over the server's bookmarks of it. Nothing happens for a comic without a StripWolf
    /// Server; a server that can't be reached is tried again with the next sync.
    /// </summary>
    public async Task SyncComicAsync(Comic comic)
    {
        if (comic is not { Source: ComicSource.Server, RemoteBookId: { Length: > 0 } bookId, ServerId: { } serverId, RemoteFileReplaced: false })
        {
            return;
        }

        var settings = settingsService.LoadSettings();
        if (!settings.SyncReadProgress || settings.Servers.FirstOrDefault(server => server.Id == serverId) is not { Type: ServerType.StripWolf } server)
        {
            return;
        }

        try
        {
            var api = komgaApiServiceFactory.GetForServer(server);
            if (!await api.SupportsPageBookmarksAsync())
            {
                return;
            }

            await SendAsync(server, api);
            bool changed;
            await _serverSemaphore.WaitAsync();
            try
            {
                var askedAt = DateTime.UtcNow;
                changed = await api.GetPageBookmarksAsync(bookId) is { } bookmarks && await StoreServerBookmarksAsync(comic, bookmarks, askedAt);
            }
            finally
            {
                _serverSemaphore.Release();
            }
            RaiseChanged(comic, changed);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException)
        {
            Logger.Info($"StripWolf Server '{server.Name}': the bookmarks of '{comic.Title}' could not be synced: {ex.Message}");
        }
    }

    /// <summary>
    /// Sends the changes made on this device to a StripWolf Server. Without changes, or when the server doesn't keep bookmarks, no request
    /// is made for them. Connection errors and refusals are thrown.
    /// </summary>
    public async Task SendAsync(KomgaServer server, KomgaApiService api)
    {
        if (!await api.SupportsPageBookmarksAsync())
        {
            return;
        }

        await _serverSemaphore.WaitAsync();
        try
        {
            foreach (var chunk in (await databaseService.GetPendingPageBookmarksAsync(server.Id)).Chunk(PageBookmarkLimits.BatchMaxItems))
            {
                var results = await api.PutPageBookmarksAsync([.. chunk.Select(bookmark => new PageBookmarkBatchItemDto(
                    bookmark.BookId!,
                    bookmark.PageIndex + 1,
                    new DateTimeOffset(bookmark.ModifiedUtcTicks, TimeSpan.Zero),
                    bookmark.Deleted ? null : bookmark.Note,
                    bookmark.Deleted))]);
                for (var index = 0; index < chunk.Length; index++)
                {
                    var sent = chunk[index];
                    if (results[index].Status != ReadProgressBatchStatus.Stale)
                    {
                        await databaseService.MarkPageBookmarkSentAsync(sent, results[index].Status == ReadProgressBatchStatus.Applied ? PageBookmarkState.Synced : PageBookmarkState.Refused);
                    }
                    // The server has a newer change: it is taken over, null when the bookmark was removed there
                    else if (await databaseService.ReplaceStalePageBookmarkAsync(sent, results[index].Current is { } current ? ToLocal(sent.ComicId, current, DateTime.UtcNow) : null))
                    {
                        BookmarksChanged?.Invoke(this, sent.ComicId);
                    }
                }
            }
        }
        finally
        {
            _serverSemaphore.Release();
        }
    }

    /// <summary>
    /// Sends the changes of every server. Connection errors are logged, the changes are sent with the next sync.
    /// </summary>
    public async Task SendAllAsync()
    {
        var settings = settingsService.LoadSettings();
        if (!settings.SyncReadProgress)
        {
            return;
        }

        foreach (var server in settings.Servers.Where(server => server.Type == ServerType.StripWolf))
        {
            try
            {
                if ((await databaseService.GetPendingPageBookmarksAsync(server.Id)).Count > 0)
                {
                    await SendAsync(server, komgaApiServiceFactory.GetForServer(server));
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or JsonException)
            {
                Logger.Info($"StripWolf Server '{server.Name}': the bookmarks could not be sent: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Reads all bookmarks of the server for these comics: the first time, or after the change log can't say what changed. Connection errors
    /// and refusals are thrown.
    /// </summary>
    public async Task LoadAsync(KomgaApiService api, IReadOnlyCollection<Comic> comics)
    {
        if (comics.Count == 0 || !await api.SupportsPageBookmarksAsync())
        {
            return;
        }

        var askedAt = DateTime.UtcNow;
        var bookmarks = await api.GetAllPageBookmarksAsync();
        foreach (var comic in comics)
        {
            await ApplyAsync(comic, bookmarks.GetValueOrDefault(comic.RemoteBookId!) ?? [], askedAt);
        }
    }

    /// <summary>
    /// Takes over the server's bookmarks of a comic: the whole list as it was at <paramref name="askedAtUtc"/>
    /// </summary>
    public async Task ApplyAsync(Comic comic, IReadOnlyList<PageBookmarkDto> bookmarks, DateTime askedAtUtc)
    {
        if (!comic.RemoteFileReplaced)
        {
            RaiseChanged(comic, await StoreServerBookmarksAsync(comic, bookmarks, askedAtUtc));
        }
    }

    private Task<bool> StoreServerBookmarksAsync(Comic comic, IReadOnlyList<PageBookmarkDto> bookmarks, DateTime askedAtUtc) =>
        databaseService.ReplaceSyncedPageBookmarksAsync(comic.Id, [.. bookmarks.Where(bookmark => bookmark.Page >= 1).Select(bookmark => ToLocal(comic.Id, bookmark, askedAtUtc))], askedAtUtc);

    private static PageBookmark ToLocal(int comicId, PageBookmarkDto bookmark, DateTime askedAtUtc) => new()
    {
        ComicId = comicId,
        PageIndex = bookmark.Page - 1,
        Note = bookmark.Note,
        // Never later than now: a server clock ahead must not make its bookmarks look like newer changes of this device
        ModifiedUtcTicks = Math.Min(bookmark.LastModified.UtcTicks, askedAtUtc.Ticks),
        State = PageBookmarkState.Synced
    };

    private void RaiseChanged(Comic comic, bool changed)
    {
        if (changed)
        {
            BookmarksChanged?.Invoke(this, comic.Id);
        }
    }
}
