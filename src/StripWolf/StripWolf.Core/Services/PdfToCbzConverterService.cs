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
using System.Text;
using StripWolf.Core.Models;

namespace StripWolf.Core.Services;

/// <summary>
/// Service for converting PDF files to CBZ format.
/// Uses platform-specific IPdfRenderer implementations for PDF rendering.
/// </summary>
public class PdfToCbzConverterService
{
    private readonly IPdfRenderer _pdfRenderer;

    /// <summary>
    /// Creates a new instance of the PDF to CBZ converter service.
    /// </summary>
    /// <param name="pdfRenderer">The platform-specific PDF renderer to use</param>
    public PdfToCbzConverterService(IPdfRenderer pdfRenderer)
    {
        _pdfRenderer = pdfRenderer;
    }

    /// <summary>
    /// The DPI to use when rendering PDF pages
    /// </summary>
    public int RenderDpi
    {
        get => _pdfRenderer.RenderDpi;
        set => _pdfRenderer.RenderDpi = value;
    }

    /// <summary>
    /// The JPEG quality to use when saving pages (1-100)
    /// </summary>
    public int JpegQuality
    {
        get => _pdfRenderer.JpegQuality;
        set => _pdfRenderer.JpegQuality = value;
    }

    /// <summary>
    /// A render session for the pages of a PDF, e.g. for the comic editor (which wants the best quality per page)
    /// </summary>
    public Task<IPdfRenderSession> CreateRenderSessionAsync(string pdfFilePath) => _pdfRenderer.CreateRenderSessionAsync(pdfFilePath);

    /// <summary>
    /// Converts a PDF file to CBZ format
    /// </summary>
    /// <param name="pdfFilePath">Path to the PDF file</param>
    /// <param name="outputDirectory">Directory where the CBZ file will be created</param>
    /// <param name="progress">Optional progress reporter (0-1)</param>
    /// <returns>Path to the created CBZ file</returns>
    public async Task<string> ConvertPdfToCbzAsync(
        string pdfFilePath, 
        string outputDirectory,
        IProgress<double>? progress = null)
    {
        using var importData = await ConvertPdfToCbzForImportAsync(pdfFilePath, outputDirectory, progress);
        return importData.FilePath;
    }

    public async Task<ComicImportData> ConvertPdfToCbzForImportAsync(
        string pdfFilePath,
        string outputDirectory,
        IProgress<double>? progress = null)
    {
        if (!File.Exists(pdfFilePath))
        {
            throw new FileNotFoundException("PDF file not found", pdfFilePath);
        }

        var pdfFileName = Path.GetFileNameWithoutExtension(pdfFilePath);
        var cbzFilePath = Path.Combine(outputDirectory, $"{pdfFileName}.cbz");

        // Ensure output directory exists
        Directory.CreateDirectory(outputDirectory);

        using var renderSession = await _pdfRenderer.CreateRenderSessionAsync(pdfFilePath);

        if (File.Exists(cbzFilePath))
        {
            File.Delete(cbzFilePath);
        }

        Stream? coverImageStream = null;
        ComicInfo? comicInfo = null;
        using var archive = ZipFile.Open(cbzFilePath, ZipArchiveMode.Create);
        var pdfMetadata = renderSession.GetMetadata();
        var pageCount = renderSession.GetPageCount();

        if (pdfMetadata is not null)
        {
            comicInfo = CreateComicInfoFromPdfMetadata(pdfMetadata, pdfFileName);
            var comicInfoEntry = archive.CreateEntry("ComicInfo.xml", CompressionLevel.Optimal);
            await using var comicInfoStream = comicInfoEntry.Open();
            await WriteComicInfoAsync(comicInfo, comicInfoStream);
        }

        for (var pageIndex = 0; pageIndex < pageCount; pageIndex++)
        {
            var pageEntry = archive.CreateEntry($"Page_{pageIndex + 1:D5}.jpg", CompressionLevel.NoCompression);
            if (pageIndex == 0)
            {
                var firstPageStream = RecyclableStreamManagerProvider.Manager.GetStream(nameof(PdfToCbzConverterService));
                try
                {
                    await renderSession.RenderPageToJpegAsync(pageIndex, firstPageStream);
                    firstPageStream.Position = 0;
                    await using var pageStream = pageEntry.Open();
                    await firstPageStream.CopyToAsync(pageStream);
                    firstPageStream.Position = 0;
                    coverImageStream = firstPageStream;
                }
                catch
                {
                    firstPageStream.Dispose();
                    throw;
                }
            }
            else
            {
                await using var pageStream = pageEntry.Open();
                await renderSession.RenderPageToJpegAsync(pageIndex, pageStream);
            }

            progress?.Report((double)(pageIndex + 1) / pageCount);
        }

        archive.Dispose();

        return new ComicImportData
        {
            FilePath = cbzFilePath,
            Format = ComicFormat.Cbz,
            ComicInfo = comicInfo,
            PageCount = pageCount,
            FileSize = new FileInfo(cbzFilePath).Length,
            CoverImageStream = coverImageStream
        };
    }

    public async Task<ComicImportData> AnalyzePdfForImportAsync(string pdfFilePath)
    {
        if (!File.Exists(pdfFilePath))
        {
            throw new FileNotFoundException("PDF file not found", pdfFilePath);
        }

        await using var coverStream = RecyclableStreamManagerProvider.Manager.GetStream(nameof(PdfToCbzConverterService));
        using var renderSession = await _pdfRenderer.CreateRenderSessionAsync(pdfFilePath);
        var pageCount = renderSession.GetPageCount();
        if (pageCount > 0)
        {
            await renderSession.RenderPageToJpegAsync(0, coverStream);
            coverStream.Position = 0;
        }

        Stream? storedCoverStream = null;
        if (coverStream.Length > 0)
        {
            storedCoverStream = RecyclableStreamManagerProvider.Manager.GetStream(nameof(PdfToCbzConverterService));
            coverStream.Position = 0;
            await coverStream.CopyToAsync(storedCoverStream);
            storedCoverStream.Position = 0;
        }

        return new ComicImportData
        {
            FilePath = pdfFilePath,
            Format = ComicFormat.Pdf,
            ComicInfo = await ExtractComicInfoAsync(pdfFilePath, pageCount),
            PageCount = pageCount,
            FileSize = new FileInfo(pdfFilePath).Length,
            CoverImageStream = storedCoverStream
        };
    }

    public async Task<ComicInfo?> ExtractComicInfoAsync(string pdfFilePath, int? knownPageCount = null)
    {
        if (!File.Exists(pdfFilePath))
        {
            throw new FileNotFoundException("PDF file not found", pdfFilePath);
        }

        return await Task.Run(() =>
        {
            var metadata = _pdfRenderer.GetMetadata(pdfFilePath);
            if (metadata is null)
            {
                return knownPageCount.HasValue
                    ? new ComicInfo
                    {
                        Title = Path.GetFileNameWithoutExtension(pdfFilePath),
                        PageCount = knownPageCount.Value
                    }
                    : null;
            }

            var comicInfo = CreateComicInfoFromPdfMetadata(metadata, Path.GetFileNameWithoutExtension(pdfFilePath));
            if (knownPageCount.HasValue)
            {
                comicInfo.PageCount = knownPageCount.Value;
            }

            return comicInfo;
        });
    }

    /// <summary>
    /// Gets the number of pages in a PDF file
    /// </summary>
    public int GetPageCount(string pdfFilePath)
    {
        return _pdfRenderer.GetPageCount(pdfFilePath);
    }

    /// <summary>
    /// Checks if a file is a PDF
    /// </summary>
    public static bool IsPdfFile(string filePath)
    {
        return Path.GetExtension(filePath).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Creates a ComicInfo object from PDF metadata
    /// </summary>
    private static ComicInfo CreateComicInfoFromPdfMetadata(PdfMetadata pdfMetadata, string fallbackTitle)
    {
        var comicInfo = new ComicInfo
        {
            Title = !string.IsNullOrEmpty(pdfMetadata.Title) ? pdfMetadata.Title : fallbackTitle,
            Writer = pdfMetadata.Author,
            Summary = pdfMetadata.Subject,
            Tags = pdfMetadata.Keywords,
            Notes = !string.IsNullOrEmpty(pdfMetadata.Creator) 
                ? $"Created with: {pdfMetadata.Creator}" 
                : null
        };

        // Set year/month/day from creation date
        if (pdfMetadata.CreationDate.HasValue)
        {
            comicInfo.Year = pdfMetadata.CreationDate.Value.Year;
            comicInfo.Month = pdfMetadata.CreationDate.Value.Month;
            comicInfo.Day = pdfMetadata.CreationDate.Value.Day;
        }

        return comicInfo;
    }

    /// <summary>
    /// Writes a ComicInfo.xml file to the specified stream.
    /// </summary>
    private static async Task WriteComicInfoAsync(ComicInfo comicInfo, Stream outputStream)
    {
        await Task.Run(() =>
        {
            ComicInfoXmlService.Write(outputStream, comicInfo);
        });
    }
}

