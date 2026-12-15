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

using System.Net;
using System.Text.Json;
using StripWolf.Core.Models;
using StripWolf.Core.Models.StripWolfApi;
using StripWolf.Core.Services;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>
/// KomgaApiService against a StripWolf Server: the stored server type chooses the API, the capabilities, the one time type
/// detection of servers saved before the type was asked, and the read progress batch
/// </summary>
public sealed class StripWolfServerApiTests
{
    internal const string CapabilitiesJson = """
        {
          "server": "StripWolf",
          "version": "0.1.0",
          "api": 1,
          "features": ["sync", "librarySeries", "thumbnailBatch", "readProgressBatch", "uploads", "pdfPages", "cbzConversion", "pairing"],
          "limits": { "syncDefaultLimit": 500, "syncMaxLimit": 5000, "thumbnailBatchMaxItems": 100, "readProgressBatchMaxItems": 1000, "thumbnailUploadMaxBytes": 5242880 },
          "uploads": { "libraryIds": [], "maxFileBytes": 2147483648, "chunkBytes": 8388608, "maxSessionsPerUser": 3 },
          "publicUrl": null
        }
        """;

    private static (KomgaApiService Service, FakeKomgaServer Server) Create(Func<RecordedRequest, HttpResponseMessage> responder,
        ServerType type = ServerType.StripWolf)
    {
        var fake = new FakeKomgaServer(responder);
        var service = new KomgaApiService(fake.CreateHandler);
        service.Configure(new KomgaServer { Id = 1, Name = "Test", BaseUrl = "https://comics.example.org/sw", ApiKey = "key", Type = type });
        return (service, fake);
    }

    [Fact]
    public async Task StripWolfServer_CapabilitiesAreRead_AndRemembered()
    {
        var (service, server) = Create(_ => FakeKomgaServer.Json(CapabilitiesJson));

        var capabilities = await service.GetStripWolfCapabilitiesAsync();
        var again = await service.GetStripWolfCapabilitiesAsync();

        Assert.NotNull(capabilities);
        Assert.Same(capabilities, again);
        Assert.Equal("0.1.0", capabilities.Version);
        Assert.True(capabilities.HasFeature(StripWolfFeatures.ReadProgressBatch));
        Assert.Equal(1000, capabilities.ReadProgressBatchMaxItems());
        Assert.True(service.IsStripWolfServer);
        Assert.Same(capabilities, service.KnownStripWolfCapabilities);
        var request = Assert.Single(server.Requests);
        Assert.Equal("/sw/api/stripwolf/v1/capabilities", request.Path);
        Assert.Equal("key", request.Header("X-API-Key"));
    }

    [Theory]
    [InlineData(ServerType.Komga)]
    [InlineData(ServerType.Unknown)]
    public async Task NotAStripWolfServer_IsNeverAskedForCapabilities(ServerType type)
    {
        var (service, server) = Create(_ => FakeKomgaServer.Json(CapabilitiesJson), type);

        Assert.Null(await service.GetStripWolfCapabilitiesAsync());

        Assert.False(service.IsStripWolfServer);
        Assert.Null(service.KnownStripWolfCapabilities);
        Assert.Empty(server.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task StripWolfServer_CapabilitiesNotRead_AreAskedAgain(HttpStatusCode statusCode)
    {
        var (service, server) = Create(_ => FakeKomgaServer.Status(statusCode));

        Assert.Null(await service.GetStripWolfCapabilitiesAsync());
        // Still a StripWolf Server: the stored type is never changed by an answer
        Assert.True(service.IsStripWolfServer);

        server.Responder = (_, _) => Task.FromResult(FakeKomgaServer.Json(CapabilitiesJson));
        Assert.NotNull(await service.GetStripWolfCapabilitiesAsync());
        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public async Task DetectServerType_StripWolfServer()
    {
        var (service, server) = Create(_ => FakeKomgaServer.Json(CapabilitiesJson), ServerType.Unknown);

        Assert.Equal(ServerType.StripWolf, await service.DetectServerTypeAsync());
        Assert.Equal("/sw/api/stripwolf/v1/capabilities", Assert.Single(server.Requests).Path);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task DetectServerType_Komga(HttpStatusCode statusCode)
    {
        var (service, _) = Create(_ => FakeKomgaServer.Status(statusCode), ServerType.Unknown);

        Assert.Equal(ServerType.Komga, await service.DetectServerTypeAsync());
    }

    [Theory]
    [InlineData("<!DOCTYPE html><html><body>index.html of a web app</body></html>")]
    [InlineData("""{"server": "Komga", "version": "1.20.0"}""")]
    [InlineData("""{"version": "1.0"}""")]
    [InlineData("[]")]
    public async Task DetectServerType_GarbageAnswer_IsKomga(string body)
    {
        var (service, _) = Create(_ => FakeKomgaServer.Json(body), ServerType.Unknown);

        Assert.Equal(ServerType.Komga, await service.DetectServerTypeAsync());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task DetectServerType_NoClearAnswer_IsUnknown(HttpStatusCode statusCode)
    {
        var (service, _) = Create(_ => FakeKomgaServer.Status(statusCode), ServerType.Unknown);

        Assert.Equal(ServerType.Unknown, await service.DetectServerTypeAsync());
    }

    [Fact]
    public async Task DetectServerType_ConnectionError_IsUnknown()
    {
        var (service, _) = Create(_ => throw new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused"), ServerType.Unknown);

        Assert.Equal(ServerType.Unknown, await service.DetectServerTypeAsync());
    }

    [Fact]
    public async Task Configure_ForgetsTheCapabilities()
    {
        var (service, server) = Create(_ => FakeKomgaServer.Json(CapabilitiesJson));
        await service.GetStripWolfCapabilitiesAsync();

        service.Configure(new KomgaServer { Id = 1, Name = "Other", BaseUrl = "https://komga.example.org", ApiKey = "key", Type = ServerType.Komga });

        Assert.False(service.IsStripWolfServer);
        Assert.Null(service.KnownStripWolfCapabilities);
        Assert.Null(await service.GetStripWolfCapabilitiesAsync());
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task ReadProgressBatchLimit_StaysWithinTheDocumentedMaximum()
    {
        var (service, _) = Create(_ => FakeKomgaServer.Json("""{"server":"StripWolf","version":"9","api":1,"features":["readProgressBatch"],"limits":{"readProgressBatchMaxItems":2}}"""));
        Assert.Equal(2, (await service.GetStripWolfCapabilitiesAsync())!.ReadProgressBatchMaxItems());

        var (withoutLimits, _) = Create(_ => FakeKomgaServer.Json("""{"server":"StripWolf","version":"9","api":1,"features":[]}"""));
        Assert.Equal(StripWolfCapabilities.DefaultReadProgressBatchMaxItems, (await withoutLimits.GetStripWolfCapabilitiesAsync())!.ReadProgressBatchMaxItems());
    }

    [Fact]
    public async Task PutReadProgressBatch_WritesOneOfPageCompletedDeleted()
    {
        var (service, server) = Create(_ => FakeKomgaServer.Json("""
            {"results":[
              {"bookId":"B1","status":"applied","current":{"page":12,"completed":false,"readDate":"2026-12-10T08:15:30Z","created":"2026-12-09T19:02:11Z","lastModified":"2026-12-10T08:15:30Z","deviceId":"","deviceName":""}},
              {"bookId":"B2","status":"stale","current":{"page":40,"completed":true,"readDate":"2026-12-10T09:00:00Z","created":"2026-12-09T19:02:11Z","lastModified":"2026-12-10T09:00:00Z","deviceId":"phone","deviceName":"Phone"}},
              {"bookId":"B3","status":"applied","current":null}
            ]}
            """));
        var timestamp = new DateTime(2026, 12, 10, 8, 15, 30, 250, DateTimeKind.Utc);

        var response = await service.PutReadProgressBatchAsync(
        [
            new ReadProgressBatchItemDto("B1", Page: 12, Completed: null, Timestamp: timestamp),
            new ReadProgressBatchItemDto("B2", Page: null, Completed: true, Timestamp: timestamp),
            new ReadProgressBatchItemDto("B3", Page: null, Completed: null, Timestamp: timestamp, Deleted: true)
        ]);

        Assert.NotNull(response);
        Assert.Equal(new[] { "applied", "stale", "applied" }, response.Results!.Select(result => result.Status));
        Assert.Equal(40, response.Results[1].Current!.Page);
        Assert.Null(response.Results[2].Current);

        var request = Assert.Single(server.Requests);
        Assert.Equal(HttpMethod.Put, request.Method);
        Assert.Equal("/sw/api/stripwolf/v1/read-progress", request.Path);
        using var body = JsonDocument.Parse(request.Body!);
        var items = body.RootElement.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(3, items.Count);
        // Null values are left out; deleted is always written (false unless the progress is removed)
        Assert.Equal(new[] { "bookId", "page", "timestamp", "deleted" }, items[0].EnumerateObject().Select(property => property.Name));
        Assert.Equal(new[] { "bookId", "completed", "timestamp", "deleted" }, items[1].EnumerateObject().Select(property => property.Name));
        Assert.Equal(12, items[0].GetProperty("page").GetInt32());
        Assert.False(items[0].GetProperty("deleted").GetBoolean());
        Assert.True(items[1].GetProperty("completed").GetBoolean());
        Assert.True(items[2].GetProperty("deleted").GetBoolean());
        Assert.Equal("B3", items[2].GetProperty("bookId").GetString());
        Assert.Equal(timestamp, items[0].GetProperty("timestamp").GetDateTime().ToUniversalTime());
        Assert.EndsWith("Z", items[0].GetProperty("timestamp").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(400, """{"status":400}""")]
    [InlineData(500, "")]
    [InlineData(200, "not json")]
    [InlineData(200, """{"results":[]}""")]
    [InlineData(200, "{}")]
    public async Task PutReadProgressBatch_UnexpectedAnswer_IsNull(int statusCode, string body)
    {
        var (service, _) = Create(_ => FakeKomgaServer.Json(body, (HttpStatusCode)statusCode));

        Assert.Null(await service.PutReadProgressBatchAsync([new ReadProgressBatchItemDto("B1", Page: 1, Completed: null, Timestamp: DateTime.UtcNow)]));
    }

    private static HttpResponseMessage StripWolfServer(RecordedRequest request)
    {
        if (request.Path.EndsWith("/capabilities", StringComparison.Ordinal))
        {
            return FakeKomgaServer.Json(CapabilitiesJson);
        }

        return request.Path.EndsWith("/libraries", StringComparison.Ordinal)
            ? FakeKomgaServer.Json("[]")
            : FakeKomgaServer.Json("""{"content":[],"totalElements":0,"totalPages":0,"last":true,"size":20,"number":0,"first":true,"empty":true}""");
    }

    [Fact]
    public async Task StripWolfServer_KomgaRequests_GoToTheStripWolfApi_WithoutAskingFirst()
    {
        var (service, server) = Create(StripWolfServer);

        await service.GetLibrariesAsync();
        await service.GetSeriesAsync(page: 2, size: 50, libraryId: "LIB1");
        await service.GetBooksAsync(page: 0, size: 10);

        var requests = server.Requests;
        Assert.Equal("/sw/api/stripwolf/v1/libraries", requests[0].Path);
        Assert.Equal("/sw/api/stripwolf/v1/series/list", requests[1].Path);
        Assert.Equal("?page=2&size=50&sort=metadata.titleSort,asc", requests[1].Query);
        Assert.Contains("LIB1", requests[1].Body);
        Assert.StartsWith("/sw/api/stripwolf/v1/books", requests[2].Path);
        Assert.Equal(3, requests.Count);
        Assert.All(requests, request => Assert.Equal("key", request.Header("X-API-Key")));
    }

    [Fact]
    public void StripWolfServer_ThumbnailUrls_UseTheStripWolfApi()
    {
        var (service, server) = Create(StripWolfServer);

        Assert.Equal("https://comics.example.org/sw/api/stripwolf/v1/books/B1/thumbnail", service.GetBookThumbnailUrl("B1"));
        Assert.Equal("https://comics.example.org/sw/api/stripwolf/v1/series/S1/thumbnail", service.GetSeriesThumbnailUrl("S1"));
        Assert.Equal("https://comics.example.org/sw/api/stripwolf/v1/readlists/R1/thumbnail", service.GetReadListThumbnailUrl("R1"));
        Assert.Empty(server.Requests);
    }

    [Theory]
    [InlineData(ServerType.Komga)]
    [InlineData(ServerType.Unknown)]
    public async Task Komga_KomgaRequests_StayOnTheKomgaApi_WithoutAskingFirst(ServerType type)
    {
        var (service, server) = Create(_ => FakeKomgaServer.Json("[]"), type);

        await service.GetLibrariesAsync();
        await service.GetLibrariesAsync();

        Assert.Equal(new[] { "/sw/api/v1/libraries", "/sw/api/v1/libraries" }, server.Requests.Select(request => request.Path));
        Assert.Equal("https://comics.example.org/sw/api/v1/books/B1/thumbnail", service.GetBookThumbnailUrl("B1"));
    }

    [Theory]
    [InlineData("https://comics.example.org/sw/api/stripwolf/v1")]
    [InlineData("https://comics.example.org/sw/api/stripwolf/v1/")]
    [InlineData("https://comics.example.org/sw/api/v2")]
    public async Task BaseUrl_WithAnApiPath_IsNormalized(string baseUrl)
    {
        var fake = new FakeKomgaServer(StripWolfServer);
        using var service = new KomgaApiService(fake.CreateHandler);
        service.Configure(new KomgaServer { Id = 1, Name = "Test", BaseUrl = baseUrl, ApiKey = "key", Type = ServerType.StripWolf });

        await service.GetLibrariesAsync();

        Assert.Equal("https://comics.example.org/sw/api/stripwolf/v1/libraries", fake.Requests[^1].Uri.ToString());
    }

    private const string RepeatedPagesCapabilitiesJson = """
        { "server": "StripWolf", "version": "0.1.0", "api": 1, "features": ["sync", "repeatedPages"], "limits": {} }
        """;

    private const string PagesJson = """
        [
          { "number": 1, "fileName": "001.jpg", "mediaType": "image/jpeg", "width": 800, "height": 1200, "sizeBytes": 1000, "size": "1000 B" },
          { "number": 2, "fileName": "002.jpg", "mediaType": "image/jpeg", "width": 800, "height": 1200, "sizeBytes": 1000, "size": "1000 B", "skip": true },
          { "number": 3, "fileName": "003.jpg", "mediaType": "image/jpeg", "width": 800, "height": 1200, "sizeBytes": 1000, "size": "1000 B", "skip": false },
          { "number": 4, "fileName": "zz-credits.jpg", "mediaType": "image/jpeg", "width": 800, "height": 1200, "sizeBytes": 1000, "size": "1000 B", "skip": true }
        ]
        """;

    private static Func<RecordedRequest, HttpResponseMessage> RepeatedPagesServer(string capabilities = RepeatedPagesCapabilitiesJson) => request =>
        request.Path switch
        {
            "/sw/api/stripwolf/v1/capabilities" => FakeKomgaServer.Json(capabilities),
            "/sw/api/stripwolf/v1/books/0BOOK1/pages" => FakeKomgaServer.Json(PagesJson),
            _ => FakeKomgaServer.Status(HttpStatusCode.NotFound)
        };

    [Fact]
    public async Task SkippedPages_AreTheServersSkipMarks_AsPageIndexes()
    {
        var (service, server) = Create(RepeatedPagesServer());

        var skipped = await service.GetStripWolfSkippedPagesAsync("0BOOK1", 4, TestContext.Current.CancellationToken);

        Assert.Equal(new[] { 1, 3 }, skipped);
        Assert.Equal("/sw/api/stripwolf/v1/books/0BOOK1/pages", server.Requests[^1].Path);
    }

    [Fact]
    public async Task SkippedPages_AnotherPageCount_IsNotUsed()
    {
        var (service, _) = Create(RepeatedPagesServer());

        Assert.Null(await service.GetStripWolfSkippedPagesAsync("0BOOK1", 5, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SkippedPages_ServerWithoutTheFeature_IsNotAsked()
    {
        var (service, server) = Create(RepeatedPagesServer(CapabilitiesJson));

        Assert.Null(await service.GetStripWolfSkippedPagesAsync("0BOOK1", 4, TestContext.Current.CancellationToken));
        Assert.DoesNotContain(server.Requests, request => request.Path.EndsWith("/pages", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SkippedPages_Komga_IsNeverAsked()
    {
        var (service, server) = Create(RepeatedPagesServer(), ServerType.Komga);

        Assert.Null(await service.GetStripWolfSkippedPagesAsync("0BOOK1", 4, TestContext.Current.CancellationToken));
        Assert.Empty(server.Requests);
    }

    [Theory]
    [InlineData(null, new int[0])]
    [InlineData("", new int[0])]
    [InlineData("3,1, 7,x,-2,3", new[] { 1, 3, 7 })]
    public void ServerSkippedPageList_Parse(string? value, int[] expected)
    {
        Assert.Equal(expected, ServerSkippedPageList.Parse(value).Order());
    }

    [Fact]
    public void ServerSkippedPageList_Format_IsSortedWithoutDuplicates()
    {
        Assert.Equal("1,3,7", ServerSkippedPageList.Format([7, 3, 1, 3, -1]));
        Assert.Equal("", ServerSkippedPageList.Format([]));
    }
}
