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


using System.IO.Compression;
using SharpCompress.Archives.Rar;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Archives.Tar;
using StripWolf.Core.Models;

namespace StripWolf.Core.Services;

/// <summary>
/// Supplies the panels of a page from panel data that comes with the comic, instead of detecting them.
/// Currently this is an ACBF document (*.acbf) inside the archive, its frames are the panels in reading order.
/// </summary>
public class ComicPanelDataService
{
    /// <summary>
    /// The panel data of the last few opened comics is kept, a comic is usually read page after page.
    /// </summary>
    private const int MaximumCachedComics = 4;

    private readonly ComicReaderService _comicReaderService;
    private readonly Dictionary<string, Task<Dictionary<int, IReadOnlyList<AcbfFrame>>?>> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _cacheOrder = new();
    private readonly object _cacheLock = new();

    public ComicPanelDataService(ComicReaderService comicReaderService)
    {
        _comicReaderService = comicReaderService;
    }

    /// <summary>
    /// True when the comic carries panel data (ACBF frames) for at least one page.
    /// </summary>
    public async Task<bool> HasPanelDataAsync(string comicFilePath)
    {
        var pages = await GetPanelDataAsync(comicFilePath);
        return pages is { Count: > 0 };
    }

    /// <summary>
    /// Returns the panels of the page from the panel data of the comic, or null when the comic has none for this
    /// page (then the panels have to be detected).
    /// </summary>
    /// <param name="comicFilePath">The comic (archive) the page is read from</param>
    /// <param name="pageIndex">The page index</param>
    /// <param name="pageData">The page image, its size is needed as frames are in pixels</param>
    public async Task<PagePanelInfo?> GetPanelsAsync(string comicFilePath, int pageIndex, byte[] pageData)
    {
        var pages = await GetPanelDataAsync(comicFilePath);
        if (pages is null || !pages.TryGetValue(pageIndex, out var frames))
        {
            return null;
        }

        int width = 0, height = 0;
        if (frames.Count > 0)
        {
            try
            {
                var info = SixLabors.ImageSharp.Image.Identify(pageData.AsSpan());
                width = info.Width;
                height = info.Height;
            }
            catch (Exception ex)
            {
                Logger.Warning($"ComicPanelDataService: could not read the size of page {pageIndex}: {ex.Message}");
                return null;
            }
        }

        return AcbfService.ToPagePanelInfo(pageIndex, frames, width, height);
    }

    public void ClearCache(string comicFilePath)
    {
        lock (_cacheLock)
        {
            _cache.Remove(comicFilePath);
            _cacheOrder.Remove(comicFilePath);
        }
    }

    private Task<Dictionary<int, IReadOnlyList<AcbfFrame>>?> GetPanelDataAsync(string comicFilePath)
    {
        if (string.IsNullOrEmpty(comicFilePath))
        {
            return Task.FromResult<Dictionary<int, IReadOnlyList<AcbfFrame>>?>(null);
        }

        lock (_cacheLock)
        {
            if (_cache.TryGetValue(comicFilePath, out var cached))
            {
                return cached;
            }

            var load = LoadPanelDataAsync(comicFilePath);
            _cache[comicFilePath] = load;
            _cacheOrder.AddFirst(comicFilePath);
            while (_cacheOrder.Count > MaximumCachedComics)
            {
                _cache.Remove(_cacheOrder.Last!.Value);
                _cacheOrder.RemoveLast();
            }

            return load;
        }
    }

    private async Task<Dictionary<int, IReadOnlyList<AcbfFrame>>?> LoadPanelDataAsync(string comicFilePath)
    {
        try
        {
            var acbf = await Task.Run(() => ReadAcbfFromArchive(comicFilePath));
            if (acbf is null || !acbf.Value.Document.HasFrames)
            {
                return null;
            }

            var pageNames = await _comicReaderService.GetPageNamesAsync(comicFilePath);
            var pages = AcbfService.MapPages(acbf.Value.Document, acbf.Value.EntryName, pageNames);
            if (pages.Count == 0)
            {
                Logger.Warning($"ComicPanelDataService: the ACBF document {acbf.Value.EntryName} has frames, but none of its images is a page of {Path.GetFileName(comicFilePath)}");
                return null;
            }

            Logger.Info($"ComicPanelDataService: using the ACBF frames of {pages.Count} pages of {Path.GetFileName(comicFilePath)} for guided reading");
            return pages;
        }
        catch (Exception ex)
        {
            Logger.Warning($"ComicPanelDataService: could not read the panel data of {Path.GetFileName(comicFilePath)}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Finds and reads the ACBF document in a comic archive (CBZ, CBR, CB7, CBT).
    /// Other formats (PDF, EPUB, directories) have no ACBF document.
    /// </summary>
    internal static (string EntryName, AcbfDocument Document)? ReadAcbfFromArchive(string comicFilePath)
    {
        if (!File.Exists(comicFilePath))
        {
            return null;
        }

        static bool IsAcbfEntry(string? key) =>
            !string.IsNullOrEmpty(key) && ComicConstants.IsAcbfFile(key) && !ComicConstants.IsIgnoredImportPath(key);

        switch (ComicReaderService.GetComicFormat(comicFilePath))
        {
            case ComicFormat.Cbz:
            {
                using var archive = ZipFile.OpenRead(comicFilePath);
                var entry = archive.Entries
                    .Where(e => IsAcbfEntry(e.FullName))
                    .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();
                if (entry is null)
                {
                    return null;
                }

                using var entryStream = entry.Open();
                return ReadDocument(entry.FullName, entryStream);
            }
            case ComicFormat.Cbr:
            {
                using var stream = new FileStream(comicFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var archive = RarArchive.OpenArchive(stream);
                if (archive.IsSolid)
                {
                    using var reader = archive.ExtractAllEntries();
                    while (reader.MoveToNextEntry())
                    {
                        if (!reader.Entry.IsDirectory && IsAcbfEntry(reader.Entry.Key))
                        {
                            using var entryStream = reader.OpenEntryStream();
                            return ReadDocument(reader.Entry.Key!, entryStream);
                        }
                    }

                    return null;
                }

                var entry = archive.Entries.FirstOrDefault(e => !e.IsDirectory && IsAcbfEntry(e.Key));
                if (entry is null)
                {
                    return null;
                }

                using (var entryStream = entry.OpenEntryStream())
                {
                    return ReadDocument(entry.Key!, entryStream);
                }
            }
            case ComicFormat.Cb7:
            {
                using var stream = new FileStream(comicFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var archive = SevenZipArchive.OpenArchive(stream);
                if (archive.IsSolid)
                {
                    using var reader = archive.ExtractAllEntries();
                    while (reader.MoveToNextEntry())
                    {
                        if (!reader.Entry.IsDirectory && IsAcbfEntry(reader.Entry.Key))
                        {
                            using var entryStream = reader.OpenEntryStream();
                            return ReadDocument(reader.Entry.Key!, entryStream);
                        }
                    }

                    return null;
                }

                var entry = archive.Entries.FirstOrDefault(e => !e.IsDirectory && IsAcbfEntry(e.Key));
                if (entry is null)
                {
                    return null;
                }

                using (var entryStream = entry.OpenEntryStream())
                {
                    return ReadDocument(entry.Key!, entryStream);
                }
            }
            case ComicFormat.Cbt:
            {
                using var stream = new FileStream(comicFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var archive = TarArchive.OpenArchive(stream);
                var entry = archive.Entries.FirstOrDefault(e => !e.IsDirectory && IsAcbfEntry(e.Key));
                if (entry is null)
                {
                    return null;
                }

                using var entryStream = entry.OpenEntryStream();
                return ReadDocument(entry.Key!, entryStream);
            }
            default:
                return null;
        }
    }

    private static (string EntryName, AcbfDocument Document)? ReadDocument(string entryName, Stream entryStream)
    {
        var document = AcbfService.Read(entryStream);
        return document is null ? null : (entryName, document);
    }
}
