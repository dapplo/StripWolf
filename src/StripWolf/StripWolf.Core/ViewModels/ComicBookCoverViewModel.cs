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
using StripWolf.Core.Models.Komga;
using StripWolf.Core.Services;
using StripWolf.Formats.Images;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// A comic's cover as a 3D book (<see cref="BookCover3D"/>, setting <see cref="AppSettings.ShowCoversAs3DBooks"/>) wherever one
/// comic's details show (the library's and the reader's comic information, a server book's information; one view model each, the
/// views are <see cref="Views.BookCoverView"/> and <see cref="Views.BookFullScreenView"/>): small beside the details and, behind the
/// magnifier, full screen with the covers at a larger size. The covers come from an <see cref="IBookCoverSource"/> (a file on this
/// device or a server's pages). The rules are the Formats package's <see cref="BookCovers"/>, shared with StripWolf Server's browser
/// UI: the back cover page, the thickness, and a wrap-around scan's front, spine and back (its front found by
/// <see cref="CoverCrop.Automatic"/>). A wide cover that is no wrap-around (a landscape album) is shown flat, as without the setting.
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
    private readonly PanelFixService _panelFixService;
    private IBookCoverSource? _source;
    private BookPlan? _plan;
    private int _prepareVersion;
    private int _largeVersion;

    public ComicBookCoverViewModel(SettingsService settingsService, LibraryService libraryService, ComicReaderService comicReaderService,
        PanelFixService panelFixService)
    {
        _settingsService = settingsService;
        _libraryService = libraryService;
        _comicReaderService = comicReaderService;
        _panelFixService = panelFixService;
        _settingsService.SettingsChanged += (_, settings) =>
        {
            if (settings.ShowCoversAs3DBooks != IsEnabled)
            {
                Dispatcher.UIThread.Post(() => _ = PrepareAsync(_source));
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

    /// <summary>Reads the book of a comic on this device for the dialog (nothing without the setting)</summary>
    public Task PrepareAsync(Comic? comic) =>
        PrepareAsync(comic is null ? null : new LocalComicCoverSource(comic, _libraryService, _comicReaderService, _panelFixService));

    /// <summary>Reads the book of a book on a server for the dialog (nothing without the setting)</summary>
    /// <param name="rightToLeft">Its series reads right to left (manga)</param>
    public Task PrepareAsync(KomgaApiService api, KomgaBook? book, bool rightToLeft) =>
        PrepareAsync(book is null ? null : new ServerBookCoverSource(api, book, rightToLeft));

    /// <summary>Reads the book whose covers come from <paramref name="source"/> for the dialog (nothing without the setting)</summary>
    public async Task PrepareAsync(IBookCoverSource? source)
    {
        var version = ++_prepareVersion;
        _source = source;
        _plan = null;
        var settings = _settingsService.LoadSettings();
        IsEnabled = settings.ShowCoversAs3DBooks;
        CloseFullScreen();
        Book = null;
        if (source is null || !IsEnabled)
        {
            return;
        }
        var plan = await PlanAsync(source, settings.SkipAdvertisementPages);
        var book = plan is null ? null : await LoadAsync(source, plan, SmallWidth);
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
        if (_source is not { } source || _plan is not { } plan || Book is null)
        {
            return;
        }
        var version = ++_largeVersion;
        IsFullScreen = true;
        var book = await LoadAsync(source, plan, LargeWidth);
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
    /// What the book from <paramref name="source"/> is made of, decided once from the cover page's full size, so the dialog and
    /// full screen always show the same book whatever size the covers are decoded to; null when it stays flat
    /// </summary>
    /// <param name="skipAdvertisements">The reader skips advertisements, so such a page (a scanner's page at the end) is no back cover</param>
    internal static async Task<BookPlan?> PlanAsync(IBookCoverSource source, bool skipAdvertisements = true)
    {
        try
        {
            if (await source.CoverSizeAsync() is not var (coverWidth, coverHeight))
            {
                return null;
            }
            var pageCount = source.PageCount;
            if (coverWidth > coverHeight)
            {
                // a wrap-around scan (back, spine and front on one page) is a book of its own parts; another wide cover stays flat
                var crop = CoverCrop.Automatic(coverWidth, coverHeight, await source.OtherPageSizesAsync(), await source.RightToLeftAsync());
                if (BookCovers.SplitWrapAround(coverWidth, coverHeight, crop) is not { } parts)
                {
                    return null;
                }
                return new BookPlan(true, parts, null, BookCovers.Depth(pageCount));
            }
            var (types, hidden) = await source.PageFactsAsync();
            return new BookPlan(false, null, BookCovers.BackCoverPage(types, hidden, skipAdvertisements), BookCovers.Depth(pageCount));
        }
        catch (Exception ex)
        {
            Logger.Info($"No 3D book for {source.Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>The book of <paramref name="plan"/> with its covers decoded to <paramref name="width"/>; null when it stays flat</summary>
    private static async Task<BookSides?> LoadAsync(IBookCoverSource source, BookPlan plan, int width)
    {
        Bitmap? front = null;
        Bitmap? back = null;
        try
        {
            var coverWidth = plan.Wide ? width * 2 : width;
            if (await source.CoverAsync(coverWidth) is not { } coverBytes)
            {
                return null;
            }
            front = await Task.Run(() => ThumbnailDecoder.Decode(coverBytes, coverWidth));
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
            if (plan.BackPage is { } number && await source.PageAsync(number - 1) is { } backBytes)
            {
                try
                {
                    back = await Task.Run(() => ThumbnailDecoder.Decode(backBytes, width));
                }
                catch (Exception ex)
                {
                    // the book then has a plain back
                    Logger.Info($"No back cover for {source.Name}: {ex.Message}");
                }
            }
            var whole = new BookSides(front, BookSides.Whole(front), back, back is null ? default : BookSides.Whole(back), null, false, plan.Depth,
                CoverPixels.SideColour(front, BookSides.Whole(front), rightEdge: false));
            front = back = null;
            return whole;
        }
        catch (Exception ex)
        {
            Logger.Info($"No 3D book for {source.Name}: {ex.Message}");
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
    internal sealed record BookPlan(bool Wide, WrapAroundParts? Parts, int? BackPage, double Depth);

    private static Rect Pixels(CoverCrop crop, PixelSize size) =>
        new(crop.Left * size.Width, crop.Top * size.Height, crop.Width * size.Width, crop.Height * size.Height);
}
