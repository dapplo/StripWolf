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

using Avalonia.Media.Imaging;
using StripWolf.Core.Models;
using StripWolf.Core.Reading;
using StripWolf.Core.Services;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// Continuous scrolling: all pages below each other, made for webtoons. The view (ContinuousReadingView) lays the pages out, keeps only
/// those near the screen in memory and tells which page is being read; everything else (progress, page buttons, slider) works on
/// <see cref="CurrentPage"/> as in the other modes.
/// </summary>
public partial class ReaderViewModel
{
    /// <summary>The page the view scrolled to itself, -1 when the current page was chosen in another way and the view has to go there</summary>
    private int _scrolledToPage = -1;

    private bool _isPageFromScrolling;

    /// <summary>The server says that the series is a webtoon</summary>
    private bool _isWebtoonSeries;

    public bool IsContinuousMode => ReadingMode == ReadingMode.Continuous;

    /// <summary>The column of pages changed (another comic, sizes, skipped pages): lay it out again, the spot being read stays</summary>
    public event EventHandler? ContinuousLayoutChanged;

    /// <summary>The page to show was chosen (page buttons, slider, a comic was opened): scroll to it</summary>
    public event EventHandler<int>? ContinuousPageRequested;

    /// <summary>The pages in the order they are read, without the skipped ones. Empty while no comic is shown.</summary>
    public IReadOnlyList<int> GetContinuousPages()
    {
        if (!IsContinuousMode || !IsComicShown || Comic is null)
        {
            return [];
        }

        var pages = Enumerable.Range(0, Comic.PageCount).Where(page => !_skippedPages.Contains(page));
        return [.. StartsAtBack() ? pages.Reverse() : pages];
    }

    /// <summary>The reader scrolled to another page</summary>
    public void SetPageFromScrolling(int page)
    {
        if (!IsContinuousMode || !IsComicShown || _isInitializingComic || Comic is null || page < 0 || page >= Comic.PageCount)
        {
            return;
        }

        _isPageFromScrolling = true;
        try
        {
            CurrentPage = page;
        }
        finally
        {
            _isPageFromScrolling = false;
        }

        if (HasPendingEpubConversion && page >= Comic.PageCount - 1)
        {
            // The column ends here only until the next pages are converted
            _ = EnsureEpubPagesAvailableAsync(page + 1);
        }
    }

    /// <summary>A page for the column, decoded for the width it is shown at; null when it can't be read</summary>
    /// <param name="page">The page (index in the file)</param>
    /// <param name="pixelWidth">The width of the column in pixels of the screen</param>
    /// <param name="cancellationToken">The page is no longer needed</param>
    public async Task<Bitmap?> LoadContinuousPageAsync(int page, int pixelWidth, CancellationToken cancellationToken)
    {
        DecodeTarget? target = _imageQuality == ReaderImageQuality.Original
            ? null
            : new DecodeTarget(pixelWidth, 1, StretchMode.FitWidth,
                _imageQuality == ReaderImageQuality.SaveMemory ? BitmapInterpolationMode.MediumQuality : BitmapInterpolationMode.HighQuality);
        try
        {
            return await LoadBitmapAsync(GetActiveReadPath(), page, cancellationToken, new PageDecode(target, Crop: false));
        }
        catch (Exception ex)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                Logger.Warning($"Reader: page {page} could not be shown: {ex.Message}");
            }

            return null;
        }
    }

    /// <summary>
    /// A webtoon opens in continuous scrolling when the reader's own choice is the normal mode: the server says that the series is one, or
    /// its pages are long strips
    /// </summary>
    private async Task ApplyWebtoonAsync()
    {
        if (ReadingMode != ReadingMode.Normal)
        {
            return;
        }

        var isWebtoon = _isWebtoonSeries;
        try
        {
            isWebtoon = isWebtoon || (!HasPendingEpubConversion && await _comicReaderService.HasStripPagesAsync(GetActiveReadPath()));
        }
        catch (Exception ex)
        {
            // The first page shows what is wrong with the file
            Logger.Warning($"Reader: could not look at the shape of the pages: {ex.Message}");
        }

        if (isWebtoon)
        {
            Logger.Info("Reader: the comic is a webtoon, opening it in continuous scrolling");
            ReadingMode = ReadingMode.Continuous;
        }
    }
}
