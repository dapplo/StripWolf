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


using StripWolf.Core.Models;
using StripWolf.Core.Models.Komga;
using StripWolf.Formats.Images;

namespace StripWolf.Core.Services;

/// <summary>
/// Where the 3D book's covers come from (<see cref="ViewModels.ComicBookCoverViewModel"/>): a comic on this device or a book on a
/// server. The book is decided from what a source tells (the cover page's size, a few other pages' sizes, the page types) by the
/// Formats package's <see cref="BookCovers"/> rules, the same for both and for StripWolf Server's browser UI.
/// </summary>
public interface IBookCoverSource
{
    /// <summary>For log lines: the file or the server book</summary>
    string Name { get; }

    /// <summary>The book's page count (its thickness), 0 when unknown</summary>
    int PageCount { get; }

    /// <summary>The cover page's full size in pixels; null when it cannot be read</summary>
    Task<(int Width, int Height)?> CoverSizeAsync();

    /// <summary>The sizes of a few other pages (the second, the third and the middle one), for a wrap-around scan's front cover</summary>
    Task<IReadOnlyList<(int? Width, int? Height)>> OtherPageSizesAsync();

    /// <summary>The page types (ComicInfo, null where none is stated) and the 1-based pages a reader skips, for the back cover page</summary>
    Task<(IReadOnlyList<string?> Types, IReadOnlySet<int> Hidden)> PageFactsAsync();

    /// <summary>The pages run right to left (manga): a wrap-around scan's front cover is then its left part</summary>
    Task<bool> RightToLeftAsync();

    /// <summary>
    /// The cover picture (the whole cover page), at least <paramref name="width"/> pixels wide where there is one that large: a
    /// stored small cover for a small book, the page itself for a large one
    /// </summary>
    Task<byte[]?> CoverAsync(int width);

    /// <summary>The picture of the page at 0-based <paramref name="index"/></summary>
    Task<byte[]?> PageAsync(int index);
}

/// <summary>The indexes of the pages whose sizes tell a page's shape: the second, the third and the middle one</summary>
internal static class BookCoverPages
{
    public static IEnumerable<int> SizeSamples(int pageCount) =>
        new[] { 1, 2, pageCount / 2 }.Where(index => index > 0 && index < pageCount).Distinct();
}

/// <summary>A comic on this device: its stored cover (page 0, whole), its pages from the file, its ComicInfo and the page types set in the app</summary>
public sealed class LocalComicCoverSource(Comic comic, LibraryService libraryService, ComicReaderService comicReaderService, PanelFixService panelFixService) : IBookCoverSource
{
    private ComicInfo? _info;
    private bool _infoRead;

    public string Name => comic.FilePath;

    public int PageCount => comic.PageCount;

    /// <summary>Pages can be read from the file (not a text EPUB, the file is there)</summary>
    private bool ReadsPages => comic.Format != ComicFormat.Epub && !comic.IsPendingEpubConversion && comic.PageCount >= 2 && File.Exists(comic.FilePath);

    public Task<(int Width, int Height)?> CoverSizeAsync()
    {
        if (string.IsNullOrEmpty(comic.CoverPath) || !File.Exists(comic.CoverPath))
        {
            return Task.FromResult<(int, int)?>(null);
        }
        using var stream = File.OpenRead(comic.CoverPath);
        return Task.FromResult<(int, int)?>(ImageSize.TryRead(stream, out var width, out var height) && width > 0 && height > 0 ? (width, height) : null);
    }

    public async Task<IReadOnlyList<(int? Width, int? Height)>> OtherPageSizesAsync()
    {
        var sizes = new List<(int? Width, int? Height)>();
        if (!ReadsPages)
        {
            return sizes;
        }
        foreach (var index in BookCoverPages.SizeSamples(comic.PageCount))
        {
            if (await PageAsync(index) is { } bytes && ImageSize.TryRead(bytes, out var width, out var height, out _))
            {
                sizes.Add((width, height));
            }
        }
        return sizes;
    }

    public async Task<(IReadOnlyList<string?> Types, IReadOnlySet<int> Hidden)> PageFactsAsync()
    {
        if (!ReadsPages)
        {
            return ([], new HashSet<int>());
        }
        var info = await InfoAsync();
        var types = new string?[comic.PageCount];
        foreach (var page in info?.Pages ?? [])
        {
            if (page.Type is { } type && page.Image >= 0 && page.Image < types.Length)
            {
                types[page.Image] = type.ToString();
            }
        }
        foreach (var (index, type) in await panelFixService.GetPageTypesAsync(comic.Id))
        {
            if (index < types.Length)
            {
                types[index] = type?.ToString();
            }
        }
        // the pages a StripWolf Server marks as skipped, 1-based
        HashSet<int> hidden = [.. ServerSkippedPageList.Parse(comic.ServerSkippedPages).Select(index => index + 1)];
        return (types, hidden);
    }

    public async Task<bool> RightToLeftAsync() => (await InfoAsync())?.Manga is Manga.Yes or Manga.YesAndRightToLeft;

    public async Task<byte[]?> CoverAsync(int width)
    {
        // the stored cover is a thumbnail (a few hundred pixels): enough for the small book, the file's first page for a larger one
        var stored = string.IsNullOrEmpty(comic.CoverPath) || !File.Exists(comic.CoverPath) ? null : await File.ReadAllBytesAsync(comic.CoverPath);
        if (stored is not null && ImageSize.TryRead(stored, out var storedWidth, out _, out _) && storedWidth >= width)
        {
            return stored;
        }
        return (ReadsPages ? await PageAsync(0) : null) ?? stored;
    }

    public async Task<byte[]?> PageAsync(int index)
    {
        try
        {
            // without the reader's page cache: looking at the cover must not push out the pages of the comic being read
            return await comicReaderService.GetPageWithoutCacheAsync(comic.FilePath, index);
        }
        catch (Exception ex)
        {
            Logger.Info($"Page {index + 1} of {comic.FilePath} for the 3D book: {ex.Message}");
            return null;
        }
    }

    private async Task<ComicInfo?> InfoAsync()
    {
        if (!_infoRead)
        {
            _infoRead = true;
            _info = ReadsPages && comic.Format != ComicFormat.Pdf ? await libraryService.GetComicInfoAsync(comic) : null;
        }
        return _info;
    }
}

/// <summary>
/// A book on a Komga or StripWolf server: its pages list (sizes) and its pages through the Komga API. The cover is the first page,
/// whole, as the server stores it; the server has no page types to give, so the back cover is the last page.
/// </summary>
public sealed class ServerBookCoverSource(KomgaApiService api, KomgaBook book, bool rightToLeft) : IBookCoverSource
{
    private List<KomgaPageInfo>? _pages;
    private readonly Dictionary<int, byte[]?> _read = [];

    public string Name => $"server book {book.Id}";

    public int PageCount => book.Media?.PagesCount ?? 0;

    public async Task<(int Width, int Height)?> CoverSizeAsync()
    {
        var pages = await PagesAsync();
        if (pages.Count > 0 && pages[0].Width > 0 && pages[0].Height > 0)
        {
            return (pages[0].Width, pages[0].Height);
        }
        // a server that did not measure its pages: the picture tells
        return await PageAsync(0) is { } bytes && ImageSize.TryRead(bytes, out var width, out var height, out _) ? (width, height) : null;
    }

    public async Task<IReadOnlyList<(int? Width, int? Height)>> OtherPageSizesAsync()
    {
        var pages = await PagesAsync();
        return [.. BookCoverPages.SizeSamples(pages.Count)
            .Select(index => pages[index])
            .Where(page => page.Width > 0 && page.Height > 0)
            .Select(page => ((int?)page.Width, (int?)page.Height))];
    }

    public async Task<(IReadOnlyList<string?> Types, IReadOnlySet<int> Hidden)> PageFactsAsync() =>
        (new string?[(await PagesAsync()).Count], new HashSet<int>());

    public Task<bool> RightToLeftAsync() => Task.FromResult(rightToLeft);

    // the server's first page, whole: its thumbnail is too small for the full-screen book (and cut for a wrap-around scan)
    public Task<byte[]?> CoverAsync(int width) => PageAsync(0);

    public async Task<byte[]?> PageAsync(int index)
    {
        // the dialog's book and the full-screen one read the same pages: each comes over the network once
        if (_read.TryGetValue(index, out var known))
        {
            return known;
        }
        byte[]? bytes;
        try
        {
            bytes = await api.GetBookPageAsync(book.Id, index + 1);
        }
        catch (Exception ex)
        {
            Logger.Info($"Page {index + 1} of {Name} for the 3D book: {ex.Message}");
            bytes = null;
        }
        _read[index] = bytes;
        return bytes;
    }

    private async Task<List<KomgaPageInfo>> PagesAsync()
    {
        if (_pages is null)
        {
            try
            {
                _pages = await api.GetBookPagesAsync(book.Id);
            }
            catch (Exception ex)
            {
                Logger.Info($"No pages of {Name} for the 3D book: {ex.Message}");
                _pages = [];
            }
        }
        return _pages;
    }
}
