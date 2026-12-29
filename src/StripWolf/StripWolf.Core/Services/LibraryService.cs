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

using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using StripWolf.Core.Data;
using StripWolf.Core.Models;
using StripWolf.Core.Models.Komga;
using StripWolf.Formats.Catalogues;
using StripWolf.Formats.Naming;

namespace StripWolf.Core.Services;

/// <summary>
/// Service for managing the local comic library
/// </summary>
public class LibraryService
{
    private const int CoverThumbnailMaxWidth = 300;
    private const int CoverThumbnailMaxHeight = 400;
    private const int CoverThumbnailJpegQuality = 85;

    private readonly DatabaseService _databaseService;
    private readonly ComicReaderService _comicReaderService;
    private readonly KomgaApiServiceFactory _komgaApiServiceFactory;
    private readonly SettingsService _settingsService;
    private readonly INetworkConnectionService _networkConnectionService;
    private readonly PdfToCbzConverterService _pdfConverter;
    private readonly EpubToCbzConverterService _epubConverter;
    private readonly EpubShadowConversionService _epubShadowConversionService;
    private readonly ComicConverterService _comicConverter;
    private readonly string _appDataDirectory;
    private readonly string _comicsDirectory;
    private readonly string _coversDirectory;
    private readonly object _libraryChangedLock = new();
    private int _deferredLibraryChangedCount;
    private bool _libraryChangedPending;

    /// <summary>
    /// Event raised when the library content changes (add, delete, import)
    /// </summary>
    public event EventHandler? LibraryChanged;

    /// <summary>
    /// A comic which was opened before its conversion is converted now, its file is another one. Raised on any thread.
    /// </summary>
    public event EventHandler<int>? ComicFileReplaced;

    /// <summary>
    /// The ids of the comics which are converted in the background, see <see cref="ConvertInBackgroundAsync"/>
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, byte> _convertingComics = new();

    private readonly TrialService _trialService;
    private readonly IAppEventsService _appEventsService;

    public LibraryService(
        DatabaseService databaseService,
        ComicReaderService comicReaderService,
        KomgaApiServiceFactory komgaApiServiceFactory,
        SettingsService settingsService,
        INetworkConnectionService networkConnectionService,
        PdfToCbzConverterService pdfConverter,
        EpubToCbzConverterService epubConverter,
        EpubShadowConversionService epubShadowConversionService,
        ComicConverterService comicConverter,
        TrialService trialService,
        IAppEventsService appEventsService)
        : this(databaseService, comicReaderService, komgaApiServiceFactory, settingsService, networkConnectionService,
            pdfConverter, epubConverter, epubShadowConversionService, comicConverter, trialService, appEventsService,
            AppPaths.DefaultAppDataDirectory)
    {
    }

    /// <summary>
    /// Use a specific application data directory (used by the tests)
    /// </summary>
    internal LibraryService(
        DatabaseService databaseService,
        ComicReaderService comicReaderService,
        KomgaApiServiceFactory komgaApiServiceFactory,
        SettingsService settingsService,
        INetworkConnectionService networkConnectionService,
        PdfToCbzConverterService pdfConverter,
        EpubToCbzConverterService epubConverter,
        EpubShadowConversionService epubShadowConversionService,
        ComicConverterService comicConverter,
        TrialService trialService,
        IAppEventsService appEventsService,
        string appDataDirectory)
    {
        _databaseService = databaseService;
        _comicReaderService = comicReaderService;
        _komgaApiServiceFactory = komgaApiServiceFactory;
        _settingsService = settingsService;
        _networkConnectionService = networkConnectionService;
        _pdfConverter = pdfConverter;
        _epubConverter = epubConverter;
        _epubShadowConversionService = epubShadowConversionService;
        _comicConverter = comicConverter;
        _trialService = trialService;
        _appEventsService = appEventsService;

        _appDataDirectory = appDataDirectory;
        _comicsDirectory = Path.Combine(_appDataDirectory, "Comics");
        _coversDirectory = Path.Combine(_appDataDirectory, "Covers");

        Directory.CreateDirectory(_comicsDirectory);
        Directory.CreateDirectory(_coversDirectory);

        _epubShadowConversionService.ConversionFinalized += (_, _) => OnLibraryChanged();
    }

    /// <summary>
    /// Gets the comics directory path
    /// </summary>
    public string ComicsDirectory => _comicsDirectory;

    /// <summary>
    /// Defers LibraryChanged notifications until the returned scope is disposed.
    /// Nested scopes are supported and only raise a single change event when the outermost scope completes.
    /// </summary>
    public IDisposable DeferLibraryChanged()
    {
        lock (_libraryChangedLock)
        {
            _deferredLibraryChangedCount++;
        }

        return new DeferredLibraryChangedScope(this);
    }

    internal bool IsAppOwnedSourcePath(string filePath)
    {
        return IsPathWithinDirectory(filePath, _appDataDirectory);
    }

    private static bool IsPathWithinDirectory(string filePath, string directoryPath)
    {
        var fullFilePath = Path.GetFullPath(filePath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullDirectoryPath = Path.GetFullPath(directoryPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        return fullFilePath.StartsWith(fullDirectoryPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(fullFilePath, fullDirectoryPath, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task DeleteManagedSourceFileAsync(string filePath)
    {
        for (int i = 0; i < 5; i++)
        {
            try
            {
                File.Delete(filePath);
                return;
            }
            catch
            {
                await Task.Delay(500);
            }
        }

        System.Diagnostics.Debug.WriteLine($"Warning: Failed to delete managed source file '{filePath}' after conversion.");
    }

    private UnsupportedFormatHandlingMode GetUnsupportedFormatHandlingMode()
    {
        return _settingsService.LoadSettings().UnsupportedFormatHandlingMode;
    }

    private bool ShouldRenderUnsupportedFormatWhileReading(ComicFormat format)
    {
        return GetUnsupportedFormatHandlingMode() == UnsupportedFormatHandlingMode.ConvertWhileReading &&
               (format == ComicFormat.Pdf || format == ComicFormat.Epub);
    }

    /// <summary>
    /// Gets all comics in the local library
    /// </summary>
    public Task<List<Comic>> GetAllComicsAsync()
    {
        return _databaseService.GetComicsAsync();
    }

    /// <summary>
    /// Checks if all comic files exist and removes missing ones from the library.
    /// A comic is only removed when its folder is still there: comics are read where they were imported, and a folder
    /// which is gone as a whole is usually a USB drive, SD card or network share which is not connected right now.
    /// Before, starting the app without that drive removed all its comics, with their reading progress and favourites.
    /// </summary>
    public async Task<int> CleanupMissingFilesAsync()
    {
        var comics = await _databaseService.GetComicsAsync();
        var missingComics = comics.Where(IsComicFileGone).ToList();

        foreach (var comic in missingComics)
        {
            await _databaseService.DeleteComicAsync(comic);

            if (!string.IsNullOrEmpty(comic.CoverPath) && File.Exists(comic.CoverPath))
            {
                try { File.Delete(comic.CoverPath); } catch { /* Ignore cleanup errors */ }
            }
        }

        return missingComics.Count;
    }

    private static bool IsComicFileGone(Comic comic)
    {
        if (string.IsNullOrEmpty(comic.FilePath) || File.Exists(comic.FilePath) || Directory.Exists(comic.FilePath))
        {
            return false;
        }

        var directory = Path.GetDirectoryName(comic.FilePath);
        return !string.IsNullOrEmpty(directory) && Directory.Exists(directory);
    }

    /// <summary>
    /// Gets recently read or added comics
    /// </summary>
    public Task<List<Comic>> GetRecentComicsAsync(int count = 10)
    {
        return _databaseService.GetRecentComicsAsync(count);
    }

    /// <summary>
    /// Gets comics that are currently being read
    /// </summary>
    public Task<List<Comic>> GetInProgressComicsAsync()
    {
        return _databaseService.GetInProgressComicsAsync();
    }

    /// <summary>
    /// Gets comics that have been completely read
    /// </summary>
    public Task<List<Comic>> GetCompletedComicsAsync()
    {
        return _databaseService.GetCompletedComicsAsync();
    }

    /// <summary>
    /// Gets comics that haven't been started yet
    /// </summary>
    public Task<List<Comic>> GetNewComicsAsync()
    {
        return _databaseService.GetNewComicsAsync();
    }

    /// <summary>
    /// Gets all comics downloaded from a specific Komga server
    /// </summary>
    public Task<List<Comic>> GetComicsByServerIdAsync(int serverId)
    {
        return _databaseService.GetComicsByServerIdAsync(serverId);
    }

    /// <summary>
    /// Gets a comic by Komga ID or hash
    /// </summary>
    public Task<Comic?> GetComicByRemoteBookIdOrHashAsync(string komgaId, string? fileHash)
    {
        return _databaseService.GetComicByRemoteBookIdOrHashAsync(komgaId, fileHash);
    }

    /// <summary>
    /// Gets a comic by ID
    /// </summary>
    public Task<Comic?> GetComicAsync(int id)
    {
        return _databaseService.GetComicAsync(id);
    }

    /// <summary>
    /// Gets the next locally available comic in the same series, based on library series ordering.
    /// </summary>
    public async Task<Comic?> GetNextComicInSeriesAsync(int comicId)
    {
        var currentComic = await _databaseService.GetComicAsync(comicId);
        if (currentComic is null || string.IsNullOrWhiteSpace(currentComic.SeriesName))
        {
            return null;
        }

        var normalizedSeriesName = NormalizeSeriesName(currentComic.SeriesName);
        var orderedSeriesComics = ComicSeriesOrder.Order((await _databaseService.GetComicsAsync())
                .Where(comic => !string.IsNullOrWhiteSpace(comic.SeriesName) &&
                                string.Equals(NormalizeSeriesName(comic.SeriesName!), normalizedSeriesName, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var currentIndex = orderedSeriesComics.FindIndex(comic => comic.Id == comicId);
        if (currentIndex < 0 || currentIndex >= orderedSeriesComics.Count - 1)
        {
            return null;
        }

        return orderedSeriesComics[currentIndex + 1];
    }

    /// <summary>
    /// Searches comics by title, series name, or authors
    /// </summary>
    public Task<List<Comic>> SearchComicsAsync(string searchText)
    {
        return _databaseService.SearchComicsAsync(searchText);
    }

    private static string? NormalizeSeriesName(string? seriesName)
    {
        if (string.IsNullOrWhiteSpace(seriesName))
        {
            return null;
        }

        return string.Join(' ', seriesName
            .Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// Toggle the read/unread status of a comic
    /// </summary>
    public Task ToggleReadStatusAsync(int comicId)
    {
        return _databaseService.ToggleReadStatusAsync(comicId);
    }

    /// <summary>
    /// Gets comics marked as favorites
    /// </summary>
    public Task<List<Comic>> GetFavoriteComicsAsync()
    {
        return _databaseService.GetFavoriteComicsAsync();
    }

    /// <summary>
    /// Toggle the favorite status of a comic
    /// </summary>
    public Task ToggleFavoriteAsync(int comicId)
    {
        return _databaseService.ToggleFavoriteAsync(comicId);
    }

    /// <summary>
    /// Remembers that the suggestion to read the comic without guided reading was shown
    /// </summary>
    public Task SetGuidedReadingHintAnsweredAsync(int comicId)
    {
        return _databaseService.SetGuidedReadingHintAnsweredAsync(comicId);
    }

    /// <summary>
    /// Gets the ComicInfo metadata from a comic file
    /// </summary>
    /// <param name="filePath">Path to the comic file</param>
    /// <returns>ComicInfo if found, null otherwise</returns>
    public async Task<ComicInfo?> GetComicInfoAsync(string filePath)
    {
        var format = ComicReaderService.GetComicFormat(filePath);
        return format switch
        {
            ComicFormat.Pdf => await _pdfConverter.ExtractComicInfoAsync(filePath),
            ComicFormat.Epub => await _epubConverter.ExtractComicInfoAsync(filePath),
            _ => await _comicConverter.ExtractComicInfoAsync(filePath)
        };
    }

    /// <summary>
    /// The ComicInfo of a comic of the library: what the user saved in the app when the file cannot take it
    /// (<see cref="StoredComicInfo"/>), else the file's own. The pages always come from the file. To show or edit a comic's details, use
    /// <see cref="ComicDetailsService"/>, which adds what the library and the catalogues know.
    /// </summary>
    public async Task<ComicInfo?> GetComicInfoAsync(Comic comic)
    {
        if (await _databaseService.GetStoredComicInfoAsync(comic.Id) is not { } xml || ComicInfoXmlService.FromXml(xml) is not { } stored)
        {
            return await GetComicInfoAsync(comic.FilePath);
        }
        ComicInfo? file = null;
        try
        {
            file = await GetComicInfoAsync(comic.FilePath);
        }
        catch (Exception ex)
        {
            Logger.Info($"No ComicInfo.xml read from {comic.FilePath}: {ex.Message}");
        }
        stored.Pages = file?.Pages;
        return stored;
    }

    /// <summary>
    /// Imports a local comic file into the library
    /// </summary>
    /// <param name="filePath">The comic file</param>
    /// <param name="progress">0-1</param>
    /// <param name="seriesNameFallback">The series when the comic has no ComicInfo series</param>
    /// <param name="titleSuffix">Added to the title as " (suffix)", e.g. "edited" for a copy made with the editor: it
    /// has the same metadata and cover as the original, without it both look the same in the library</param>
    /// <param name="openFirst">The comic is opened right away ("Open with"): only do what the reader needs, the cover and a
    /// conversion (PDF, solid CBR/CB7) follow in the background. <see cref="ComicFileReplaced"/> tells when the comic
    /// was converted. A text EPUB is rendered while reading, whatever the settings say about imports.</param>
    public async Task<Comic> ImportLocalComicAsync(string filePath, IProgress<double>? progress = null, string? seriesNameFallback = null, string? titleSuffix = null, bool openFirst = false)
    {
        // Check if already imported
        var existing = await _databaseService.GetComicByFilePathAsync(filePath) ??
                       await _databaseService.GetComicBySourcePathAsync(filePath);
        if (existing is not null && (existing.FilePath == filePath || File.Exists(existing.FilePath)))
        {
            if (openFirst && existing.FilePath == filePath)
            {
                // Its conversion was cut off when the app was closed
                await StartConversionIfNeededAsync(existing, seriesNameFallback, titleSuffix);
            }
            return existing;
        }

        // Enforce local import trial limit (capacity-based)
        if (!await _trialService.CanImportLocalAsync(filePath))
        {
            _trialService.RequestPremiumUnlock();
            throw new InvalidOperationException("TRIAL_LIMIT_REACHED");
        }

        var format = ComicReaderService.GetComicFormat(filePath);
        if (format == ComicFormat.Unknown)
        {
            throw new NotSupportedException("Unsupported comic format.");
        }

        if (openFirst && await ImportBeforeConversionAsync(filePath, format, seriesNameFallback, titleSuffix) is { } unconverted)
        {
            return unconverted;
        }

        var renderWhileReading = ShouldRenderUnsupportedFormatWhileReading(format) || (openFirst && format == ComicFormat.Epub);
        using var importData = await PrepareLocalImportAsync(filePath, format, progress, renderWhileReading);
        var actualFilePath = importData.FilePath;
        // A picture-book EPUB comes back as a CBZ (PictureEpubConverter): only a text EPUB is rendered while reading
        var isLazyEpubImport = format == ComicFormat.Epub && importData.Format == ComicFormat.Epub && renderWhileReading;
        if (isLazyEpubImport)
        {
            progress?.Report(0.75);
            actualFilePath = await _epubShadowConversionService.StoreManagedSourceAsync(actualFilePath);
            progress?.Report(0.9);
        }

        var sourcePath = GetSourcePathToRemember(filePath, actualFilePath);
        if (!string.Equals(actualFilePath, filePath, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(filePath) &&
            IsAppOwnedSourcePath(filePath))
        {
            await DeleteManagedSourceFileAsync(filePath);
        }

        // Generate a unique ID for the cover filename
        var coverId = Guid.NewGuid().ToString();

        // Extract cover to the unified covers directory with unique filename
        string? coverPath = null;
        // The original image of an EPUB cover is kept, its file name is only known once it was looked at
        var makeCoverLater = openFirst && !isLazyEpubImport && importData.CoverImageStream is not null;
        if (makeCoverLater)
        {
            coverPath = GetCoverThumbnailPath(coverId);
        }
        else if (importData.CoverImageStream is not null)
        {
            try
            {
                coverPath = isLazyEpubImport
                    ? await CreateCoverImageAsync(importData.CoverImageStream, coverId, preferOriginal: true)
                    : await CreateCoverThumbnailAsync(importData.CoverImageStream, coverId);
            }
            catch
            {
                // Cover extraction failed, continue without cover
            }
        }

        var comic = await BuildLocalComicAsync(filePath, importData, seriesNameFallback, titleSuffix);
        comic.FilePath = actualFilePath;
        comic.SourcePath = sourcePath;
        comic.CoverPath = coverPath;

        await _databaseService.SaveComicAsync(comic);

        if (isLazyEpubImport)
        {
            await _epubShadowConversionService.InitializePendingConversionAsync(comic, importData.ComicInfo);
            progress?.Report(1);
        }

        if (makeCoverLater && importData.DetachCoverImageStream() is { } coverStream)
        {
            // Tells about the import when it is done: what then starts (the barcode search) reads the comic as well
            _ = CreateCoverInBackgroundAsync(coverStream, comic.Id, coverId, filePath);
        }
        else
        {
            _appEventsService.RaiseLocalComicImported(filePath);
        }

        OnLibraryChanged();
        return comic;
    }

    /// <summary>
    /// The file the user knows, when the library reads a converted copy of it: opening it again then finds the comic. Not for
    /// the app's own copies, those are deleted and another file can get the same path.
    /// </summary>
    private string? GetSourcePathToRemember(string filePath, string actualFilePath) =>
        string.Equals(actualFilePath, filePath, StringComparison.OrdinalIgnoreCase) || IsAppOwnedSourcePath(filePath) ? null : filePath;

    /// <summary>
    /// Adds a comic which has to be converted (<see cref="PrepareLocalImportAsync"/>) as it is, so it can be read at once,
    /// and converts it in the background.
    /// </summary>
    /// <returns>null when the format needs no conversion, or can't be read before it</returns>
    private async Task<Comic?> ImportBeforeConversionAsync(string filePath, ComicFormat format, string? seriesNameFallback, string? titleSuffix)
    {
        if (!await IsConvertedAfterOpeningAsync(filePath, format))
        {
            return null;
        }

        // The reader opens the file next, it finds what was read here in the cache
        var (pageCount, fileSize) = await _comicReaderService.GetComicInfoAsync(filePath);
        if (pageCount <= 0)
        {
            return null;
        }

        using var importData = new ComicImportData { FilePath = filePath, Format = format, PageCount = pageCount, FileSize = fileSize };
        var comic = await BuildLocalComicAsync(filePath, importData, seriesNameFallback, titleSuffix);
        await _databaseService.SaveComicAsync(comic);
        await StartConversionIfNeededAsync(comic, seriesNameFallback, titleSuffix);

        OnLibraryChanged();
        return comic;
    }

    private async Task<bool> IsConvertedAfterOpeningAsync(string filePath, ComicFormat format) => format switch
    {
        ComicFormat.Pdf => !ShouldRenderUnsupportedFormatWhileReading(format),
        ComicFormat.Cbr or ComicFormat.Cb7 => await Task.Run(() => ComicConverterService.NeedsConversion(filePath)),
        _ => false
    };

    private async Task StartConversionIfNeededAsync(Comic comic, string? seriesNameFallback, string? titleSuffix)
    {
        if (await IsConvertedAfterOpeningAsync(comic.FilePath, comic.Format) && _convertingComics.TryAdd(comic.Id, 0))
        {
            _ = ConvertInBackgroundAsync(comic.Id, comic.FilePath, comic.Format, seriesNameFallback, titleSuffix);
        }
    }

    /// <summary>
    /// Converts a comic which was added by <see cref="ImportBeforeConversionAsync"/>, and adds the cover and the details of its
    /// ComicInfo.xml. When this fails (or the app is closed before it is done) the comic stays readable as it is.
    /// </summary>
    private async Task ConvertInBackgroundAsync(int comicId, string filePath, ComicFormat format, string? seriesNameFallback, string? titleSuffix)
    {
        try
        {
            using var importData = await Task.Run(() => PrepareLocalImportAsync(filePath, format, progress: null, renderWhileReading: false));
            using var withoutDetails = new ComicImportData { FilePath = filePath, Format = format };
            var unconverted = await BuildLocalComicAsync(filePath, withoutDetails, seriesNameFallback, titleSuffix);
            var converted = await BuildLocalComicAsync(filePath, importData, seriesNameFallback, titleSuffix);
            converted.Id = comicId;
            converted.SourcePath = GetSourcePathToRemember(filePath, converted.FilePath);
            if (importData.CoverImageStream is { } coverStream)
            {
                try
                {
                    converted.CoverPath = await CreateCoverThumbnailAsync(coverStream, Guid.NewGuid().ToString());
                }
                catch (Exception ex)
                {
                    Logger.Warning($"No cover made for {filePath}: {ex.Message}");
                }
            }

            if (!await _databaseService.ReplaceComicFileAsync(converted, unconverted))
            {
                // The comic was removed meanwhile
                CleanupPartialFile(converted.FilePath);
                CleanupPartialFile(converted.CoverPath);
                return;
            }

            ComicFileReplaced?.Invoke(this, comicId);
            if (IsAppOwnedSourcePath(filePath))
            {
                await DeleteManagedSourceFileAsync(filePath);
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"Converting {filePath} in the background failed, it is read as it is", ex);
        }
        finally
        {
            _convertingComics.TryRemove(comicId, out _);
        }

        _appEventsService.RaiseLocalComicImported(filePath);
        OnLibraryChanged();
    }

    /// <summary>
    /// The library entry of a local comic: ComicInfo.xml wins, the file name (read like StripWolf Server does) fills what it
    /// leaves empty
    /// </summary>
    private async Task<Comic> BuildLocalComicAsync(string filePath, ComicImportData importData, string? seriesNameFallback, string? titleSuffix)
    {
        var comicInfo = importData.ComicInfo;
        var fileName = LocalComicNames.Parse(filePath);
        var title = !string.IsNullOrWhiteSpace(comicInfo?.Title)
            ? comicInfo.Title
            : fileName.DisplayTitle;
        if (!string.IsNullOrWhiteSpace(titleSuffix) && !title.EndsWith($"({titleSuffix})", StringComparison.OrdinalIgnoreCase))
        {
            title = $"{title} ({titleSuffix})";
        }

        var seriesName = !string.IsNullOrWhiteSpace(comicInfo?.Series)
            ? comicInfo.Series
            : LocalComicNames.ChooseSeries(NormalizeSeriesName(seriesNameFallback), fileName, await _databaseService.GetSeriesNamesAsync());
        float? number = fileName.NumberSort;
        // Invariant culture: ComicInfo numbers use a dot ("1.5"), with a German UI the current culture turned it into 15
        if (!string.IsNullOrEmpty(comicInfo?.Number) && float.TryParse(comicInfo.Number, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedNumber))
        {
            number = parsedNumber;
        }

        return new Comic
        {
            Title = title,
            SeriesName = seriesName,
            Number = number,
            Summary = comicInfo?.Summary,
            Publisher = !string.IsNullOrWhiteSpace(comicInfo?.Publisher) ? comicInfo.Publisher : fileName.Publisher,
            Authors = comicInfo?.GetSimpleAuthors(),
            ReleaseDate = comicInfo?.GetReleaseDate() ?? LocalComicNames.ReleaseDate(fileName),
            FilePath = importData.FilePath,
            PageCount = importData.PageCount,
            FileSize = importData.FileSize,
            Format = importData.Format,
            Source = ComicSource.Local,
            AddedDate = DateTime.UtcNow
        };
    }

    /// <summary>
    /// Downloads a Komga book to the managed comics directory without importing it into the library yet.
    /// Returns null when the book is already present in the library.
    /// </summary>
    public async Task<KomgaDownloadedFile?> DownloadKomgaBookAsync(
        KomgaBook book,
        int? serverId = null,
        IProgress<double>? progress = null,
        IProgress<KomgaDownloadProgress>? detailedProgress = null,
        CancellationToken cancellationToken = default,
        bool isUpdate = false)
    {
        if (_networkConnectionService.IsConnectionMetered() && !_settingsService.LoadSettings().AllowMeteredKomgaDownloads)
        {
            throw new InvalidOperationException("Downloads on metered connections are disabled. Enable the setting to allow this.");
        }

        // Enforce Komga download trial limit (capacity-based), an update replaces a comic which is already counted
        if (!isUpdate && !await _trialService.CanDownloadKomgaAsync())
        {
            _trialService.RequestPremiumUnlock();
            throw new InvalidOperationException("TRIAL_LIMIT_REACHED");
        }

        if (!isUpdate)
        {
            var existing = await _databaseService.GetComicByRemoteBookIdOrHashAsync(book.Id, book.FileHash);
            if (existing is not null)
            {
                return null;
            }
        }

        var filePath = GetKomgaDownloadFilePath(book);

        try
        {
            var komgaApiService = ResolveKomgaApiService(serverId);
            var downloadResult = await komgaApiService.DownloadBookToFileAsync(book.Id, filePath, progress, detailedProgress, cancellationToken);
            if (!downloadResult.Success)
            {
                throw new Exception(downloadResult.ErrorMessage ?? "Failed to download comic from the server");
            }

            cancellationToken.ThrowIfCancellationRequested();

            var format = ComicReaderService.GetComicFormat(filePath);
            _appEventsService.RaiseKomgaBookDownloaded(book.Id);
            return new KomgaDownloadedFile
            {
                Book = book,
                ServerId = serverId,
                FilePath = filePath,
                Format = format,
                RequiresConversion = RequiresKomgaConversion(filePath, format)
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            throw;
        }
    }

    public void CleanupPendingDownload(KomgaBook book)
    {
        var filePath = GetKomgaDownloadFilePath(book);
        CleanupPartialFile(filePath);
        CleanupPartialFile(filePath + ".partial");
        CleanupPartialFile(filePath + ".partial.validator");
    }

    private string GetKomgaDownloadFilePath(KomgaBook book)
    {
        var extension = GetKomgaDownloadExtension(book);
        // The book id makes the name unique: two books with the same series and name (different libraries or
        // servers) used to overwrite each other's download.
        var fileName = SanitizeFileName($"{book.SeriesTitle} - {book.Name} [{book.Id}]{extension}");
        return Path.Combine(_comicsDirectory, fileName);
    }

    /// <summary>
    /// The pages a StripWolf Server marks to skip, stored with a downloaded book so they are also skipped offline
    /// </summary>
    /// <returns>See <see cref="Comic.ServerSkippedPages"/>; null when the server wasn't asked or couldn't answer</returns>
    private static async Task<string?> ReadServerSkippedPagesAsync(KomgaApiService komgaApiService, string bookId, int pageCount, CancellationToken cancellationToken)
    {
        try
        {
            var skipped = await komgaApiService.GetStripWolfSkippedPagesAsync(bookId, pageCount, cancellationToken);
            return skipped is null ? null : ServerSkippedPageList.Format(skipped);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Optional: the reader asks again when the book is opened
            return null;
        }
    }

    private KomgaApiService ResolveKomgaApiService(int? serverId)
    {
        var settings = _settingsService.LoadSettings();
        var resolvedServerId = serverId ?? settings.ActiveServerId;
        var server = settings.Servers.FirstOrDefault(configuredServer => configuredServer.Id == resolvedServerId);
        if (server is null)
        {
            throw new InvalidOperationException("No configured Komga server available for this operation.");
        }

        return _komgaApiServiceFactory.GetForServer(server);
    }

    /// <summary>
    /// Imports a previously downloaded Komga file into the library, converting it when needed.
    /// </summary>
    /// <param name="isUpdate">Imports even though the book is in the library (<see cref="UpdateKomgaComicAsync"/>)</param>
    public async Task<Comic> ImportDownloadedKomgaBookAsync(KomgaDownloadedFile downloadedFile, IProgress<double>? progress = null, CancellationToken cancellationToken = default, bool isUpdate = false)
    {
        var existing = isUpdate ? null : await _databaseService.GetComicByRemoteBookIdOrHashAsync(downloadedFile.Book.Id, downloadedFile.Book.FileHash);
        if (existing is not null)
        {
            if (!string.Equals(existing.FilePath, downloadedFile.FilePath, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(downloadedFile.FilePath) &&
                IsAppOwnedSourcePath(downloadedFile.FilePath))
            {
                await DeleteManagedSourceFileAsync(downloadedFile.FilePath);
            }

            return existing;
        }

        var filePath = downloadedFile.FilePath;
        var actualFilePath = filePath;
        string? coverPath = null;
        ComicImportData? convertedImportData = null;
        var pageCount = downloadedFile.Book.Media?.PagesCount ?? 0;
        var fileSize = downloadedFile.Book.SizeBytes;
        var needsConversion = downloadedFile.RequiresConversion;
        var renderWhileReading = needsConversion && ShouldRenderUnsupportedFormatWhileReading(downloadedFile.Format);

        try
        {
            if (needsConversion)
            {
                if (downloadedFile.Format == ComicFormat.Pdf)
                {
                    convertedImportData = renderWhileReading
                        ? await _pdfConverter.AnalyzePdfForImportAsync(filePath)
                        : await _pdfConverter.ConvertPdfToCbzForImportAsync(filePath, _comicsDirectory, progress);
                }
                else if (downloadedFile.Format == ComicFormat.Epub)
                {
                    convertedImportData = renderWhileReading
                        ? await _epubConverter.AnalyzeEpubForImportAsync(filePath, progress: progress, cancellationToken: cancellationToken, pictureBookDirectory: _comicsDirectory)
                        : await _epubConverter.ConvertEpubToCbzForImportAsync(filePath, _comicsDirectory, progress: progress, cancellationToken: cancellationToken);
                }
                else
                {
                    convertedImportData = await _comicConverter.ConvertToCbzForImportAsync(filePath, _comicsDirectory, progress);
                }

                actualFilePath = convertedImportData.FilePath;
                cancellationToken.ThrowIfCancellationRequested();

                if (!string.Equals(actualFilePath, filePath, StringComparison.OrdinalIgnoreCase) && File.Exists(filePath))
                {
                    var deleted = false;
                    for (var attempt = 0; attempt < 5; attempt++)
                    {
                        try
                        {
                            File.Delete(filePath);
                            deleted = true;
                            break;
                        }
                        catch
                        {
                            await Task.Delay(500, cancellationToken);
                        }
                    }

                    if (!deleted)
                    {
                        System.Diagnostics.Debug.WriteLine($"Warning: Failed to delete original file '{filePath}' after conversion.");
                    }
                }

                pageCount = convertedImportData.PageCount;
                fileSize = convertedImportData.FileSize;
            }

            cancellationToken.ThrowIfCancellationRequested();

            var comicInfo = convertedImportData?.ComicInfo;
            if (comicInfo is null)
            {
                try
                {
                    comicInfo = await GetComicInfoAsync(actualFilePath);
                }
                catch
                {
                    // ComicInfo extraction failed, continue without it
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            var komgaApiService = ResolveKomgaApiService(downloadedFile.ServerId);
            var thumbnailData = await komgaApiService.GetBookThumbnailAsync(downloadedFile.Book.Id, cancellationToken);
            if (thumbnailData is not null)
            {
                coverPath = Path.Combine(_coversDirectory, $"{downloadedFile.Book.Id}.jpg");
                await File.WriteAllBytesAsync(coverPath, thumbnailData, cancellationToken);
            }
            else
            {
                try
                {
                    if (convertedImportData?.CoverImageStream is not null)
                    {
                        coverPath = renderWhileReading && downloadedFile.Format == ComicFormat.Epub && convertedImportData?.Format == ComicFormat.Epub
                            ? await CreateCoverImageAsync(convertedImportData.CoverImageStream, downloadedFile.Book.Id, preferOriginal: true)
                            : await CreateCoverThumbnailAsync(convertedImportData.CoverImageStream, downloadedFile.Book.Id);
                    }
                    else
                    {
                        coverPath = await ExtractCoverToUnifiedDirectoryAsync(actualFilePath, downloadedFile.Book.Id);
                    }
                }
                catch
                {
                    // Cover extraction failed, continue without cover
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            DateTime? releaseDate = null;
            if (!string.IsNullOrEmpty(downloadedFile.Book.Metadata?.ReleaseDate) &&
                DateTime.TryParse(downloadedFile.Book.Metadata.ReleaseDate, out var parsed))
            {
                releaseDate = parsed;
            }

            var comic = new Comic
            {
                RemoteBookId = downloadedFile.Book.Id,
                RemoteFileHash = downloadedFile.Book.FileHash,
                RemoteFileSize = downloadedFile.Book.SizeBytes > 0 ? downloadedFile.Book.SizeBytes : null,
                RemoteFileLastModified = KomgaFileChange.NormalizeFileLastModified(downloadedFile.Book.FileLastModified),
                RemoteSeriesId = downloadedFile.Book.SeriesId,
                Title = downloadedFile.Book.Title,
                SeriesName = downloadedFile.Book.SeriesTitle,
                // The book's own number; Book.Number is only its position in the series ("Part 1" as the 4th book is 4)
                Number = downloadedFile.Book.Metadata?.NumberSort ?? downloadedFile.Book.Number,
                Summary = downloadedFile.Book.Metadata?.Summary,
                Authors = downloadedFile.Book.Metadata?.Authors is not null
                    ? string.Join(", ", downloadedFile.Book.Metadata.Authors.Select(author => author.Name))
                    : null,
                ReleaseDate = releaseDate,
                FilePath = actualFilePath,
                PageCount = pageCount,
                FileSize = fileSize,
                CoverPath = coverPath,
                Format = convertedImportData?.Format ?? (needsConversion ? ComicFormat.Cbz : downloadedFile.Format),
                Source = ComicSource.Server,
                AddedDate = DateTime.UtcNow,
                CurrentPage = downloadedFile.Book.ReadProgress?.Page ?? 0,
                IsCompleted = downloadedFile.Book.ReadProgress?.Completed ?? false,
                ServerId = downloadedFile.ServerId,
                ServerSkippedPages = await ReadServerSkippedPagesAsync(komgaApiService, downloadedFile.Book.Id, pageCount, cancellationToken)
            };

            if (comicInfo == null)
            {
                var newInfo = CreateComicInfoFromKomgaBook(downloadedFile.Book);
                await WriteComicInfoSidecarAsync(newInfo, actualFilePath);
            }

            cancellationToken.ThrowIfCancellationRequested();

            await _databaseService.SaveComicAsync(comic);
            if (comic.ServerId is { } comicServerId)
            {
                // Wanted again: only the user downloads a book that was dismissed
                await _databaseService.DeleteDismissedDownloadAsync(comicServerId, downloadedFile.Book.Id);
            }

            if (renderWhileReading && downloadedFile.Format == ComicFormat.Epub && convertedImportData?.Format == ComicFormat.Epub)
            {
                progress?.Report(0.9);
                await _epubShadowConversionService.InitializePendingConversionAsync(comic, comicInfo);
                progress?.Report(1);
            }

            OnLibraryChanged();
            return comic;
        }
        catch (OperationCanceledException)
        {
            CleanupPartialFile(actualFilePath);
            if (!string.Equals(actualFilePath, filePath, StringComparison.OrdinalIgnoreCase))
            {
                CleanupPartialFile(filePath);
            }

            if (!string.IsNullOrEmpty(coverPath))
            {
                CleanupPartialFile(coverPath);
            }

            throw;
        }
        finally
        {
            convertedImportData?.Dispose();
        }
    }

    /// <summary>
    /// Stores what is known about the server file of a downloaded Komga book (hash, size, time, replaced)
    /// </summary>
    /// <param name="notifyLibraryChanged">True when the library shows something new (the replaced state)</param>
    public async Task SaveKomgaFileStateAsync(Comic comic, bool notifyLibraryChanged)
    {
        await _databaseService.UpdateRemoteFileStateAsync(comic);
        if (notifyLibraryChanged)
        {
            OnLibraryChanged();
        }
    }

    /// <summary>
    /// Stores the pages a StripWolf Server marks to skip (<see cref="Comic.ServerSkippedPages"/>)
    /// </summary>
    public Task SaveServerSkippedPagesAsync(Comic comic) => _databaseService.UpdateServerSkippedPagesAsync(comic);

    /// <summary>
    /// Downloads the current version of a Komga comic whose file was replaced on the server and replaces the local copy.
    /// The library entry is kept (favorite, added date, series grouping); the reading progress is kept when the page
    /// count didn't change, otherwise Komga's progress for the new file is taken (Komga resets it then).
    /// The old file is restored when the download or the import fails.
    /// </summary>
    public async Task<Comic> UpdateKomgaComicAsync(Comic comic, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        if (comic.Source != ComicSource.Server || string.IsNullOrEmpty(comic.RemoteBookId))
        {
            throw new InvalidOperationException("Only comics downloaded from Komga can be updated from Komga.");
        }

        var komgaApiService = ResolveKomgaApiService(comic.ServerId);
        var book = await komgaApiService.GetBookAsync(comic.RemoteBookId)
            ?? throw new InvalidOperationException(Resources.Loc.Instance.KomgaBookNotOnServer);

        // No flicker of a second entry while the new file is imported
        using var deferredLibraryChanged = DeferLibraryChanged();

        var oldFilePath = comic.FilePath;
        var backupPath = oldFilePath + ".update-backup";
        var hasBackup = false;
        if (File.Exists(oldFilePath))
        {
            // The new download can have the same name (same book id and extension)
            File.Move(oldFilePath, backupPath, overwrite: true);
            hasBackup = true;
        }

        Comic imported;
        try
        {
            var downloadedFile = await DownloadKomgaBookAsync(book, comic.ServerId, progress is null ? null : new Progress<double>(value => progress.Report(value * 0.8)),
                cancellationToken: cancellationToken, isUpdate: true)
                ?? throw new InvalidOperationException("Failed to download comic from the server");
            imported = await ImportDownloadedKomgaBookAsync(downloadedFile, progress is null ? null : new Progress<double>(value => progress.Report(0.8 + value * 0.2)),
                cancellationToken, isUpdate: true);
        }
        catch
        {
            CleanupPendingDownload(book);
            if (hasBackup)
            {
                File.Move(backupPath, oldFilePath, overwrite: true);
            }
            throw;
        }

        // The rendered pages of the old EPUB don't belong to the new file
        await _epubShadowConversionService.DeleteConversionArtifactsAsync(comic.Id);

        var oldCoverPath = comic.CoverPath;
        var pageCountChanged = imported.PageCount != comic.PageCount;
        comic.FilePath = imported.FilePath;
        comic.PageCount = imported.PageCount;
        comic.FileSize = imported.FileSize;
        comic.Format = imported.Format;
        comic.CoverPath = imported.CoverPath ?? comic.CoverPath;
        comic.RemoteFileHash = imported.RemoteFileHash;
        comic.RemoteFileSize = imported.RemoteFileSize;
        comic.RemoteFileLastModified = imported.RemoteFileLastModified;
        comic.RemoteSeriesId = imported.RemoteSeriesId;
        comic.ServerSkippedPages = imported.ServerSkippedPages;
        comic.ServerBookmarksLoaded = false;
        comic.RemoteFileReplaced = false;

        if (pageCountChanged)
        {
            // The local page refers to the old file. Komga reset its progress when it analyzed the new file, or has
            // progress for the new file from another device.
            var readProgress = book.ReadProgress;
            comic.CurrentPage = readProgress is null ? 0 : Math.Clamp(readProgress.Page - 1, 0, Math.Max(0, comic.PageCount - 1));
            comic.IsCompleted = readProgress?.Completed ?? false;
            comic.ReadProgressLastModified = readProgress?.LastModified.ToUniversalTime() ?? DateTime.UtcNow;
            await _databaseService.DeletePendingReadProgressAsync(comic.Id);
        }
        else if (comic.PageCount > 0 && comic.CurrentPage >= comic.PageCount)
        {
            comic.CurrentPage = comic.PageCount - 1;
        }

        await _databaseService.SaveComicAsync(comic);

        // The import created a second entry for the new file, its data is now in the existing entry
        var importedConversion = await _databaseService.GetEpubConversionStateAsync(imported.Id);
        if (importedConversion is not null)
        {
            await _epubShadowConversionService.DeleteConversionArtifactsAsync(imported.Id);
        }
        await _databaseService.DeleteComicAsync(imported);
        if (importedConversion is not null)
        {
            await _epubShadowConversionService.InitializePendingConversionAsync(comic, null, cancellationToken);
        }

        if (hasBackup)
        {
            CleanupPartialFile(backupPath);
        }

        if (!string.IsNullOrEmpty(oldCoverPath) &&
            !string.Equals(oldCoverPath, comic.CoverPath, StringComparison.OrdinalIgnoreCase))
        {
            CleanupPartialFile(oldCoverPath);
        }

        OnLibraryChanged();
        return comic;
    }

    /// <summary>
    /// Downloads a comic from Komga and adds it to the library.
    /// </summary>
    public async Task<Comic> DownloadFromKomgaAsync(KomgaBook book, int? serverId = null, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var downloadedFile = await DownloadKomgaBookAsync(book, serverId, progress, cancellationToken: cancellationToken);
        if (downloadedFile is null)
        {
            return await _databaseService.GetComicByRemoteBookIdOrHashAsync(book.Id, book.FileHash)
                ?? throw new InvalidOperationException($"Komga book '{book.Name}' is already present but could not be reloaded from the library.");
        }

        return await ImportDownloadedKomgaBookAsync(downloadedFile, progress, cancellationToken);
    }

    /// <summary>
    /// Updates reading progress for a comic
    /// </summary>
    /// <summary>
    /// Updates comic metadata in the database and persists it to the ComicInfo.xml file within the archive. Only a CBZ can be written:
    /// for every other format the whole ComicInfo is kept in the app (<see cref="StoredComicInfo"/>).
    /// </summary>
    public async Task UpdateComicMetadataAsync(Comic comic, ComicInfo comicInfo)
    {
        // 1. Update the comic object and database
        comic.Title = !string.IsNullOrWhiteSpace(comicInfo.Title) ? comicInfo.Title : comic.Title;
        comic.SeriesName = !string.IsNullOrWhiteSpace(comicInfo.Series) ? comicInfo.Series : comic.SeriesName;

        if (!string.IsNullOrEmpty(comicInfo.Number) && float.TryParse(comicInfo.Number, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedNumber))
        {
            comic.Number = parsedNumber;
        }

        comic.Summary = comicInfo.Summary;
        comic.Publisher = comicInfo.Publisher;
        comic.Authors = comicInfo.GetSimpleAuthors();
        comic.ReleaseDate = comicInfo.GetReleaseDate();

        await _databaseService.SaveComicAsync(comic);

        // 2. Persist to the file if it's a ZIP/CBZ
        if (comic.Format == ComicFormat.Cbz)
        {
            await WriteComicInfoAsync(comic.FilePath, comicInfo);
            await _databaseService.SaveStoredComicInfoAsync(comic.Id, null);
        }
        else
        {
            await _databaseService.SaveStoredComicInfoAsync(comic.Id, ComicInfoXmlService.ToXml(comicInfo));
        }

        OnLibraryChanged();
    }

    /// <summary>
    /// Fills the empty details of a comic in the library with what the online catalogues know (<see cref="CatalogueDetails"/>). The
    /// comic file is not changed.
    /// </summary>
    public async Task FillComicDetailsAsync(int comicId, BookRecord record)
    {
        if (await _databaseService.GetComicAsync(comicId) is not { } comic)
        {
            return;
        }
        var fill = CatalogueDetails.For(comic, record, await _databaseService.GetSeriesNamesAsync());
        if (!fill.IsEmpty)
        {
            await _databaseService.FillComicDetailsAsync(comic, fill);
            OnLibraryChanged();
        }
    }

    private async Task WriteComicInfoAsync(string filePath, ComicInfo comicInfo)
    {
        await Task.Run(() =>
        {
            // (A Path.GetTempFileName() which was never used nor deleted was removed here: it left a file behind per edit)
            try
            {
                using (var archive = ZipFile.Open(filePath, ZipArchiveMode.Update))
                {
                    // Remove existing ComicInfo.xml if present
                    var existingEntry = archive.Entries.FirstOrDefault(e =>
                        Path.GetFileName(e.FullName).Equals("ComicInfo.xml", StringComparison.OrdinalIgnoreCase));
                    existingEntry?.Delete();

                    // Create new entry
                    var entry = archive.CreateEntry("ComicInfo.xml", CompressionLevel.Optimal);
                    using var entryStream = entry.Open();
                    ComicInfoXmlService.Write(entryStream, comicInfo);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to update ComicInfo.xml for {filePath}: {ex.Message}");
                throw;
            }
        });
    }

    /// <param name="notifyLibraryChanged">
    /// The reader passes false: it saves the progress on every page turn, and a LibraryChanged event makes the
    /// library reload all its sections each time. The library is refreshed when the reader is closed.
    /// </param>
    public async Task UpdateReadingProgressAsync(Comic comic, int currentPage, DateTime? lastModified = null, bool? isCompletedOverride = null, bool notifyLibraryChanged = true)
    {
        if (comic.PageCount <= 0)
        {
            return;
        }

        bool isCompleted;
        if (isCompletedOverride.HasValue)
        {
            isCompleted = isCompletedOverride.Value;
        }
        else
        {
            var conversionState = await _epubShadowConversionService.GetConversionStateAsync(comic.Id);
            isCompleted = conversionState is null && currentPage >= comic.PageCount - 1;
        }

        var effectiveLastModified = (lastModified ?? DateTime.UtcNow).ToUniversalTime();

        await _databaseService.UpdateReadingProgressAsync(comic.Id, currentPage, isCompleted, effectiveLastModified, readHere: lastModified is null);

        comic.CurrentPage = currentPage;
        comic.IsCompleted = isCompleted;
        comic.ReadProgressLastModified = effectiveLastModified;

        if (lastModified == null && comic.Source == ComicSource.Server && !string.IsNullOrEmpty(comic.RemoteBookId) && comic.CanSendReadingProgress)
        {
            await _databaseService.SavePendingReadProgressAsync(
                comic.Id,
                comic.RemoteBookId,
                comic.ServerId,
                currentPage,
                isCompleted,
                effectiveLastModified);
            comic.SyncState = RemoteSyncState.Pending;
        }

        if (notifyLibraryChanged)
        {
            OnLibraryChanged();
        }
    }

    public Task<EpubConversionState?> GetEpubConversionStateAsync(int comicId)
    {
        return _epubShadowConversionService.GetConversionStateAsync(comicId);
    }

    public async Task<Comic> PrepareComicForReadingAsync(Comic comic, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        if (comic.Format != ComicFormat.Epub ||
            !Path.GetExtension(comic.FilePath).Equals(".epub", StringComparison.OrdinalIgnoreCase))
        {
            return comic;
        }

        using var importData = await _epubConverter.ConvertEpubToCbzForImportAsync(
            comic.FilePath,
            _comicsDirectory,
            progress: progress,
            cancellationToken: cancellationToken);

        var originalFilePath = comic.FilePath;
        comic.FilePath = importData.FilePath;
        comic.Format = importData.Format;
        comic.PageCount = importData.PageCount;
        comic.FileSize = importData.FileSize;

        if (!string.Equals(importData.FilePath, originalFilePath, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(originalFilePath) &&
            IsAppOwnedSourcePath(originalFilePath))
        {
            await DeleteManagedSourceFileAsync(originalFilePath);
        }

        await _databaseService.SaveComicAsync(comic);
        OnLibraryChanged();
        return comic;
    }

    public async Task<Comic> ConvertPendingEpubAsync(Comic comic, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var state = await _epubShadowConversionService.GetConversionStateAsync(comic.Id);
        if (state is null)
        {
            return comic;
        }

        await _epubShadowConversionService.StopReadingSessionAsync(comic.Id);

        using var importData = await _epubConverter.ConvertEpubToCbzForImportAsync(
            state.SourceEpubPath,
            _comicsDirectory,
            progress: progress,
            cancellationToken: cancellationToken);

        await _epubShadowConversionService.DeleteConversionArtifactsAsync(comic.Id);

        var originalFilePath = comic.FilePath;
        comic.FilePath = importData.FilePath;
        comic.Format = importData.Format;
        comic.PageCount = importData.PageCount;
        comic.FileSize = importData.FileSize;

        if (!string.Equals(originalFilePath, importData.FilePath, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(originalFilePath) &&
            IsAppOwnedSourcePath(originalFilePath))
        {
            await DeleteManagedSourceFileAsync(originalFilePath);
        }

        await _databaseService.SaveComicAsync(comic);
        OnLibraryChanged();
        return comic;
    }

    /// <summary>
    /// Removes a comic from the library database but keeps the physical file
    /// </summary>
    public async Task RemoveComicFromLibraryAsync(Comic comic)
    {
        await _epubShadowConversionService.DeleteConversionArtifactsAsync(comic.Id);

        // Delete cover (now just a single file in unified covers directory)
        if (!string.IsNullOrEmpty(comic.CoverPath) && File.Exists(comic.CoverPath))
        {
            try
            {
                File.Delete(comic.CoverPath);
            }
            catch
            {
                // Ignore cleanup errors
            }
        }

        await _databaseService.DeleteComicAsync(comic);
        OnLibraryChanged();
    }

    /// <summary>
    /// Deletes a comic from the library
    /// </summary>
    /// <param name="byUser">False when the app removes a read download by itself (<see cref="NextBooksService"/>)</param>
    public async Task DeleteComicAsync(Comic comic, bool byUser = true)
    {
        await _epubShadowConversionService.DeleteConversionArtifactsAsync(comic.Id);

        // If we want to protect the file, e.g. only delete if file is in our managed directory, add this: comic.FilePath.StartsWith(_comicsDirectory)

        if (File.Exists(comic.FilePath))
        {
            File.Delete(comic.FilePath);
        }

        if (comic.Source == ComicSource.Server && IsAppOwnedSourcePath(comic.FilePath))
        {
            // The details of a download without a ComicInfo.xml of its own, see WriteComicInfoSidecarAsync
            CleanupPartialFile(Path.ChangeExtension(comic.FilePath, ".xml"));
        }

        if (byUser && comic is { Source: ComicSource.Server, IsCompleted: false, ServerId: { } serverId, RemoteBookId: { Length: > 0 } bookId })
        {
            await _databaseService.SaveDismissedDownloadAsync(serverId, bookId);
        }

        // Delete cover (now just a single file in unified covers directory)
        if (!string.IsNullOrEmpty(comic.CoverPath) && File.Exists(comic.CoverPath))
        {
            try
            {
                File.Delete(comic.CoverPath);
            }
            catch
            {
                // Ignore cleanup errors
            }
        }

        await _databaseService.DeleteComicAsync(comic);
        OnLibraryChanged();
    }

    /// <summary>
    /// Scans a directory for comic files and imports them
    /// </summary>
    public async Task<List<Comic>> ScanAndImportDirectoryAsync(string directoryPath)
    {
        var comics = new List<Comic>();

        if (!Directory.Exists(directoryPath))
        {
            return comics;
        }

        var files = GetSupportedComicFilesInDirectory(directoryPath);

        using var deferredLibraryChanged = DeferLibraryChanged();
        foreach (var file in files)
        {
            try
            {
                var comic = await ImportLocalComicAsync(file, seriesNameFallback: GetDirectorySeriesNameFallback(file, directoryPath));
                comics.Add(comic);
            }
            catch
            {
                // Skip files that can't be imported
            }
        }

        return comics;
    }

    public static string GetDirectoryDisplayName(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return string.Empty;
        }

        var trimmedPath = Path.TrimEndingDirectorySeparator(directoryPath);
        return Path.GetFileName(trimmedPath);
    }

    public static string GetSuggestedSeriesNameFromDirectory(string directoryPath)
    {
        return GetSuggestedSeriesNameFromDirectoryName(GetDirectoryDisplayName(directoryPath));
    }

    public static string GetSuggestedSeriesNameFromDirectoryName(string directoryName)
    {
        if (string.IsNullOrWhiteSpace(directoryName))
        {
            return string.Empty;
        }

        var match = Regex.Match(directoryName, @"^[A-Za-z0-9_ ]+");
        var candidate = match.Success ? match.Value : string.Empty;
        candidate = candidate.Replace('_', ' ');
        candidate = Regex.Replace(candidate, @"\s+", " ").Trim();
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return string.Empty;
        }

        return CultureInfo.CurrentCulture.TextInfo.ToTitleCase(candidate.ToLower(CultureInfo.CurrentCulture));
    }

    public List<string> GetSupportedComicFilesInDirectory(string directoryPath)
    {
        if (!Directory.Exists(directoryPath))
        {
            return [];
        }

        return Directory.GetFiles(directoryPath, "*.*", SearchOption.AllDirectories)
            .Where(filePath => !ComicConstants.IsIgnoredImportPath(filePath) && ComicConstants.IsSupportedComicFile(filePath))
            .OrderBy(filePath => filePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string? GetDirectorySeriesNameFallback(string filePath, string rootDirectoryPath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(rootDirectoryPath))
        {
            return null;
        }

        var relativeDirectory = Path.GetRelativePath(rootDirectoryPath, Path.GetDirectoryName(filePath) ?? string.Empty);
        if (string.IsNullOrWhiteSpace(relativeDirectory) ||
            relativeDirectory == "." ||
            relativeDirectory.StartsWith("..", StringComparison.Ordinal))
        {
            return null;
        }

        var segments = relativeDirectory
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
            .Where(segment => !segment.Equals(".", StringComparison.Ordinal) &&
                              !segment.Equals("..", StringComparison.Ordinal))
            .ToArray();

        return segments.Length == 0 ? null : string.Join(" / ", segments);
    }

    /// <summary>
    /// Extracts a cover to the unified covers directory with the specified ID as filename
    /// </summary>
    private async Task<ComicImportData> PrepareLocalImportAsync(string filePath, ComicFormat format, IProgress<double>? progress, bool renderWhileReading)
    {
        // Solid CBR/CB7 archives are converted (ComicConverterService.NeedsConversion): reading a page from a solid archive
        // means decompressing everything before it. Non-solid archives and CBT are read as they are.
        var needsConversion = format == ComicFormat.Pdf ||
                               format == ComicFormat.Epub ||
                               ((format is ComicFormat.Cbr or ComicFormat.Cb7) && ComicConverterService.NeedsConversion(filePath));

        if (needsConversion)
        {
            if (format == ComicFormat.Pdf)
            {
                if (renderWhileReading)
                {
                    return await _pdfConverter.AnalyzePdfForImportAsync(filePath);
                }

                return await _pdfConverter.ConvertPdfToCbzForImportAsync(filePath, _comicsDirectory, progress);
            }

            if (format == ComicFormat.Epub)
            {
                if (renderWhileReading)
                {
                    return await _epubConverter.AnalyzeEpubForImportAsync(filePath, progress: progress, pictureBookDirectory: _comicsDirectory);
                }

                return await _epubConverter.ConvertEpubToCbzForImportAsync(filePath, _comicsDirectory, progress: progress);
            }

            return await _comicConverter.ConvertToCbzForImportAsync(filePath, _comicsDirectory, progress);
        }

        return await _comicConverter.AnalyzeArchiveForImportAsync(filePath);
    }

    private async Task<string> ExtractCoverToUnifiedDirectoryAsync(string comicFilePath, string coverId)
    {
        using var coverStream = RecyclableStreamManagerProvider.Manager.GetStream(nameof(LibraryService));
        await _comicReaderService.CopyPageWithoutCacheAsync(comicFilePath, 0, coverStream);
        coverStream.Position = 0;
        return await CreateCoverThumbnailAsync(coverStream, coverId);
    }

    private async Task<string> CreateCoverImageAsync(Stream imageStream, string coverId, bool preferOriginal)
    {
        if (preferOriginal && TryGetImageExtension(imageStream, out var extension))
        {
            var coverPath = Path.Combine(_coversDirectory, $"{coverId}{extension}");
            if (imageStream.CanSeek)
            {
                imageStream.Position = 0;
            }

            await using var outputStream = File.Create(coverPath);
            await imageStream.CopyToAsync(outputStream);
            return coverPath;
        }

        return await CreateCoverThumbnailAsync(imageStream, coverId);
    }

    private string GetCoverThumbnailPath(string coverId) => Path.Combine(_coversDirectory, $"{coverId}.jpg");

    /// <summary>
    /// Makes the cover of a comic which was saved with its path already (<see cref="GetCoverThumbnailPath"/>)
    /// </summary>
    private async Task CreateCoverInBackgroundAsync(Stream imageStream, int comicId, string coverId, string filePath)
    {
        await using (imageStream)
        {
            try
            {
                await CreateCoverThumbnailAsync(imageStream, coverId);
            }
            catch (Exception ex)
            {
                Logger.Warning($"No cover made for comic {comicId}: {ex.Message}");
                try
                {
                    await _databaseService.ClearCoverPathAsync(comicId);
                }
                catch (Exception clearException)
                {
                    // Nobody waits for this task
                    Logger.Warning($"Cover of comic {comicId} not cleared: {clearException.Message}");
                }
            }
        }

        _appEventsService.RaiseLocalComicImported(filePath);
        OnLibraryChanged();
    }

    private async Task<string> CreateCoverThumbnailAsync(Stream imageStream, string coverId)
    {
        var coverPath = GetCoverThumbnailPath(coverId);

        if (imageStream.CanSeek)
        {
            imageStream.Position = 0;
        }

        await Task.Run(() =>
        {
            if (imageStream.CanSeek)
            {
                imageStream.Position = 0;
            }

            // Let the decoder scale down while decoding (JPEG uses scaled IDCT), instead of decoding the full page
            // (a 4000x6000 scan is ~96MB as Rgba32) and resizing afterwards. A square box so EXIF rotation can't make it too small.
            var maxSide = Math.Max(CoverThumbnailMaxWidth, CoverThumbnailMaxHeight);
            var decoderOptions = new DecoderOptions { TargetSize = new Size(maxSide, maxSide) };
            using var sourceImage = Image.Load<Rgba32>(decoderOptions, imageStream);
            sourceImage.Mutate(context => context.AutoOrient());

            var resizeOptions = new ResizeOptions
            {
                Mode = ResizeMode.Max,
                Size = new Size(CoverThumbnailMaxWidth, CoverThumbnailMaxHeight),
                Sampler = KnownResamplers.Lanczos3
            };

            using var resizedImage = sourceImage.Clone(context => context.Resize(resizeOptions));
            using var flattenedImage = new Image<Rgba32>(resizedImage.Width, resizedImage.Height, Color.White.ToPixel<Rgba32>());
            flattenedImage.Mutate(context => context.DrawImage(resizedImage, 1f));

            using var outputStream = File.Create(coverPath);
            flattenedImage.SaveAsJpeg(outputStream, new JpegEncoder
            {
                Quality = CoverThumbnailJpegQuality
            });

            // Note: no MemoryAllocator.ReleaseRetainedResources() per cover anymore, that threw away ImageSharp's buffer pool
            // for every cover during a batch import. The pool is trimmed when the reader is closed.
        });

        return coverPath;
    }

    private static bool TryGetImageExtension(Stream imageStream, out string extension)
    {
        extension = string.Empty;
        if (!imageStream.CanSeek)
        {
            return false;
        }

        var originalPosition = imageStream.Position;
        Span<byte> header = stackalloc byte[16];
        var read = imageStream.Read(header);
        imageStream.Position = originalPosition;

        if (read >= 3 &&
            header[0] == 0xFF &&
            header[1] == 0xD8 &&
            header[2] == 0xFF)
        {
            extension = ".jpg";
            return true;
        }

        if (read >= 8 &&
            header[0] == 0x89 &&
            header[1] == 0x50 &&
            header[2] == 0x4E &&
            header[3] == 0x47 &&
            header[4] == 0x0D &&
            header[5] == 0x0A &&
            header[6] == 0x1A &&
            header[7] == 0x0A)
        {
            extension = ".png";
            return true;
        }

        if (read >= 6 &&
            header[0] == 0x47 &&
            header[1] == 0x49 &&
            header[2] == 0x46 &&
            header[3] == 0x38)
        {
            extension = ".gif";
            return true;
        }

        if (read >= 2 &&
            header[0] == 0x42 &&
            header[1] == 0x4D)
        {
            extension = ".bmp";
            return true;
        }

        if (read >= 12 &&
            header[0] == 0x52 &&
            header[1] == 0x49 &&
            header[2] == 0x46 &&
            header[3] == 0x46 &&
            header[8] == 0x57 &&
            header[9] == 0x45 &&
            header[10] == 0x42 &&
            header[11] == 0x50)
        {
            extension = ".webp";
            return true;
        }

        return false;
    }

    private ComicInfo CreateComicInfoFromKomgaBook(KomgaBook book)
    {
        var metadata = book.Metadata;
        var info = new ComicInfo
        {
            Title = book.Title,
            Series = book.SeriesTitle,
            Number = !string.IsNullOrWhiteSpace(metadata?.Number)
                ? metadata.Number
                : (metadata?.NumberSort ?? book.Number).ToString(CultureInfo.InvariantCulture),
            Summary = metadata?.Summary,
            Tags = metadata?.Tags != null ? string.Join(", ", metadata.Tags) : null,
            Writer = metadata?.Authors?.FirstOrDefault(a => a.Role?.Equals("writer", StringComparison.OrdinalIgnoreCase) == true)?.Name,
            Penciller = metadata?.Authors?.FirstOrDefault(a => a.Role?.Equals("penciller", StringComparison.OrdinalIgnoreCase) == true)?.Name,
            Inker = metadata?.Authors?.FirstOrDefault(a => a.Role?.Equals("inker", StringComparison.OrdinalIgnoreCase) == true)?.Name,
            Colorist = metadata?.Authors?.FirstOrDefault(a => a.Role?.Equals("colorist", StringComparison.OrdinalIgnoreCase) == true)?.Name,
            Letterer = metadata?.Authors?.FirstOrDefault(a => a.Role?.Equals("letterer", StringComparison.OrdinalIgnoreCase) == true)?.Name,
            CoverArtist = metadata?.Authors?.FirstOrDefault(a => a.Role?.Equals("cover artist", StringComparison.OrdinalIgnoreCase) == true)?.Name,
            Editor = metadata?.Authors?.FirstOrDefault(a => a.Role?.Equals("editor", StringComparison.OrdinalIgnoreCase) == true)?.Name,
        };

        if (DateTime.TryParse(metadata?.ReleaseDate, out var date))
        {
            info.Year = date.Year;
            info.Month = date.Month;
            info.Day = date.Day;
        }

        return info;
    }

    private async Task WriteComicInfoSidecarAsync(ComicInfo comicInfo, string comicFilePath)
    {
        var sidecarPath = Path.ChangeExtension(comicFilePath, ".xml");

        await Task.Run(() =>
        {
            try
            {
                ComicInfoXmlService.Write(sidecarPath, comicInfo);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to write sidecar ComicInfo for {comicFilePath}: {ex.Message}");
            }
        });
    }

    /// <summary>
    /// A safe file name with the rules StripWolf Server uses (Dapplo.StripWolf.Formats): no path, no characters Windows, SMB shares
    /// or Android storage refuse, no reserved names, at most <see cref="SafeFileNames.MaxLength"/> characters; a short extension
    /// like ".cbz" is kept when the name is shortened.
    /// </summary>
    internal static string SanitizeFileName(string fileName)
    {
        // A separator inside a title ("AC/DC") is part of the name, not a folder
        var name = (fileName ?? string.Empty).Replace('/', '_').Replace('\\', '_');
        var extension = Path.GetExtension(name);
        if (extension.Length is < 2 or > 6 || extension.AsSpan(1).ContainsAnyExcept(AsciiLettersAndDigits))
        {
            extension = string.Empty;
        }
        var stem = SafeFileNames.Sanitize(name[..^extension.Length], "comic", SafeFileNames.MaxLength - extension.Length);
        return stem + extension.ToLowerInvariant();
    }

    private static readonly System.Buffers.SearchValues<char> AsciiLettersAndDigits =
        System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789");

    private static string GetKomgaDownloadExtension(KomgaBook book)
    {
        var baseMediaType = book.Media?.MediaType?.Split(';')[0].Trim();
        return baseMediaType switch
        {
            "application/zip" => ".cbz",
            "application/x-rar-compressed" => ".cbr",
            "application/x-7z-compressed" => ".cb7",
            "application/x-tar" => ".cbt",
            "application/pdf" => ".pdf",
            "application/epub+zip" => ".epub",
            _ => ".cbz"
        };
    }

    private static bool RequiresKomgaConversion(string filePath, ComicFormat format)
    {
        return format == ComicFormat.Pdf ||
               format == ComicFormat.Epub ||
               ((format is ComicFormat.Cbr or ComicFormat.Cb7) && ComicConverterService.NeedsConversion(filePath));
    }

    private static void CleanupPartialFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to clean up partial file '{path}': {ex.Message}");
        }
    }

    private void OnLibraryChanged()
    {
        bool shouldRaise;
        lock (_libraryChangedLock)
        {
            if (_deferredLibraryChangedCount > 0)
            {
                _libraryChangedPending = true;
                return;
            }

            shouldRaise = true;
        }

        if (shouldRaise)
        {
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void EndDeferredLibraryChanged()
    {
        bool shouldRaise = false;
        lock (_libraryChangedLock)
        {
            if (_deferredLibraryChangedCount == 0)
            {
                return;
            }

            _deferredLibraryChangedCount--;
            if (_deferredLibraryChangedCount == 0 && _libraryChangedPending)
            {
                _libraryChangedPending = false;
                shouldRaise = true;
            }
        }

        if (shouldRaise)
        {
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class DeferredLibraryChangedScope : IDisposable
    {
        private LibraryService? _owner;

        public DeferredLibraryChangedScope(LibraryService owner)
        {
            _owner = owner;
        }

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.EndDeferredLibraryChanged();
        }
    }
}
