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
using StripWolf.Core.Models;
using StripWolf.Archives;
using StripWolf.Formats.Archives;
using StripWolf.Formats.Containers;
using StripWolf.Formats.Sorting;

namespace StripWolf.Core.Services;

/// <summary>
/// Service for converting various comic book archive formats to CBZ format.
/// Supports CB7 (7z), CBT (TAR), CBR (RAR including solid archives).
/// </summary>
public class ComicConverterService
{
    /// <summary>
    /// Gets the underlying archive type for a comic book file
    /// </summary>
    public static ComicArchiveType GetArchiveType(string filePath)
    {
        if (Path.GetExtension(filePath).Equals(".cba", StringComparison.OrdinalIgnoreCase))
        {
            return ComicArchiveType.Ace; // ACE is not supported by SharpCompress
        }

        // The content decides which archive a .cbz/.cbr/.cb7/.cbt really is (a .cbr is often a ZIP)
        return ComicReaderService.GetComicFormat(filePath) switch
        {
            ComicFormat.Cbz => ComicArchiveType.Zip,
            ComicFormat.Cbr => ComicArchiveType.Rar,
            ComicFormat.Cb7 => ComicArchiveType.SevenZip,
            ComicFormat.Cbt => ComicArchiveType.Tar,
            _ => ComicArchiveType.Unknown
        };
    }

    /// <summary>
    /// Checks if a file format is supported for reading
    /// </summary>
    public static bool IsSupported(string filePath)
    {
        var archiveType = GetArchiveType(filePath);
        // ACE is not supported by SharpCompress
        return archiveType != ComicArchiveType.Unknown && archiveType != ComicArchiveType.Ace;
    }

    /// <summary>
    /// Checks if the file is a solid RAR archive that requires sequential reading
    /// </summary>
    public static bool IsSolidRar(string filePath)
    {
        var archiveType = GetArchiveType(filePath);
        if (archiveType != ComicArchiveType.Rar)
        {
            return false;
        }

        return IsSolid(filePath, ComicArchiveType.Rar);
    }

    /// <summary>
    /// Checks if the file is a solid 7z archive that requires sequential reading
    /// </summary>
    public static bool IsSolidSevenZip(string filePath)
    {
        if (GetArchiveType(filePath) != ComicArchiveType.SevenZip)
        {
            return false;
        }

        return IsSolid(filePath, ComicArchiveType.SevenZip);
    }

    private static bool IsSolid(string filePath, ComicArchiveType archiveType)
    {
        try
        {
            using var archive = ComicArchive.Open(filePath, container: GetContainer(archiveType));
            return archive.IsSolid;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>The container of an archive type, for the archive reader StripWolf Server uses (Dapplo.StripWolf.Archives)</summary>
    private static ComicContainer GetContainer(ComicArchiveType archiveType) => archiveType switch
    {
        ComicArchiveType.Zip => ComicContainer.Zip,
        ComicArchiveType.Rar => ComicContainer.Rar,
        ComicArchiveType.SevenZip => ComicContainer.SevenZip,
        ComicArchiveType.Tar => ComicContainer.Tar,
        _ => throw new NotSupportedException("Unsupported comic archive format.")
    };

    /// <summary>
    /// Checks if the file needs to be converted to CBZ for reading.
    /// Only solid archives (RAR, 7z) are converted: to read a page, everything before it has to be decompressed.
    /// Non-solid RAR/7z support random access and TAR is uncompressed, those are read as they are.
    /// </summary>
    public static bool NeedsConversion(string filePath)
    {
        return GetArchiveType(filePath) switch
        {
            ComicArchiveType.Rar => IsSolidRar(filePath),
            ComicArchiveType.SevenZip => IsSolidSevenZip(filePath),
            _ => false
        };
    }

    /// <summary>
    /// Converts a comic book archive to CBZ format
    /// </summary>
    /// <param name="inputPath">Path to the source comic file</param>
    /// <param name="outputDirectory">Directory where the CBZ file will be created</param>
    /// <param name="progress">Optional progress reporter (0-1)</param>
    /// <returns>Path to the created CBZ file</returns>
    public async Task<string> ConvertToCbzAsync(
        string inputPath, 
        string outputDirectory,
        IProgress<double>? progress = null)
    {
        using var importData = await ConvertToCbzForImportAsync(inputPath, outputDirectory, progress);
        return importData.FilePath;
    }

    public async Task<ComicImportData> ConvertToCbzForImportAsync(
        string inputPath,
        string outputDirectory,
        IProgress<double>? progress = null)
    {
        if (!File.Exists(inputPath))
        {
            throw new FileNotFoundException("Comic file not found", inputPath);
        }

        var archiveType = GetArchiveType(inputPath);
        if (archiveType == ComicArchiveType.Ace)
        {
            throw new NotSupportedException("ACE format is not supported. Please convert the file manually.");
        }

        var cbzFileName = Path.GetFileNameWithoutExtension(inputPath) + ".cbz";
        var cbzFilePath = Path.Combine(outputDirectory, cbzFileName);

        // Ensure output directory exists
        Directory.CreateDirectory(outputDirectory);

        await using var inputStream = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return await ConvertArchiveToCbzAsync(inputStream, archiveType, cbzFilePath, progress);
    }

    /// <summary>
    /// Converts a comic book archive stream to CBZ format.
    /// </summary>
    public async Task<string> ConvertToCbzAsync(
        Stream inputStream,
        string sourceFileName,
        ComicArchiveType archiveType,
        string outputDirectory,
        IProgress<double>? progress = null)
    {
        using var importData = await ConvertToCbzForImportAsync(inputStream, sourceFileName, archiveType, outputDirectory, progress);
        return importData.FilePath;
    }

    public async Task<ComicImportData> ConvertToCbzForImportAsync(
        Stream inputStream,
        string sourceFileName,
        ComicArchiveType archiveType,
        string outputDirectory,
        IProgress<double>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(inputStream);

        if (archiveType == ComicArchiveType.Unknown)
        {
            throw new NotSupportedException("Unsupported comic archive format.");
        }

        if (archiveType == ComicArchiveType.Ace)
        {
            throw new NotSupportedException("ACE format is not supported. Please convert the file manually.");
        }

        Directory.CreateDirectory(outputDirectory);
        var cbzFileName = Path.GetFileNameWithoutExtension(sourceFileName) + ".cbz";
        var cbzFilePath = Path.Combine(outputDirectory, cbzFileName);

        return await ConvertArchiveToCbzAsync(inputStream, archiveType, cbzFilePath, progress);
    }

    public async Task<ComicImportData> AnalyzeArchiveForImportAsync(string filePath)
    {
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("Comic file not found", filePath);
        }

        var archiveType = GetArchiveType(filePath);
        if (archiveType == ComicArchiveType.Unknown || archiveType == ComicArchiveType.Ace)
        {
            throw new NotSupportedException("Unsupported comic archive format.");
        }

        var format = archiveType switch
        {
            ComicArchiveType.Zip => ComicFormat.Cbz,
            ComicArchiveType.Rar => ComicFormat.Cbr,
            ComicArchiveType.SevenZip => ComicFormat.Cb7,
            ComicArchiveType.Tar => ComicFormat.Cbt,
            _ => ComicFormat.Unknown
        };

        var capture = await Task.Run(() =>
        {
            using var archive = ComicArchive.Open(filePath, container: GetContainer(archiveType));
            return archive.IsSolid ? CaptureSolidArchive(archive) : CaptureArchiveEntries(archive);
        });

        return capture.Build(filePath, format, new FileInfo(filePath).Length);
    }

    /// <summary>
    /// Extracts ComicInfo.xml from a comic archive if present
    /// </summary>
    public async Task<ComicInfo?> ExtractComicInfoAsync(string filePath)
    {
        var archiveType = GetArchiveType(filePath);
        
        try
        {
            return archiveType is ComicArchiveType.Zip or ComicArchiveType.Rar or ComicArchiveType.SevenZip or ComicArchiveType.Tar
                ? await ExtractComicInfoFromArchiveAsync(filePath, archiveType)
                : null;
        }
        catch
        {
            // If extraction fails, return null
            return null;
        }
    }

    /// <summary>
    /// Parses ComicInfo XML from a byte array
    /// </summary>
    public static ComicInfo? ParseComicInfo(byte[] xmlData)
    {
        try
        {
            using var stream = new MemoryStream(xmlData);
            return ComicInfoXmlService.Read(stream);
        }
        catch
        {
            return null;
        }
    }

    public static ComicInfo? ParseComicInfo(Stream xmlStream)
    {
        if (xmlStream.CanSeek)
        {
            xmlStream.Position = 0;
        }

        return ComicInfoXmlService.Read(xmlStream);
    }

    private async Task<ComicImportData> ConvertArchiveToCbzAsync(
        Stream inputStream,
        ComicArchiveType archiveType,
        string cbzFilePath,
        IProgress<double>? progress)
    {
        if (File.Exists(cbzFilePath))
        {
            File.Delete(cbzFilePath);
        }

        var capture = await Task.Run(() =>
        {
            using var outputStream = new FileStream(cbzFilePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            using var archive = new ZipArchive(outputStream, ZipArchiveMode.Create);
            return ConvertArchiveStreamToCbz(inputStream, archiveType, archive, progress);
        });

        return capture.Build(cbzFilePath, ComicFormat.Cbz, new FileInfo(cbzFilePath).Length);
    }

    /// <summary>
    /// A solid archive in one sequential pass: every included entry goes through the capture (ComicInfo, page count, cover).
    /// </summary>
    private static ComicImportCapture CaptureSolidArchive(IComicArchive archive)
    {
        using var capture = new ComicImportCapture();
        archive.ReadEntries(
            entry => ShouldIncludeEntry(GetSafeEntryName(entry.Name)),
            (entry, entryStream) => capture.ProcessEntry(GetSafeEntryName(entry.Name), entryStream));
        return capture.Detach();
    }

    /// <summary>
    /// A random-access archive: the entry list gives the page count and the cover; only ComicInfo.xml and the cover are read.
    /// </summary>
    private static ComicImportCapture CaptureArchiveEntries(IComicArchive archive)
    {
        using var capture = new ComicImportCapture();
        ComicArchiveEntry? comicInfoEntry = null;
        ComicArchiveEntry? coverEntry = null;
        string? coverEntryName = null;
        var pageCount = 0;

        foreach (var entry in archive.Entries)
        {
            var safeEntryName = GetSafeEntryName(entry.Name);
            if (!ShouldIncludeEntry(safeEntryName))
            {
                continue;
            }

            if (ComicConstants.IsComicInfoFile(safeEntryName) && comicInfoEntry is null)
            {
                comicInfoEntry = entry;
            }

            if (!PageEntries.IsPageByName(safeEntryName))
            {
                continue;
            }

            pageCount++;
            if (coverEntryName is null || NaturalPathComparer.Instance.Compare(safeEntryName, coverEntryName) < 0)
            {
                coverEntry = entry;
                coverEntryName = safeEntryName;
            }
        }

        if (comicInfoEntry is not null)
        {
            using var comicInfoStream = archive.OpenEntry(comicInfoEntry);
            capture.SetComicInfo(ParseComicInfo(comicInfoStream));
        }

        if (coverEntry is not null && coverEntryName is not null)
        {
            using var coverStream = archive.OpenEntry(coverEntry);
            capture.SetCover(coverEntryName, coverStream);
        }

        capture.SetPageCount(pageCount);
        return capture.Detach();
    }

    private static ComicImportCapture ConvertArchiveStreamToCbz(
        Stream inputStream,
        ComicArchiveType archiveType,
        ZipArchive outputArchive,
        IProgress<double>? progress)
    {
        // One sequential pass, so solid archives are decompressed only once
        using var archive = ComicArchive.Open(inputStream, leaveOpen: true, container: GetContainer(archiveType));
        var included = archive.Entries.Count(entry => ShouldIncludeEntry(GetSafeEntryName(entry.Name)));
        var done = 0;
        using var comicImportCapture = new ComicImportCapture();
        archive.ReadEntries(
            entry => ShouldIncludeEntry(GetSafeEntryName(entry.Name)),
            (entry, entryStream) =>
            {
                var safeEntryName = GetSafeEntryName(entry.Name);
                using var bufferedEntryStream = RecyclableStreamManagerProvider.Manager.GetStream(nameof(ComicConverterService));
                entryStream.CopyTo(bufferedEntryStream);
                bufferedEntryStream.Position = 0;
                comicImportCapture.ProcessEntry(safeEntryName, bufferedEntryStream);
                bufferedEntryStream.Position = 0;
                CopyEntryToZip(bufferedEntryStream, outputArchive, safeEntryName);
                progress?.Report((double)++done / Math.Max(1, included));
            });

        progress?.Report(1);
        return comicImportCapture.Detach();
    }

    private static bool ShouldIncludeEntry(string safeEntryName)
    {
        if (PageEntries.IsJunk(safeEntryName))
        {
            return false;
        }

        // ACBF documents are kept, so a converted archive still has its panel (frame) data for guided reading
        return ComicConstants.IsImageFile(safeEntryName) || ComicConstants.IsComicInfoFile(safeEntryName) || ComicConstants.IsAcbfFile(safeEntryName);
    }

    private static void CopyEntryToZip(Stream entryStream, ZipArchive outputArchive, string safeEntryName)
    {
        var zipEntry = outputArchive.CreateEntry(safeEntryName, GetCompressionLevel(safeEntryName));
        using var zipEntryStream = zipEntry.Open();
        entryStream.CopyTo(zipEntryStream);
    }

    /// <summary>
    /// JPEG/PNG/WebP/GIF/AVIF/JXL are already compressed: deflating them again costs a lot of CPU (noticeable on mobile)
    /// for ~1% smaller files, and makes reading slower. Only uncompressed formats (BMP/TIFF) and ComicInfo.xml are deflated.
    /// </summary>
    private static CompressionLevel GetCompressionLevel(string entryName)
    {
        var extension = Path.GetExtension(entryName);
        return extension.ToLowerInvariant() switch
        {
            ".bmp" or ".tif" or ".tiff" or ".xml" => CompressionLevel.Optimal,
            _ when ComicConstants.IsImageFile(entryName) => CompressionLevel.NoCompression,
            _ => CompressionLevel.Optimal
        };
    }

    private static string GetSafeEntryName(string entryKey)
    {
        // Sanitize the entry path to prevent path traversal
        var safePath = entryKey.Replace('\\', '/');

        // Remove any leading slashes or parent directory references with loop protection
        var previousLength = -1;
        while (safePath.Length != previousLength && (safePath.StartsWith('/') || safePath.StartsWith("../")))
        {
            previousLength = safePath.Length;
            safePath = safePath.TrimStart('/');
            if (safePath.StartsWith("../"))
            {
                safePath = safePath[3..];
            }
        }

        // Remove any remaining parent directory references
        safePath = safePath.Replace("../", "");

        // Ensure path is not empty
        if (string.IsNullOrEmpty(safePath))
        {
            safePath = "extracted_file";
        }

        return safePath;
    }

    private sealed class ComicImportCapture : IDisposable
    {
        private string? _coverEntryName;
        private Stream? _coverImageStream;

        public ComicInfo? ComicInfo { get; private set; }

        public int PageCount { get; private set; }

        public void SetComicInfo(ComicInfo? comicInfo)
        {
            ComicInfo ??= comicInfo;
        }

        public void SetPageCount(int pageCount)
        {
            PageCount = pageCount;
        }

        public void ProcessEntry(string safeEntryName, Stream entryStream)
        {
            if (ComicConstants.IsComicInfoFile(safeEntryName) && ComicInfo is null)
            {
                ComicInfo = ParseComicInfo(entryStream);
                if (entryStream.CanSeek)
                {
                    entryStream.Position = 0;
                }
            }

            if (!PageEntries.IsPageByName(safeEntryName))
            {
                return;
            }

            PageCount++;
            if (_coverEntryName is not null &&
                NaturalPathComparer.Instance.Compare(safeEntryName, _coverEntryName) >= 0)
            {
                return;
            }

            SetCover(safeEntryName, entryStream);
        }

        public void SetCover(string safeEntryName, Stream entryStream)
        {
            var coverStream = RecyclableStreamManagerProvider.Manager.GetStream(nameof(ComicConverterService));
            entryStream.CopyTo(coverStream);
            coverStream.Position = 0;

            _coverImageStream?.Dispose();
            _coverImageStream = coverStream;
            _coverEntryName = safeEntryName;
        }

        public ComicImportCapture Detach()
        {
            var detachedCapture = new ComicImportCapture
            {
                ComicInfo = ComicInfo,
                PageCount = PageCount,
                _coverEntryName = _coverEntryName,
                _coverImageStream = _coverImageStream
            };

            _coverEntryName = null;
            _coverImageStream = null;
            return detachedCapture;
        }

        public ComicImportData Build(string filePath, ComicFormat format, long fileSize)
        {
            var coverImageStream = _coverImageStream;
            _coverImageStream = null;
            _coverEntryName = null;

            return new ComicImportData
            {
                FilePath = filePath,
                Format = format,
                ComicInfo = ComicInfo,
                PageCount = PageCount,
                FileSize = fileSize,
                CoverImageStream = coverImageStream
            };
        }

        public void Dispose()
        {
            _coverImageStream?.Dispose();
        }
    }
    #region ComicInfo Extraction

    private static async Task<ComicInfo?> ExtractComicInfoFromArchiveAsync(string filePath, ComicArchiveType archiveType)
    {
        return await Task.Run(() =>
        {
            using var archive = ComicArchive.Open(filePath, container: GetContainer(archiveType));
            static bool IsComicInfo(ComicArchiveEntry entry) =>
                !PageEntries.IsJunk(entry.Name) && Path.GetFileName(entry.Name).Equals("ComicInfo.xml", StringComparison.OrdinalIgnoreCase);
            if (!archive.Entries.Any(IsComicInfo))
            {
                // Looking for it below decompresses a whole solid archive
                return null;
            }

            ComicInfo? comicInfo = null;
            // The first ComicInfo.xml in archive order; a solid archive is read only up to it
            archive.ReadEntriesUntil(
                IsComicInfo,
                (_, entryStream) =>
                {
                    using var memoryStream = new MemoryStream();
                    entryStream.CopyTo(memoryStream);
                    comicInfo = ParseComicInfo(memoryStream.ToArray());
                    return false;
                });
            return comicInfo;
        });
    }

    #endregion
}

