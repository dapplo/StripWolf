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
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using StripWolf.Core.Controls;
using StripWolf.Core.Models;
using StripWolf.Core.Services;

namespace StripWolf.Core.ViewModels;

/// <summary>
/// The cover of the comic in the comic information as a 3D book (<see cref="BookCover3D"/>, setting
/// <see cref="AppSettings.ShowCoversAs3DBooks"/>): the front cover, the back cover (<see cref="BookCoverPages.BackCoverIndex"/>,
/// read from the comic file) and the thickness. A wide front cover (a scan of back and front together) is no book: the comic
/// information shows it flat, as without the setting.
/// </summary>
public sealed partial class ComicBookCoverViewModel : ObservableObject
{
    /// <summary>The covers are shown at about 150 DIP, a little more than the library's covers when turned towards the user</summary>
    private const int MaxDecodeWidth = 600;

    private readonly SettingsService _settingsService;
    private readonly LibraryService _libraryService;
    private readonly ComicReaderService _comicReaderService;
    private Comic? _comic;
    private int _prepareVersion;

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

    /// <summary>The front cover, decoded at a bounded size</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsBook))]
    private Bitmap? _front;

    /// <summary>The back cover, null while it is read or when the comic has none (the book's back is then plain)</summary>
    [ObservableProperty]
    private Bitmap? _back;

    /// <summary>The thickness as a fraction of the cover's width (<see cref="BookCoverPages.Depth"/>)</summary>
    [ObservableProperty]
    private double _depth = BookCoverPages.Depth(0);

    /// <summary>True when the comic information shows the 3D book instead of the flat cover</summary>
    public bool ShowsBook => IsEnabled && Front is { } front && front.PixelSize.Height >= front.PixelSize.Width;

    /// <summary>Reads the covers of <paramref name="comic"/> (nothing without the setting)</summary>
    public async Task PrepareAsync(Comic? comic)
    {
        var version = ++_prepareVersion;
        _comic = comic;
        IsEnabled = _settingsService.LoadSettings().ShowCoversAs3DBooks;
        Show(null, null);
        if (comic is null || !IsEnabled)
        {
            return;
        }
        Depth = BookCoverPages.Depth(comic.PageCount);
        var front = await LoadFrontAsync(comic);
        if (version != _prepareVersion)
        {
            front?.Dispose();
            return;
        }
        Show(front, null);
        if (!ShowsBook)
        {
            return;
        }
        var back = await LoadBackAsync(comic);
        if (version != _prepareVersion)
        {
            back?.Dispose();
            return;
        }
        Back = back;
    }

    /// <summary>Replaces the shown covers; the old bitmaps are released (the renderer keeps its own reference while it draws)</summary>
    private void Show(Bitmap? front, Bitmap? back)
    {
        var (oldFront, oldBack) = (Front, Back);
        Front = front;
        Back = back;
        if (!ReferenceEquals(oldFront, front))
        {
            oldFront?.Dispose();
        }
        if (!ReferenceEquals(oldBack, back))
        {
            oldBack?.Dispose();
        }
    }

    private static async Task<Bitmap?> LoadFrontAsync(Comic comic)
    {
        if (string.IsNullOrEmpty(comic.CoverPath) || !File.Exists(comic.CoverPath))
        {
            return null;
        }
        try
        {
            var bytes = await File.ReadAllBytesAsync(comic.CoverPath);
            return await Task.Run(() => ThumbnailDecoder.Decode(bytes, MaxDecodeWidth));
        }
        catch (Exception ex)
        {
            Logger.Info($"No 3D book for {comic.FilePath}, its cover could not be read: {ex.Message}");
            return null;
        }
    }

    private async Task<Bitmap?> LoadBackAsync(Comic comic)
    {
        if (comic.Format == ComicFormat.Epub || comic.IsPendingEpubConversion || comic.PageCount < 2 || !File.Exists(comic.FilePath))
        {
            return null;
        }
        try
        {
            var types = new Dictionary<int, ComicPageType>();
            if (comic.Format != ComicFormat.Pdf)
            {
                foreach (var page in (await _libraryService.GetComicInfoAsync(comic.FilePath))?.Pages ?? [])
                {
                    if (page.Type is { } type && page.Image >= 0 && page.Image < comic.PageCount)
                    {
                        types[page.Image] = type;
                    }
                }
            }
            var index = BookCoverPages.BackCoverIndex(comic.PageCount, types, ServerSkippedPageList.Parse(comic.ServerSkippedPages));
            if (index is null)
            {
                return null;
            }
            // without the reader's page cache: looking at the cover must not push out the pages of the comic being read
            var bytes = await _comicReaderService.GetPageWithoutCacheAsync(comic.FilePath, index.Value);
            return await Task.Run(() => ThumbnailDecoder.Decode(bytes, MaxDecodeWidth));
        }
        catch (Exception ex)
        {
            // the book then has a plain back
            Logger.Info($"No back cover for {comic.FilePath}: {ex.Message}");
            return null;
        }
    }
}
