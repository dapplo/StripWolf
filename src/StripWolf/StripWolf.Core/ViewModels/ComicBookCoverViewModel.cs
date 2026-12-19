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
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StripWolf.Core.Controls;
using StripWolf.Core.Models;
using StripWolf.Core.Services;
using StripWolf.Formats.Images;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// The cover of the comic in the comic information as a 3D book (<see cref="BookCover3D"/>, setting
/// <see cref="AppSettings.ShowCoversAs3DBooks"/>): small in the dialog and, behind the magnifier, full screen with the covers at a
/// larger size. The rules are the Formats package's <see cref="BookCovers"/>, shared with StripWolf Server's browser UI: the back
/// cover page, the thickness, and a wrap-around scan's front, spine and back (its front found by <see cref="CoverCrop.Automatic"/>).
/// A wide cover that is no wrap-around (a landscape album) is shown flat, as without the setting.
/// </summary>
public sealed partial class ComicBookCoverViewModel : ObservableObject
{
    /// <summary>The dialog shows the book about 130 DIP wide: covers are decoded to this width (a wrap-around page to twice it)</summary>
    private const int SmallWidth = 600;

    /// <summary>Full screen: covers are decoded to this width (a wrap-around page to twice it)</summary>
    private const int LargeWidth = 1800;

    private readonly SettingsService _settingsService;
    private readonly LibraryService _libraryService;
    private readonly ComicReaderService _comicReaderService;
    private Comic? _comic;
    private BookPlan? _plan;
    private int _prepareVersion;
    private int _largeVersion;

    public ComicBookCoverViewModel(SettingsService settingsService, LibraryService libraryService, ComicReaderService comicReaderService)
    {
        _settingsService = settingsService;
        _libraryService = libraryService;
        _comicReaderService = comicReaderService;
        _settingsService.SettingsChanged += (_, settings) =>
        {
            if (settings.ShowCoversAs3DBooks != IsEnabled)
            {
                Dispatcher.UIThread.Post(() => _ = PrepareAsync(_comic));
            }
        };
    }

    /// <summary>Whether the setting is on</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsBook))]
    private bool _isEnabled;

    /// <summary>The book in the dialog</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsBook))]
    [NotifyPropertyChangedFor(nameof(FullScreenBook))]
    private BookSides? _book;

    /// <summary>The book full screen at the larger size, null while it is read</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FullScreenBook))]
    [NotifyPropertyChangedFor(nameof(IsLoadingLargeBook))]
    private BookSides? _largeBook;

    /// <summary>The full-screen book is open</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoadingLargeBook))]
    private bool _isFullScreen;

    /// <summary>True when the comic information shows the 3D book instead of the flat cover</summary>
    public bool ShowsBook => IsEnabled && Book is not null;

    /// <summary>
    /// The book full screen: the dialog's book until the larger covers are read, so it shows at once and can be turned meanwhile
    /// (the same parts, so it only gets sharper)
    /// </summary>
    public BookSides? FullScreenBook => LargeBook ?? Book;

    /// <summary>The larger covers are still being read</summary>
    public bool IsLoadingLargeBook => IsFullScreen && LargeBook is null;

    partial void OnBookChanged(BookSides? oldValue, BookSides? newValue) => Release(oldValue, newValue);

    partial void OnLargeBookChanged(BookSides? oldValue, BookSides? newValue) => Release(oldValue, newValue);

    /// <summary>Releases replaced bitmaps after the renderer is done with the frame that still showed them</summary>
    private static void Release(BookSides? oldValue, BookSides? newValue)
    {
        if (oldValue is not null && !ReferenceEquals(oldValue, newValue))
        {
            Dispatcher.UIThread.Post(oldValue.Dispose, DispatcherPriority.Background);
        }
    }

    /// <summary>Reads the book of <paramref name="comic"/> for the dialog (nothing without the setting)</summary>
    public async Task PrepareAsync(Comic? comic)
    {
        var version = ++_prepareVersion;
        _comic = comic;
        _plan = null;
        IsEnabled = _settingsService.LoadSettings().ShowCoversAs3DBooks;
        CloseFullScreen();
        Book = null;
        if (comic is null || !IsEnabled)
        {
            return;
        }
        var plan = await PlanAsync(comic);
        var book = plan is null ? null : await LoadAsync(comic, plan, SmallWidth);
        if (version != _prepareVersion)
        {
            book?.Dispose();
            return;
        }
        _plan = plan;
        Book = book;
    }

    /// <summary>The magnifier: the book over the whole screen, its covers read again at a larger size</summary>
    [RelayCommand]
    private async Task OpenFullScreenAsync()
    {
        if (_comic is not { } comic || _plan is not { } plan || Book is null)
        {
            return;
        }
        var version = ++_largeVersion;
        IsFullScreen = true;
        var book = await LoadAsync(comic, plan, LargeWidth);
        if (version != _largeVersion || !IsFullScreen)
        {
            book?.Dispose();
            return;
        }
        LargeBook = book;
    }

    [RelayCommand]
    private void CloseFullScreen()
    {
        _largeVersion++;
        IsFullScreen = false;
        LargeBook = null;
    }

    /// <summary>
    /// What the book of <paramref name="comic"/> is made of, decided once from the cover page's full size (its header), so the
    /// dialog and full screen always show the same book whatever size the covers are decoded to; null when it stays flat
    /// </summary>
    private async Task<BookPlan?> PlanAsync(Comic comic)
    {
        try
        {
            // the app's cover is the comic's first page, stored whole
            if (string.IsNullOrEmpty(comic.CoverPath) || !File.Exists(comic.CoverPath))
            {
                return null;
            }
            int coverWidth, coverHeight;
            await using (var stream = File.OpenRead(comic.CoverPath))
            {
                if (!ImageSize.TryRead(stream, out coverWidth, out coverHeight) || coverWidth <= 0 || coverHeight <= 0)
                {
                    return null;
                }
            }
            var pageCount = comic.PageCount;
            var readsPages = comic.Format != ComicFormat.Epub && !comic.IsPendingEpubConversion && pageCount >= 2 && File.Exists(comic.FilePath);
            var info = readsPages && comic.Format != ComicFormat.Pdf ? await _libraryService.GetComicInfoAsync(comic.FilePath) : null;
            var rightToLeft = info?.Manga is Manga.Yes or Manga.YesAndRightToLeft;
            if (coverWidth > coverHeight)
            {
                // a wrap-around scan (back, spine and front on one page) is a book of its own parts; another wide cover stays flat
                var others = readsPages ? await PageSizesAsync(comic, pageCount) : [];
                var crop = CoverCrop.Automatic(coverWidth, coverHeight, others, rightToLeft);
                if (BookCovers.SplitWrapAround(coverWidth, coverHeight, crop) is not { } parts)
                {
                    return null;
                }
                return new BookPlan(true, parts, null, BookCovers.Depth(pageCount));
            }
            var backPage = readsPages ? BookCovers.BackCoverPage(PageTypes(info, pageCount), HiddenPages(comic)) : null;
            return new BookPlan(false, null, backPage, BookCovers.Depth(pageCount));
        }
        catch (Exception ex)
        {
            Logger.Info($"No 3D book for {comic.FilePath}: {ex.Message}");
            return null;
        }
    }

    /// <summary>The book of <paramref name="plan"/> with its covers decoded to <paramref name="width"/>; null when it stays flat</summary>
    private async Task<BookSides?> LoadAsync(Comic comic, BookPlan plan, int width)
    {
        Bitmap? front = null;
        Bitmap? back = null;
        try
        {
            var coverBytes = await File.ReadAllBytesAsync(comic.CoverPath!);
            front = await Task.Run(() => ThumbnailDecoder.Decode(coverBytes, plan.Wide ? width * 2 : width));
            var pixels = front.PixelSize;
            if (plan.Parts is { } planned)
            {
                // a cover is often wider than its trimmed inner pages: the front starts at the spine's fold found in the pixels
                var crop = planned.Front.AlignToFold(CoverPixels.Luminance(front), pixels.Width, pixels.Height);
                var parts = BookCovers.SplitWrapAround(pixels.Width, pixels.Height, crop) ?? planned;
                var frontRect = Pixels(parts.Front, pixels);
                var book = new BookSides(front, frontRect, front, Pixels(parts.Back, pixels),
                    parts.Spine is { } spine ? Pixels(spine, pixels) : null, parts.SpineOnRight, BookCovers.ClampDepth(parts.Depth ?? plan.Depth),
                    parts.Spine is null ? CoverPixels.SideColour(front, frontRect, parts.SpineOnRight) : null);
                front = null;
                return book;
            }
            if (plan.BackPage is { } number)
            {
                back = await ReadPageAsync(comic, number - 1, width);
            }
            var whole = new BookSides(front, BookSides.Whole(front), back, back is null ? default : BookSides.Whole(back), null, false, plan.Depth,
                CoverPixels.SideColour(front, BookSides.Whole(front), rightEdge: false));
            front = back = null;
            return whole;
        }
        catch (Exception ex)
        {
            Logger.Info($"No 3D book for {comic.FilePath}: {ex.Message}");
            front?.Dispose();
            back?.Dispose();
            return null;
        }
    }

    /// <summary>What a book is made of, whatever size its covers are decoded to</summary>
    /// <param name="Wide">The cover page is wider than high (decoded to twice the width)</param>
    /// <param name="Parts">A wrap-around scan's front, spine and back, as fractions of the cover page</param>
    /// <param name="BackPage">The 1-based page shown as the back cover of an upright cover; null for a plain back</param>
    /// <param name="Depth">The book's thickness from its page count, as a part of the front cover's width (a scanned spine sets its own)</param>
    private sealed record BookPlan(bool Wide, WrapAroundParts? Parts, int? BackPage, double Depth);

    /// <summary>The ComicInfo types of each page in order, for <see cref="BookCovers.BackCoverPage"/></summary>
    private static List<string?> PageTypes(ComicInfo? info, int pageCount)
    {
        var types = new string?[pageCount];
        foreach (var page in info?.Pages ?? [])
        {
            if (page.Type is { } type && page.Image >= 0 && page.Image < pageCount)
            {
                types[page.Image] = type.ToString();
            }
        }
        return [.. types];
    }

    /// <summary>The pages a StripWolf Server marks as skipped, 1-based</summary>
    private static HashSet<int> HiddenPages(Comic comic) => [.. ServerSkippedPageList.Parse(comic.ServerSkippedPages).Select(index => index + 1)];

    /// <summary>
    /// The sizes of a few of the comic's other pages (read from their headers), so <see cref="CoverCrop.Automatic"/> knows how wide
    /// one page is: the second, the third and the middle one
    /// </summary>
    private async Task<List<(int? Width, int? Height)>> PageSizesAsync(Comic comic, int pageCount)
    {
        var sizes = new List<(int? Width, int? Height)>();
        foreach (var index in new[] { 1, 2, pageCount / 2 }.Where(index => index > 0 && index < pageCount).Distinct())
        {
            try
            {
                var bytes = await _comicReaderService.GetPageWithoutCacheAsync(comic.FilePath, index);
                if (ImageSize.TryRead(bytes, out var width, out var height, out _))
                {
                    sizes.Add((width, height));
                }
            }
            catch (Exception ex)
            {
                Logger.Info($"Page {index + 1} of {comic.FilePath} has no size: {ex.Message}");
            }
        }
        return sizes;
    }

    /// <summary>A page decoded to at most <paramref name="width"/> pixels wide, without the reader's page cache</summary>
    private async Task<Bitmap?> ReadPageAsync(Comic comic, int index, int width)
    {
        try
        {
            // without the reader's page cache: looking at the cover must not push out the pages of the comic being read
            var bytes = await _comicReaderService.GetPageWithoutCacheAsync(comic.FilePath, index);
            return await Task.Run(() => ThumbnailDecoder.Decode(bytes, width));
        }
        catch (Exception ex)
        {
            // the book then has a plain back
            Logger.Info($"No back cover for {comic.FilePath}: {ex.Message}");
            return null;
        }
    }

    private static Rect Pixels(CoverCrop crop, PixelSize size) =>
        new(crop.Left * size.Width, crop.Top * size.Height, crop.Width * size.Width, crop.Height * size.Height);
}
