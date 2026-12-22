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
using StripWolf.Core.TextRecognition;
using StripWolf.Formats.Images;
using StripWolf.Formats.Ocr;

namespace StripWolf.Core.Services;

/// <summary>
/// Reads the ISBN printed on the imprint page (or the number under an unreadable barcode) of local comics whose barcode was not found,
/// with the optional text recognition (<see cref="TextRecognitionService"/>). Which pages are read, in which order, and what counts
/// as an ISBN is decided by the code StripWolf Server uses (<see cref="ImprintSearch"/>), so both find the same.
/// <para>
/// The background search goes over the comics one at a time, newest first, after their barcode search. Its result is stored with the
/// barcode's (<see cref="ComicBarcode"/>, <see cref="ComicBarcode.FromText"/>), so everything that uses a barcode uses it too. The
/// comic files are not changed.
/// </para>
/// </summary>
public sealed class ComicTextService
{
    /// <summary>Comics read per database query</summary>
    private const int BatchSize = 20;

    /// <summary>Text pages read per comic at most, as on the server: about a second each</summary>
    private const int MaxTextPages = 3;

    /// <summary>A break between two comics, so the search never takes the CPU away from reading for long</summary>
    private static readonly TimeSpan PauseBetweenComics = TimeSpan.FromMilliseconds(500);

    private readonly DatabaseService _databaseService;
    private readonly ComicReaderService _comicReaderService;
    private readonly SettingsService _settingsService;
    private readonly ComicBarcodeService _barcodeService;
    private readonly TextRecognitionService _recognition;
    private readonly Lock _lock = new();

    /// <summary>Comics this run could not read (file gone, broken archive): not tried again until the next start</summary>
    private readonly HashSet<int> _failed = [];
    private bool _running;
    private bool _again;

    public ComicTextService(DatabaseService databaseService, ComicReaderService comicReaderService, SettingsService settingsService,
        ComicBarcodeService barcodeService, TextRecognitionService recognition)
    {
        _databaseService = databaseService;
        _comicReaderService = comicReaderService;
        _settingsService = settingsService;
        _barcodeService = barcodeService;
        _recognition = recognition;
        barcodeService.Searched += (_, _) => StartBackgroundSearch();
    }

    /// <summary>The text recognition is switched on for the library and runs here (it may be there for a server's comics only)</summary>
    public bool IsReady => _recognition.State == TextRecognitionState.Ready && _settingsService.LoadSettings().ReadImprintPages;

    /// <summary>Downloads or deletes the text recognition as the setting says, then searches the comics that need it</summary>
    public async Task ApplySettingAsync()
    {
        if (await _recognition.ApplyAsync(_settingsService.LoadSettings().NeedsTextRecognition))
        {
            StartBackgroundSearch();
        }
    }

    /// <summary>Starts the background search (no-op when it runs, or when the text recognition is not there)</summary>
    public void StartBackgroundSearch()
    {
        if (!IsReady)
        {
            return;
        }
        lock (_lock)
        {
            if (_running)
            {
                // another comic was searched for a barcode meanwhile: the database is asked once more before the search stops
                _again = true;
                return;
            }
            _running = true;
            _again = false;
        }
        _ = Task.Run(RunBackgroundSearchAsync);
    }

    private async Task RunBackgroundSearchAsync()
    {
        try
        {
            while (true)
            {
                await SearchPendingAsync();
                lock (_lock)
                {
                    if (!_again)
                    {
                        _running = false;
                        return;
                    }
                    _again = false;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("The search for ISBNs on imprint pages stopped", ex);
            lock (_lock)
            {
                _running = false;
            }
        }
    }

    private async Task SearchPendingAsync()
    {
        // loaded for the run only: the models take about 30 MB, a page being read about 150 MB more
        ITextReader? reader = null;
        int searched = 0, found = 0;
        try
        {
            while (IsReady)
            {
                var comics = (await _databaseService.GetComicsWithoutTextSearchAsync(ImprintPages.Version, BatchSize + _failed.Count))
                    .Where(comic => !_failed.Contains(comic.Id))
                    .Take(BatchSize)
                    .ToList();
                if (comics.Count == 0)
                {
                    break;
                }
                reader ??= _recognition.Load();
                foreach (var comic in comics)
                {
                    if (!IsReady)
                    {
                        break;
                    }
                    try
                    {
                        found += await SearchAsync(reader, comic, CancellationToken.None) is null ? 0 : 1;
                        searched++;
                    }
                    catch (Exception ex)
                    {
                        _failed.Add(comic.Id);
                        Logger.Info($"No text search for {comic.FilePath}: {ex.Message}");
                    }
                    await Task.Delay(PauseBetweenComics);
                }
            }
        }
        finally
        {
            reader?.Dispose();
        }
        if (searched > 0)
        {
            Logger.Info($"Text recognition: {found} of {searched} comics have an ISBN or UPC on their pages");
        }
    }

    /// <summary>Searches one comic now ("Read barcode", when no barcode was found); null when nothing was read</summary>
    /// <exception cref="IOException">No page of the comic could be read.</exception>
    public async Task<ComicBarcode?> SearchNowAsync(Comic comic, CancellationToken cancellationToken = default)
    {
        using var reader = await Task.Run(_recognition.Load, cancellationToken);
        return await SearchAsync(reader, comic, cancellationToken);
    }

    private async Task<ComicBarcode?> SearchAsync(ITextReader reader, Comic comic, CancellationToken cancellationToken)
    {
        var pageCount = comic.PageCount > 0 ? comic.PageCount : (await _comicReaderService.GetComicInfoWithoutCacheAsync(comic.FilePath)).pageCount;
        if (pageCount == 0)
        {
            throw new IOException("The comic has no pages");
        }
        var scan = await ImprintSearch.SearchAsync(
            new ImprintSearchBook(new BookPageShape[pageCount], ImprintPageOrder.Default, MaxTextPages),
            (page, textOnly, look, token) => ReadAsync(reader, comic, page, textOnly, look, token),
            (page, ex) => Logger.Info($"Page {page} of {comic.FilePath} not read as text: {ex.Message}"),
            cancellationToken);
        if (scan.Result == OcrResults.Failed)
        {
            throw new IOException("No page could be read");
        }
        var stored = new ComicBarcode
        {
            ComicId = comic.Id,
            // an ISBN names the comic best, else the UPC of a single issue
            Code = scan.Isbn ?? scan.Code,
            Isbn = scan.Isbn,
            Page = scan.Isbn is not null ? scan.Page ?? 0 : scan.CodePage ?? 0,
            Version = ComicBarcodeService.ReaderVersion,
            FromText = scan.Isbn is not null || scan.Code is not null,
            TextVersion = ImprintPages.Version,
            SearchedUtcTicks = DateTime.UtcNow.Ticks
        };
        await _barcodeService.StoreTextResultAsync(stored);
        return stored.Code is null ? null : stored;
    }

    /// <summary>The lines of a page; null when only text is wanted and the page is a picture (tested on a small copy first)</summary>
    private async Task<List<TextLine>?> ReadAsync(ITextReader reader, Comic comic, int page, bool textOnly, TextLook look, CancellationToken cancellationToken)
    {
        using var image = RecyclableStreamManagerProvider.Manager.GetStream(nameof(ComicTextService));
        // without the reader's page cache: a background search must not push out the pages of the comic being read
        await _comicReaderService.CopyPageWithoutCacheAsync(comic.FilePath, page - 1, image);
        return await Task.Run(() =>
        {
            image.Position = 0;
            if (textOnly && !TextPage.IsText(ComicBarcodeService.ReadGrey(image, TextPage.MinLongEdge)))
            {
                return null;
            }
            image.Position = 0;
            return ImprintSearch.Read(reader, ComicBarcodeService.ReadGrey(image, ImprintSearch.LongEdge), look, cancellationToken);
        }, cancellationToken);
    }
}
