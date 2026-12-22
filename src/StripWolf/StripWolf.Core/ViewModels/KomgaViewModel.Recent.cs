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
using CommunityToolkit.Mvvm.Input;
using StripWolf.Core.Models.Komga;
using StripWolf.Core.Resources;
using StripWolf.Core.Services;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// "Recently added" of a StripWolf Server with recent lists: what is new since the user marked it as seen, page by page.
/// Komga, an older StripWolf Server and the offline catalogue show their latest books and series without pages instead.
/// </summary>
public partial class KomgaViewModel
{
    /// <summary>The state read last, null when the server has no recent lists</summary>
    private RecentStateDto? _recentState;

    /// <summary>The state before the user marked the lists as seen, what an undo goes back to</summary>
    private RecentStateDto? _recentUndoState;

    /// <summary>The server's time before each list was loaded: marking up to then leaves what came later new</summary>
    private DateTimeOffset? _recentBooksLoadedAt;
    private DateTimeOffset? _recentSeriesLoadedAt;

    public SectionPagerViewModel RecentBooksPager { get; }

    public SectionPagerViewModel RecentSeriesPager { get; }

    private bool AreRecentBooksShown => ShowRecentBooksSection && RecentBooksSection.IsExpanded;

    private bool AreRecentSeriesShown => ShowRecentSeriesSection && RecentSeriesSection.IsExpanded;

    public bool CanMarkRecentSeen => _recentState is not null && (AreRecentBooksShown || AreRecentSeriesShown);

    public bool CanUndoRecentSeen => _recentUndoState is not null;

    public bool ShowRecentSeenBar => CanMarkRecentSeen || CanUndoRecentSeen;

    /// <summary>"New since ..." after a mark, before the first one what marking does</summary>
    public string RecentSinceText => _recentState?.Since is { } since
        ? string.Format(Loc.Instance.RecentNewSince, since.ToLocalTime().ToString("g"))
        : Loc.Instance.RecentMarkSeenHint;

    private void RefreshRecentSeenState()
    {
        OnPropertyChanged(nameof(CanMarkRecentSeen));
        OnPropertyChanged(nameof(CanUndoRecentSeen));
        OnPropertyChanged(nameof(ShowRecentSeenBar));
        OnPropertyChanged(nameof(RecentSinceText));
    }

    /// <summary>Forgets everything about the recent lists, e.g. for another server</summary>
    private void ResetRecentLists()
    {
        _recentState = null;
        _recentUndoState = null;
        _recentBooksLoadedAt = null;
        _recentSeriesLoadedAt = null;
        RecentBooksPager.Reset();
        RecentSeriesPager.Reset();
        RefreshRecentSeenState();
    }

    private async Task LoadRecentListsAsync(bool useCache, CancellationToken ct)
    {
        if (RecentBooksSection.IsVisible && RecentBooksSection.IsExpanded)
        {
            await LoadRecentBooksAsync(useCache, ct);
        }

        if (RecentSeriesSection.IsVisible && RecentSeriesSection.IsExpanded)
        {
            await LoadRecentSeriesAsync(useCache, ct);
        }
    }

    /// <summary>Shows a page of the new books</summary>
    /// <param name="page">0-based</param>
    /// <param name="reload">Whether the list is loaded again, not only another page of it</param>
    private async Task LoadNewBooksAsync(int page, bool reload)
    {
        var api = _komgaApiService;
        var loaded = await LoadNewPageAsync(api, RecentBooksPager, RecentlyAddedBooks, page, reload, api.GetNewBooksAsync,
            book => CreateBookDisplay(book, null, isDownloaded: false));
        if (loaded is null)
        {
            return;
        }

        if (loaded.State is { } state)
        {
            _recentBooksLoadedAt = state.Now;
            _recentBooksCacheTime = DateTime.UtcNow;
        }

        HasRecentBooks = RecentlyAddedBooks.Count > 0;
        RefreshHomeSectionVisibilityState();
        _ = Task.Run(() => LoadBooksDownloadStateAsync(loaded.Displays, CancellationToken.None), CancellationToken.None);
    }

    /// <summary>Shows a page of the new series, see <see cref="LoadNewBooksAsync"/></summary>
    private async Task LoadNewSeriesAsync(int page, bool reload)
    {
        var api = _komgaApiService;
        var loaded = await LoadNewPageAsync(api, RecentSeriesPager, RecentlyAddedSeries, page, reload, api.GetNewSeriesAsync,
            series => CreateSeriesDisplay(series, null));
        if (loaded is null)
        {
            return;
        }

        if (loaded.State is { } state)
        {
            _recentSeriesLoadedAt = state.Now;
            _recentSeriesCacheTime = DateTime.UtcNow;
        }

        HasRecentSeries = RecentlyAddedSeries.Count > 0;
        RefreshHomeSectionVisibilityState();
    }

    /// <param name="Displays">The cards of the page</param>
    /// <param name="State">The state read before the page, when the list was loaded again</param>
    private sealed record LoadedNewPage<TDisplay>(List<TDisplay> Displays, RecentStateDto? State);

    /// <summary>
    /// Loads a page and replaces the cards with it. The cards stay until the page is there, so a failure or a navigation meanwhile
    /// leaves no empty list behind.
    /// </summary>
    /// <returns>null when the page is no longer wanted (another load, another server)</returns>
    private async Task<LoadedNewPage<TDisplay>?> LoadNewPageAsync<TItem, TDisplay>(
        KomgaApiService api, SectionPagerViewModel pager, ObservableCollection<TDisplay> shown, int page, bool reload,
        Func<int, int, CancellationToken, Task<KomgaPage<TItem>>> getPage, Func<TItem, TDisplay> createDisplay)
        where TDisplay : KomgaThumbnailDisplay
    {
        var version = pager.BeginLoad();
        var size = _smartListSize;
        // Before the page: what is added while it loads is newer than this
        var state = reload ? await api.GetRecentStateAsync() : null;
        var result = await getPage(page, size, CancellationToken.None);
        if (result.Content.Count == 0 && page > 0)
        {
            // There are fewer pages now, e.g. marked as seen on another device: the last one
            page = Math.Clamp(result.TotalPages - 1, 0, page - 1);
            result = await getPage(page, size, CancellationToken.None);
        }

        if (!pager.IsCurrent(version) || !ReferenceEquals(api, _komgaApiService))
        {
            return null;
        }

        _recentState = state ?? _recentState;
        var displays = result.Content.Select(createDisplay).ToList();
        ClearAndReleaseThumbnails(shown);
        foreach (var display in displays)
        {
            shown.Add(display);
        }

        pager.Show(page, size, displays.Count, result.TotalElements, isCountOfNew: _recentState?.Since is not null);
        return new LoadedNewPage<TDisplay>(displays, state);
    }

    /// <summary>Everything shown so far has been seen, on every device of the user</summary>
    [RelayCommand]
    private async Task MarkRecentSeenAsync()
    {
        if (_recentState is not { } before)
        {
            return;
        }

        // The list loaded first counts: what was added after it isn't on the screen yet
        DateTimeOffset?[] loadedAt = [AreRecentBooksShown ? _recentBooksLoadedAt : null, AreRecentSeriesShown ? _recentSeriesLoadedAt : null];
        await SetRecentSeenAsync(loadedAt.Min() ?? before.Now, undoState: before);
    }

    [RelayCommand]
    private async Task UndoRecentSeenAsync()
    {
        if (_recentUndoState is { } before)
        {
            await SetRecentSeenAsync(before.Seen, undoState: null);
        }
    }

    private Task SetRecentSeenAsync(DateTimeOffset? until, RecentStateDto? undoState) => ChangeRecentListsAsync(async () =>
    {
        var api = _komgaApiService;
        var state = await api.SetRecentSeenAsync(until);
        if (!ReferenceEquals(api, _komgaApiService))
        {
            return;
        }

        _recentState = state;
        _recentUndoState = undoState;
        // Also a list that is collapsed now is loaded again when it is opened
        _recentBooksCacheTime = DateTime.MinValue;
        _recentSeriesCacheTime = DateTime.MinValue;
        RefreshRecentSeenState();
        await LoadRecentListsAsync(useCache: false, CancellationToken.None);
    });

    /// <summary>Runs what the user asked for on the recent lists, a failure is shown</summary>
    private async Task ChangeRecentListsAsync(Func<Task> change)
    {
        try
        {
            ErrorMessage = string.Empty;
            await change();
        }
        catch (Exception ex)
        {
            ErrorMessage = string.Format(Loc.Instance.RecentListsFailed, ex.Message);
            Logger.Warning($"Changing the recently added lists failed: {ex.Message}");
        }
    }
}
