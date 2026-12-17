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

using System.Buffers;
using System.IO.Hashing;
using System.Net;
using StripWolf.Archives;
using StripWolf.Core.Models;
using StripWolf.Formats.Quality;

namespace StripWolf.Core.Services;

/// <summary>A library of a StripWolf Server the user may upload to</summary>
public sealed record ServerUploadTarget(KomgaServer Server, string LibraryId, string LibraryName, bool CanCheck, long MaxFileBytes)
{
    /// <summary>"Server – Library", for the picker</summary>
    public string DisplayName => $"{(string.IsNullOrWhiteSpace(Server.Name) ? Server.BaseUrl : Server.Name)} – {LibraryName}";

    public override string ToString() => DisplayName;
}

/// <summary>What the server is told about a local file before it is uploaded</summary>
/// <param name="Path">The local file</param>
/// <param name="Size">Its size in bytes</param>
/// <param name="Xxh128">XXH3-128 of the whole file, lowercase hex (the hash StripWolf Server and Komga keep per book)</param>
/// <param name="Gtin">The ComicInfo.xml GTIN (an ISBN or another barcode number), null when there is none</param>
public sealed record ServerUploadFile(string Path, long Size, string Xxh128, string? Gtin);

/// <summary>Where an upload is</summary>
public enum ServerUploadStage
{
    /// <summary>The local file is read to compute its hash</summary>
    Hashing,

    /// <summary>The server is asked whether it has the comic already</summary>
    Checking,

    /// <summary>The bytes are sent</summary>
    Uploading,

    /// <summary>The server checks, identifies and stores the file</summary>
    Storing
}

/// <summary>Progress of an upload: the stage and, for hashing and uploading, the part done (0 to 1)</summary>
public readonly record struct ServerUploadProgress(ServerUploadStage Stage, double Fraction);

/// <summary>How an upload ended</summary>
public enum ServerUploadOutcome
{
    /// <summary>The server stored the comic as a new book</summary>
    Stored,

    /// <summary>All bytes arrived, the server was still storing the comic when the app stopped waiting</summary>
    StillStoring,

    /// <summary>The server refused the file or the upload failed; see <see cref="ServerUploadResult.Error"/></summary>
    Failed
}

/// <param name="Outcome">How it ended</param>
/// <param name="BookId">The new book on the server (<see cref="ServerUploadOutcome.Stored"/>)</param>
/// <param name="Error">The server's message or what went wrong (<see cref="ServerUploadOutcome.Failed"/>)</param>
public sealed record ServerUploadResult(ServerUploadOutcome Outcome, string? BookId = null, string? Error = null);

/// <summary>
/// The comic on the device compared with a book the server has already (a rough check from page headers, <see cref="CopyQuality"/>):
/// <see cref="CopyComparison.Candidate"/> is the device's copy, <see cref="CopyComparison.Existing"/> the server's.
/// </summary>
/// <param name="Duplicate">The server's book, as the duplicate check found it</param>
/// <param name="Comparison">The verdict is said of the device's copy: <see cref="CopyQualityVerdicts.Better"/> means it looks better</param>
/// <param name="CanReplace">The user may replace the server's book with this copy (<c>BOOK_REPLACE</c> and <c>UPLOAD</c>, not replaced yet)</param>
/// <param name="LibraryId">Where a replacement goes: the server's book's library when it takes files, else null (the upload target)</param>
public sealed record ServerCopyCheck(UploadDuplicateDto Duplicate, CopyComparison Comparison, bool CanReplace, string? LibraryId);

/// <summary>
/// Uploads a comic of the local library to a StripWolf Server: finds the libraries the user may upload to, asks the server
/// whether it has the comic already (the same file, ISBN or barcode number: <c>POST uploads/check</c>) and sends the file as a
/// resumable upload that the server files by itself (placement <c>AUTO</c>, as uploads from the browser). Komga servers are never
/// offered: Komga has no uploads.
/// </summary>
public sealed class ServerUploadService
{
    /// <summary>Chunk size when the server names none; also the largest chunk the app sends (memory on phones)</summary>
    internal const int DefaultChunkBytes = 8 * 1024 * 1024;
    private const int MaxChunkBytes = 16 * 1024 * 1024;
    private const int MaxChunkRetries = 5;
    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxStoringWait = TimeSpan.FromMinutes(30);

    private readonly SettingsService _settingsService;
    private readonly KomgaApiServiceFactory _komgaApiServiceFactory;
    private readonly LibraryService _libraryService;
    private readonly ComicBarcodeService _barcodeService;

    public ServerUploadService(SettingsService settingsService, KomgaApiServiceFactory komgaApiServiceFactory, LibraryService libraryService,
        ComicBarcodeService barcodeService)
    {
        _barcodeService = barcodeService;
        _settingsService = settingsService;
        _komgaApiServiceFactory = komgaApiServiceFactory;
        _libraryService = libraryService;
    }

    /// <summary>
    /// The libraries of the configured StripWolf Servers the user may upload to (<c>capabilities.uploads.libraryIds</c>). A server
    /// that cannot be reached is left out.
    /// </summary>
    public async Task<IReadOnlyList<ServerUploadTarget>> GetTargetsAsync(CancellationToken cancellationToken = default)
    {
        var targets = new List<ServerUploadTarget>();
        foreach (var server in _settingsService.LoadSettings().Servers.Where(server => server.Type == ServerType.StripWolf && server.Id > 0))
        {
            try
            {
                targets.AddRange(await GetTargetsAsync(_komgaApiServiceFactory.GetForServer(server), server, cancellationToken));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or System.Text.Json.JsonException)
            {
                Logger.Info($"Upload libraries of '{server.Name}' could not be read: {ex.Message}");
            }
        }
        return targets;
    }

    /// <summary>The libraries of one StripWolf Server the user may upload to</summary>
    internal static async Task<IReadOnlyList<ServerUploadTarget>> GetTargetsAsync(KomgaApiService api, KomgaServer server, CancellationToken cancellationToken)
    {
        var capabilities = await api.GetStripWolfCapabilitiesAsync(cancellationToken);
        if (capabilities?.Uploads is not { LibraryIds: { Count: > 0 } libraryIds } uploads || !capabilities.HasFeature(StripWolfFeatures.Uploads))
        {
            return [];
        }

        var names = (await api.GetLibrariesAsync()).ToDictionary(library => library.Id, library => library.Name, StringComparer.Ordinal);
        return libraryIds
            .Where(id => !string.IsNullOrEmpty(id))
            .Select(id => new ServerUploadTarget(server, id, names.GetValueOrDefault(id) ?? id, capabilities.HasFeature(StripWolfFeatures.UploadCheck),
                uploads.MaxFileBytes))
            .ToList();
    }

    /// <summary>Reads what the server is told about a local comic: its size, hash and ComicInfo.xml GTIN</summary>
    public async Task<ServerUploadFile> DescribeAsync(Comic comic, IProgress<ServerUploadProgress>? progress, CancellationToken cancellationToken = default)
    {
        var hash = await ComputeXxh128Async(comic.FilePath, progress, cancellationToken);
        string? gtin = null;
        try
        {
            gtin = (await _libraryService.GetComicInfoAsync(comic.FilePath))?.GTIN;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.Info($"No ComicInfo.xml read from {comic.FilePath}: {ex.Message}");
        }
        if (string.IsNullOrWhiteSpace(gtin) && comic.Id != 0)
        {
            // without a ComicInfo.xml GTIN the barcode found on the pages tells the server which comic it is
            gtin = (await _barcodeService.GetAsync(comic.Id))?.Code;
        }
        return new ServerUploadFile(comic.FilePath, new FileInfo(comic.FilePath).Length, hash, string.IsNullOrWhiteSpace(gtin) ? null : gtin.Trim());
    }

    /// <summary>XXH3-128 of a file as lowercase hex, as StripWolf Server and Komga hash book files; streamed in 1 MiB reads</summary>
    public static async Task<string> ComputeXxh128Async(string path, IProgress<ServerUploadProgress>? progress, CancellationToken cancellationToken = default)
    {
        const int readSize = 1024 * 1024;
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var length = stream.Length;
        var hash = new XxHash128();
        var buffer = ArrayPool<byte>.Shared.Rent(readSize);
        try
        {
            long done = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, readSize), cancellationToken)) > 0)
            {
                hash.Append(buffer.AsSpan(0, read));
                done += read;
                progress?.Report(new ServerUploadProgress(ServerUploadStage.Hashing, length > 0 ? (double)done / length : 1));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        return Convert.ToHexStringLower(hash.GetCurrentHash());
    }

    /// <summary>
    /// The books the user sees on the server that the file would duplicate; null when the server cannot check (an older server
    /// without <see cref="StripWolfFeatures.UploadCheck"/>) or refused the check
    /// </summary>
    public Task<IReadOnlyList<UploadDuplicateDto>?> CheckAsync(ServerUploadTarget target, ServerUploadFile file, CancellationToken cancellationToken = default)
    {
        return target.CanCheck
            ? CheckAsync(_komgaApiServiceFactory.GetForServer(target.Server), file, cancellationToken)
            : Task.FromResult<IReadOnlyList<UploadDuplicateDto>?>(null);
    }

    internal static Task<IReadOnlyList<UploadDuplicateDto>?> CheckAsync(KomgaApiService api, ServerUploadFile file, CancellationToken cancellationToken) =>
        // The GTIN goes as it is: the server takes an ISBN in it as the ISBN and any other number as a barcode number
        api.CheckUploadAsync(new UploadCheckDto { Xxh128 = file.Xxh128, Gtin = file.Gtin }, cancellationToken);

    /// <summary>
    /// Compares the comic on the device with a book the server has already and asks whether the user may replace that book. Only
    /// the headers of the local pages are read and only the server's page list is asked for: no page is downloaded.
    /// </summary>
    public Task<ServerCopyCheck> CompareAsync(ServerUploadTarget target, ServerUploadFile file, UploadDuplicateDto duplicate, CancellationToken cancellationToken = default) =>
        CompareAsync(_komgaApiServiceFactory.GetForServer(target.Server), file.Path, duplicate, cancellationToken);

    internal static async Task<ServerCopyCheck> CompareAsync(KomgaApiService api, string path, UploadDuplicateDto duplicate, CancellationToken cancellationToken)
    {
        var book = duplicate.Book;
        var local = await Task.Run(() => MeasureLocal(path, cancellationToken), cancellationToken);
        BookQuality? remote = null;
        BookFileStateDto? state = null;
        try
        {
            var pages = await api.GetStripWolfPagesAsync(book.Id, cancellationToken);
            remote = pages is null
                ? null
                : CopyQuality.Measure([.. pages.Select(page => new PageQuality(page.Width, page.Height, page.SizeBytes, page.MediaType))], book.SizeBytes);
            state = await api.GetBookFileStateAsync(book.Id, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.Text.Json.JsonException
                                   || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            Logger.Info($"Book {book.Id} could not be compared: {ex.Message}");
        }

        var pdf = local.Pdf || string.Equals(book.Media?.MediaType, "application/pdf", StringComparison.OrdinalIgnoreCase);
        var comparison = CopyQuality.Compare(local.Quality, remote, pdf);
        return new ServerCopyCheck(duplicate, comparison, state?.CanReplace == true, state is { Writable: true } ? state.LibraryId : null);
    }

    /// <summary>The device's copy measured from its page headers; a PDF has no page sizes of its own</summary>
    internal static (BookQuality? Quality, bool Pdf) MeasureLocal(string path, CancellationToken cancellationToken)
    {
        try
        {
            return (ArchiveQuality.Measure(path, cancellationToken: cancellationToken), false);
        }
        catch (NotSupportedException)
        {
            return (null, string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Logger.Info($"{path} could not be measured: {ex.Message}");
            return (null, false);
        }
    }

    /// <summary>
    /// Uploads the file as the replacement of a book of the server: a new book that hides the old one, whose file the server never
    /// changes or deletes (deleting the replacement brings it back). It goes into the old book's library and series when that
    /// library takes files, else into the target library.
    /// </summary>
    public Task<ServerUploadResult> ReplaceAsync(ServerUploadTarget target, ServerUploadFile file, ServerCopyCheck check, IProgress<ServerUploadProgress>? progress,
        CancellationToken cancellationToken = default) =>
        UploadAsync(_komgaApiServiceFactory.GetForServer(target.Server), check.LibraryId ?? target.LibraryId, file, progress, DefaultPollInterval, cancellationToken,
            check.Duplicate.Book.Id);

    /// <summary>Uploads the file into the target library and waits until the server stored it</summary>
    public Task<ServerUploadResult> UploadAsync(ServerUploadTarget target, ServerUploadFile file, IProgress<ServerUploadProgress>? progress,
        CancellationToken cancellationToken = default) =>
        UploadAsync(_komgaApiServiceFactory.GetForServer(target.Server), target.LibraryId, file, progress, DefaultPollInterval, cancellationToken);

    /// <summary>
    /// The resumable upload: start a session, send the chunks (going on from the server's offset after a refused or failed chunk),
    /// complete it in the background and ask until the server stored or refused the file. A cancelled upload cancels its session.
    /// </summary>
    internal static async Task<ServerUploadResult> UploadAsync(KomgaApiService api, string libraryId, ServerUploadFile file,
        IProgress<ServerUploadProgress>? progress, TimeSpan pollInterval, CancellationToken cancellationToken, string? replacesBookId = null)
    {
        var start = await api.StartUploadAsync(new UploadCreateDto
        {
            LibraryId = libraryId,
            FileName = Path.GetFileName(file.Path),
            Size = file.Size,
            Xxh128 = file.Xxh128,
            // a replacement goes where the book it replaces is (the server ignores the placement then)
            ReplacesBookId = replacesBookId,
            Placement = replacesBookId is null ? UploadPlacements.Auto : null,
        }, cancellationToken);
        if (!start.IsSuccess || start.Session is not { Id.Length: > 0 } session)
        {
            return Failed(start);
        }

        try
        {
            var chunkSize = session.ChunkSize > 0 ? Math.Min(session.ChunkSize, MaxChunkBytes) : DefaultChunkBytes;
            var sent = await SendAsync(api, session.Id, file, chunkSize, progress, cancellationToken);
            if (sent is not null)
            {
                await api.CancelUploadAsync(session.Id, CancellationToken.None);
                return sent;
            }

            progress?.Report(new ServerUploadProgress(ServerUploadStage.Storing, 1));
            var complete = await api.CompleteUploadAsync(session.Id, cancellationToken);
            if (complete.Status == HttpStatusCode.Created)
            {
                // a server that stored it at once
                return new ServerUploadResult(ServerUploadOutcome.Stored);
            }
            if (!complete.IsSuccess)
            {
                await api.CancelUploadAsync(session.Id, CancellationToken.None);
                return Failed(complete);
            }
            return await WaitUntilStoredAsync(api, session.Id, complete.Session, pollInterval, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await api.CancelUploadAsync(session.Id, CancellationToken.None);
            throw;
        }
    }

    /// <summary>Sends every chunk; null when all arrived, else why it failed</summary>
    private static async Task<ServerUploadResult?> SendAsync(KomgaApiService api, string uploadId, ServerUploadFile file, int chunkSize,
        IProgress<ServerUploadProgress>? progress, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous);
        if (stream.Length != file.Size)
        {
            return new ServerUploadResult(ServerUploadOutcome.Failed, Error: "The file changed while it was being uploaded");
        }

        var buffer = ArrayPool<byte>.Shared.Rent(chunkSize);
        try
        {
            long offset = 0;
            var failures = 0;
            progress?.Report(new ServerUploadProgress(ServerUploadStage.Uploading, 0));
            while (offset < file.Size)
            {
                stream.Position = offset;
                var count = (int)Math.Min(chunkSize, file.Size - offset);
                await stream.ReadExactlyAsync(buffer.AsMemory(0, count), cancellationToken);

                StripWolfUploadAnswer? answer;
                try
                {
                    answer = await api.SendUploadChunkAsync(uploadId, offset, buffer.AsMemory(0, count), cancellationToken);
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException
                                           || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
                {
                    // connection dropped or timed out: the bytes that arrived are kept, ask the server where to go on
                    Logger.Info($"Upload chunk at {offset} failed: {ex.Message}");
                    answer = null;
                }

                if (answer is { IsSuccess: true })
                {
                    offset = answer.ServerOffset ?? answer.Session?.Offset ?? offset + count;
                    failures = 0;
                }
                else if (answer is { Status: HttpStatusCode.Conflict, ServerOffset: { } serverOffset } && ++failures <= MaxChunkRetries)
                {
                    offset = serverOffset;
                }
                else if (answer is null or { Status: HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError } && ++failures <= MaxChunkRetries)
                {
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, 2 << failures)), cancellationToken);
                    offset = await ServerOffsetAsync(api, uploadId, offset, cancellationToken) ?? offset;
                }
                else
                {
                    return answer is null
                        ? new ServerUploadResult(ServerUploadOutcome.Failed, Error: "The connection to the server failed")
                        : Failed(answer);
                }

                progress?.Report(new ServerUploadProgress(ServerUploadStage.Uploading, file.Size > 0 ? (double)offset / file.Size : 1));
            }
            return null;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task<long?> ServerOffsetAsync(KomgaApiService api, string uploadId, long fallback, CancellationToken cancellationToken)
    {
        try
        {
            var state = await api.GetUploadAsync(uploadId, cancellationToken);
            return state.ServerOffset ?? state.Session?.Offset ?? fallback;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
    }

    private static async Task<ServerUploadResult> WaitUntilStoredAsync(KomgaApiService api, string uploadId, UploadSessionDto? session,
        TimeSpan pollInterval, CancellationToken cancellationToken)
    {
        var waited = TimeSpan.Zero;
        while (true)
        {
            switch (session?.State)
            {
                case UploadStates.Stored:
                    return new ServerUploadResult(ServerUploadOutcome.Stored, session.BookId);
                case UploadStates.Failed:
                    return new ServerUploadResult(ServerUploadOutcome.Failed, Error: session.Error);
            }

            if (waited >= MaxStoringWait)
            {
                return new ServerUploadResult(ServerUploadOutcome.StillStoring);
            }

            await Task.Delay(pollInterval, cancellationToken);
            waited += pollInterval;
            try
            {
                var state = await api.GetUploadAsync(uploadId, cancellationToken);
                if (state.Status == HttpStatusCode.NotFound)
                {
                    return new ServerUploadResult(ServerUploadOutcome.Failed, Error: "The server no longer knows the upload");
                }
                if (state.IsSuccess)
                {
                    session = state.Session;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                // the server is busy storing or the connection dropped: ask again
                Logger.Info($"Asking for upload {uploadId} failed: {ex.Message}");
            }
        }
    }

    private static ServerUploadResult Failed(StripWolfUploadAnswer answer) => new(ServerUploadOutcome.Failed, Error: answer.Error);
}
