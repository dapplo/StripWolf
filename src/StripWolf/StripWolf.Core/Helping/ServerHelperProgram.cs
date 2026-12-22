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

using StripWolf.Archives;
using StripWolf.Barcodes;
using StripWolf.Core.Services;
using StripWolf.Core.TextRecognition;
using StripWolf.Formats.Identifiers;
using StripWolf.Formats.Images;
using StripWolf.Formats.Ocr;
using StripWolf.Helpers;

namespace StripWolf.Core.Helping;

/// <summary>
/// The app as a helper of a StripWolf Server (dapplo/StripWolf-Server, docs/helpers.md): the shared package does the searches and talks
/// to the server, this brings the app's archive, PDF, image, barcode and text readers. Nothing of a lent comic enters the library.
/// </summary>
public sealed class ServerHelperProgram(IPdfRenderer pdf, TextRecognitionService recognition, SettingsService settings, IHomeNetwork network) : IHelperProgram
{
    public string Version { get; } = "StripWolf app " + UpdateService.GetRawCurrentVersion();

    public string Speed { get; set; } = SearchSpeeds.Balanced;

    public bool CanReadText => recognition.State == TextRecognitionState.Ready;

    public int SearchesAtOnce
    {
        get
        {
            var books = SearchSpeeds.Books(Speed, Environment.ProcessorCount);
            return CanReadText ? Math.Min(books, SearchSpeeds.TextBooksByMemory(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes)) : books;
        }
    }

    /// <summary>Only in the private network, unless the settings allow more: every comic is several MB</summary>
    public async Task<bool> MayHelpAsync(HelperSettings helper, CancellationToken cancellationToken) =>
        settings.LoadSettings().HelpServerOverInternet || await network.IsHomeAsync(helper.Server, helper.Folders.Select(folder => folder.Local), cancellationToken);

    public int BarcodeVersion => ComicBarcodes.Version;

    public int BarcodeLongEdge => ComicBarcodes.MinLongEdge;

    public BarcodeResult? FindBarcode(LuminanceImage page) => ComicBarcodes.Find(page);

    public BarcodeResult? FindBarcode(ReadOnlySpan<byte> pixels, int width, int height, int bytesPerPixel) =>
        ComicBarcodes.FindInPixels(pixels, width, height, bytesPerPixel);

    public Task<T> ReadGreyAsync<T>(Stream encoded, int minLongEdge, Func<LuminanceImage, T> work, CancellationToken cancellationToken) =>
        RunAsync(() => work(ComicBarcodeService.ReadGrey(encoded, minLongEdge)), cancellationToken);

    /// <summary>On a thread of its own with a low priority, so reading and scrolling go first</summary>
    public Task<T> RunAsync<T>(Func<T> work, CancellationToken cancellationToken) => Task.Factory.StartNew(() =>
    {
        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        return work();
    }, cancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>One page per search at a time: <see cref="SearchesAtOnce"/> is the limit already</summary>
    public Task<T> RecognizeAsync<T>(Func<T> work, CancellationToken cancellationToken) => RunAsync(work, cancellationToken);

    /// <summary>One thread each: several searches run side by side</summary>
    public Task<ITextReader> LoadTextReaderAsync(int detectionSide, CancellationToken cancellationToken) =>
        RunAsync(() => recognition.Load(threads: 1, detectionSide), cancellationToken);

    public ISearchPages? Open(HelperBook book, string? file, string? converted, IReadOnlyCollection<int> wanted)
    {
        // the CBZ the server made of the file is quicker to read than a solid archive or a PDF
        if ((converted ?? file) is not { } path)
        {
            return null;
        }
        if (converted is null && book.MediaType.StartsWith("application/pdf", StringComparison.OrdinalIgnoreCase))
        {
            return new PdfPages(pdf, path);
        }
        if (converted is null && book.MediaType == "application/x-acbf+xml")
        {
            // a single XML file with the pages inside: the server reads that one
            return null;
        }
        return new ArchivePages(() => ComicArchive.Open(path), book, converted is not null, wanted, Buffer, this);
    }

    public void ReleaseMemory() => GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);

    public void LogWarning(string message, Exception? exception = null) =>
        Logger.Warning(exception is null ? $"Server helper: {message}" : $"Server helper: {message} ({exception.GetType().Name}: {exception.Message})");

    public void LogDetail(string message) => System.Diagnostics.Debug.WriteLine($"Server helper: {message}");

    /// <summary>Pooled memory for a page</summary>
    internal static Stream Buffer() => RecyclableStreamManagerProvider.Manager.GetStream(nameof(ServerHelperProgram));

    /// <summary>The pages of a PDF: the scan stored in it, or the page drawn as JPEG</summary>
    private sealed class PdfPages(IPdfRenderer pdf, string path) : ISearchPages
    {
        private IPdfRenderSession? _session;

        public async Task<SearchPage> ReadAsync(int page, int pdfLongEdge, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _session ??= await pdf.CreateRenderSessionAsync(path);
            var image = Buffer();
            try
            {
                await _session.RenderPageOriginalAsync(page - 1, image);
                image.Position = 0;
                return new SearchPage(image);
            }
            catch
            {
                await image.DisposeAsync();
                throw;
            }
        }

        public ValueTask DisposeAsync()
        {
            _session?.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
