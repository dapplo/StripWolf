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
using System.Buffers;
using PDFiumCore;
using StripWolf.Core.Models;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using System;
using System.Threading.Tasks;
using System.IO;

namespace StripWolf.Core.Services;

/// <summary>
/// PDFium-based PDF renderer for desktop platforms (Windows, macOS, Linux).
/// Uses the PDFiumCore library for native PDF rendering.
/// </summary>
public class PdfiumPdfRenderer : IPdfRenderer
{
    private static bool _pdfiumInitialized;
    private static readonly object InitLock = new();

    /// <summary>
    /// PDFium is not thread-safe. Imports (page count/metadata), conversions and the reader can call into it at the
    /// same time from different threads, so every FPDF_* call has to be serialized through this lock.
    /// </summary>
    private static readonly System.Threading.Lock PdfiumLock = new();

    /// <summary>
    /// Upper bound for the rendered page size (per side), protects against int overflow and huge allocations
    /// for poster-sized PDF pages.
    /// </summary>
    private const int MaxRenderDimension = 8192;

    /// <summary>
    /// White background color in ARGB format (opaque white)
    /// </summary>
    private const uint WhiteBackgroundColor = 0xFFFFFFFF;

    /// <inheritdoc />
    public int RenderDpi { get; set; } = 150;

    /// <inheritdoc />
    public int JpegQuality { get; set; } = 85;

    public Task<IPdfRenderSession> CreateRenderSessionAsync(string pdfFilePath)
    {
        EnsurePdfiumInitialized();

        lock (PdfiumLock)
        {
            var document = OpenDocument(pdfFilePath);
            try
            {
                var pageCount = fpdfview.FPDF_GetPageCount(document);
                var metadata = CreateMetadata(document);
                return Task.FromResult<IPdfRenderSession>(new PdfiumRenderSession(pdfFilePath, pageCount, metadata, RenderDpi, JpegQuality));
            }
            finally
            {
                fpdfview.FPDF_CloseDocument(document);
            }
        }
    }

    /// <summary>
    /// Ensures PDFium is initialized (thread-safe)
    /// </summary>
    private static void EnsurePdfiumInitialized()
    {
        if (_pdfiumInitialized) return;

        lock (InitLock)
        {
            if (_pdfiumInitialized) return;

            fpdfview.FPDF_InitLibrary();
            _pdfiumInitialized = true;
        }
    }

    /// <inheritdoc />
    public int GetPageCount(string pdfFilePath)
    {
        EnsurePdfiumInitialized();

        lock (PdfiumLock)
        {
            var document = fpdfview.FPDF_LoadDocument(pdfFilePath, null);
            if (document == null)
            {
                var fileName = Path.GetFileName(pdfFilePath);
                throw new InvalidOperationException($"Failed to open PDF file: {fileName}");
            }

            try
            {
                return fpdfview.FPDF_GetPageCount(document);
            }
            finally
            {
                fpdfview.FPDF_CloseDocument(document);
            }
        }
    }

    /// <inheritdoc />
    public PdfMetadata? GetMetadata(string pdfFilePath)
    {
        EnsurePdfiumInitialized();

        lock (PdfiumLock)
        {
            var document = fpdfview.FPDF_LoadDocument(pdfFilePath, null);
            if (document == null)
            {
                return null;
            }

            try
            {
                return CreateMetadata(document);
            }
            finally
            {
                fpdfview.FPDF_CloseDocument(document);
            }
        }
    }

    private static FpdfDocumentT OpenDocument(string pdfFilePath)
    {
        var document = fpdfview.FPDF_LoadDocument(pdfFilePath, null);
        if (document == null)
        {
            var error = fpdfview.FPDF_GetLastError();
            var fileName = Path.GetFileName(pdfFilePath);
            throw new InvalidOperationException($"Failed to open PDF file '{fileName}'. Error code: {error}");
        }

        return document;
    }

    private static PdfMetadata? CreateMetadata(FpdfDocumentT document)
    {
        var metadata = new PdfMetadata
        {
            Title = GetMetaText(document, "Title"),
            Author = GetMetaText(document, "Author"),
            Subject = GetMetaText(document, "Subject"),
            Keywords = GetMetaText(document, "Keywords"),
            Creator = GetMetaText(document, "Creator"),
            Producer = GetMetaText(document, "Producer"),
            CreationDate = ParsePdfDate(GetMetaText(document, "CreationDate")),
            ModificationDate = ParsePdfDate(GetMetaText(document, "ModDate"))
        };

        return metadata.HasAnyMetadata ? metadata : null;
    }

    /// <summary>
    /// Gets a metadata text value from the PDF document
    /// </summary>
    private static string? GetMetaText(FpdfDocumentT document, string tag)
    {
        // First call with null buffer to get the required buffer size
        var requiredSize = fpdf_doc.FPDF_GetMetaText(document, tag, IntPtr.Zero, 0);
        if (requiredSize <= 2) // Size includes null terminator, 2 bytes for empty UTF-16 string
        {
            return null;
        }

        // Allocate buffer and get the actual text
        var buffer = Marshal.AllocHGlobal((int)requiredSize);
        try
        {
            fpdf_doc.FPDF_GetMetaText(document, tag, buffer, requiredSize);
            
            // PDFium returns UTF-16LE encoded strings
            var text = Marshal.PtrToStringUni(buffer);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>
    /// Parses a PDF date string to a DateTime.
    /// PDF dates are in the format: D:YYYYMMDDHHmmSSOHH'mm'
    /// where O is the timezone offset direction (+ or -)
    /// </summary>
    private static DateTime? ParsePdfDate(string? pdfDate)
    {
        if (string.IsNullOrWhiteSpace(pdfDate))
        {
            return null;
        }

        // Remove the "D:" prefix if present
        if (pdfDate.StartsWith("D:", StringComparison.Ordinal))
        {
            pdfDate = pdfDate[2..];
        }

        // Try to parse the date components
        // Format: YYYYMMDDHHmmSS with optional timezone
        if (pdfDate.Length < 4)
        {
            return null;
        }

        try
        {
            // Extract year (required)
            if (!int.TryParse(pdfDate.AsSpan(0, 4), out var year))
            {
                return null;
            }

            // Extract month (default to 1)
            var month = 1;
            if (pdfDate.Length >= 6 && int.TryParse(pdfDate.AsSpan(4, 2), out var m))
            {
                month = m;
            }

            // Extract day (default to 1)
            var day = 1;
            if (pdfDate.Length >= 8 && int.TryParse(pdfDate.AsSpan(6, 2), out var d))
            {
                day = d;
            }

            // Extract hour (default to 0)
            var hour = 0;
            if (pdfDate.Length >= 10 && int.TryParse(pdfDate.AsSpan(8, 2), out var h))
            {
                hour = h;
            }

            // Extract minute (default to 0)
            var minute = 0;
            if (pdfDate.Length >= 12 && int.TryParse(pdfDate.AsSpan(10, 2), out var min))
            {
                minute = min;
            }

            // Extract second (default to 0)
            var second = 0;
            if (pdfDate.Length >= 14 && int.TryParse(pdfDate.AsSpan(12, 2), out var s))
            {
                second = s;
            }

            // Validate ranges
            if (year < 1 || year > 9999 ||
                month < 1 || month > 12 ||
                day < 1 || day > DateTime.DaysInMonth(year, month) ||
                hour < 0 || hour > 23 ||
                minute < 0 || minute > 59 ||
                second < 0 || second > 59)
            {
                return null;
            }

            // Use Unspecified since PDF dates may contain timezone info that we're not fully parsing
            return new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified);
        }
        catch
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task RenderPdfPagesToJpgAsync(
        string pdfFilePath,
        string outputDir,
        IProgress<double>? progress)
    {
        using var renderSession = await CreateRenderSessionAsync(pdfFilePath);
        var pageCount = renderSession.GetPageCount();
        for (var i = 0; i < pageCount; i++)
        {
            var outputPath = Path.Combine(outputDir, $"{i + 1:D5}.jpg");
            await using var outputStream = File.OpenWrite(outputPath);
            if (PdfQuality.Current == PdfPageQuality.Original)
            {
                await renderSession.RenderPageOriginalAsync(i, outputStream);
            }
            else
            {
                await renderSession.RenderPageToJpegAsync(i, outputStream);
            }

            progress?.Report((double)(i + 1) / pageCount);
        }
    }

    private sealed class PdfiumRenderSession(string pdfFilePath, int pageCount, PdfMetadata? metadata, int renderDpi, int jpegQuality) : IPdfRenderSession
    {
        private PinnedBgra32Buffer? _pageBuffer;

        public int GetPageCount()
        {
            return pageCount;
        }

        public PdfMetadata? GetMetadata()
        {
            return metadata;
        }

        public Task RenderPageToJpegAsync(int pageIndex, Stream outputStream)
        {
            return Task.Run(() => RenderPageToJpeg(pageIndex, outputStream, renderDpi, jpegQuality));
        }

        /// <summary>
        /// Comic PDFs mostly hold one JPEG per page: that one is copied as it is (no quality loss, the original pixel
        /// size). Other pages are rendered at the resolution of their largest image (or 300 DPI) in high JPEG quality,
        /// instead of the 150 DPI used for reading.
        /// </summary>
        public Task<string> RenderPageOriginalAsync(int pageIndex, Stream outputStream) => Task.Run(() =>
        {
            var (jpeg, dpi) = AnalyzePage(pageIndex);
            if (jpeg is not null && IsPlainJpeg(jpeg))
            {
                outputStream.Write(jpeg);
                return ".jpg";
            }

            RenderPageToJpeg(pageIndex, outputStream, Math.Max(dpi, renderDpi), Math.Max(EditJpegQuality, jpegQuality));
            return ".jpg";
        });

        private const int EditDpi = 300;
        private const int MaxEditDpi = 600;
        private const int EditJpegQuality = 95;
        private const int PageObjectImage = 3; // FPDF_PAGEOBJ_IMAGE

        /// <summary>
        /// The raw JPEG of a page that is one image covering the whole page (else null), and the DPI to render it at
        /// </summary>
        private (byte[]? Jpeg, int Dpi) AnalyzePage(int pageIndex)
        {
            lock (PdfiumLock)
            {
                var document = OpenDocument(pdfFilePath);
                FpdfPageT? page = null;
                try
                {
                    page = fpdfview.FPDF_LoadPage(document, pageIndex);
                    if (page == null)
                    {
                        return (null, EditDpi);
                    }

                    float pageWidth = fpdfview.FPDF_GetPageWidthF(page), pageHeight = fpdfview.FPDF_GetPageHeightF(page);
                    int count = fpdf_edit.FPDFPageCountObjects(page);
                    FpdfPageobjectT? largest = null;
                    double largestArea = 0, dpi = 0;
                    int images = 0;
                    float left = 0, bottom = 0, right = 0, top = 0;
                    for (int i = 0; i < count; i++)
                    {
                        var item = fpdf_edit.FPDFPageGetObject(page, i);
                        if (item == null || fpdf_edit.FPDFPageObjGetType(item) != PageObjectImage)
                        {
                            continue;
                        }

                        images++;
                        float l = 0, b = 0, r = 0, t = 0;
                        uint pixelWidth = 0, pixelHeight = 0;
                        if (fpdf_edit.FPDFPageObjGetBounds(item, ref l, ref b, ref r, ref t) == 0 ||
                            fpdf_edit.FPDFImageObjGetImagePixelSize(item, ref pixelWidth, ref pixelHeight) == 0)
                        {
                            continue;
                        }

                        double area = (r - l) * (double)(t - b);
                        if (area > largestArea && r > l)
                        {
                            largestArea = area;
                            largest = item;
                            (left, bottom, right, top) = (l, b, r, t);
                            dpi = pixelWidth / ((r - l) / 72.0);
                        }
                    }

                    int renderAt = dpi > 0 ? (int)Math.Clamp(dpi, EditDpi, MaxEditDpi) : EditDpi;
                    // Only one object on the page, an image covering (nearly) all of it, upright, stored as JPEG
                    bool fullPage = count == 1 && images == 1 && largest is not null && pageWidth > 0 && pageHeight > 0 &&
                                    largestArea >= 0.97 * pageWidth * pageHeight &&
                                    left <= pageWidth * 0.02 && bottom <= pageHeight * 0.02 &&
                                    right >= pageWidth * 0.98 && top >= pageHeight * 0.98;
                    if (!fullPage || !IsOnlyFilter(largest!, "DCTDecode"))
                    {
                        return (null, renderAt);
                    }

                    var length = (int)fpdf_edit.FPDFImageObjGetImageDataRaw(largest!, IntPtr.Zero, 0);
                    if (length <= 0)
                    {
                        return (null, renderAt);
                    }

                    var data = new byte[length];
                    var handle = GCHandle.Alloc(data, GCHandleType.Pinned);
                    try
                    {
                        fpdf_edit.FPDFImageObjGetImageDataRaw(largest!, handle.AddrOfPinnedObject(), (ulong)length);
                    }
                    finally
                    {
                        handle.Free();
                    }

                    return (data, renderAt);
                }
                finally
                {
                    if (page != null)
                    {
                        fpdfview.FPDF_ClosePage(page);
                    }

                    fpdfview.FPDF_CloseDocument(document);
                }
            }
        }

        private static bool IsOnlyFilter(FpdfPageobjectT image, string filter)
        {
            if (fpdf_edit.FPDFImageObjGetImageFilterCount(image) != 1)
            {
                return false;
            }

            var length = (int)fpdf_edit.FPDFImageObjGetImageFilter(image, 0, IntPtr.Zero, 0);
            if (length <= 0)
            {
                return false;
            }

            var buffer = Marshal.AllocHGlobal(length);
            try
            {
                fpdf_edit.FPDFImageObjGetImageFilter(image, 0, buffer, (ulong)length);
                return Marshal.PtrToStringAnsi(buffer) == filter;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        /// <summary>
        /// A JPEG that decodes the same outside the PDF: CMYK/YCCK JPEGs can depend on a /Decode array of the PDF
        /// (inverted Adobe CMYK), those are rendered instead
        /// </summary>
        private static bool IsPlainJpeg(byte[] data)
        {
            try
            {
                var info = Image.Identify(data);
                var colour = info.Metadata.GetJpegMetadata().ColorType;
                return colour is not (JpegColorType.Cmyk or JpegColorType.Ycck);
            }
            catch
            {
                return false;
            }
        }

        public void Dispose()
        {
            ((IDisposable?)_pageBuffer)?.Dispose();
        }

        private void RenderPageToJpeg(int pageIndex, Stream outputStream, int dpi, int quality)
        {
            int widthInPixels;
            int heightInPixels;
            PinnedBgra32Buffer pixelBuffer;

            // Only the PDFium part is done under the global lock, the JPEG encoding runs outside of it
            lock (PdfiumLock)
            {
                var document = OpenDocument(pdfFilePath);
                FpdfPageT? page = null;
                FpdfBitmapT? bitmap = null;
                try
                {
                    page = fpdfview.FPDF_LoadPage(document, pageIndex);
                    if (page == null)
                    {
                        // Note: the document used to leak in this case, the throw happened before the try/finally
                        throw new InvalidOperationException($"Failed to load page {pageIndex}");
                    }

                    var widthInPoints = fpdfview.FPDF_GetPageWidthF(page);
                    var heightInPoints = fpdfview.FPDF_GetPageHeightF(page);
                    var scale = dpi / 72.0;
                    var maxPoints = Math.Max(widthInPoints, heightInPoints);
                    if (maxPoints * scale > MaxRenderDimension)
                    {
                        scale = MaxRenderDimension / maxPoints;
                    }
                    widthInPixels = Math.Max(1, (int)(widthInPoints * scale));
                    heightInPixels = Math.Max(1, (int)(heightInPoints * scale));
                    var stride = widthInPixels * 4; // BGRA, 4 bytes per pixel
                    pixelBuffer = EnsurePageBufferCapacity(stride * heightInPixels);

                    bitmap = fpdfview.FPDFBitmapCreateEx(
                        widthInPixels,
                        heightInPixels,
                        (int)FPDFBitmapFormat.BGRA,
                        pixelBuffer.Pointer,
                        stride);

                    if (bitmap == null)
                    {
                        throw new InvalidOperationException($"Failed to create bitmap for page {pageIndex}");
                    }

                    fpdfview.FPDFBitmapFillRect(bitmap, 0, 0, widthInPixels, heightInPixels, WhiteBackgroundColor);
                    fpdfview.FPDF_RenderPageBitmap(
                        bitmap,
                        page,
                        0, 0,
                        widthInPixels,
                        heightInPixels,
                        0,
                        (int)(RenderFlags.RenderAnnotations | RenderFlags.LimitedImageCache));
                }
                finally
                {
                    if (bitmap != null)
                    {
                        fpdfview.FPDFBitmapDestroy(bitmap);
                    }
                    if (page != null)
                    {
                        fpdfview.FPDF_ClosePage(page);
                    }
                    fpdfview.FPDF_CloseDocument(document);
                }
            }

            using var image = Image.WrapMemory<Bgra32>(
                Configuration.Default,
                pixelBuffer.GetMemory(widthInPixels * heightInPixels),
                widthInPixels,
                heightInPixels);
            var encoder = new JpegEncoder { Quality = quality };
            image.Save(outputStream, encoder);
        }

        private PinnedBgra32Buffer EnsurePageBufferCapacity(int requiredByteLength)
        {
            if (_pageBuffer is not null && _pageBuffer.ByteLength >= requiredByteLength)
            {
                return _pageBuffer;
            }

            ((IDisposable?)_pageBuffer)?.Dispose();
            _pageBuffer = new PinnedBgra32Buffer(requiredByteLength);
            return _pageBuffer;
        }

        private sealed class PinnedBgra32Buffer : MemoryManager<Bgra32>
        {
            private readonly byte[] _buffer;
            private readonly GCHandle _handle;
            private readonly int _pixelCount;
            private bool _disposed;

            public PinnedBgra32Buffer(int byteLength)
            {
                _buffer = new byte[byteLength];
                _handle = GCHandle.Alloc(_buffer, GCHandleType.Pinned);
                _pixelCount = _buffer.Length / Marshal.SizeOf<Bgra32>();
            }

            public int ByteLength => _buffer.Length;

            public IntPtr Pointer => _handle.AddrOfPinnedObject();

            public Memory<Bgra32> GetMemory(int pixelCount)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return Memory.Slice(0, pixelCount);
            }

            public override Span<Bgra32> GetSpan()
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return MemoryMarshal.Cast<byte, Bgra32>(_buffer.AsSpan(0, _pixelCount * Marshal.SizeOf<Bgra32>()));
            }

            public override MemoryHandle Pin(int elementIndex = 0)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var byteOffset = elementIndex * Marshal.SizeOf<Bgra32>();
                return _buffer.AsMemory(byteOffset).Pin();
            }

            public override void Unpin()
            {
            }

            protected override void Dispose(bool disposing)
            {
                if (_disposed)
                {
                    return;
                }

                if (_handle.IsAllocated)
                {
                    _handle.Free();
                }

                _disposed = true;
            }
        }
    }
}

