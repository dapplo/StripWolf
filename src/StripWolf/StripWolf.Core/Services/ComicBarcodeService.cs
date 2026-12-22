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

using System.Runtime.InteropServices;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using StripWolf.Barcodes;
using StripWolf.Core.Data;
using StripWolf.Core.Models;
using StripWolf.Formats.Identifiers;
using StripWolf.Formats.Images;

namespace StripWolf.Core.Services;

/// <summary>
/// Reads the ISBN or UPC barcode of local comics, with the barcode reader that StripWolf Server uses (the package
/// Dapplo.StripWolf.Barcodes: managed code only, so it runs the same on Windows, macOS, Linux, Android and iOS).
/// The pages are those the server reads: the back cover, then the front cover and pages 2 and 3 (an indicia page of a US comic).
/// <para>
/// A background search goes over the local comics one at a time, newest first, while the app runs (iOS and Android may pause it
/// with the app; it continues on the next start): comics with a GTIN in their ComicInfo.xml are skipped, comics downloaded from
/// a server too (the server reads their barcodes itself). A "nothing found" is searched again when a newer reader
/// (<see cref="ComicBarcodes.Version"/>) comes with an app update. The search never changes the comic file: the barcode is kept
/// in the app's database and offered as the GTIN when the metadata is edited.
/// </para>
/// </summary>
public sealed class ComicBarcodeService
{
    /// <summary>Comics read per database query</summary>
    private const int BatchSize = 20;

    /// <summary>A short break between two comics, so the search never takes the CPU away from reading or scrolling for long</summary>
    private static readonly TimeSpan PauseBetweenComics = TimeSpan.FromMilliseconds(200);

    /// <summary>Pages with more pixels than this are not decoded (a broken or hostile header, or a poster)</summary>
    internal const long MaxPixels = 100_000_000;

    private readonly DatabaseService _databaseService;
    private readonly ComicReaderService _comicReaderService;
    private readonly LibraryService _libraryService;
    private readonly SettingsService _settingsService;
    private readonly Lock _lock = new();

    /// <summary>Comics this run could not read (file gone, broken archive): not tried again until the next start</summary>
    private readonly HashSet<int> _failed = [];
    private bool _running;
    private bool _again;

    /// <summary>A barcode search of a comic finished (its id), found or not</summary>
    public event EventHandler<int>? Searched;

    public ComicBarcodeService(DatabaseService databaseService, ComicReaderService comicReaderService, LibraryService libraryService,
        SettingsService settingsService, IAppEventsService appEventsService)
    {
        _databaseService = databaseService;
        _comicReaderService = comicReaderService;
        _libraryService = libraryService;
        _settingsService = settingsService;
        appEventsService.LocalComicImported += (_, _) => StartBackgroundSearch();
    }

    /// <summary>The reader version stored with a result</summary>
    public static int ReaderVersion => ComicBarcodes.Version;

    /// <summary>The stored result of a comic, null when it was not searched yet</summary>
    public Task<ComicBarcode?> GetAsync(int comicId) => _databaseService.GetComicBarcodeAsync(comicId);

    /// <summary>
    /// Starts the background search over the local comics that still need one (no-op when it runs, or when the setting is off)
    /// </summary>
    public void StartBackgroundSearch()
    {
        if (!_settingsService.LoadSettings().ReadBarcodes)
        {
            return;
        }
        lock (_lock)
        {
            if (_running)
            {
                // more comics came meanwhile: the running search asks the database once more before it stops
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
                var searched = 0;
                while (_settingsService.LoadSettings().ReadBarcodes)
                {
                    var comics = (await _databaseService.GetComicsWithoutBarcodeSearchAsync(ReaderVersion, BatchSize + _failed.Count))
                        .Where(comic => !_failed.Contains(comic.Id))
                        .Take(BatchSize)
                        .ToList();
                    if (comics.Count == 0)
                    {
                        break;
                    }
                    foreach (var comic in comics)
                    {
                        try
                        {
                            await SearchAsync(comic, CancellationToken.None);
                            searched++;
                        }
                        catch (Exception ex)
                        {
                            lock (_lock)
                            {
                                _failed.Add(comic.Id);
                            }
                            Logger.Info($"No barcode search for {comic.FilePath}: {ex.Message}");
                        }
                        await Task.Delay(PauseBetweenComics);
                    }
                }
                if (searched > 0)
                {
                    Logger.Info($"Barcode search: {searched} comics searched");
                }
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
            Logger.Error("The barcode search stopped", ex);
            lock (_lock)
            {
                _running = false;
            }
        }
    }

    /// <summary>
    /// Searches one comic now (the "Read barcode" button) and stores the result, also for a comic from a server or one with a
    /// ComicInfo.xml GTIN; null when no page has a barcode
    /// </summary>
    /// <exception cref="IOException">The comic file could not be read.</exception>
    public async Task<BarcodeResult?> SearchNowAsync(Comic comic, CancellationToken cancellationToken = default)
    {
        var found = await FindAsync(comic, cancellationToken);
        await SaveAsync(comic.Id, found.Result, found.Page, fromComicInfo: false);
        return found.Result;
    }

    /// <summary>The background search of one comic: skipped when its ComicInfo.xml has a GTIN</summary>
    private async Task SearchAsync(Comic comic, CancellationToken cancellationToken)
    {
        if (comic.IsPendingEpubConversion || comic.Format == ComicFormat.Epub)
        {
            // a text book (rendered while reading): its pages are no pictures with a barcode
            await SaveAsync(comic.Id, null, 0, fromComicInfo: false);
            return;
        }
        if (!File.Exists(comic.FilePath) && !Directory.Exists(comic.FilePath))
        {
            throw new FileNotFoundException("The comic file is missing", comic.FilePath);
        }
        string? gtin = null;
        try
        {
            gtin = (await _libraryService.GetComicInfoAsync(comic.FilePath))?.GTIN;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // no readable ComicInfo.xml: the pages decide
        }
        if (Gtin.DuplicateKey(gtin) is not null || Isbn.Normalize(gtin) is not null)
        {
            await SaveAsync(comic.Id, null, 0, fromComicInfo: true);
            return;
        }
        var found = await FindAsync(comic, cancellationToken);
        await SaveAsync(comic.Id, found.Result, found.Page, fromComicInfo: false);
    }

    private async Task SaveAsync(int comicId, BarcodeResult? result, int page, bool fromComicInfo)
    {
        if (result is null && await _databaseService.GetComicBarcodeAsync(comicId) is { FromComicInfo: false, TextVersion: > 0 } known && !fromComicInfo)
        {
            // still no barcode: what its text gave stays
            known.Version = ReaderVersion;
            await StoreTextResultAsync(known);
            return;
        }
        await _databaseService.SaveComicBarcodeAsync(new ComicBarcode
        {
            ComicId = comicId,
            Code = result?.Stored,
            Isbn = result?.Isbn,
            Page = result is null ? 0 : page,
            Version = ReaderVersion,
            FromComicInfo = fromComicInfo,
            SearchedUtcTicks = DateTime.UtcNow.Ticks
        });
        Searched?.Invoke(this, comicId);
    }

    /// <summary>Stores what the text recognition found in a comic without a readable barcode (<see cref="ComicTextService"/>)</summary>
    internal async Task StoreTextResultAsync(ComicBarcode result)
    {
        await _databaseService.SaveComicBarcodeAsync(result);
        Searched?.Invoke(this, result.ComicId);
    }

    /// <summary>Reads the candidate pages (<see cref="BarcodePages.Candidates"/>) until one has a barcode</summary>
    private async Task<(BarcodeResult? Result, int Page)> FindAsync(Comic comic, CancellationToken cancellationToken)
    {
        var pageCount = comic.PageCount > 0 ? comic.PageCount : (await _comicReaderService.GetComicInfoWithoutCacheAsync(comic.FilePath)).pageCount;
        var failed = 0;
        var candidates = BarcodePages.Candidates(pageCount);
        foreach (var number in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            BarcodeResult? result;
            try
            {
                using var page = RecyclableStreamManagerProvider.Manager.GetStream(nameof(ComicBarcodeService));
                // without the reader's page cache: a background search must not push out the pages of the comic being read
                await _comicReaderService.CopyPageWithoutCacheAsync(comic.FilePath, number - 1, page);
                page.Position = 0;
                result = await Task.Run(() => FindInImage(page), cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // one unreadable page (broken image) does not stop the search, every page unreadable does
                Logger.Info($"Page {number} of {comic.FilePath} not searched for a barcode: {ex.Message}");
                if (++failed == candidates.Count)
                {
                    throw new IOException($"No page of {comic.FilePath} could be read", ex);
                }
                continue;
            }
            if (result is not null)
            {
                return (result, number);
            }
        }
        return (null, 0);
    }

    /// <summary>
    /// The barcode of one page image, null when it has none
    /// </summary>
    /// <exception cref="InvalidDataException">The image is too large or cannot be decoded.</exception>
    internal static BarcodeResult? FindInImage(Stream image) => ComicBarcodes.Find(ReadGrey(image, ComicBarcodes.MinLongEdge));

    /// <summary>
    /// A page image as 8-bit grey, reduced by halves (1/2, 1/4, 1/8) as long as its longest edge stays at least
    /// <paramref name="minLongEdge"/>, as StripWolf Server does (a JPEG with the scaled IDCT while decoding, so thin bars and small
    /// print stay sharp; other formats with a box filter after decoding)
    /// </summary>
    /// <exception cref="InvalidDataException">The image is too large or cannot be decoded.</exception>
    internal static LuminanceImage ReadGrey(Stream image, int minLongEdge)
    {
        var start = image.Position;
        var info = Image.Identify(image);
        if ((long)info.Width * info.Height > MaxPixels)
        {
            throw new InvalidDataException($"The page is too large ({info.Width}x{info.Height})");
        }
        image.Position = start;
        var divisor = HalvingDivisor(Math.Max(info.Width, info.Height), minLongEdge);
        using var grey = info.Metadata.DecodedImageFormat is JpegFormat && divisor > 1
            ? JpegDecoder.Instance.Decode<L8>(new JpegDecoderOptions
            {
                GeneralOptions = new DecoderOptions
                {
                    MaxFrames = 1,
                    TargetSize = new Size(Math.Max(1, info.Width / divisor), Math.Max(1, info.Height / divisor))
                },
                ResizeMode = JpegDecoderResizeMode.IdctOnly
            }, image)
            : Image.Load<L8>(new DecoderOptions { MaxFrames = 1 }, image);
        grey.Mutate(context =>
        {
            context.AutoOrient();
            var size = context.GetCurrentSize();
            var left = HalvingDivisor(Math.Max(size.Width, size.Height), minLongEdge);
            if (left > 1)
            {
                context.Resize(new ResizeOptions
                {
                    Mode = ResizeMode.Stretch,
                    Size = new Size(Math.Max(1, size.Width / left), Math.Max(1, size.Height / left)),
                    Sampler = KnownResamplers.Box
                });
            }
        });
        var pixels = new byte[grey.Width * grey.Height];
        grey.CopyPixelDataTo(MemoryMarshal.Cast<byte, L8>(pixels.AsSpan()));
        return new LuminanceImage(pixels, grey.Width, grey.Height);
    }

    /// <summary>The largest of 1, 2, 4 and 8 that keeps <paramref name="longEdge"/> at least <paramref name="minLongEdge"/></summary>
    internal static int HalvingDivisor(int longEdge, int minLongEdge)
    {
        var divisor = 1;
        while (divisor < 8 && longEdge / (divisor * 2) >= minLongEdge)
        {
            divisor *= 2;
        }
        return divisor;
    }
}
