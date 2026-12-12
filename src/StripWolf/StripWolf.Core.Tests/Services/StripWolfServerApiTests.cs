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
/// KomgaApiService against a StripWolf Server: detection through GET api/stripwolf/v1/capabilities and the read progress batch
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

    private static (KomgaApiService Service, FakeKomgaServer Server) Create(Func<RecordedRequest, HttpResponseMessage> responder)
    {
        var fake = new FakeKomgaServer(responder) { AnswersDetectionAsKomga = false };
        var service = new KomgaApiService(fake.CreateHandler);
        service.Configure(new KomgaServer { Id = 1, Name = "Test", BaseUrl = "https://comics.example.org/sw", ApiKey = "key" });
        return (service, fake);
    }

    [Fact]
    public async Task StripWolfServer_IsDetected_AndRemembered()
    {
        var (service, server) = Create(_ => FakeKomgaServer.Json(CapabilitiesJson));

        var capabilities = await service.GetStripWolfCapabilitiesAsync();
        var again = await service.GetStripWolfCapabilitiesAsync();

        Assert.NotNull(capabilities);
        Assert.Same(capabilities, again);
        Assert.Equal("0.1.0", capabilities.Version);
        Assert.True(capabilities.HasFeature(StripWolfCapabilities.ReadProgressBatchFeature));
        Assert.Equal(1000, capabilities.ReadProgressBatchMaxItems);
        Assert.Equal(StripWolfServerKind.StripWolf, service.ServerKind);
        Assert.Same(capabilities, service.KnownStripWolfCapabilities);
        var request = Assert.Single(server.Requests);
        Assert.Equal("/sw/api/stripwolf/v1/capabilities", request.Path);
        Assert.Equal("key", request.Header("X-API-Key"));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task Komga_IsDetectedSilently_AndRemembered(HttpStatusCode statusCode)
    {
        var (service, server) = Create(_ => FakeKomgaServer.Status(statusCode));

        Assert.Null(await service.GetStripWolfCapabilitiesAsync());
        Assert.Null(await service.GetStripWolfCapabilitiesAsync());

        Assert.Equal(StripWolfServerKind.Komga, service.ServerKind);
        Assert.Null(service.KnownStripWolfCapabilities);
        Assert.Single(server.Requests);
    }

    [Theory]
    [InlineData("<!DOCTYPE html><html><body>index.html of a web app</body></html>")]
    [InlineData("""{"server": "Komga", "version": "1.20.0"}""")]
    [InlineData("""{"version": "1.0"}""")]
    [InlineData("[]")]
    public async Task GarbageAnswer_IsKomga(string body)
    {
        var (service, _) = Create(_ => FakeKomgaServer.Json(body));

        Assert.Null(await service.GetStripWolfCapabilitiesAsync());
        Assert.Equal(StripWolfServerKind.Komga, service.ServerKind);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task NoClearAnswer_StaysUnknown_AndIsAskedAgain(HttpStatusCode statusCode)
    {
        var (service, server) = Create(_ => FakeKomgaServer.Status(statusCode));

        Assert.Null(await service.GetStripWolfCapabilitiesAsync());
        Assert.Equal(StripWolfServerKind.Unknown, service.ServerKind);

        server.Responder = (_, _) => Task.FromResult(FakeKomgaServer.Json(CapabilitiesJson));
        Assert.NotNull(await service.GetStripWolfCapabilitiesAsync());
        Assert.Equal(StripWolfServerKind.StripWolf, service.ServerKind);
        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public async Task ConnectionError_StaysUnknown()
    {
        var (service, _) = Create(_ => throw new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused"));

        Assert.Null(await service.GetStripWolfCapabilitiesAsync());
        Assert.Equal(StripWolfServerKind.Unknown, service.ServerKind);
    }

    [Fact]
    public async Task Configure_ForgetsTheServerKind()
    {
        var (service, _) = Create(_ => FakeKomgaServer.Json(CapabilitiesJson));
        await service.GetStripWolfCapabilitiesAsync();

        service.Configure(new KomgaServer { Id = 1, Name = "Other", BaseUrl = "https://komga.example.org", ApiKey = "key" });

        Assert.Equal(StripWolfServerKind.Unknown, service.ServerKind);
    }

    [Fact]
    public async Task ReadProgressBatchLimit_StaysWithinTheDocumentedMaximum()
    {
        var (service, _) = Create(_ => FakeKomgaServer.Json("""{"server":"StripWolf","version":"9","api":1,"features":["readProgressBatch"],"limits":{"readProgressBatchMaxItems":2}}"""));
        Assert.Equal(2, (await service.GetStripWolfCapabilitiesAsync())!.ReadProgressBatchMaxItems);

        var (withoutLimits, _) = Create(_ => FakeKomgaServer.Json("""{"server":"StripWolf","version":"9","api":1,"features":[]}"""));
        Assert.Equal(StripWolfCapabilities.DefaultReadProgressBatchMaxItems, (await withoutLimits.GetStripWolfCapabilitiesAsync())!.ReadProgressBatchMaxItems);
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
            new ReadProgressBatchItem { BookId = "B1", Page = 12, Timestamp = timestamp },
            new ReadProgressBatchItem { BookId = "B2", Completed = true, Timestamp = timestamp },
            new ReadProgressBatchItem { BookId = "B3", Deleted = true, Timestamp = timestamp }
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
        Assert.Equal(new[] { "bookId", "page", "timestamp" }, items[0].EnumerateObject().Select(property => property.Name));
        Assert.Equal(new[] { "bookId", "completed", "timestamp" }, items[1].EnumerateObject().Select(property => property.Name));
        Assert.Equal(new[] { "bookId", "deleted", "timestamp" }, items[2].EnumerateObject().Select(property => property.Name));
        Assert.Equal(12, items[0].GetProperty("page").GetInt32());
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

        Assert.Null(await service.PutReadProgressBatchAsync([new ReadProgressBatchItem { BookId = "B1", Page = 1, Timestamp = DateTime.UtcNow }]));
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
    public async Task StripWolfServer_KomgaRequests_GoToTheStripWolfApi()
    {
        var (service, server) = Create(StripWolfServer);

        await service.GetLibrariesAsync();
        await service.GetSeriesAsync(page: 2, size: 50, libraryId: "LIB1");
        await service.GetBooksAsync(page: 0, size: 10);

        var requests = server.Requests;
        Assert.Equal("/sw/api/stripwolf/v1/capabilities", requests[0].Path);
        Assert.Equal("/sw/api/stripwolf/v1/libraries", requests[1].Path);
        Assert.Equal("/sw/api/stripwolf/v1/series/list", requests[2].Path);
        Assert.Equal("?page=2&size=50&sort=metadata.titleSort,asc", requests[2].Query);
        Assert.Contains("LIB1", requests[2].Body);
        Assert.StartsWith("/sw/api/stripwolf/v1/books", requests[3].Path);
        Assert.Equal(4, requests.Count);
        Assert.All(requests, request => Assert.Equal("key", request.Header("X-API-Key")));
        Assert.Equal(StripWolfServerKind.StripWolf, service.ServerKind);
    }

    [Fact]
    public async Task StripWolfServer_ThumbnailUrls_UseTheStripWolfApiOnceKnown()
    {
        var (service, _) = Create(StripWolfServer);
        Assert.Equal("https://comics.example.org/sw/api/v1/books/B1/thumbnail", service.GetBookThumbnailUrl("B1"));

        await service.GetLibrariesAsync();

        Assert.Equal("https://comics.example.org/sw/api/stripwolf/v1/books/B1/thumbnail", service.GetBookThumbnailUrl("B1"));
        Assert.Equal("https://comics.example.org/sw/api/stripwolf/v1/series/S1/thumbnail", service.GetSeriesThumbnailUrl("S1"));
        Assert.Equal("https://comics.example.org/sw/api/stripwolf/v1/readlists/R1/thumbnail", service.GetReadListThumbnailUrl("R1"));
    }

    [Fact]
    public async Task Komga_KomgaRequests_StayOnTheKomgaApi_AndAreDetectedOnce()
    {
        var (service, server) = Create(request => request.Path.EndsWith("/capabilities", StringComparison.Ordinal)
            ? FakeKomgaServer.Status(HttpStatusCode.NotFound)
            : FakeKomgaServer.Json("[]"));

        await service.GetLibrariesAsync();
        await service.GetLibrariesAsync();

        Assert.Equal(new[] { "/sw/api/stripwolf/v1/capabilities", "/sw/api/v1/libraries", "/sw/api/v1/libraries" }, server.Requests.Select(request => request.Path));
        Assert.Equal(StripWolfServerKind.Komga, service.ServerKind);
        Assert.Equal("https://comics.example.org/sw/api/v1/books/B1/thumbnail", service.GetBookThumbnailUrl("B1"));
    }

    [Fact]
    public async Task NoClearAnswer_UsesTheKomgaApi_AndDoesNotAskBeforeEveryRequest()
    {
        var (service, server) = Create(request => request.Path.EndsWith("/capabilities", StringComparison.Ordinal)
            ? FakeKomgaServer.Status(HttpStatusCode.BadGateway)
            : FakeKomgaServer.Json("[]"));

        await service.GetLibrariesAsync();
        await service.GetLibrariesAsync();

        Assert.Equal(new[] { "/sw/api/stripwolf/v1/capabilities", "/sw/api/v1/libraries", "/sw/api/v1/libraries" }, server.Requests.Select(request => request.Path));
        Assert.Equal(StripWolfServerKind.Unknown, service.ServerKind);
    }

    [Fact]
    public async Task ConcurrentFirstRequests_ShareOneDetection()
    {
        var release = new TaskCompletionSource();
        var fake = new FakeKomgaServer(async (request, _) =>
        {
            if (request.Path.EndsWith("/capabilities", StringComparison.Ordinal))
            {
                await release.Task;
                return FakeKomgaServer.Json(CapabilitiesJson);
            }
            return FakeKomgaServer.Json("[]");
        }) { AnswersDetectionAsKomga = false };
        using var service = new KomgaApiService(fake.CreateHandler);
        service.Configure(new KomgaServer { Id = 1, Name = "Test", BaseUrl = "https://comics.example.org", ApiKey = "key" });

        var calls = Enumerable.Range(0, 5).Select(_ => service.GetLibrariesAsync()).ToList();
        await Task.Delay(50);
        release.SetResult();
        await Task.WhenAll(calls);

        Assert.Single(fake.Requests, request => request.Path == "/api/stripwolf/v1/capabilities");
        Assert.Equal(5, fake.Requests.Count(request => request.Path == "/api/stripwolf/v1/libraries"));
    }

    [Theory]
    [InlineData("https://comics.example.org/sw/api/stripwolf/v1")]
    [InlineData("https://comics.example.org/sw/api/stripwolf/v1/")]
    [InlineData("https://comics.example.org/sw/api/v2")]
    public async Task BaseUrl_WithAnApiPath_IsNormalized(string baseUrl)
    {
        var fake = new FakeKomgaServer(StripWolfServer) { AnswersDetectionAsKomga = false };
        using var service = new KomgaApiService(fake.CreateHandler);
        service.Configure(new KomgaServer { Id = 1, Name = "Test", BaseUrl = baseUrl, ApiKey = "key" });

        await service.GetLibrariesAsync();

        Assert.Equal("https://comics.example.org/sw/api/stripwolf/v1/libraries", fake.Requests[^1].Uri.ToString());
    }
}
