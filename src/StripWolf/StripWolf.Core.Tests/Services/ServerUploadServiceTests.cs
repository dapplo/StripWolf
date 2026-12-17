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
using System.Net;
using System.Text;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using StripWolf.Core.Models;
using StripWolf.Core.Services;
using StripWolf.Core.ViewModels;
using StripWolf.Formats.Quality;
using Xunit;

namespace StripWolf.Core.Tests;

public sealed class ServerUploadServiceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "sw-upload-" + Guid.NewGuid().ToString("N"));

    public ServerUploadServiceTests()
    {
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        Directory.Delete(_folder, true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly KomgaServer Server = new() { Id = 1, Name = "Home", BaseUrl = "https://comics.example.org", ApiKey = "key", Type = ServerType.StripWolf };

    private static (KomgaApiService Service, FakeKomgaServer Fake) Create(Func<RecordedRequest, HttpResponseMessage> responder)
    {
        var fake = new FakeKomgaServer(responder);
        var service = new KomgaApiService(fake.CreateHandler);
        service.Configure(Server);
        return (service, fake);
    }

    private static HttpResponseMessage Session(string state = "UPLOADING", long offset = 0, int chunkSize = 10, string? bookId = null, string? error = null,
        HttpStatusCode status = HttpStatusCode.OK)
    {
        var response = FakeKomgaServer.Json($$"""
            {"id": "U1", "libraryId": "L1", "series": null, "fileName": "Comic", "size": 25, "offset": {{offset}}, "chunkSize": {{chunkSize}},
             "expires": "2026-12-17T10:00:00Z", "replacesBookId": null, "placement": "AUTO", "state": "{{state}}",
             "bookId": {{(bookId is null ? "null" : $"\"{bookId}\"")}}, "error": {{(error is null ? "null" : $"\"{error}\"")}}}
            """, status);
        response.Headers.Add("Upload-Offset", offset.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return response;
    }

    private ServerUploadFile WriteFile(string content = "0123456789abcdefghijKLMNO")
    {
        var path = Path.Combine(_folder, "Comic 01.cbz");
        File.WriteAllText(path, content, Encoding.ASCII);
        return new ServerUploadFile(path, content.Length, "0123456789abcdef0123456789abcdef", "978-90-7654-321-5");
    }

    [Fact]
    public async Task Hash_IsXxh3_128_AsTheServerComputesIt()
    {
        var empty = Path.Combine(_folder, "empty");
        await File.WriteAllBytesAsync(empty, [], Ct);

        Assert.Equal("99aa06d3014798d86001c324468d497f", await ServerUploadService.ComputeXxh128Async(empty, null, Ct));
    }

    [Fact]
    public async Task Targets_AreTheUploadLibraries_WithTheirNames()
    {
        var (service, _) = Create(request => request.Path switch
        {
            "/api/stripwolf/v1/capabilities" => FakeKomgaServer.Json("""
                {"server": "StripWolf", "version": "1.0.0", "api": 1, "features": ["uploads", "uploadCheck"],
                 "limits": {"syncDefaultLimit": 500, "syncMaxLimit": 5000, "thumbnailBatchMaxItems": 100, "readProgressBatchMaxItems": 1000, "thumbnailUploadMaxBytes": 1},
                 "uploads": {"libraryIds": ["L2"], "maxFileBytes": 1000, "chunkBytes": 10, "maxSessionsPerUser": 3}}
                """),
            "/api/stripwolf/v1/libraries" => FakeKomgaServer.Json("""[{"id": "L1", "name": "Comics"}, {"id": "L2", "name": "Uploads"}]"""),
            _ => FakeKomgaServer.Status(HttpStatusCode.NotFound),
        });

        var target = Assert.Single(await ServerUploadService.GetTargetsAsync(service, Server, Ct));

        Assert.Equal("L2", target.LibraryId);
        Assert.Equal("Home – Uploads", target.DisplayName);
        Assert.True(target.CanCheck);
        Assert.Equal(1000, target.MaxFileBytes);
    }

    [Fact]
    public async Task Check_SendsHashAndBarcode_AndReadsTheBooksFound()
    {
        var (service, fake) = Create(_ => FakeKomgaServer.Json("""
            {"duplicates": [{"reasons": ["FILE", "ISBN"], "book": {"id": "B1", "seriesId": "S1", "seriesTitle": "Saga", "name": "Saga 01"}}]}
            """));
        var file = WriteFile();

        var duplicates = await ServerUploadService.CheckAsync(service, file, Ct);

        var duplicate = Assert.Single(duplicates!);
        Assert.Equal(["FILE", "ISBN"], duplicate.Reasons);
        Assert.Equal("B1", duplicate.Book.Id);
        var request = Assert.Single(fake.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/api/stripwolf/v1/uploads/check", request.Path);
        Assert.Contains("\"xxh128\":\"0123456789abcdef0123456789abcdef\"", request.Body);
        Assert.Contains("\"gtin\":\"978-90-7654-321-5\"", request.Body);
    }

    [Fact]
    public async Task Check_RefusedByTheServer_IsNull()
    {
        var (service, _) = Create(_ => FakeKomgaServer.Status(HttpStatusCode.Forbidden));

        Assert.Null(await ServerUploadService.CheckAsync(service, WriteFile(), Ct));
    }

    [Fact]
    public async Task Upload_SendsChunks_GoesOnFromTheServerOffset_AndWaitsUntilStored()
    {
        var file = WriteFile();
        var refusedOnce = false;
        var polls = 0;
        var (service, fake) = Create(request =>
        {
            if (request.Method == HttpMethod.Post && request.Path == "/api/stripwolf/v1/uploads")
            {
                return Session(status: HttpStatusCode.Created);
            }
            if (request.Method == HttpMethod.Patch)
            {
                var offset = long.Parse(request.Query.Split("offset=")[1], System.Globalization.CultureInfo.InvariantCulture);
                if (offset == 10 && !refusedOnce)
                {
                    // the server got only 5 bytes of the previous chunk
                    refusedOnce = true;
                    var conflict = FakeKomgaServer.Json("""{"timestamp": "2026-12-16T20:00:00.000+00:00", "status": 409, "error": "Conflict", "message": "wrong offset", "path": "/"}""",
                        HttpStatusCode.Conflict);
                    conflict.Headers.Add("Upload-Offset", "5");
                    return conflict;
                }
                return Session(offset: offset + request.Body!.Length);
            }
            if (request.Path == "/api/stripwolf/v1/uploads/U1/complete")
            {
                return Session("CHECKING", 25, status: HttpStatusCode.Accepted);
            }
            if (request.Method == HttpMethod.Get && request.Path == "/api/stripwolf/v1/uploads/U1")
            {
                return ++polls < 2 ? Session("CHECKING", 25) : Session("STORED", 25, bookId: "B9");
            }
            return FakeKomgaServer.Status(HttpStatusCode.NotFound);
        });
        var stages = new List<ServerUploadProgress>();

        var result = await ServerUploadService.UploadAsync(service, "L1", file, new SyncProgress(stages.Add), TimeSpan.FromMilliseconds(1), Ct);

        Assert.Equal(ServerUploadOutcome.Stored, result.Outcome);
        Assert.Equal("B9", result.BookId);
        var start = fake.Requests[0];
        Assert.Contains("\"libraryId\":\"L1\"", start.Body);
        Assert.Contains("\"fileName\":\"Comic 01.cbz\"", start.Body);
        Assert.Contains("\"size\":25", start.Body);
        Assert.Contains("\"placement\":\"AUTO\"", start.Body);
        var chunks = fake.Requests.Where(request => request.Method == HttpMethod.Patch).Select(request => (request.Query, request.Body)).ToList();
        Assert.Equal(
            [("?offset=0", "0123456789"), ("?offset=10", "abcdefghij"), ("?offset=5", "56789abcde"), ("?offset=15", "fghijKLMNO")],
            chunks);
        Assert.All(fake.Requests.Where(request => request.Method == HttpMethod.Patch), request => Assert.Equal("application/octet-stream", request.ContentType));
        Assert.Contains(stages, stage => stage is { Stage: ServerUploadStage.Uploading, Fraction: 1 });
        Assert.Equal(ServerUploadStage.Storing, stages[^1].Stage);
    }

    [Fact]
    public async Task Upload_RefusedByTheServer_ReportsItsMessage()
    {
        var (service, fake) = Create(request => request.Path switch
        {
            "/api/stripwolf/v1/uploads" => Session(status: HttpStatusCode.Created),
            "/api/stripwolf/v1/uploads/U1/complete" => Session("CHECKING", 25, status: HttpStatusCode.Accepted),
            "/api/stripwolf/v1/uploads/U1" when request.Method == HttpMethod.Get => Session("FAILED", 25, error: "not a supported book"),
            _ when request.Method == HttpMethod.Patch => Session(offset: 25),
            _ => FakeKomgaServer.Status(HttpStatusCode.NotFound),
        });

        var result = await ServerUploadService.UploadAsync(service, "L1", WriteFile(), null, TimeSpan.FromMilliseconds(1), Ct);

        Assert.Equal(ServerUploadOutcome.Failed, result.Outcome);
        Assert.Equal("not a supported book", result.Error);
        Assert.Single(fake.Requests, request => request.Method == HttpMethod.Patch);
    }

    [Fact]
    public async Task Upload_StartRefused_ReportsTheServerMessage_AndSendsNothing()
    {
        var (service, fake) = Create(_ => FakeKomgaServer.Json(
            """{"timestamp": "2026-12-16T20:00:00.000+00:00", "status": 409, "error": "Conflict", "message": "The library is read-only", "path": "/"}""",
            HttpStatusCode.Conflict));

        var result = await ServerUploadService.UploadAsync(service, "L1", WriteFile(), null, TimeSpan.FromMilliseconds(1), Ct);

        Assert.Equal(ServerUploadOutcome.Failed, result.Outcome);
        Assert.Equal("The library is read-only", result.Error);
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task Upload_Cancelled_CancelsTheSession()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var (service, fake) = Create(request =>
        {
            if (request.Method == HttpMethod.Patch)
            {
                cancellation.Cancel();
                return Session(offset: 10);
            }
            return request.Method == HttpMethod.Delete ? FakeKomgaServer.Status(HttpStatusCode.NoContent) : Session(status: HttpStatusCode.Created);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ServerUploadService.UploadAsync(service, "L1", WriteFile(), null, TimeSpan.FromMilliseconds(1), cancellation.Token));

        Assert.Contains(fake.Requests, request => request.Method == HttpMethod.Delete && request.Path == "/api/stripwolf/v1/uploads/U1");
    }

    /// <summary>Reports at once (Progress&lt;T&gt; posts to the thread pool)</summary>
    private sealed class SyncProgress(Action<ServerUploadProgress> report) : IProgress<ServerUploadProgress>
    {
        public void Report(ServerUploadProgress value) => report(value);
    }

    private string WriteCbz(int pages, int width, int height)
    {
        var path = Path.Combine(_folder, $"Copy {width}.cbz");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        for (var i = 1; i <= pages; i++)
        {
            using var image = new Image<Rgb24>(width, height);
            using var entry = zip.CreateEntry($"{i:00}.jpg").Open();
            image.SaveAsJpeg(entry);
        }
        return path;
    }

    private static UploadDuplicateDto Duplicate(string reason = "ISBN") => new([reason], new StripWolf.Server.Contracts.Komga.BookDto
    {
        Id = "B1", SeriesTitle = "Saga", Name = "Saga 01", SizeBytes = 4_000_000, Media = new StripWolf.Server.Contracts.Komga.MediaDto { MediaType = "application/zip", PagesCount = 3 },
    });

    private static string Pages(int width, int height) =>
        "[" + string.Join(",", Enumerable.Range(1, 3).Select(n =>
            $$"""{"number": {{n}}, "fileName": "{{n}}.jpg", "mediaType": "image/jpeg", "width": {{width}}, "height": {{height}}, "sizeBytes": 50000, "size": "48 KB"}""")) + "]";

    [Fact]
    public async Task Compare_MeasuresThePageHeaders_AgainstTheServersPageList_AndReadsTheReplaceRight()
    {
        var path = WriteCbz(3, 600, 900);
        var (service, fake) = Create(request => request.Path switch
        {
            "/api/stripwolf/v1/books/B1/pages" => FakeKomgaServer.Json(Pages(300, 450)),
            "/api/stripwolf/v1/books/B1/file-state" => FakeKomgaServer.Json("""{"bookId": "B1", "libraryId": "L1", "writable": true, "canReplace": true, "canDelete": false}"""),
            _ => FakeKomgaServer.Status(HttpStatusCode.NotFound),
        });

        var check = await ServerUploadService.CompareAsync(service, path, Duplicate(), Ct);

        Assert.Equal((CopyQualityVerdicts.Better, CopyQualityReasons.HigherResolution), (check.Comparison.Verdict, check.Comparison.Reason));
        Assert.Equal((3, 600, 900), (check.Comparison.Candidate!.Pages, check.Comparison.Candidate.Width, check.Comparison.Candidate.Height));
        Assert.Equal((300, 450, 50_000L, 4_000_000L), (check.Comparison.Existing!.Width, check.Comparison.Existing.Height,
            check.Comparison.Existing.BytesPerPage, check.Comparison.Existing.FileSize));
        Assert.True(check.CanReplace);
        Assert.Equal("L1", check.LibraryId);
        // only the page list and the file state: no page or file is downloaded
        Assert.Equal(["/api/stripwolf/v1/books/B1/pages", "/api/stripwolf/v1/books/B1/file-state"], fake.Requests.Select(request => request.Path));

        var item = new ServerDuplicateItem(check.Duplicate, _ => Task.CompletedTask);
        item.Show(check);
        Assert.True(item.ReplaceCommand.CanExecute(null));
        Assert.Contains("600 × 900 px", item.ThisCopy);
        Assert.Contains("300 × 450 px", item.ServerCopy);
    }

    [Fact]
    public async Task Compare_WithoutTheRight_OrAServerThatCannotTell_OffersNoReplace()
    {
        var path = WriteCbz(3, 300, 450);
        var (service, _) = Create(request => request.Path switch
        {
            "/api/stripwolf/v1/books/B1/pages" => FakeKomgaServer.Status(HttpStatusCode.NotFound),
            "/api/stripwolf/v1/books/B1/file-state" => FakeKomgaServer.Json("""{"bookId": "B1", "libraryId": "L1", "writable": false, "canReplace": false}"""),
            _ => FakeKomgaServer.Status(HttpStatusCode.NotFound),
        });

        var check = await ServerUploadService.CompareAsync(service, path, Duplicate(), Ct);

        Assert.Equal((CopyQualityVerdicts.Unknown, CopyQualityReasons.NoSizes), (check.Comparison.Verdict, check.Comparison.Reason));
        Assert.False(check.CanReplace);
        Assert.Null(check.LibraryId);

        var pdf = Path.Combine(_folder, "Comic.pdf");
        await File.WriteAllTextAsync(pdf, "%PDF-1.7\n%%EOF\n", Ct);
        Assert.Equal(CopyQualityReasons.Pdf, (await ServerUploadService.CompareAsync(service, pdf, Duplicate(), Ct)).Comparison.Reason);
        Assert.True(new ServerDuplicateItem(Duplicate("FILE"), _ => Task.CompletedTask).IsSameFile);
    }

    [Fact]
    public async Task Replace_StartsAnUploadThatNamesTheBook_WithoutAPlacement()
    {
        var file = WriteFile();
        var (service, fake) = Create(request =>
            request.Method == HttpMethod.Post && request.Path == "/api/stripwolf/v1/uploads"
                ? FakeKomgaServer.Status(HttpStatusCode.Forbidden)
                : FakeKomgaServer.Status(HttpStatusCode.NotFound));

        var result = await ServerUploadService.UploadAsync(service, "L1", file, null, TimeSpan.Zero, Ct, replacesBookId: "B1");

        Assert.Equal(ServerUploadOutcome.Failed, result.Outcome);
        var start = Assert.Single(fake.Requests);
        Assert.Contains("\"replacesBookId\":\"B1\"", start.Body);
        Assert.Contains("\"libraryId\":\"L1\"", start.Body);
        Assert.DoesNotContain("\"placement\":\"AUTO\"", start.Body);
    }
}
