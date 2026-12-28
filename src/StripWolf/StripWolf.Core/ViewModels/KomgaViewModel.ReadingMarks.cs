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

using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using StripWolf.Core.Models;
using StripWolf.Core.Models.Komga;
using StripWolf.Core.Services;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// "Want to read" and series set aside, on a StripWolf Server (Komga doesn't have them)
/// </summary>
public partial class KomgaViewModel
{
    /// <summary>More books in progress than anyone has: the local catalogue is asked for all, those of series set aside are left out after</summary>
    private const int CatalogueBooksInProgress = 500;

    private readonly ReadingMarkService _readingMarkService;
    private DateTime _wantToReadCacheTime;
    private bool _readingMarksReloadRequested;
    private bool _readingMarksReloadRunning;

    [ObservableProperty]
    private ObservableCollection<KomgaSeriesDisplay> _wantToReadSeries = [];

    [ObservableProperty]
    private ObservableCollection<KomgaBookDisplay> _wantToReadBooks = [];

    public SectionLayoutItemViewModel WantToReadSection { get; } = new(KomgaSectionKeys.WantToRead);

    public bool ShowWantToReadSection => WantToReadSection.IsVisible && WantToReadSeries.Count + WantToReadBooks.Count > 0;

    /// <summary>The buttons in the book information</summary>
    public ReadingMarksViewModel BookMarks { get; }

    /// <summary>The buttons above the books of a series</summary>
    public ReadingMarksViewModel SeriesMarks { get; }

    /// <summary>
    /// Whether the active server's books can be marked; without a connection they can too, the server learns it later
    /// </summary>
    private async Task<bool> HasReadingMarksAsync() => _activeServer?.Type == ServerType.StripWolf && (_isOffline || await _komgaApiService.SupportsReadingMarksAsync());

    private async Task PrepareMarksAsync(ReadingMarksViewModel marks, Func<(string? BookId, string? SeriesId)> shown)
    {
        var before = shown();
        marks.Prepare(null, null);
        try
        {
            if (before == default || _activeServer is not { } server || !await HasReadingMarksAsync() || shown() != before)
            {
                return;
            }
            marks.Prepare(string.IsNullOrEmpty(before.BookId) ? null : ReadingTarget.ServerBook(server.Id, before.BookId),
                string.IsNullOrEmpty(before.SeriesId) ? null : ReadingTarget.ServerSeries(server.Id, before.SeriesId));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // Without the buttons then
            Logger.Warning($"The server could not tell whether it keeps reading marks: {ex.Message}");
        }
    }

    private void OnReadingMarksChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() => _ = ReloadMarkedListsAsync());

    /// <summary>
    /// Marks changed: the lists they decide are read again, once more when they change meanwhile
    /// </summary>
    private async Task ReloadMarkedListsAsync()
    {
        _wantToReadCacheTime = _keepReadingCacheTime = _onDeckCacheTime = DateTime.MinValue;
        if (!IsConnected || _activeServer?.Type != ServerType.StripWolf)
        {
            return;
        }

        _readingMarksReloadRequested = true;
        if (_readingMarksReloadRunning)
        {
            return;
        }

        _readingMarksReloadRunning = true;
        try
        {
            while (_readingMarksReloadRequested)
            {
                _readingMarksReloadRequested = false;
                await SyncReadingMarksAsync();
                await LoadMarkedListsAsync(useCache: false, _loadingCts?.Token ?? CancellationToken.None);
            }
        }
        finally
        {
            _readingMarksReloadRunning = false;
        }
    }

    /// <summary>The server's lists are only right once it knows the marks of this device</summary>
    private Task SyncReadingMarksAsync() => !_isOffline && _activeServer is { Type: ServerType.StripWolf } server
        ? _readingMarkService.SyncServerAsync(server.Id)
        : Task.CompletedTask;

    private async Task LoadMarkedListsAsync(bool useCache, CancellationToken ct)
    {
        if (WantToReadSection.IsVisible)
        {
            await LoadWantToReadAsync(useCache, ct);
        }

        if (KeepReadingSection.IsVisible && KeepReadingSection.IsExpanded)
        {
            await LoadKeepReadingBooksAsync(useCache, ct);
        }

        if (OnDeckSection.IsVisible && OnDeckSection.IsExpanded)
        {
            await LoadOnDeckBooksAsync(useCache, ct);
        }
    }

    private async Task LoadWantToReadAsync(bool useCache, CancellationToken ct)
    {
        if (!ShouldRefreshCachedCollection(useCache, _wantToReadCacheTime, WantToReadSeries.Count + WantToReadBooks.Count))
        {
            return;
        }

        try
        {
            var (series, books) = await GetWantToReadAsync();
            if (ct.IsCancellationRequested)
            {
                return;
            }

            ClearAndReleaseThumbnails(WantToReadSeries);
            ClearAndReleaseThumbnails(WantToReadBooks);
            foreach (var entry in series)
            {
                WantToReadSeries.Add(CreateSeriesDisplay(entry, null));
            }
            var newDisplays = books.Select(book => CreateBookDisplay(book, null, isDownloaded: false)).ToList();
            foreach (var display in newDisplays)
            {
                WantToReadBooks.Add(display);
            }
            _wantToReadCacheTime = DateTime.UtcNow;
            RefreshHomeSectionVisibilityState();
            _ = Task.Run(() => LoadBooksDownloadStateAsync(newDisplays, ct), CancellationToken.None);
        }
        catch (Exception ex)
        {
            Logger.Warning($"The books to read could not be loaded: {ex.Message}");
        }
    }

    private async Task<(IReadOnlyList<KomgaSeries> Series, IReadOnlyList<KomgaBook> Books)> GetWantToReadAsync()
    {
        if (!await HasReadingMarksAsync())
        {
            return ([], []);
        }

        // Without "Sync reading progress" the server doesn't know the marks of this device
        if (!_isOffline && _settingsService.LoadSettings().SyncReadProgress)
        {
            return await _komgaApiService.GetWantToReadAsync(_smartListSize);
        }

        var series = new List<KomgaSeries>();
        var books = new List<KomgaBook>();
        if (TryGetCatalogueServer(out var serverId))
        {
            var state = await _readingMarkService.GetStateAsync();
            foreach (var id in state.WantedOnServer(serverId, series: true).Take(_smartListSize))
            {
                if (await _catalogue.GetSeriesAsync(serverId, id) is { } found)
                {
                    series.Add(found);
                }
            }
            foreach (var id in state.WantedOnServer(serverId, series: false).Take(_smartListSize))
            {
                if (await _catalogue.GetBookAsync(serverId, id) is { } found)
                {
                    books.Add(found);
                }
            }
        }
        return (series, books);
    }

    private async Task<IReadOnlyList<KomgaBook>> GetKeepReadingBooksAsync()
    {
        var books = _isOffline && TryGetCatalogueServer(out var catalogueServerId)
            ? await _catalogue.GetBooksInProgressAsync(catalogueServerId, CatalogueBooksInProgress)
            : await HasReadingMarksAsync()
                ? await _komgaApiService.GetBooksKeepReadingAsync(_smartListSize)
                : await _komgaApiService.GetBooksInProgressAsync(0, _smartListSize);
        return [.. (await WithoutSetAsideAsync(books.Content)).Take(_smartListSize)];
    }

    /// <summary>The server leaves out the series set aside which it knows, this device those it could not send</summary>
    private async Task<IReadOnlyList<KomgaBook>> WithoutSetAsideAsync(IReadOnlyList<KomgaBook> books)
    {
        if (books.Count == 0 || _activeServer is not { Type: ServerType.StripWolf } server)
        {
            return books;
        }

        var state = await _readingMarkService.GetStateAsync();
        return [.. books.Where(book => !state.IsSetAside(ReadingTarget.ServerSeries(server.Id, book.SeriesId)))];
    }
}
