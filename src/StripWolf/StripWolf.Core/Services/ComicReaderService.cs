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

using System.Collections.Concurrent;
using System.IO.Compression;
using Avalonia;
using StripWolf.Core.Models;
using StripWolf.Archives;
using StripWolf.Formats.Archives;
using StripWolf.Formats.Containers;
using StripWolf.Formats.Images;
using StripWolf.Formats.Sorting;

namespace StripWolf.Core.Services;

/// <summary>
/// Service for reading comic book archives after import/conversion.
/// </summary>
public class ComicReaderService
{
    private readonly IPdfRenderer _pdfRenderer;
    private readonly EpubToCbzConverterService _epubConverter;
    private readonly Dictionary<(string, int), PageCacheEntry> _pageCache = new();
    private readonly LinkedList<(string, int)> _pageCacheLru = new();
    private readonly Dictionary<string, List<string>> _pageNamesCache = new();
    private readonly Dictionary<string, Task<PdfReaderSession>> _pdfSessions = new();
    private readonly Dictionary<string, Task<EpubToCbzConverterService.EpubReaderSession>> _epubSessions = new();
    private readonly object _cacheLock = new();
    private const int MaxCachedPageEntries = 16; // Increased from 8
    private const long MaxCachedPageBytes = 64L * 1024 * 1024; // Increased from 24MB
    private long _cachedPageBytes;

    public ComicReaderService(IPdfRenderer pdfRenderer, EpubToCbzConverterService epubConverter)
    {
        _pdfRenderer = pdfRenderer;
        _epubConverter = epubConverter;
    }

    /// <summary>
    /// The format of a comic file. The extension names the format, but for an archive (.cbz, .cbr, .cb7, .cbt) the first bytes
    /// decide which archive it really is: a .cbr that is a ZIP (common) is read as a ZIP instead of failing with
    /// "Rar signature not found". Same detection as StripWolf Server (Dapplo.StripWolf.Formats).
    /// </summary>
    public static ComicFormat GetComicFormat(string filePath)
    {
        var extension = Path.GetExtension(filePath).ToLowerInvariant();
        var byExtension = extension switch
        {
            ".cbz" => ComicFormat.Cbz,
            ".cbr" => ComicFormat.Cbr,
            ".cb7" => ComicFormat.Cb7,
            ".cbt" => ComicFormat.Cbt,
            ".pdf" => ComicFormat.Pdf,
#if !DISABLE_EPUB_SUPPORT
            ".epub" => ComicFormat.Epub,
#endif
            _ => ComicFormat.Unknown
        };

        return byExtension is ComicFormat.Cbz or ComicFormat.Cbr or ComicFormat.Cb7 or ComicFormat.Cbt
            ? GetArchiveFormatFromContent(filePath) ?? byExtension
            : byExtension;
    }

    private const int MaxDetectedFormats = 512;
    private static readonly ConcurrentDictionary<string, (long Length, long WriteTicks, ComicFormat? Format)> DetectedFormats = new();

    /// <summary>
    /// The archive format of a file from its first bytes, remembered per path, size and write time (the reader asks for every page).
    /// Null when the file can't be read or its content says nothing usable, so the extension decides as before.
    /// </summary>
    private static ComicFormat? GetArchiveFormatFromContent(string filePath)
    {
        try
        {
            var fileInfo = new FileInfo(filePath);
            if (!fileInfo.Exists)
            {
                return null;
            }

            var length = fileInfo.Length;
            var writeTicks = fileInfo.LastWriteTimeUtc.Ticks;
            if (DetectedFormats.TryGetValue(filePath, out var known) && known.Length == length && known.WriteTicks == writeTicks)
            {
                return known.Format;
            }

            ComicFormat? format = ComicContainerDetector.Detect(filePath)?.Container switch
            {
                ComicContainer.Zip => ComicFormat.Cbz,
                // An EPUB is a ZIP; named as an archive it is read as one, like before
                ComicContainer.Epub => ComicFormat.Cbz,
                ComicContainer.Rar => ComicFormat.Cbr,
                ComicContainer.SevenZip => ComicFormat.Cb7,
                ComicContainer.Tar => ComicFormat.Cbt,
                ComicContainer.Pdf => ComicFormat.Pdf,
                _ => null
            };

            if (DetectedFormats.Count >= MaxDetectedFormats)
            {
                DetectedFormats.Clear();
            }
            DetectedFormats[filePath] = (length, writeTicks, format);
            return format;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Gets information about a comic file without extracting all pages
    /// </summary>
    public async Task<(int pageCount, long fileSize)> GetComicInfoAsync(string filePath)
    {
        if (Directory.Exists(filePath))
        {
            var pageNames = await GetCachedPageNamesAsync(filePath);
            return (pageNames.Count, 0);
        }

        var fileInfo = new FileInfo(filePath);
        
        if (!fileInfo.Exists)
        {
            throw new FileNotFoundException("Comic file not found", filePath);
        }

        var format = GetComicFormat(filePath);
        return format switch
        {
            ComicFormat.Pdf => await GetPdfComicInfoAsync(filePath),
            ComicFormat.Epub => await GetEpubComicInfoAsync(filePath),
            _ => ((await GetCachedPageNamesAsync(filePath)).Count, fileInfo.Length)
        };
    }

    /// <summary>
    /// Gets information about a comic file without populating reader caches.
    /// Useful for import/scan workflows that should not retain archive metadata in memory.
    /// </summary>
    public async Task<(int pageCount, long fileSize)> GetComicInfoWithoutCacheAsync(string filePath)
    {
        if (Directory.Exists(filePath))
        {
            var pageNames = await GetPageNamesWithoutCacheAsync(filePath);
            return (pageNames.Count, 0);
        }

        var fileInfo = new FileInfo(filePath);

        if (!fileInfo.Exists)
        {
            throw new FileNotFoundException("Comic file not found", filePath);
        }

        var format = GetComicFormat(filePath);
        return format switch
        {
            ComicFormat.Pdf => (GetPdfPageCount(filePath), fileInfo.Length),
            ComicFormat.Epub => await GetEpubComicInfoWithoutCacheAsync(filePath),
            _ => ((await GetPageNamesWithoutCacheAsync(filePath)).Count, fileInfo.Length)
        };
    }

    /// <summary>
    /// Gets all page file names from a comic archive (cached after the first call)
    /// </summary>
    public async Task<List<string>> GetPageNamesAsync(string filePath)
    {
        return await GetCachedPageNamesAsync(filePath);
    }

    /// <summary>
    /// Gets all page file names from a comic archive without populating reader caches.
    /// </summary>
    public async Task<List<string>> GetPageNamesWithoutCacheAsync(string filePath)
    {
        if (Directory.Exists(filePath))
        {
            return await BuildDirectoryPageNamesAsync(filePath);
        }

        var format = GetComicFormat(filePath);
        return format switch
        {
            ComicFormat.Cbz or ComicFormat.Cbr or ComicFormat.Cb7 or ComicFormat.Cbt => await BuildArchivePageNamesAsync(filePath, format),
            ComicFormat.Pdf => BuildSyntheticPageNames(GetPdfPageCount(filePath), ".jpg"),
            ComicFormat.Epub => await GetEpubPageNamesWithoutCacheAsync(filePath),
            _ => throw new NotSupportedException($"Unsupported comic format: {format}")
        };
    }

    /// <summary>
    /// Returns the cached sorted page-name list, building and caching it on first access
    /// </summary>
    private async Task<List<string>> GetCachedPageNamesAsync(string filePath)
    {
        if (Directory.Exists(filePath))
        {
            return await BuildDirectoryPageNamesAsync(filePath);
        }

        lock (_cacheLock)
        {
            if (_pageNamesCache.TryGetValue(filePath, out var cached))
            {
                return cached;
            }
        }

        var format = GetComicFormat(filePath);
        var names = format switch
        {
            ComicFormat.Cbz or ComicFormat.Cbr or ComicFormat.Cb7 or ComicFormat.Cbt => await BuildArchivePageNamesAsync(filePath, format),
            ComicFormat.Pdf => BuildSyntheticPageNames((await GetOrCreatePdfSessionAsync(filePath)).PageCount, ".jpg"),
            ComicFormat.Epub => BuildSyntheticPageNames((await GetOrCreateEpubSessionAsync(filePath)).PageCount, ".png"),
            _ => throw new NotSupportedException($"Unsupported comic format: {format}")
        };

        lock (_cacheLock)
        {
            // Another thread may have populated the cache while we were building; prefer theirs
            if (!_pageNamesCache.TryGetValue(filePath, out var existing))
            {
                _pageNamesCache[filePath] = names;
                existing = names;
            }
            return existing;
        }
    }

    /// <summary>
    /// Extracts a specific page from the comic as a byte array
    /// </summary>
    public async Task<byte[]> GetPageAsync(string filePath, int pageIndex)
    {
        if (TryGetCachedPageData(filePath, pageIndex, out var cached))
        {
            return cached;
        }

        var sortedNames = await GetCachedPageNamesAsync(filePath);
        var data = await ReadPageAsync(filePath, pageIndex, sortedNames);
        CachePageData(filePath, pageIndex, data);

        return data;
    }

    /// <summary>
    /// Extracts a specific page from the comic without populating the page cache.
    /// Useful for one-off work such as thumbnail generation during import.
    /// </summary>
    public async Task<byte[]> GetPageWithoutCacheAsync(string filePath, int pageIndex)
    {
        if (TryGetCachedPageData(filePath, pageIndex, out var cached))
        {
            return cached;
        }

        var sortedNames = await GetPageNamesWithoutCacheAsync(filePath);
        return await ReadPageAsync(filePath, pageIndex, sortedNames, populateCache: false);
    }

    /// <summary>
    /// Copies a specific page to the supplied stream, using cached page bytes when available.
    /// </summary>
    public async Task CopyPageAsync(string filePath, int pageIndex, Stream outputStream)
    {
        if (TryGetCachedPageData(filePath, pageIndex, out var cached))
        {
            await outputStream.WriteAsync(cached, 0, cached.Length);
            return;
        }

        var sortedNames = await GetCachedPageNamesAsync(filePath);
        await CopyPageAsync(filePath, pageIndex, sortedNames, outputStream);
    }

    /// <summary>
    /// Copies a specific page to the supplied stream without populating the page cache.
    /// </summary>
    public async Task CopyPageWithoutCacheAsync(string filePath, int pageIndex, Stream outputStream)
    {
        var sortedNames = await GetPageNamesWithoutCacheAsync(filePath);
        await CopyPageAsync(filePath, pageIndex, sortedNames, outputStream, populateCache: false);
    }

    private async Task<byte[]> ReadPageAsync(string filePath, int pageIndex, List<string> sortedNames, bool populateCache = true)
    {
        using var stream = RecyclableStreamManagerProvider.Manager.GetStream(nameof(ComicReaderService));
        await CopyPageAsync(filePath, pageIndex, sortedNames, stream, populateCache);
        return stream.ToArray();
    }

    /// <param name="populateCache">When false (one-off reads like import/thumbnails) solid archives don't read ahead into the page cache</param>
    private async Task CopyPageAsync(string filePath, int pageIndex, List<string> sortedNames, Stream outputStream, bool populateCache = true)
    {
        if (pageIndex < 0 || pageIndex >= sortedNames.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(pageIndex), "Page index is out of range");
        }

        var entryName = sortedNames[pageIndex];
        if (Directory.Exists(filePath))
        {
            await CopyDirectoryPageAsync(filePath, entryName, outputStream);
            return;
        }

        var format = GetComicFormat(filePath);

        switch (format)
        {
            case ComicFormat.Cbz or ComicFormat.Cbr or ComicFormat.Cb7 or ComicFormat.Cbt:
                await CopyArchivePageAsync(filePath, format, pageIndex, entryName, sortedNames, outputStream, populateCache);
                break;
            case ComicFormat.Pdf:
                await CopyPdfPageAsync(filePath, pageIndex, outputStream);
                break;
            case ComicFormat.Epub:
                await CopyEpubPageAsync(filePath, pageIndex, outputStream);
                break;
            default:
                throw new NotSupportedException($"Unsupported comic format: {format}");
        }
    }

    /// <summary>
    /// Clears the page caches and closes the PDF/EPUB sessions in the background.
    /// </summary>
    public void ClearCache()
    {
        var disposeTask = ClearCacheAsync();
        if (!disposeTask.IsCompleted)
        {
            // Observe failures of the background disposal
            _ = disposeTask.ContinueWith(
                t => System.Diagnostics.Debug.WriteLine($"ComicReaderService: Failed to close a session: {t.Exception?.GetBaseException().Message}"),
                TaskContinuationOptions.OnlyOnFaulted);
        }
    }

    /// <summary>
    /// Clears the page caches and closes the PDF/EPUB sessions. A session is only disposed after the page render that
    /// is currently running in it has finished: before, sessions were disposed immediately, while a (prefetch) render
    /// could still be writing into its native buffers. Sessions still being created are awaited and disposed as well
    /// (previously they were dropped without being disposed).
    /// </summary>
    public async Task ClearCacheAsync()
    {
        Task<PdfReaderSession>[] pdfSessions;
        Task<EpubToCbzConverterService.EpubReaderSession>[] epubSessions;

        lock (_cacheLock)
        {
            _pageCache.Clear();
            _pageCacheLru.Clear();
            _cachedPageBytes = 0;
            _pageNamesCache.Clear();
            pdfSessions = _pdfSessions.Values.ToArray();
            epubSessions = _epubSessions.Values.ToArray();
            _pdfSessions.Clear();
            _epubSessions.Clear();
        }

        foreach (var pdfSessionTask in pdfSessions)
        {
            PdfReaderSession pdfSession;
            try
            {
                pdfSession = await pdfSessionTask;
            }
            catch
            {
                // Creating the session failed, nothing to dispose
                continue;
            }

            await pdfSession.DisposeAsync();
        }

        foreach (var epubSessionTask in epubSessions)
        {
            EpubToCbzConverterService.EpubReaderSession epubSession;
            try
            {
                epubSession = await epubSessionTask;
            }
            catch
            {
                continue;
            }

            await epubSession.DisposeAsync();
        }
    }

    /// <summary>
    /// Extracts the cover image (first page) and saves it to the specified path
    /// </summary>
    public async Task<string> ExtractCoverAsync(string filePath, string outputPath)
    {
        var coverData = await GetPageWithoutCacheAsync(filePath, 0);
        var pageNames = await GetPageNamesWithoutCacheAsync(filePath);
        
        if (pageNames.Count == 0)
        {
            throw new InvalidOperationException("Comic has no pages");
        }

        var extension = Path.GetExtension(pageNames[0]);
        var coverPath = Path.Combine(outputPath, $"cover{extension}");
        
        await File.WriteAllBytesAsync(coverPath, coverData);
        
        return coverPath;
    }

    private async Task<(int pageCount, long fileSize)> GetPdfComicInfoAsync(string filePath)
    {
        var session = await GetOrCreatePdfSessionAsync(filePath);
        return (session.PageCount, session.FileSize);
    }

    private async Task<(int pageCount, long fileSize)> GetEpubComicInfoAsync(string filePath)
    {
        var session = await GetOrCreateEpubSessionAsync(filePath);
        return (session.PageCount, session.FileSize);
    }

    private async Task<(int pageCount, long fileSize)> GetEpubComicInfoWithoutCacheAsync(string filePath)
    {
        await using var session = await _epubConverter.CreateReaderSessionAsync(filePath);
        return (session.PageCount, session.FileSize);
    }

    private async Task<List<string>> GetEpubPageNamesWithoutCacheAsync(string filePath)
    {
        await using var session = await _epubConverter.CreateReaderSessionAsync(filePath);
        return BuildSyntheticPageNames(session.PageCount, ".png");
    }

    private bool TryGetCachedPageData(string filePath, int pageIndex, out byte[] data)
    {
        lock (_cacheLock)
        {
            if (_pageCache.TryGetValue((filePath, pageIndex), out var cached))
            {
                MovePageCacheEntryToFront(cached.Node);
                data = cached.Data;
                return true;
            }
        }

        data = [];
        return false;
    }

    private void CachePageData(string filePath, int pageIndex, byte[] data)
    {
        if (!ShouldCachePageData(filePath, data.Length))
        {
            return;
        }

        lock (_cacheLock)
        {
            if (_pageCache.TryGetValue((filePath, pageIndex), out var existing))
            {
                _cachedPageBytes -= existing.Data.Length;
                existing.Data = data;
                _cachedPageBytes += data.Length;
                MovePageCacheEntryToFront(existing.Node);
            }
            else
            {
                var key = (filePath, pageIndex);
                var node = _pageCacheLru.AddFirst(key);
                _pageCache[key] = new PageCacheEntry(data, node);
                _cachedPageBytes += data.Length;
            }

            TrimPageCache();
        }
    }

    private static bool ShouldCachePageData(string filePath, int dataLength)
    {
        // Note: rendered PDF/EPUB pages used to be excluded from the cache on Windows (memory optimization of 2026-05-12).
        // The cache is bounded (MaxCachedPageEntries / MaxCachedPageBytes) and rendering is by far the most expensive
        // way to get a page: guided mode requests the same page several times (display, panel detection, prefetch),
        // which re-rendered it every time.
        return dataLength <= MaxCachedPageBytes / 2;
    }

    private void TrimPageCache()
    {
        while (_pageCache.Count > MaxCachedPageEntries || _cachedPageBytes > MaxCachedPageBytes)
        {
            var oldestNode = _pageCacheLru.Last;
            if (oldestNode is null)
            {
                break;
            }

            var key = oldestNode.Value;
            if (_pageCache.Remove(key, out var entry))
            {
                _cachedPageBytes -= entry.Data.Length;
            }

            _pageCacheLru.Remove(oldestNode);
        }
    }

    private void MovePageCacheEntryToFront(LinkedListNode<(string, int)> node)
    {
        if (!ReferenceEquals(_pageCacheLru.First, node))
        {
            _pageCacheLru.Remove(node);
            _pageCacheLru.AddFirst(node);
        }
    }

    private int GetPdfPageCount(string filePath)
    {
        return _pdfRenderer.GetPageCount(filePath);
    }

    private static List<string> BuildSyntheticPageNames(int pageCount, string extension)
    {
        return Enumerable.Range(1, pageCount)
            .Select(index => $"Page_{index:D5}{extension}")
            .ToList();
    }

    private static Task<List<string>> BuildDirectoryPageNamesAsync(string filePath)
    {
        return Task.FromResult(Directory.EnumerateFiles(filePath, "Page_*.*", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Cast<string>()
            .OrderBy(static name => name, NaturalPathComparer.Instance)
            .ToList());
    }

    private static Task<byte[]> ReadDirectoryPageAsync(string directoryPath, string entryName)
    {
        return File.ReadAllBytesAsync(Path.Combine(directoryPath, entryName));
    }

    private static async Task CopyDirectoryPageAsync(string directoryPath, string entryName, Stream outputStream)
    {
        await using var inputStream = File.OpenRead(Path.Combine(directoryPath, entryName));
        await inputStream.CopyToAsync(outputStream);
    }

    private Task<PdfReaderSession> GetOrCreatePdfSessionAsync(string filePath)
    {
        lock (_cacheLock)
        {
            if (_pdfSessions.TryGetValue(filePath, out var existing))
            {
                return existing;
            }

            var created = CreatePdfSessionAsync(filePath);
            _pdfSessions[filePath] = created;
            return created;
        }
    }

    private Task<EpubToCbzConverterService.EpubReaderSession> GetOrCreateEpubSessionAsync(string filePath)
    {
        lock (_cacheLock)
        {
            if (_epubSessions.TryGetValue(filePath, out var existing))
            {
                return existing;
            }

            var created = CreateEpubSessionAsync(filePath);
            _epubSessions[filePath] = created;
            return created;
        }
    }

    private async Task<PdfReaderSession> CreatePdfSessionAsync(string filePath)
    {
        try
        {
            var session = await _pdfRenderer.CreateRenderSessionAsync(filePath);
            return new PdfReaderSession(session, new FileInfo(filePath).Length);
        }
        catch
        {
            lock (_cacheLock)
            {
                _pdfSessions.Remove(filePath);
            }

            throw;
        }
    }

    private async Task<EpubToCbzConverterService.EpubReaderSession> CreateEpubSessionAsync(string filePath)
    {
        try
        {
            return await Task.Run(() => _epubConverter.CreateReaderSessionAsync(filePath));
        }
        catch
        {
            lock (_cacheLock)
            {
                _epubSessions.Remove(filePath);
            }

            throw;
        }
    }

    private async Task<byte[]> ReadPdfPageAsync(string filePath, int pageIndex)
    {
        using var stream = new MemoryStream();
        await CopyPdfPageAsync(filePath, pageIndex, stream);
        return stream.ToArray();
    }

    private async Task CopyPdfPageAsync(string filePath, int pageIndex, Stream outputStream)
    {
        var session = await GetOrCreatePdfSessionAsync(filePath);
        await session.RenderPageAsync(pageIndex, outputStream);
    }

    private async Task<byte[]> ReadEpubPageAsync(string filePath, int pageIndex)
    {
        using var stream = new MemoryStream();
        await CopyEpubPageAsync(filePath, pageIndex, stream);
        return stream.ToArray();
    }

    private async Task CopyEpubPageAsync(string filePath, int pageIndex, Stream outputStream)
    {
        var session = await GetOrCreateEpubSessionAsync(filePath);
        await session.RenderPageToStreamAsync(pageIndex, outputStream);
    }

    private sealed class PdfReaderSession(IPdfRenderSession session, long fileSize) : IAsyncDisposable
    {
        // Serializes renders within the session and protects the native session against being disposed mid-render.
        // Note: the semaphore itself is not disposed, a render waiting on it would otherwise get an ObjectDisposedException.
        private readonly SemaphoreSlim _gate = new(1, 1);
        private bool _disposed;

        public int PageCount { get; } = session.GetPageCount();

        public long FileSize { get; } = fileSize;

        public async Task RenderPageAsync(int pageIndex, Stream outputStream)
        {
            await _gate.WaitAsync();
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (PdfQuality.Current == PdfPageQuality.Original)
                {
                    await session.RenderPageOriginalAsync(pageIndex, outputStream);
                }
                else
                {
                    await session.RenderPageToJpegAsync(pageIndex, outputStream);
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            // Wait for a running render to finish before releasing the native resources
            await _gate.WaitAsync();
            try
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                session.Dispose();
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    #region Archives (CBZ, CBR, CB7, CBT)

    /// <summary>
    /// The container to open for a format. The format already comes from the content (<see cref="GetComicFormat"/>), so the
    /// archive reader does not detect it a second time.
    /// </summary>
    private static ComicContainer GetContainer(ComicFormat format) => format switch
    {
        ComicFormat.Cbz => ComicContainer.Zip,
        ComicFormat.Cbr => ComicContainer.Rar,
        ComicFormat.Cb7 => ComicContainer.SevenZip,
        ComicFormat.Cbt => ComicContainer.Tar,
        _ => throw new NotSupportedException($"Unsupported comic format: {format}")
    };

    /// <summary>
    /// Opens an archive with the reader StripWolf Server uses (Dapplo.StripWolf.Archives): damaged books are read as far as they go
    /// (a broken page costs that page, a RAR cut off at the end keeps its complete pages, old RAR 2.x files with a comment open).
    /// </summary>
    internal static IComicArchive OpenArchive(string filePath, ComicFormat format) =>
        ComicArchive.Open(filePath, container: GetContainer(format));

    private static async Task<List<string>> BuildArchivePageNamesAsync(string filePath, ComicFormat format)
    {
        return await Task.Run(() =>
        {
            using var archive = OpenArchive(filePath, format);
            return archive.Entries
                .Select(e => e.Name)
                .Where(PageEntries.IsPageByName)
                .OrderBy(name => name, NaturalPathComparer.Instance)
                .ToList();
        });
    }

    private async Task CopyArchivePageAsync(string filePath, ComicFormat format, int pageIndex, string entryName, List<string> sortedNames, Stream outputStream, bool populateCache)
    {
        await Task.Run(() =>
        {
            using var archive = OpenArchive(filePath, format);

            if (archive.IsSolid)
            {
                CopyPageFromSolidArchive(archive, filePath, pageIndex, entryName, sortedNames, outputStream, populateCache);
                return;
            }

            // Non-solid archives support random access, no need to decompress everything before the entry
            var entry = archive.FindEntry(entryName)
                ?? throw new InvalidOperationException($"Could not find entry '{entryName}' in archive");
            using var entryStream = archive.OpenEntry(entry);
            entryStream.CopyTo(outputStream);
        });
    }

    /// <summary>
    /// Number of pages after the requested one which are cached while reading a solid archive sequentially.
    /// </summary>
    private const int SolidArchiveReadAhead = 3;

    /// <summary>
    /// Solid archives (RAR/7z) can only be read sequentially: to get page N all entries before it have to be
    /// decompressed. Previously every page (and every prefetch of the previous/next page) started from the beginning
    /// of the archive, which makes reading a book quadratic. Pages close to the requested one are now put into the
    /// page cache while passing them, so turning pages mostly hits the cache. The pass stops right after the last wanted page.
    /// </summary>
    private void CopyPageFromSolidArchive(IComicArchive archive, string filePath, int pageIndex, string targetName, List<string> sortedNames, Stream outputStream, bool populateCache)
    {
        if (pageIndex < 0 || pageIndex >= sortedNames.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(pageIndex), "Page index is out of range");
        }

        var wanted = new Dictionary<string, int>(StringComparer.Ordinal) { [targetName] = pageIndex };
        if (populateCache)
        {
            var firstIndex = Math.Max(0, pageIndex - 1);
            var lastIndex = Math.Min(sortedNames.Count - 1, pageIndex + SolidArchiveReadAhead);
            for (var i = firstIndex; i <= lastIndex; i++)
            {
                if (i != pageIndex && !IsPageCached(filePath, i))
                {
                    wanted.TryAdd(sortedNames[i], i);
                }
            }
        }

        var found = false;
        var entriesAfterTarget = 0;
        // Every entry is passed to the visitor (in a solid archive an entry that is not read costs no more than skipping it), so
        // the pass can stop shortly after the target
        archive.ReadEntriesUntil(_ => true, (entry, entryStream) =>
        {
            if (found && ++entriesAfterTarget > SolidArchiveReadAhead + 2)
            {
                // Don't decompress the rest of the archive when its physical order differs from the page order
                return false;
            }

            if (!wanted.Remove(entry.Name, out var index))
            {
                return true;
            }

            if (entry.Name == targetName)
            {
                entryStream.CopyTo(outputStream);
                found = true;
            }
            else
            {
                using var memoryStream = new MemoryStream();
                entryStream.CopyTo(memoryStream);
                CachePageData(filePath, index, memoryStream.ToArray());
            }

            return wanted.Count > 0;
        });

        if (!found)
        {
            throw new InvalidOperationException($"Could not find page {pageIndex} ('{targetName}') in solid archive");
        }
    }

    private bool IsPageCached(string filePath, int pageIndex)
    {
        lock (_cacheLock)
        {
            return _pageCache.ContainsKey((filePath, pageIndex));
        }
    }

    #endregion

    #region Page sizes

    /// <summary>Enough for the image header of almost every page</summary>
    private const int ImageHeaderLength = 64 * 1024;

    /// <summary>
    /// The size of every page in pixels, from the image headers only: no page is decoded. Empty for a PDF or EPUB, whose pages only have a
    /// size once they are rendered. A page that can't be read is left out.
    /// </summary>
    public async Task<IReadOnlyDictionary<int, PixelSize>> ReadPageSizesAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (!HasImageFiles(filePath))
        {
            return new Dictionary<int, PixelSize>();
        }

        var names = await GetCachedPageNamesAsync(filePath);
        return await Task.Run(() =>
        {
            if (Directory.Exists(filePath))
            {
                return ReadDirectoryPageSizes(filePath, names, cancellationToken);
            }

            using var archive = OpenArchive(filePath, GetComicFormat(filePath));
            var sizes = new Dictionary<int, PixelSize>(names.Count);
            var indexes = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < names.Count; i++)
            {
                indexes.TryAdd(names[i], i);
            }

            // In one pass, also for a solid archive, where every page needs those before it
            archive.ReadEntries(entry => indexes.ContainsKey(entry.Name), (entry, stream) =>
            {
                if (TryReadPageSize(stream) is { } size)
                {
                    sizes[indexes[entry.Name]] = size;
                }
            }, cancellationToken);
            return sizes;
        }, cancellationToken);
    }

    /// <summary>
    /// The comic is made of long strips (a webtoon, meant to be scrolled) instead of pages: most of a few pages spread over the comic are
    /// much taller than wide. False when that can't be told quickly: a PDF, an EPUB, a solid archive.
    /// </summary>
    public async Task<bool> HasStripPagesAsync(string filePath)
    {
        const int samples = 5;
        const double minAspect = 2.5;
        if (!HasImageFiles(filePath))
        {
            return false;
        }

        var names = await GetCachedPageNamesAsync(filePath);
        // Not the first page: it is often a cover in the shape of a book
        var sampled = Enumerable.Range(1, samples).Select(i => (int)((long)i * (names.Count - 1) / samples)).Where(i => i > 0).Distinct()
            .Select(i => names[i]).ToList();
        if (sampled.Count == 0)
        {
            return false;
        }

        return await Task.Run(() =>
        {
            IReadOnlyCollection<PixelSize> sizes;
            if (Directory.Exists(filePath))
            {
                sizes = ReadDirectoryPageSizes(filePath, sampled, CancellationToken.None).Values;
            }
            else
            {
                using var archive = OpenArchive(filePath, GetComicFormat(filePath));
                if (archive.IsSolid)
                {
                    return false;
                }

                var found = new List<PixelSize>(sampled.Count);
                foreach (var entry in sampled.Select(archive.FindEntry).OfType<ComicArchiveEntry>())
                {
                    using var stream = archive.OpenEntry(entry);
                    if (TryReadPageSize(stream) is { } size)
                    {
                        found.Add(size);
                    }
                }
                sizes = found;
            }

            return sizes.Count(size => size.Height >= minAspect * size.Width) * 2 > sampled.Count;
        });
    }

    private static bool HasImageFiles(string filePath) =>
        Directory.Exists(filePath) || GetComicFormat(filePath) is ComicFormat.Cbz or ComicFormat.Cbr or ComicFormat.Cb7 or ComicFormat.Cbt;

    private static Dictionary<int, PixelSize> ReadDirectoryPageSizes(string directory, List<string> names, CancellationToken cancellationToken)
    {
        var sizes = new Dictionary<int, PixelSize>(names.Count);
        for (var i = 0; i < names.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var stream = File.OpenRead(Path.Combine(directory, names[i]));
            if (TryReadPageSize(stream) is { } size)
            {
                sizes[i] = size;
            }
        }

        return sizes;
    }

    /// <summary>The size of an image from its first bytes; the whole image is only read when they are not enough</summary>
    private static PixelSize? TryReadPageSize(Stream stream)
    {
        try
        {
            using var image = RecyclableStreamManagerProvider.Manager.GetStream(nameof(ComicReaderService));
            var header = new byte[ImageHeaderLength];
            var length = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            var found = ImageHeaders.Read(header.AsSpan(0, length));
            if (found.Status == ImageHeaderStatus.Found)
            {
                return new PixelSize(found.Width, found.Height);
            }

            image.Write(header, 0, length);
            stream.CopyTo(image);
            image.Position = 0;
            return ImageSize.TryRead(image, out var width, out var height) ? new PixelSize(width, height) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // One broken page must not hide the size of the others
            return null;
        }
    }

    #endregion


    private sealed class PageCacheEntry(byte[] data, LinkedListNode<(string, int)> node)
    {
        public byte[] Data { get; set; } = data;

        public LinkedListNode<(string, int)> Node { get; } = node;
    }
}

