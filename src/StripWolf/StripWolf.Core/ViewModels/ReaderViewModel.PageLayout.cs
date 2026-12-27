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

using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StripWolf.Core.Models;
using StripWolf.Core.Reading;
using StripWolf.Core.Services;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// How the pages are laid out: which two belong together in two-page mode (<see cref="PageSpreads"/>), and the sizes of the pages, which
/// two-page mode (a double page in one image) and continuous scrolling (the height of the column) need before the pages are decoded.
/// </summary>
public partial class ReaderViewModel
{
    /// <summary>How long the first page waits for the page sizes, so that it isn't laid out twice; they come later when a file is slow</summary>
    private static readonly TimeSpan PageSizesWait = TimeSpan.FromMilliseconds(400);

    private Dictionary<int, PixelSize> _pageSizes = [];

    /// <summary>The pages ComicInfo.xml declares as double pages</summary>
    private HashSet<int> _doublePages = [];

    /// <summary>Changes with every change of the sizes or double pages, for <see cref="_spreads"/></summary>
    private int _pageSizesVersion;

    /// <summary>The page sizes being read for the open comic, null until they are needed</summary>
    private Task? _pageSizesTask;

    private CancellationTokenSource? _pageSizesCts;

    private (PageSpreads Spreads, PageSpreadsKey Key)? _spreads;

    /// <summary>Everything the pairs depend on</summary>
    private readonly record struct PageSpreadsKey(int PageCount, bool StartsAtBack, bool RightToLeft, bool CoverAlone, HashSet<int> SkippedPages, int SizesVersion);

    /// <summary>The page(s) on the screen now, in single and two-page mode</summary>
    private PageSpread? _shownSpread;

    /// <summary>
    /// Two-page mode shows the cover alone, so that the pages side by side are those that face each other in the book. Off when a comic has
    /// no cover page: the pairs move by one page. The choice is remembered.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageDisplay))]
    private bool _isCoverAlone = true;

    partial void OnIsCoverAloneChanged(bool value) => OnPageLayoutChanged();

    [RelayCommand]
    private Task ToggleCoverAloneAsync()
    {
        IsCoverAlone = !IsCoverAlone;
        var value = IsCoverAlone;
        return _settingsService.UpdateSettingsAsync(settings => settings.ShowCoverAlone = value);
    }

    private PageSpreads GetSpreads()
    {
        var key = new PageSpreadsKey(Comic?.PageCount ?? 0, StartsAtBack(), IsRightToLeftNavigation, IsCoverAlone, _skippedPages, _pageSizesVersion);
        if (_spreads is { } current && current.Key == key)
        {
            return current.Spreads;
        }

        var spreads = PageSpreads.Build(key.PageCount, key.StartsAtBack, key.RightToLeft, key.CoverAlone, _skippedPages.Contains, IsWidePage);
        _spreads = (spreads, key);
        return spreads;
    }

    /// <summary>The page(s) that belong on the screen for the current page</summary>
    private PageSpread GetCurrentSpread() => GetSpread(CurrentPage);

    private PageSpread GetSpread(int page) => IsTwoPageMode ? GetSpreads().Find(page) : new PageSpread(page);

    /// <summary>A double page in one image: declared, or by its shape</summary>
    private bool IsWidePage(int page) =>
        _doublePages.Contains(page) || (_pageSizes.TryGetValue(page, out var size) && size.Width > size.Height);

    /// <summary>
    /// The page turning goes to: skipped pages are passed, and in two-page mode the pages shown together count as one. -1 when there is none.
    /// </summary>
    /// <param name="direction">1 for the next page, -1 for the previous one, in reading direction</param>
    private int FindNeighbourPage(int direction)
    {
        if (Comic is null || Comic.PageCount <= 0)
        {
            return -1;
        }

        var step = direction * NextPageStep;
        return IsTwoPageMode
            ? GetSpreads().Neighbour(CurrentPage, step)?.FirstRead(IsRightToLeftNavigation) ?? -1
            : SkipHiddenPages(CurrentPage + step, step);
    }

    /// <summary>The size of a page in pixels, null when it is not known (yet)</summary>
    public PixelSize? GetPageSize(int page) => _pageSizes.TryGetValue(page, out var size) ? size : null;

    private void ResetPageLayout()
    {
        _pageSizesCts?.Cancel();
        _pageSizesCts = null;
        _pageSizesTask = null;
        _pageSizes = [];
        _doublePages = [];
        _pageSizesVersion++;
        _spreads = null;
        _shownSpread = null;
        _pageCrops.Clear();
    }

    /// <summary>
    /// What ComicInfo.xml says about the pages, to start with. The sizes in the images themselves replace it.
    /// </summary>
    private void SetPageHints(IEnumerable<ComicPageInfo> pages, int pageCount)
    {
        foreach (var page in pages.Where(page => page.Image >= 0 && page.Image < pageCount))
        {
            if (page.DoublePage)
            {
                _doublePages.Add(page.Image);
            }

            if (page is { ImageWidth: > 0, ImageHeight: > 0 })
            {
                _pageSizes.TryAdd(page.Image, new PixelSize(page.ImageWidth, page.ImageHeight));
            }
        }

        _pageSizesVersion++;
    }

    /// <summary>
    /// Two-page mode and continuous scrolling need the page sizes: reads them once per comic, and waits a moment for them. Pages laid out
    /// before are laid out again when the sizes come later.
    /// </summary>
    private async Task EnsurePageSizesAsync()
    {
        if (!(IsTwoPageMode || IsContinuousMode) || Comic is null || HasPendingEpubConversion)
        {
            return;
        }

        if (_pageSizesTask is null)
        {
            _pageSizesCts = new CancellationTokenSource();
            _pageSizesTask = ReadPageSizesAsync(GetActiveReadPath(), _pageSizesCts.Token);
        }

        if (!_pageSizesTask.IsCompleted)
        {
            await Task.WhenAny(_pageSizesTask, Task.Delay(PageSizesWait));
        }
    }

    private async Task ReadPageSizesAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var sizes = await _comicReaderService.ReadPageSizesAsync(path, cancellationToken);
            if (cancellationToken.IsCancellationRequested || sizes.Count == 0)
            {
                return;
            }

            foreach (var (page, size) in sizes)
            {
                _pageSizes[page] = size;
            }

            _pageSizesVersion++;
            OnPageLayoutChanged();
        }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                // Reading goes on without: every page counts as a normal page until it was decoded
                Logger.Warning($"Reader: could not read the page sizes: {ex.Message}");
            }
        }
    }

    /// <summary>The size of a page that was decoded. For a PDF or EPUB this is the first time it is known.</summary>
    private void LearnPageSize(string path, int page, PixelSize size)
    {
        if (GetActiveReadPath() != path || (_pageSizes.TryGetValue(page, out var known) && known == size))
        {
            return;
        }

        _pageSizes[page] = size;
        _pageSizesVersion++;
        // Not in the middle of a page load: that one looks itself whether its pages still belong together
        Dispatcher.UIThread.Post(OnPageLayoutChanged);
    }

    /// <summary>
    /// The sizes, the skipped pages or the pairing changed: shows the pages that belong together now. The current page stays.
    /// </summary>
    private void OnPageLayoutChanged()
    {
        NotifyPagePosition();
        if (!IsComicShown)
        {
            return;
        }

        if (IsContinuousMode)
        {
            ContinuousLayoutChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (!IsTwoPageMode || _isLoadingPage)
        {
            // A page load looks itself which pages belong together
            return;
        }
        else if (_shownSpread is { } shown && shown != GetCurrentSpread())
        {
            ReloadPages();
        }
        else
        {
            // The neighbours may be others now
            PrefetchAdjacentPages(CurrentPage);
        }
    }

    /// <summary>Loads the current page(s) again: they are shown in another way now</summary>
    private void ReloadPages()
    {
        if (Comic is null || !IsComicShown)
        {
            return;
        }

        _lastLoadedPageIndex = -1;
        _shownSpread = null;
        _ = LoadPageAsync();
    }

    private void NotifyPagePosition()
    {
        OnPropertyChanged(nameof(HasPreviousPage));
        OnPropertyChanged(nameof(HasNextPage));
        OnPropertyChanged(nameof(PageDisplay));
        OnPropertyChanged(nameof(IsFirstPage));
        OnPropertyChanged(nameof(IsLastPage));
        RefreshBookmarkState();
    }
}
