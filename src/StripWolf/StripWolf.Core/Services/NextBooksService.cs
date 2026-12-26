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
/// The books of a series on a server which should be downloaded next, in reading order
/// </summary>
public sealed record NextBooksRequest(int ServerId, IReadOnlyList<KomgaBook> Books);

/// <summary>
/// Keeps the next unread books of the series read from a server on the device
/// (<see cref="AppSettings.NextBooksToDownload"/>) and removes the read ones again
/// (<see cref="AppSettings.RemoveReadDownloadsSince"/>). It looks at a series when one of its comics is opened or closed in the
/// reader, and at all series read lately after a full sync or when one of the options changes. It only decides: the downloads go
/// through the download queue (<see cref="DownloadsWanted"/>).
/// </summary>
public class NextBooksService
{
    /// <summary>
    /// A series which wasn't read for this long is left alone: books the server gets later are not downloaded for it
    /// </summary>
    internal static readonly TimeSpan RecentlyRead = TimeSpan.FromDays(30);

    /// <summary>
    /// A file written later than this after its download was changed by the user (the import itself ends just before
    /// <see cref="Comic.AddedDate"/>)
    /// </summary>
    private static readonly TimeSpan ChangedFileMargin = TimeSpan.FromMinutes(1);

    private readonly LibraryService _libraryService;
    private readonly DatabaseService _databaseService;
    private readonly SettingsService _settingsService;
    private readonly KomgaApiServiceFactory _komgaApiServiceFactory;
    private readonly INetworkConnectionService _networkConnectionService;
    private readonly TrialService _trialService;
    private readonly KomgaSyncService _komgaSyncService;
    private readonly SemaphoreSlim _runSemaphore = new(1, 1);
    private readonly HashSet<int> _changedComicIds = [];
    private (int, DateTime?, bool) _appliedOptions;

    public NextBooksService(
        LibraryService libraryService,
        DatabaseService databaseService,
        SettingsService settingsService,
        KomgaApiServiceFactory komgaApiServiceFactory,
        INetworkConnectionService networkConnectionService,
        TrialService trialService,
        KomgaSyncService komgaSyncService)
    {
        _libraryService = libraryService;
        _databaseService = databaseService;
        _settingsService = settingsService;
        _komgaApiServiceFactory = komgaApiServiceFactory;
        _networkConnectionService = networkConnectionService;
        _trialService = trialService;
        _komgaSyncService = komgaSyncService;

        _appliedOptions = GetOptions(settingsService.LoadSettings());
        _komgaSyncService.ReaderComicChanged += OnReaderComicChanged;
        _komgaSyncService.SyncAllFinished += (_, _) => _ = RunAsync();
        _settingsService.SettingsChanged += OnSettingsChanged;
    }

    /// <summary>
    /// How long after opening or closing a comic its series is looked at: the first page comes first, and the reader has saved the
    /// progress of the comic it left
    /// </summary>
    internal TimeSpan ReaderDelay { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Books which should be put into the download queue; some can be in it already
    /// </summary>
    public event EventHandler<NextBooksRequest>? DownloadsWanted;

    private static (int, DateTime?, bool) GetOptions(AppSettings settings) =>
        (settings.NextBooksToDownload, settings.RemoveReadDownloadsSince, settings.AllowMeteredKomgaDownloads);

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        // The settings are saved for many unrelated reasons
        var options = GetOptions(settings);
        if (options != _appliedOptions)
        {
            _appliedOptions = options;
            _ = RunAsync();
        }
    }

    private void OnReaderComicChanged(object? sender, ReaderComicChange change)
    {
        lock (_changedComicIds)
        {
            foreach (var comicId in new[] { change.PreviousComicId, change.ComicId }.OfType<int>())
            {
                _changedComicIds.Add(comicId);
            }
        }

        _ = RunForChangedComicsAsync();
    }

    private async Task RunForChangedComicsAsync()
    {
        await Task.Delay(ReaderDelay);

        int[] comicIds;
        lock (_changedComicIds)
        {
            comicIds = [.. _changedComicIds];
            _changedComicIds.Clear();
        }

        if (comicIds.Length > 0)
        {
            await RunAsync(comicIds);
        }
    }

    /// <summary>
    /// Looks which books to download and which to remove
    /// </summary>
    /// <param name="comicIds">Only the series of these comics, null for all</param>
    public async Task RunAsync(IReadOnlyCollection<int>? comicIds = null)
    {
        await _runSemaphore.WaitAsync();
        try
        {
            var settings = _settingsService.LoadSettings();
            if (settings.NextBooksToDownload <= 0 && settings.RemoveReadDownloadsSince is null)
            {
                return;
            }

            if (settings.RemoveReadDownloadsSince is not null)
            {
                // Only what the server knows as read is removed
                await _komgaSyncService.FlushPendingReadProgressAsync();
            }

            var comics = await _libraryService.GetAllComicsAsync();
            var series = comics
                .Where(comic => comic is { Source: ComicSource.Server, ServerId: not null } &&
                                !string.IsNullOrEmpty(comic.RemoteBookId) && !string.IsNullOrEmpty(comic.RemoteSeriesId))
                .GroupBy(comic => (ServerId: comic.ServerId!.Value, SeriesId: comic.RemoteSeriesId!))
                .Where(group => comicIds is null || group.Any(comic => comicIds.Contains(comic.Id)));
            foreach (var group in series)
            {
                var server = settings.Servers.FirstOrDefault(configured => configured.Id == group.Key.ServerId);
                if (server is null)
                {
                    continue;
                }

                try
                {
                    await CheckSeriesAsync(settings, server, group.Key.SeriesId, group.ToList(), comics);
                }
                catch (Exception ex)
                {
                    // Offline, or a file still in use: the next run tries again
                    Logger.Warning($"NextBooksService: could not look for the next books of '{group.First().SeriesName}': {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Looking for the next books to download failed", ex);
        }
        finally
        {
            _runSemaphore.Release();
        }
    }

    private async Task CheckSeriesAsync(AppSettings settings, KomgaServer server, string seriesId, List<Comic> seriesComics, List<Comic> allComics)
    {
        var lastRead = settings.NextBooksToDownload > 0 ? GetLastRead(seriesComics) : null;
        var read = seriesComics.Where(comic => IsReadDownload(comic, settings.RemoveReadDownloadsSince)).ToList();
        if (lastRead is null && read.Count == 0)
        {
            return;
        }

        var books = await _komgaApiServiceFactory.GetForServer(server).GetAllBooksForSeriesAsync(seriesId);
        var missing = lastRead is null
            ? []
            : GetMissingBooks(books, lastRead, settings.NextBooksToDownload, allComics, await _databaseService.GetDismissedDownloadsAsync(server.Id));

        var canDownload = !_networkConnectionService.IsConnectionMetered() || settings.AllowMeteredKomgaDownloads;
        if (missing.Count > 0 && (!canDownload || await GetRemainingDownloadsAsync() > 0))
        {
            // The read comics stay until the next ones are here: they tell where the user is in the series
            if (canDownload)
            {
                await RequestAsync(server.Id, missing);
            }
            return;
        }

        foreach (var comic in read)
        {
            await RemoveAsync(comic, settings.RemoveReadDownloadsSince, books);
        }

        if (missing.Count > 0)
        {
            // The trial limit was reached, the removed comics made room
            await RequestAsync(server.Id, missing);
        }
    }

    /// <summary>
    /// The comic the user is at in the series: the one in the reader, else the one read last
    /// </summary>
    private Comic? GetLastRead(List<Comic> seriesComics)
    {
        var oldest = DateTime.UtcNow - RecentlyRead;
        return seriesComics.FirstOrDefault(comic => comic.Id == _komgaSyncService.ReaderComicId)
               ?? seriesComics.Where(comic => comic.LastReadDate > oldest).MaxBy(comic => comic.LastReadDate);
    }

    /// <summary>
    /// Which of the next unread books are not on the device. A dismissed book counts as one of the next books: deleting it doesn't
    /// download one more instead.
    /// </summary>
    private static List<KomgaBook> GetMissingBooks(List<KomgaBook> books, Comic lastRead, int count, List<Comic> allComics, HashSet<string> dismissed)
    {
        var position = books.FindIndex(book => string.Equals(book.Id, lastRead.RemoteBookId, StringComparison.Ordinal));
        if (position < 0)
        {
            return [];
        }

        // As the download itself looks for a comic it doesn't need to download
        var localIds = allComics.Select(comic => comic.RemoteBookId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var localHashes = allComics.Select(comic => comic.RemoteFileHash).Where(hash => !string.IsNullOrEmpty(hash)).ToHashSet(StringComparer.Ordinal);
        var completedIds = allComics.Where(comic => comic.IsCompleted).Select(comic => comic.RemoteBookId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return books
            .Skip(position + 1)
            .Where(book => !book.Deleted && book.ReadProgress is not { Completed: true } && !completedIds.Contains(book.Id) &&
                           book.Media?.Status is not ("ERROR" or "UNSUPPORTED"))
            .Take(count)
            .Where(book => !localIds.Contains(book.Id) && !localHashes.Contains(book.FileHash) && !dismissed.Contains(book.Id))
            .ToList();
    }

    private async Task<int> GetRemainingDownloadsAsync()
    {
        var remaining = await _trialService.GetRemainingKomgaDownloadsAsync();
        return remaining == int.MaxValue ? remaining : remaining - (await _databaseService.GetPendingDownloadsAsync()).Count;
    }

    private async Task RequestAsync(int serverId, List<KomgaBook> books)
    {
        // Never more than the trial allows: the download would show the premium dialog, which nobody asked for
        var allowed = books.Take(await GetRemainingDownloadsAsync()).ToList();
        if (allowed.Count > 0)
        {
            DownloadsWanted?.Invoke(this, new NextBooksRequest(serverId, allowed));
        }
    }

    /// <summary>
    /// Whether the comic is a download that was finished while the option was on. Finished before it was downloaded doesn't count:
    /// the user downloaded a read book on purpose.
    /// </summary>
    private bool IsReadDownload(Comic comic, DateTime? since) =>
        since is not null &&
        comic is { Source: ComicSource.Server, IsCompleted: true, IsFavorite: false } &&
        comic.Id != _komgaSyncService.ReaderComicId &&
        comic.ReadProgressLastModified is { } finished && finished.Ticks > since.Value.Ticks && finished.Ticks > comic.AddedDate.Ticks &&
        _libraryService.IsAppOwnedSourcePath(comic.FilePath);

    private async Task RemoveAsync(Comic listed, DateTime? since, List<KomgaBook> books)
    {
        var book = books.FirstOrDefault(book => string.Equals(book.Id, listed.RemoteBookId, StringComparison.Ordinal));
        if (book is not { Deleted: false, ReadProgress.Completed: true })
        {
            // Not on the server (any more), or it doesn't know that the book was read: this copy is the only one with it
            return;
        }

        // The user may have opened it or made it a favorite while the server was asked
        var comic = await _libraryService.GetComicAsync(listed.Id);
        if (comic is null || !IsReadDownload(comic, since) || await IsChangedOnDeviceAsync(comic))
        {
            return;
        }

        await _libraryService.DeleteComicAsync(comic, byUser: false);
        Logger.Info($"NextBooksService: removed the read download '{comic.Title}'");
    }

    /// <summary>
    /// Fixed panels and page types, or a file that was edited: downloading the book again would not bring them back
    /// </summary>
    private async Task<bool> IsChangedOnDeviceAsync(Comic comic) =>
        (await _databaseService.GetPanelFixesAsync(comic.Id)).Count > 0 ||
        (await _databaseService.GetPageTypeFixesAsync(comic.Id)).Count > 0 ||
        File.Exists(comic.FilePath) &&
        File.GetLastWriteTimeUtc(comic.FilePath).Ticks > comic.AddedDate.Ticks + ChangedFileMargin.Ticks;
}
