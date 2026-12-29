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

using System.Text.Json;
using StripWolf.Core.Models;
using StripWolf.Core.Services;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>
/// KomgaSyncService gets its KomgaApiService from KomgaApiServiceFactory (no handler seam), so these tests run a tiny
/// HTTP server on 127.0.0.1. Note: page numbers are 1-based in Komga and 0-based in StripWolf.
/// </summary>
public sealed class KomgaSyncServiceTests
{
    private const int ServerId = 7;
    private const string BookId = "0BOOK1";

    private sealed class Context : IAsyncDisposable
    {
        private Context(TestServiceHost host, LoopbackHttpServer server, KomgaSyncService sync)
        {
            Host = host;
            Server = server;
            Sync = sync;
        }

        public TestServiceHost Host { get; }

        public LoopbackHttpServer Server { get; }

        public KomgaSyncService Sync { get; }

        /// <summary>
        /// The Komga book returned by GET api/v1/books/0BOOK1, null for 404
        /// </summary>
        public string? BookJson { get; set; } = KomgaJson.Book(BookId);

        public int ReadProgressStatus { get; set; } = 204;

        /// <summary>
        /// When set, GET api/v1/books/0BOOK1 answers with this status code
        /// </summary>
        public int? BookStatus { get; set; }

        /// <summary>
        /// Whether POST api/v1/books/list returns <see cref="BookJson"/> (false: an empty page)
        /// </summary>
        public bool ListBooks { get; set; } = true;

        /// <summary>
        /// When set, POST api/v1/books/list answers with this status code (404: Komga older than 1.19)
        /// </summary>
        public int? ListStatus { get; set; }

        public IEnumerable<LoopbackRequest> ReadProgressRequests => Server.Requests.Where(request => request.Method == "PATCH");

        /// <summary>
        /// GET api/stripwolf/v1/capabilities answers 200 with this, null: 404 (Komga)
        /// </summary>
        public string? CapabilitiesJson { get; private set; }

        /// <summary>
        /// Makes the loopback server a StripWolf Server with these capabilities, and stores the server as one
        /// </summary>
        public Task UseStripWolfServerAsync(string capabilitiesJson)
        {
            CapabilitiesJson = capabilitiesJson;
            return Host.Settings.UpdateSettingsAsync(settings => settings.Servers.Single(server => server.Id == ServerId).Type = ServerType.StripWolf);
        }

        /// <summary>
        /// Answers PUT api/stripwolf/v1/read-progress (default: every item "applied")
        /// </summary>
        public Func<LoopbackRequest, LoopbackResponse> BatchResponder { get; set; } = request => BatchAnswer(request, _ => "applied");

        public IEnumerable<LoopbackRequest> CapabilitiesRequests => Server.Requests.Where(request => request.PathAndQuery == "/api/stripwolf/v1/capabilities");

        public IEnumerable<LoopbackRequest> BatchRequests => Server.Requests.Where(request => request.Method == "PUT");

        /// <summary>
        /// Answers GET api/stripwolf/v1/sync (default: no changes, cursor 100)
        /// </summary>
        public Func<LoopbackRequest, LoopbackResponse> SyncResponder { get; set; } = _ => SyncAnswer(100);

        public IEnumerable<LoopbackRequest> SyncRequests => Server.Requests.Where(request => request.PathAndQuery.StartsWith("/api/stripwolf/v1/sync", StringComparison.Ordinal));

        public IEnumerable<LoopbackRequest> ListRequests => Server.Requests.Where(request => request.Method == "POST" && request.PathAndQuery.Contains("/books/list", StringComparison.Ordinal));

        /// <summary>
        /// The requests without the capabilities of a StripWolf Server
        /// </summary>
        public IEnumerable<LoopbackRequest> RequestsWithoutDetection => Server.Requests.Except(CapabilitiesRequests);

        public static async Task<Context> CreateAsync(bool syncReadProgress = true, bool configureServer = true)
        {
            Context? context = null;
            // ReSharper disable once AccessToModifiedClosure
            var server = new LoopbackHttpServer(request => context!.Handle(request));
            var host = await TestServiceHost.CreateAsync(settings =>
            {
                settings.SyncReadProgress = syncReadProgress;
                if (configureServer)
                {
                    settings.Servers.Add(new KomgaServer
                    {
                        Id = ServerId,
                        Name = "Loopback",
                        BaseUrl = server.BaseUrl,
                        Username = "reader",
                        Password = "secret"
                    });
                }
            });
            context = new Context(host, server, new KomgaSyncService(host.Library, host.KomgaApiServiceFactory, host.Settings, host.Database,
                new PageBookmarkService(host.Database, host.KomgaApiServiceFactory, host.Settings), new ReadingMarkService(host.Database, host.KomgaApiServiceFactory, host.Settings)));
            return context;
        }

        private LoopbackResponse Handle(LoopbackRequest request)
        {
            var path = request.PathAndQuery.Split('?')[0];
            if (request.Method == "GET" && path == "/api/stripwolf/v1/capabilities")
            {
                return CapabilitiesJson is null ? LoopbackResponse.Status(404) : LoopbackResponse.Json(CapabilitiesJson);
            }

            if (request.Method == "PUT" && path == "/api/stripwolf/v1/read-progress")
            {
                return BatchResponder(request);
            }

            if (request.Method == "GET" && path == "/api/stripwolf/v1/sync")
            {
                return CapabilitiesJson is null ? LoopbackResponse.Status(404) : SyncResponder(request);
            }

            // A StripWolf Server serves the Komga endpoints under api/stripwolf/v1 too (the app uses them there)
            const string stripWolfApi = "/api/stripwolf/v1/";
            if (path.StartsWith(stripWolfApi, StringComparison.Ordinal))
            {
                if (CapabilitiesJson is null)
                {
                    return LoopbackResponse.Status(404);
                }
                path = "/api/v1/" + path[stripWolfApi.Length..];
            }

            if (request.Method == "GET" && path == $"/api/v1/books/{BookId}")
            {
                if (BookStatus is { } status)
                {
                    return LoopbackResponse.Status(status);
                }
                return BookJson is null ? LoopbackResponse.Status(404) : LoopbackResponse.Json(BookJson);
            }

            if (request.Method == "POST" && path == "/api/v1/books/list")
            {
                if (ListStatus is { } listStatus)
                {
                    return LoopbackResponse.Status(listStatus);
                }

                var content = ListBooks && BookJson is not null ? BookJson : string.Empty;
                return LoopbackResponse.Json($$"""
                    { "content": [ {{content}} ], "totalElements": 1, "totalPages": 1, "last": true, "size": 200, "number": 0, "first": true, "empty": false }
                    """);
            }

            if (request.Method == "PATCH" && path.StartsWith("/api/v1/books/", StringComparison.Ordinal) && path.EndsWith("/read-progress", StringComparison.Ordinal))
            {
                return LoopbackResponse.Status(ReadProgressStatus);
            }

            return LoopbackResponse.Status(404);
        }

        /// <summary>
        /// Syncs the comic as stored in the database (like the full sync does)
        /// </summary>
        public async Task SyncFromDatabaseAsync(Comic comic)
        {
            await Sync.SyncComicReadProgressAsync((await Host.Database.GetComicAsync(comic.Id))!);
        }

        public async Task<Comic> AddKomgaComicAsync(int currentPage, DateTime? readProgressLastModified, bool isCompleted = false, string fileName = "book.cbz", Action<Comic>? configure = null)
        {
            var comic = new Comic
            {
                Title = "Wolf Strips 001",
                FilePath = Host.Temp.Combine("komga", fileName),
                PageCount = 20,
                Format = ComicFormat.Cbz,
                Source = ComicSource.Server,
                RemoteBookId = BookId,
                ServerId = ServerId,
                CurrentPage = currentPage,
                IsCompleted = isCompleted,
                ReadProgressLastModified = readProgressLastModified
            };
            configure?.Invoke(comic);
            await Host.Database.SaveComicAsync(comic);
            return comic;
        }

        public async ValueTask DisposeAsync()
        {
            await Server.DisposeAsync();
            await Host.DisposeAsync();
        }
    }

    private static (int Page, bool Completed) ParseProgress(LoopbackRequest request)
    {
        using var document = JsonDocument.Parse(request.Body);
        return (document.RootElement.GetProperty("page").GetInt32(), document.RootElement.GetProperty("completed").GetBoolean());
    }

    [Fact]
    public async Task KomgaIsNewer_UpdatesTheLocalProgress()
    {
        await using var context = await Context.CreateAsync();
        var komgaModified = DateTime.UtcNow.AddMinutes(-1);
        context.BookJson = KomgaJson.Book(BookId, KomgaJson.ReadProgress(page: 8, completed: false, komgaModified));
        var comic = await context.AddKomgaComicAsync(currentPage: 2, readProgressLastModified: DateTime.UtcNow.AddDays(-1));

        await context.Sync.SyncComicReadProgressAsync(comic);

        Assert.Equal(RemoteSyncState.UpdatedFromServer, comic.SyncState);
        Assert.Equal(7, comic.CurrentPage);
        Assert.False(comic.IsCompleted);
        var stored = await context.Host.Database.GetComicAsync(comic.Id);
        Assert.Equal(7, stored!.CurrentPage);
        Assert.Empty(context.ReadProgressRequests);
        Assert.Null(await context.Host.Database.GetPendingReadProgressAsync(comic.Id));
    }

    [Fact]
    public async Task LocalIsNewer_PushesTheProgressToKomga()
    {
        await using var context = await Context.CreateAsync();
        context.BookJson = KomgaJson.Book(BookId, KomgaJson.ReadProgress(page: 3, completed: false, DateTime.UtcNow.AddDays(-2)));
        var comic = await context.AddKomgaComicAsync(currentPage: 9, readProgressLastModified: DateTime.UtcNow.AddMinutes(-5));

        await context.Sync.SyncComicReadProgressAsync(comic);

        Assert.Equal(RemoteSyncState.Synced, comic.SyncState);
        var push = Assert.Single(context.ReadProgressRequests);
        Assert.Equal((10, false), ParseProgress(push));
        Assert.Null(await context.Host.Database.GetPendingReadProgressAsync(comic.Id));
        Assert.Equal(9, (await context.Host.Database.GetComicAsync(comic.Id))!.CurrentPage);
    }

    /// <summary>
    /// sqlite-net reads DateTime values back with DateTimeKind.Unspecified. They are UTC: treating them as local time
    /// (ToUniversalTime) shifted them by the UTC offset, so outside of UTC the wrong side "won". These run in any
    /// timezone, but only fail with the old behavior on machines which are not on UTC.
    /// </summary>
    [Fact]
    public async Task UnspecifiedLocalTimestamp_IsUtc_KomgaOneMinuteNewer()
    {
        await using var context = await Context.CreateAsync();
        var localUtc = DateTime.UtcNow.AddHours(-3);
        context.BookJson = KomgaJson.Book(BookId, KomgaJson.ReadProgress(page: 12, completed: false, localUtc.AddMinutes(1)));
        var comic = await context.AddKomgaComicAsync(currentPage: 4, readProgressLastModified: DateTime.SpecifyKind(localUtc, DateTimeKind.Unspecified));

        await context.Sync.SyncComicReadProgressAsync(comic);

        Assert.Equal(RemoteSyncState.UpdatedFromServer, comic.SyncState);
        Assert.Equal(11, comic.CurrentPage);
        Assert.Empty(context.ReadProgressRequests);
    }

    [Fact]
    public async Task UnspecifiedLocalTimestamp_IsUtc_KomgaOneMinuteOlder()
    {
        await using var context = await Context.CreateAsync();
        var localUtc = DateTime.UtcNow.AddHours(-3);
        context.BookJson = KomgaJson.Book(BookId, KomgaJson.ReadProgress(page: 12, completed: false, localUtc.AddMinutes(-1)));
        var comic = await context.AddKomgaComicAsync(currentPage: 4, readProgressLastModified: DateTime.SpecifyKind(localUtc, DateTimeKind.Unspecified));

        await context.Sync.SyncComicReadProgressAsync(comic);

        Assert.Equal(RemoteSyncState.Synced, comic.SyncState);
        Assert.Equal(4, comic.CurrentPage);
        Assert.Equal((5, false), ParseProgress(Assert.Single(context.ReadProgressRequests)));
    }

    /// <summary>
    /// The same through the database (SyncAllComicsAsync loads the comics, their dates come back Unspecified)
    /// </summary>
    [Fact]
    public async Task SyncAllComicsAsync_ComicsFromTheDatabase_CompareInUtc()
    {
        await using var context = await Context.CreateAsync();
        var localUtc = DateTime.UtcNow.AddHours(-3);
        context.BookJson = KomgaJson.Book(BookId, KomgaJson.ReadProgress(page: 12, completed: false, localUtc.AddMinutes(-1)));
        var comic = await context.AddKomgaComicAsync(currentPage: 4, readProgressLastModified: localUtc);

        await context.Sync.SyncAllComicsAsync();

        // Local is newer: pushed to Komga, not overwritten by the older Komga progress
        Assert.Equal((5, false), ParseProgress(Assert.Single(context.ReadProgressRequests)));
        Assert.Equal(4, (await context.Host.Database.GetComicAsync(comic.Id))!.CurrentPage);
    }

    [Fact]
    public async Task SameTime_IsInSync()
    {
        await using var context = await Context.CreateAsync();
        var modified = DateTime.UtcNow.AddHours(-1);
        context.BookJson = KomgaJson.Book(BookId, KomgaJson.ReadProgress(page: 4, completed: false, modified));
        var comic = await context.AddKomgaComicAsync(currentPage: 3, readProgressLastModified: modified.AddSeconds(1));

        await context.Sync.SyncComicReadProgressAsync(comic);

        Assert.Equal(RemoteSyncState.InSync, comic.SyncState);
        Assert.Empty(context.ReadProgressRequests);
    }

    [Fact]
    public async Task NoProgressOnKomga_PushesTheLocalProgress()
    {
        await using var context = await Context.CreateAsync();
        var comic = await context.AddKomgaComicAsync(currentPage: 19, readProgressLastModified: DateTime.UtcNow, isCompleted: true);

        await context.Sync.SyncComicReadProgressAsync(comic);

        Assert.Equal(RemoteSyncState.Synced, comic.SyncState);
        Assert.Equal((20, true), ParseProgress(Assert.Single(context.ReadProgressRequests)));
    }

    [Fact]
    public async Task PushFails_KeepsThePendingProgressForALaterRetry()
    {
        await using var context = await Context.CreateAsync();
        context.ReadProgressStatus = 500;
        var comic = await context.AddKomgaComicAsync(currentPage: 5, readProgressLastModified: DateTime.UtcNow);

        await context.Sync.PushProgressToKomgaAsync(comic);

        Assert.Equal(RemoteSyncState.Failed, comic.SyncState);
        var pending = await context.Host.Database.GetPendingReadProgressAsync(comic.Id);
        Assert.NotNull(pending);
        Assert.Equal(5, pending.Page);
        Assert.Equal(BookId, pending.BookId);

        // The server is back: the pending progress is pushed first during the next sync
        context.ReadProgressStatus = 204;
        context.BookJson = KomgaJson.Book(BookId, KomgaJson.ReadProgress(page: 6, completed: false, DateTime.UtcNow.AddDays(-1)));
        await context.Sync.SyncComicReadProgressAsync(comic);

        Assert.Null(await context.Host.Database.GetPendingReadProgressAsync(comic.Id));
        Assert.All(context.ReadProgressRequests, request => Assert.Equal((6, false), ParseProgress(request)));
    }

    [Fact]
    public async Task PushProgressToKomgaAsync_SendsTheCurrentPage()
    {
        await using var context = await Context.CreateAsync();
        var comic = await context.AddKomgaComicAsync(currentPage: 0, readProgressLastModified: DateTime.UtcNow);

        await context.Sync.PushProgressToKomgaAsync(comic);

        Assert.Equal(RemoteSyncState.Synced, comic.SyncState);
        Assert.Equal((1, false), ParseProgress(Assert.Single(context.ReadProgressRequests)));
        var authorization = Assert.Single(context.Server.Requests).Headers["Authorization"];
        Assert.StartsWith("Basic ", authorization);
    }

    [Fact]
    public async Task BookNotOnKomga_ChangesNothing()
    {
        await using var context = await Context.CreateAsync();
        context.BookJson = null;
        var comic = await context.AddKomgaComicAsync(currentPage: 4, readProgressLastModified: DateTime.UtcNow);

        await context.Sync.SyncComicReadProgressAsync(comic);

        Assert.Equal(4, comic.CurrentPage);
        Assert.Empty(context.ReadProgressRequests);
    }

    [Fact]
    public async Task UnknownServer_ReportsServerNotFound()
    {
        await using var context = await Context.CreateAsync(configureServer: false);
        var comic = await context.AddKomgaComicAsync(currentPage: 4, readProgressLastModified: DateTime.UtcNow);

        await context.Sync.SyncComicReadProgressAsync(comic);

        Assert.Equal(RemoteSyncState.ServerNotFound, comic.SyncState);
        Assert.Empty(context.Server.Requests);
    }

    [Fact]
    public async Task SyncDisabled_DoesNothing()
    {
        await using var context = await Context.CreateAsync(syncReadProgress: false);
        var comic = await context.AddKomgaComicAsync(currentPage: 4, readProgressLastModified: DateTime.UtcNow);

        await context.Sync.SyncComicReadProgressAsync(comic);
        await context.Sync.PushProgressToKomgaAsync(comic);
        await context.Sync.SyncAllComicsAsync();

        Assert.Equal(RemoteSyncState.None, comic.SyncState);
        Assert.Empty(context.Server.Requests);
    }

    [Fact]
    public async Task LocalComic_IsIgnored()
    {
        await using var context = await Context.CreateAsync();
        var comic = new Comic { Title = "Local", FilePath = "/comics/local.cbz", PageCount = 10, Source = ComicSource.Local, CurrentPage = 3 };
        await context.Host.Database.SaveComicAsync(comic);

        await context.Sync.SyncComicReadProgressAsync(comic);
        await context.Sync.PushProgressToKomgaAsync(comic);

        Assert.Equal(RemoteSyncState.None, comic.SyncState);
        Assert.Empty(context.Server.Requests);
    }

    [Fact]
    public async Task SyncAllComicsAsync_UpdatesTheLibraryFromKomga()
    {
        await using var context = await Context.CreateAsync();
        context.BookJson = KomgaJson.Book(BookId, KomgaJson.ReadProgress(page: 20, completed: true, DateTime.UtcNow));
        var comic = await context.AddKomgaComicAsync(currentPage: 1, readProgressLastModified: DateTime.UtcNow.AddDays(-3));

        await context.Sync.SyncAllComicsAsync();

        var stored = await context.Host.Database.GetComicAsync(comic.Id);
        Assert.NotNull(stored);
        Assert.Equal(19, stored.CurrentPage);
        Assert.True(stored.IsCompleted);
    }

    [Fact]
    public async Task SyncAllComicsAsync_StopsForAServerWhichFails()
    {
        await using var context = await Context.CreateAsync();
        context.BookStatus = 500;
        var first = await context.AddKomgaComicAsync(currentPage: 1, readProgressLastModified: DateTime.UtcNow);
        await context.AddKomgaComicAsync(currentPage: 2, readProgressLastModified: DateTime.UtcNow, fileName: "second.cbz");
        await context.AddKomgaComicAsync(currentPage: 3, readProgressLastModified: DateTime.UtcNow, fileName: "third.cbz");

        await context.Sync.SyncAllComicsAsync();

        Assert.Single(context.Server.Requests, request => request.Method == "GET");
        Assert.NotNull(await context.Host.Database.GetComicAsync(first.Id));
    }

    private static readonly DateTime BookFileLastModified = new(2024, 5, 17, 11, 0, 0, DateTimeKind.Utc);

    private static string BookWithoutHash(string? readProgress = null)
    {
        return KomgaJson.Book(BookId, readProgress).Replace("\"fileHash\": \"abc123\"", "\"fileHash\": \"\"", StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReplacedFile_ByHash_IsFlagged_AndTheProgressIsNotSynced()
    {
        await using var context = await Context.CreateAsync();
        // Komga reset the progress of the new file
        context.BookJson = KomgaJson.Book(BookId);
        var comic = await context.AddKomgaComicAsync(currentPage: 9, readProgressLastModified: DateTime.UtcNow.AddMinutes(-5),
            configure: c => c.RemoteFileHash = "old-hash");

        await context.Sync.SyncComicReadProgressAsync(comic);
        await context.Sync.PushProgressToKomgaAsync(comic);

        Assert.True(comic.RemoteFileReplaced);
        Assert.Empty(context.ReadProgressRequests);
        var stored = await context.Host.Database.GetComicAsync(comic.Id);
        Assert.True(stored!.RemoteFileReplaced);
        Assert.Equal("old-hash", stored.RemoteFileHash);
        Assert.Equal(9, stored.CurrentPage);
    }

    [Fact]
    public async Task SameHash_SyncsTheProgress_AndStoresTheFileState()
    {
        await using var context = await Context.CreateAsync();
        var comic = await context.AddKomgaComicAsync(currentPage: 9, readProgressLastModified: DateTime.UtcNow.AddMinutes(-5),
            configure: c => c.RemoteFileHash = "abc123");

        await context.Sync.SyncComicReadProgressAsync(comic);

        Assert.False(comic.RemoteFileReplaced);
        Assert.Single(context.ReadProgressRequests);
        var stored = await context.Host.Database.GetComicAsync(comic.Id);
        Assert.Equal(15105, stored!.RemoteFileSize);
        Assert.Equal(BookFileLastModified, DateTime.SpecifyKind(stored.RemoteFileLastModified!.Value, DateTimeKind.Utc));
    }

    [Fact]
    public async Task NoHashStored_TakesTheHashFromKomga()
    {
        await using var context = await Context.CreateAsync();
        var comic = await context.AddKomgaComicAsync(currentPage: 0, readProgressLastModified: null);

        await context.Sync.SyncComicReadProgressAsync(comic);

        Assert.False(comic.RemoteFileReplaced);
        Assert.Equal("abc123", (await context.Host.Database.GetComicAsync(comic.Id))!.RemoteFileHash);
    }

    [Theory]
    [InlineData(15105L, 0, false)]
    [InlineData(20000L, 0, true)]
    [InlineData(15105L, 60, true)]
    public async Task NoHashOnKomga_ComparesSizeAndFileTime(long downloadedSize, int downloadedSecondsEarlier, bool replaced)
    {
        await using var context = await Context.CreateAsync();
        context.BookJson = BookWithoutHash();
        var comic = await context.AddKomgaComicAsync(currentPage: 3, readProgressLastModified: DateTime.UtcNow.AddMinutes(-5),
            configure: c =>
            {
                c.RemoteFileHash = "abc123";
                c.RemoteFileSize = downloadedSize;
                c.RemoteFileLastModified = BookFileLastModified.AddSeconds(-downloadedSecondsEarlier);
            });

        await context.SyncFromDatabaseAsync(comic);

        var stored = await context.Host.Database.GetComicAsync(comic.Id);
        Assert.Equal(replaced, stored!.RemoteFileReplaced);
        Assert.Equal(replaced ? 0 : 1, context.ReadProgressRequests.Count());
    }

    [Fact]
    public async Task ReplacedFileRestored_ClearsTheFlag()
    {
        await using var context = await Context.CreateAsync();
        var comic = await context.AddKomgaComicAsync(currentPage: 3, readProgressLastModified: DateTime.UtcNow.AddMinutes(-5),
            configure: c =>
            {
                c.RemoteFileHash = "abc123";
                c.RemoteFileReplaced = true;
            });

        await context.Sync.SyncComicReadProgressAsync(comic);

        Assert.False((await context.Host.Database.GetComicAsync(comic.Id))!.RemoteFileReplaced);
        Assert.Single(context.ReadProgressRequests);
    }

    [Fact]
    public async Task SyncAllComicsAsync_ListsTheBooksBySeries_InsteadOfOneRequestPerComic()
    {
        await using var context = await Context.CreateAsync();
        context.BookJson = KomgaJson.Book(BookId, KomgaJson.ReadProgress(page: 20, completed: true, DateTime.UtcNow));
        var comic = await context.AddKomgaComicAsync(currentPage: 1, readProgressLastModified: DateTime.UtcNow.AddDays(-3),
            configure: c => c.RemoteSeriesId = "0SER1");

        await context.Sync.SyncAllComicsAsync();

        var stored = await context.Host.Database.GetComicAsync(comic.Id);
        Assert.Equal(19, stored!.CurrentPage);
        var request = Assert.Single(context.Server.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal("/api/v1/books/list", request.PathAndQuery.Split('?')[0]);
        using var body = JsonDocument.Parse(request.Body);
        var seriesCondition = body.RootElement.GetProperty("condition").GetProperty("anyOf")[0].GetProperty("seriesId");
        Assert.Equal("0SER1", seriesCondition.GetProperty("value").GetString());
    }

    [Fact]
    public async Task SyncAllComicsAsync_BookNotInTheList_IsRequestedOnItsOwn()
    {
        await using var context = await Context.CreateAsync();
        context.ListBooks = false;
        context.BookJson = KomgaJson.Book(BookId, KomgaJson.ReadProgress(page: 20, completed: true, DateTime.UtcNow));
        var comic = await context.AddKomgaComicAsync(currentPage: 1, readProgressLastModified: DateTime.UtcNow.AddDays(-3),
            configure: c => c.RemoteSeriesId = "0SER1");

        await context.Sync.SyncAllComicsAsync();

        Assert.Equal(19, (await context.Host.Database.GetComicAsync(comic.Id))!.CurrentPage);
        Assert.Equal(new[] { "POST", "GET" }, context.Server.Requests.Select(request => request.Method));
    }

    [Fact]
    public async Task SyncAllComicsAsync_OldKomga_RequestsEachBook()
    {
        await using var context = await Context.CreateAsync();
        context.ListStatus = 404;
        context.BookJson = KomgaJson.Book(BookId, KomgaJson.ReadProgress(page: 20, completed: true, DateTime.UtcNow));
        var comic = await context.AddKomgaComicAsync(currentPage: 1, readProgressLastModified: DateTime.UtcNow.AddDays(-3),
            configure: c => c.RemoteSeriesId = "0SER1");

        await context.Sync.SyncAllComicsAsync();

        Assert.Equal(19, (await context.Host.Database.GetComicAsync(comic.Id))!.CurrentPage);
        Assert.Equal(new[] { "POST", "GET" }, context.Server.Requests.Select(request => request.Method));
    }

    private static Task QueueProgressAsync(Context context, Comic comic, int page)
    {
        return context.Host.Database.SavePendingReadProgressAsync(comic.Id, BookId, ServerId, page, false, DateTime.UtcNow);
    }

    [Fact]
    public async Task FlushPendingReadProgressAsync_SendsTheQueue_AndSkipsTheOpenComic()
    {
        await using var context = await Context.CreateAsync();
        var queued = await context.AddKomgaComicAsync(currentPage: 4, readProgressLastModified: DateTime.UtcNow);
        var open = await context.AddKomgaComicAsync(currentPage: 9, readProgressLastModified: DateTime.UtcNow, fileName: "second.cbz");
        await QueueProgressAsync(context, queued, 4);
        await QueueProgressAsync(context, open, 9);
        context.Sync.ReaderComicId = open.Id;

        var pushed = await context.Sync.FlushPendingReadProgressAsync();

        Assert.Equal(1, pushed);
        // Only the queued page is sent: nothing is listed or requested
        var request = Assert.Single(context.Server.Requests);
        Assert.Equal((5, false), ParseProgress(request));
        Assert.Null(await context.Host.Database.GetPendingReadProgressAsync(queued.Id));
        Assert.NotNull(await context.Host.Database.GetPendingReadProgressAsync(open.Id));
    }

    [Fact]
    public async Task FlushPendingReadProgressAsync_NothingQueued_MakesNoRequest()
    {
        await using var context = await Context.CreateAsync();
        await context.AddKomgaComicAsync(currentPage: 4, readProgressLastModified: DateTime.UtcNow);

        Assert.Equal(0, await context.Sync.FlushPendingReadProgressAsync());
        Assert.Empty(context.Server.Requests);
    }

    [Fact]
    public async Task FlushPendingReadProgressAsync_ServerFails_StopsAndKeepsTheQueue()
    {
        await using var context = await Context.CreateAsync();
        context.ReadProgressStatus = 500;
        var first = await context.AddKomgaComicAsync(currentPage: 1, readProgressLastModified: DateTime.UtcNow);
        var second = await context.AddKomgaComicAsync(currentPage: 2, readProgressLastModified: DateTime.UtcNow, fileName: "second.cbz");
        await QueueProgressAsync(context, first, 1);
        await QueueProgressAsync(context, second, 2);

        Assert.Equal(0, await context.Sync.FlushPendingReadProgressAsync());

        Assert.Single(context.ReadProgressRequests);
        Assert.NotNull(await context.Host.Database.GetPendingReadProgressAsync(first.Id));
        Assert.NotNull(await context.Host.Database.GetPendingReadProgressAsync(second.Id));
    }

    [Fact]
    public async Task SyncAfterReconnectAsync_SendsTheQueueFirst_ThenListsTheBooks()
    {
        await using var context = await Context.CreateAsync();
        var modified = DateTime.UtcNow.AddMinutes(-10);
        context.BookJson = KomgaJson.Book(BookId, KomgaJson.ReadProgress(page: 7, completed: false, modified));
        var comic = await context.AddKomgaComicAsync(currentPage: 6, readProgressLastModified: modified,
            configure: c => c.RemoteSeriesId = "0SER1");
        await QueueProgressAsync(context, comic, 6);

        await context.Sync.SyncAfterReconnectAsync();

        Assert.Equal(new[] { "PATCH", "POST" }, context.Server.Requests.Select(request => request.Method));
        Assert.Equal((7, false), ParseProgress(context.ReadProgressRequests.Single()));
        Assert.Null(await context.Host.Database.GetPendingReadProgressAsync(comic.Id));
    }

    [Fact]
    public async Task SyncAfterReconnectAsync_RightAfterAFullSync_OnlySendsTheQueue()
    {
        await using var context = await Context.CreateAsync();
        var modified = DateTime.UtcNow.AddMinutes(-10);
        context.BookJson = KomgaJson.Book(BookId, KomgaJson.ReadProgress(page: 2, completed: false, modified));
        var comic = await context.AddKomgaComicAsync(currentPage: 1, readProgressLastModified: modified,
            configure: c => c.RemoteSeriesId = "0SER1");
        await context.Sync.SyncAllComicsAsync();
        await QueueProgressAsync(context, comic, 6);

        await context.Sync.SyncAfterReconnectAsync();

        Assert.Equal(new[] { "POST", "PATCH" }, context.Server.Requests.Select(request => request.Method));
        Assert.Equal((7, false), ParseProgress(context.ReadProgressRequests.Single()));
    }

    #region StripWolf Server: batched reading progress

    private const string BatchCapabilities = """
        {"server":"StripWolf","version":"0.1.0","api":1,"features":["sync","readProgressBatch","pairing"],
         "limits":{"syncDefaultLimit":500,"syncMaxLimit":5000,"thumbnailBatchMaxItems":100,"readProgressBatchMaxItems":1000,"thumbnailUploadMaxBytes":5242880}}
        """;

    /// <summary>
    /// A read progress batch answer: one result per item with the given status, "current" as the item asked for
    /// </summary>
    private static LoopbackResponse BatchAnswer(LoopbackRequest request, Func<JsonElement, string> status, Func<JsonElement, string?>? current = null)
    {
        using var document = JsonDocument.Parse(request.Body);
        var results = document.RootElement.GetProperty("items").EnumerateArray().Select(item =>
        {
            var bookId = item.GetProperty("bookId").GetString();
            var currentJson = current?.Invoke(item) ?? "null";
            return $$"""{"bookId":"{{bookId}}","status":"{{status(item)}}","current":{{currentJson}}}""";
        });
        return LoopbackResponse.Json("{\"results\":[" + string.Join(",", results) + "]}");
    }

    private static List<JsonElement> BatchItems(LoopbackRequest request)
    {
        return JsonDocument.Parse(request.Body).RootElement.GetProperty("items").EnumerateArray().ToList();
    }

    private static async Task<List<Comic>> AddQueuedComicsAsync(Context context, int count, int firstIndex = 0)
    {
        var comics = new List<Comic>();
        for (var index = firstIndex; index < firstIndex + count; index++)
        {
            var bookId = $"0BOOK{index + 10}";
            var comic = await context.AddKomgaComicAsync(currentPage: index + 1, readProgressLastModified: DateTime.UtcNow, fileName: $"book{index}.cbz",
                configure: c => c.RemoteBookId = bookId);
            await context.Host.Database.SavePendingReadProgressAsync(comic.Id, bookId, ServerId, index + 1, false,
                new DateTime(2026, 12, 10, 8, 15, index, DateTimeKind.Utc));
            comics.Add(comic);
        }
        return comics;
    }

    [Fact]
    public async Task StripWolfServer_SendsTheWholeQueueInOneBatch()
    {
        await using var context = await Context.CreateAsync();
        await context.UseStripWolfServerAsync(BatchCapabilities);
        var comics = await AddQueuedComicsAsync(context, 3);
        var completed = await context.AddKomgaComicAsync(currentPage: 19, readProgressLastModified: DateTime.UtcNow, isCompleted: true, fileName: "done.cbz",
            configure: c => c.RemoteBookId = "0DONE");
        await context.Host.Database.SavePendingReadProgressAsync(completed.Id, "0DONE", ServerId, 19, true, new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc));

        var pushed = await context.Sync.FlushPendingReadProgressAsync();

        Assert.Equal(4, pushed);
        Assert.Empty(context.ReadProgressRequests);
        var batch = Assert.Single(context.BatchRequests);
        var items = BatchItems(batch);
        Assert.Equal(4, items.Count);
        // 0-based locally, 1-based on the server; exactly one of page / completed, with the time of the change
        var first = items.Single(item => item.GetProperty("bookId").GetString() == "0BOOK10");
        Assert.Equal(2, first.GetProperty("page").GetInt32());
        Assert.False(first.TryGetProperty("completed", out _));
        Assert.False(first.GetProperty("deleted").GetBoolean());
        Assert.Equal(new DateTime(2026, 12, 10, 8, 15, 0, DateTimeKind.Utc), first.GetProperty("timestamp").GetDateTime().ToUniversalTime());
        var done = items.Single(item => item.GetProperty("bookId").GetString() == "0DONE");
        Assert.True(done.GetProperty("completed").GetBoolean());
        Assert.False(done.TryGetProperty("page", out _));
        Assert.Empty(await context.Host.Database.GetAllPendingReadProgressAsync());
        Assert.Single(context.CapabilitiesRequests);
    }

    [Fact]
    public async Task StripWolfServer_StaleResult_TakesOverTheNewerServerProgress()
    {
        await using var context = await Context.CreateAsync();
        await context.UseStripWolfServerAsync(BatchCapabilities);
        var comic = (await AddQueuedComicsAsync(context, 1)).Single();
        var serverTime = new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);
        context.BatchResponder = request => BatchAnswer(request, _ => "stale",
            _ => $$"""{"page":15,"completed":false,"readDate":"2026-12-10T10:00:00Z","created":"2026-12-09T19:02:11Z","lastModified":"2026-12-10T10:00:00Z","deviceId":"phone","deviceName":"Phone"}""");

        Assert.Equal(0, await context.Sync.FlushPendingReadProgressAsync());

        Assert.Null(await context.Host.Database.GetPendingReadProgressAsync(comic.Id));
        var stored = await context.Host.Database.GetComicAsync(comic.Id);
        Assert.Equal(14, stored!.CurrentPage);
        Assert.False(stored.IsCompleted);
        Assert.Equal(serverTime, DateTime.SpecifyKind(stored.ReadProgressLastModified!.Value, DateTimeKind.Utc));
        Assert.Empty(context.ReadProgressRequests);
    }

    [Fact]
    public async Task StripWolfServer_StaleResultWithoutProgress_MarksTheComicUnread()
    {
        await using var context = await Context.CreateAsync();
        await context.UseStripWolfServerAsync(BatchCapabilities);
        var comic = (await AddQueuedComicsAsync(context, 1)).Single();
        context.BatchResponder = request => BatchAnswer(request, _ => "stale");

        await context.Sync.FlushPendingReadProgressAsync();

        Assert.Null(await context.Host.Database.GetPendingReadProgressAsync(comic.Id));
        var stored = await context.Host.Database.GetComicAsync(comic.Id);
        Assert.Equal(0, stored!.CurrentPage);
        Assert.False(stored.IsCompleted);
    }

    [Theory]
    [InlineData("notFound")]
    [InlineData("invalid")]
    public async Task StripWolfServer_RefusedItem_LeavesTheQueue_WithoutRetrying(string status)
    {
        await using var context = await Context.CreateAsync();
        await context.UseStripWolfServerAsync(BatchCapabilities);
        var comics = await AddQueuedComicsAsync(context, 2);
        context.BatchResponder = request => BatchAnswer(request, item => item.GetProperty("bookId").GetString() == "0BOOK10" ? status : "applied");

        Assert.Equal(1, await context.Sync.FlushPendingReadProgressAsync());
        Assert.Empty(await context.Host.Database.GetAllPendingReadProgressAsync());

        // Nothing left to send: no second batch, no per comic request
        Assert.Equal(0, await context.Sync.FlushPendingReadProgressAsync());
        Assert.Single(context.BatchRequests);
        Assert.Empty(context.ReadProgressRequests);
        var refused = await context.Host.Database.GetComicAsync(comics[0].Id);
        Assert.Equal(1, refused!.CurrentPage);
    }

    [Theory]
    [InlineData(500, "")]
    [InlineData(400, "{\"status\":400}")]
    [InlineData(200, "not json")]
    [InlineData(200, "{\"results\":[]}")]
    public async Task StripWolfServer_FailedBatch_FallsBackToOneRequestPerComic(int statusCode, string body)
    {
        await using var context = await Context.CreateAsync();
        await context.UseStripWolfServerAsync(BatchCapabilities);
        await AddQueuedComicsAsync(context, 3);
        context.BatchResponder = _ => new LoopbackResponse(statusCode, body);

        Assert.Equal(3, await context.Sync.FlushPendingReadProgressAsync());

        Assert.Single(context.BatchRequests);
        Assert.Equal(3, context.ReadProgressRequests.Count());
        Assert.Empty(await context.Host.Database.GetAllPendingReadProgressAsync());
    }

    [Fact]
    public async Task StripWolfServer_WrongBookOrder_FallsBackToOneRequestPerComic()
    {
        await using var context = await Context.CreateAsync();
        await context.UseStripWolfServerAsync(BatchCapabilities);
        await AddQueuedComicsAsync(context, 2);
        context.BatchResponder = _ => LoopbackResponse.Json("""
            {"results":[{"bookId":"0BOOK11","status":"applied","current":null},{"bookId":"0BOOK10","status":"applied","current":null}]}
            """);

        Assert.Equal(2, await context.Sync.FlushPendingReadProgressAsync());
        Assert.Equal(2, context.ReadProgressRequests.Count());
    }

    [Fact]
    public async Task StripWolfServer_LargeQueue_IsSentInChunksOfTheServerLimit()
    {
        await using var context = await Context.CreateAsync();
        await context.UseStripWolfServerAsync(BatchCapabilities.Replace("\"readProgressBatchMaxItems\":1000", "\"readProgressBatchMaxItems\":2", StringComparison.Ordinal));
        await AddQueuedComicsAsync(context, 5);

        Assert.Equal(5, await context.Sync.FlushPendingReadProgressAsync());

        Assert.Equal(new[] { 2, 2, 1 }, context.BatchRequests.Select(request => BatchItems(request).Count));
        Assert.Empty(await context.Host.Database.GetAllPendingReadProgressAsync());
    }

    [Fact]
    public async Task StripWolfServer_SecondChunkFails_OnlyTheRestIsSentPerComic()
    {
        await using var context = await Context.CreateAsync();
        await context.UseStripWolfServerAsync(BatchCapabilities.Replace("\"readProgressBatchMaxItems\":1000", "\"readProgressBatchMaxItems\":2", StringComparison.Ordinal));
        await AddQueuedComicsAsync(context, 4);
        var batches = 0;
        context.BatchResponder = request => Interlocked.Increment(ref batches) == 1 ? BatchAnswer(request, _ => "applied") : LoopbackResponse.Status(503);

        Assert.Equal(4, await context.Sync.FlushPendingReadProgressAsync());

        Assert.Equal(2, context.BatchRequests.Count());
        Assert.Equal(2, context.ReadProgressRequests.Count());
    }

    [Fact]
    public async Task StripWolfServer_ChangeQueuedDuringTheBatch_StaysQueued()
    {
        await using var context = await Context.CreateAsync();
        await context.UseStripWolfServerAsync(BatchCapabilities);
        var comic = (await AddQueuedComicsAsync(context, 1)).Single();
        context.BatchResponder = request =>
        {
            // The reader turns a page while the batch is on its way
            context.Host.Database.SavePendingReadProgressAsync(comic.Id, "0BOOK10", ServerId, 7, false, DateTime.UtcNow).GetAwaiter().GetResult();
            return BatchAnswer(request, _ => "applied");
        };

        await context.Sync.FlushPendingReadProgressAsync();

        var pending = await context.Host.Database.GetPendingReadProgressAsync(comic.Id);
        Assert.NotNull(pending);
        Assert.Equal(7, pending.Page);
    }

    [Fact]
    public async Task StripWolfServerWithoutTheFeature_SendsOneRequestPerComic()
    {
        await using var context = await Context.CreateAsync();
        await context.UseStripWolfServerAsync("""{"server":"StripWolf","version":"0.0.9","api":1,"features":["sync"],"limits":{}}""");
        await AddQueuedComicsAsync(context, 2);

        Assert.Equal(2, await context.Sync.FlushPendingReadProgressAsync());

        Assert.Empty(context.BatchRequests);
        Assert.Equal(2, context.ReadProgressRequests.Count());
    }

    [Fact]
    public async Task Komga_SendsOneRequestPerComic_AndIsNeverAskedForCapabilities()
    {
        await using var context = await Context.CreateAsync();
        await AddQueuedComicsAsync(context, 2);

        Assert.Equal(2, await context.Sync.FlushPendingReadProgressAsync());
        await AddQueuedComicsAsync(context, 1, firstIndex: 2);
        Assert.Equal(1, await context.Sync.FlushPendingReadProgressAsync());

        Assert.Empty(context.BatchRequests);
        Assert.Equal(3, context.ReadProgressRequests.Count());
        // The server is stored as Komga (here: no type yet, which is used as Komga): no StripWolf request at all
        Assert.Empty(context.CapabilitiesRequests);
    }

    #endregion

    private static LoopbackResponse SyncAnswer(long cursor, string books = "", string readProgress = "", string deletedReadProgress = "", bool hasMore = false, bool resync = false)
    {
        return LoopbackResponse.Json($$"""
            {"cursor":{{cursor}},"hasMore":{{(hasMore ? "true" : "false")}},"resync":{{(resync ? "true" : "false")}},"full":false,"continuation":null,
             "series":[],"books":[{{books}}],"readProgress":[{{readProgress}}],"readLists":[],"collections":[],
             "deleted":{"series":[],"books":[],"readProgress":[{{deletedReadProgress}}],"readLists":[],"collections":[]} }
            """);
    }

    /// <summary>
    /// A book as the StripWolf Server sends it: its <c>number</c> is a whole number (Komga's test book has 1.5)
    /// </summary>
    private static string StripWolfBook(string id, string? readProgress = null) => KomgaJson.Book(id, readProgress).Replace("\"number\": 1.5", "\"number\": 1", StringComparison.Ordinal);

    private static string QueryValue(LoopbackRequest request, string name)
    {
        var query = request.PathAndQuery.Split('?', 2) is [_, var q] ? q : string.Empty;
        return query.Split('&').Select(part => part.Split('=', 2)).Where(part => part[0] == name).Select(part => Uri.UnescapeDataString(part[1])).SingleOrDefault() ?? string.Empty;
    }

    private const string SyncCapabilities = BatchCapabilities;

    [Fact]
    public async Task StripWolfServer_FirstSync_TakesTheCursor_ThenListsTheDownloadedBooks()
    {
        await using var context = await Context.CreateAsync();
        await context.UseStripWolfServerAsync(SyncCapabilities);
        context.BookJson = KomgaJson.Book(BookId, KomgaJson.ReadProgress(page: 20, completed: true, DateTime.UtcNow));
        var comic = await context.AddKomgaComicAsync(currentPage: 1, readProgressLastModified: DateTime.UtcNow.AddDays(-3),
            configure: c => c.RemoteSeriesId = "0SER1");

        await context.Sync.SyncAllComicsAsync();

        Assert.Equal(19, (await context.Host.Database.GetComicAsync(comic.Id))!.CurrentPage);
        // Only the cursor of a full pass is taken (one entity), the catalogue itself is not read
        var syncRequest = Assert.Single(context.SyncRequests);
        Assert.Equal("1", QueryValue(syncRequest, "limit"));
        Assert.Equal(string.Empty, QueryValue(syncRequest, "since"));
        Assert.Single(context.ListRequests);
        var state = await context.Host.Database.GetStripWolfSyncStateAsync(ServerId);
        Assert.Equal(100, state!.Cursor);
    }

    [Fact]
    public async Task StripWolfServer_WithCursor_ReadsOnlyTheChanges()
    {
        await using var context = await Context.CreateAsync();
        await context.UseStripWolfServerAsync(SyncCapabilities);
        var comic = await context.AddKomgaComicAsync(currentPage: 1, readProgressLastModified: DateTime.UtcNow.AddDays(-3),
            configure: c => c.RemoteSeriesId = "0SER1");
        await SaveCursorAsync(context, 100);
        context.SyncResponder = _ => SyncAnswer(120,
            readProgress: $$"""{"bookId":"{{BookId}}","progress":{{KomgaJson.ReadProgress(page: 15, completed: false, DateTime.UtcNow)}}}""");

        await context.Sync.SyncAllComicsAsync();

        Assert.Equal(14, (await context.Host.Database.GetComicAsync(comic.Id))!.CurrentPage);
        var syncRequest = Assert.Single(context.SyncRequests);
        Assert.Equal("100", QueryValue(syncRequest, "since"));
        Assert.Empty(context.ListRequests);
        Assert.DoesNotContain(context.RequestsWithoutDetection, request => request.PathAndQuery.Contains("/books/" + BookId, StringComparison.Ordinal));
        Assert.Equal(120, (await context.Host.Database.GetStripWolfSyncStateAsync(ServerId))!.Cursor);
    }

    [Fact]
    public async Task StripWolfServer_ChangedBook_IsComparedWithItsFile()
    {
        await using var context = await Context.CreateAsync();
        await context.UseStripWolfServerAsync(SyncCapabilities);
        var comic = await context.AddKomgaComicAsync(currentPage: 1, readProgressLastModified: DateTime.UtcNow.AddDays(-3));
        await SaveCursorAsync(context, 100);
        context.SyncResponder = _ => SyncAnswer(130, books: StripWolfBook(BookId, KomgaJson.ReadProgress(page: 20, completed: true, DateTime.UtcNow)));

        await context.Sync.SyncAllComicsAsync();

        var stored = await context.Host.Database.GetComicAsync(comic.Id);
        Assert.Equal(19, stored!.CurrentPage);
        Assert.True(stored.IsCompleted);
        Assert.Empty(context.ListRequests);
    }

    [Fact]
    public async Task StripWolfServer_NoChangeOfADownloadedComic_OnlyMovesTheCursor()
    {
        await using var context = await Context.CreateAsync();
        await context.UseStripWolfServerAsync(SyncCapabilities);
        var comic = await context.AddKomgaComicAsync(currentPage: 3, readProgressLastModified: DateTime.UtcNow.AddDays(-3));
        await SaveCursorAsync(context, 100);
        context.SyncResponder = _ => SyncAnswer(140,
            readProgress: $$"""{"bookId":"0OTHER","progress":{{KomgaJson.ReadProgress(page: 15, completed: false, DateTime.UtcNow)}}}""");

        await context.Sync.SyncAllComicsAsync();

        Assert.Equal(3, (await context.Host.Database.GetComicAsync(comic.Id))!.CurrentPage);
        Assert.Single(context.SyncRequests);
        Assert.Empty(context.RequestsWithoutDetection.Except(context.SyncRequests));
        Assert.Equal(140, (await context.Host.Database.GetStripWolfSyncStateAsync(ServerId))!.Cursor);
    }

    [Fact]
    public async Task StripWolfServer_MorePages_AreReadAtOnce_TheLaterStateWins()
    {
        await using var context = await Context.CreateAsync();
        await context.UseStripWolfServerAsync(SyncCapabilities);
        var comic = await context.AddKomgaComicAsync(currentPage: 1, readProgressLastModified: DateTime.UtcNow.AddDays(-3));
        await SaveCursorAsync(context, 100);
        context.SyncResponder = request => QueryValue(request, "since") == "100"
            ? SyncAnswer(110, readProgress: $$"""{"bookId":"{{BookId}}","progress":{{KomgaJson.ReadProgress(page: 5, completed: false, DateTime.UtcNow.AddMinutes(-1))}}}""", hasMore: true)
            : SyncAnswer(150, readProgress: $$"""{"bookId":"{{BookId}}","progress":{{KomgaJson.ReadProgress(page: 9, completed: false, DateTime.UtcNow)}}}""");

        await context.Sync.SyncAllComicsAsync();

        Assert.Equal(8, (await context.Host.Database.GetComicAsync(comic.Id))!.CurrentPage);
        Assert.Equal(new[] { "100", "110" }, context.SyncRequests.Select(request => QueryValue(request, "since")));
        Assert.Equal(150, (await context.Host.Database.GetStripWolfSyncStateAsync(ServerId))!.Cursor);
    }

    [Fact]
    public async Task StripWolfServer_Resync_StartsOverWithTheListing()
    {
        await using var context = await Context.CreateAsync();
        await context.UseStripWolfServerAsync(SyncCapabilities);
        context.BookJson = KomgaJson.Book(BookId, KomgaJson.ReadProgress(page: 20, completed: true, DateTime.UtcNow));
        var comic = await context.AddKomgaComicAsync(currentPage: 1, readProgressLastModified: DateTime.UtcNow.AddDays(-3),
            configure: c => c.RemoteSeriesId = "0SER1");
        await SaveCursorAsync(context, 100);
        context.SyncResponder = request => QueryValue(request, "since") == "100" ? SyncAnswer(900, resync: true) : SyncAnswer(905);

        await context.Sync.SyncAllComicsAsync();

        Assert.Equal(19, (await context.Host.Database.GetComicAsync(comic.Id))!.CurrentPage);
        Assert.Single(context.ListRequests);
        Assert.Equal(905, (await context.Host.Database.GetStripWolfSyncStateAsync(ServerId))!.Cursor);
    }

    [Fact]
    public async Task StripWolfServer_RefusedCursor_StartsOverWithTheListing()
    {
        await using var context = await Context.CreateAsync();
        await context.UseStripWolfServerAsync(SyncCapabilities);
        await context.AddKomgaComicAsync(currentPage: 1, readProgressLastModified: DateTime.UtcNow.AddDays(-3), configure: c => c.RemoteSeriesId = "0SER1");
        await SaveCursorAsync(context, 100);
        context.SyncResponder = request => QueryValue(request, "since") == "100" ? LoopbackResponse.Status(400) : SyncAnswer(7);

        await context.Sync.SyncAllComicsAsync();

        Assert.Single(context.ListRequests);
        Assert.Equal(7, (await context.Host.Database.GetStripWolfSyncStateAsync(ServerId))!.Cursor);
    }

    [Fact]
    public async Task StripWolfServer_CursorOfAnotherAddress_IsNotUsed()
    {
        await using var context = await Context.CreateAsync();
        await context.UseStripWolfServerAsync(SyncCapabilities);
        await context.AddKomgaComicAsync(currentPage: 1, readProgressLastModified: DateTime.UtcNow.AddDays(-3), configure: c => c.RemoteSeriesId = "0SER1");
        await context.Host.Database.SaveStripWolfSyncStateAsync(ServerId, "https://elsewhere.example|reader|", 100);

        await context.Sync.SyncAllComicsAsync();

        Assert.Equal(string.Empty, QueryValue(Assert.Single(context.SyncRequests), "since"));
        Assert.Single(context.ListRequests);
    }

    [Fact]
    public async Task StripWolfServer_QueuedProgress_IsSentBeforeTheChangesAreRead()
    {
        await using var context = await Context.CreateAsync();
        await context.UseStripWolfServerAsync(SyncCapabilities);
        var comic = await context.AddKomgaComicAsync(currentPage: 6, readProgressLastModified: DateTime.UtcNow);
        await QueueProgressAsync(context, comic, 6);
        await SaveCursorAsync(context, 100);

        await context.Sync.SyncAllComicsAsync();

        Assert.Single(context.BatchRequests);
        Assert.Empty(await context.Host.Database.GetAllPendingReadProgressAsync());
        var methods = context.RequestsWithoutDetection.Select(request => request.Method).ToList();
        Assert.Equal(new[] { "PUT", "GET" }, methods);
    }

    [Fact]
    public async Task Komga_IsNeverAskedForTheChangeLog()
    {
        await using var context = await Context.CreateAsync();
        context.BookJson = KomgaJson.Book(BookId, KomgaJson.ReadProgress(page: 20, completed: true, DateTime.UtcNow));
        await context.AddKomgaComicAsync(currentPage: 1, readProgressLastModified: DateTime.UtcNow.AddDays(-3), configure: c => c.RemoteSeriesId = "0SER1");

        await context.Sync.SyncAllComicsAsync();
        await context.Sync.SyncAllComicsAsync(force: true);

        Assert.Empty(context.SyncRequests);
        Assert.Equal(2, context.ListRequests.Count());
        Assert.Null(await context.Host.Database.GetStripWolfSyncStateAsync(ServerId));
    }

    private static async Task SaveCursorAsync(Context context, long cursor)
    {
        var server = context.Host.Settings.LoadSettings().Servers.Single(s => s.Id == ServerId);
        await context.Host.Database.SaveStripWolfSyncStateAsync(ServerId, KomgaSyncService.GetSyncServerKey(server), cursor);
    }
}
