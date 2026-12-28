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

using System.Text.Json.Nodes;
using StripWolf.Core.Models;
using StripWolf.Core.Services;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>
/// The reader's own bookmarks: on this device alone, and synced with a StripWolf Server
/// </summary>
public sealed class PageBookmarkServiceTests
{
    private const int ServerId = 7;
    private const string BookId = "0BOOK1";

    /// <summary>A StripWolf Server with one user's bookmarks (pages 1-based), the newest change of a page wins</summary>
    private sealed class Context : IAsyncDisposable
    {
        private long _cursor = 100;
        private readonly List<string> _changedBooks = [];

        private Context(TestServiceHost host) => Host = host;

        public TestServiceHost Host { get; }
        public LoopbackHttpServer Server { get; private set; } = null!;
        public PageBookmarkService Service { get; private set; } = null!;
        public KomgaSyncService Sync { get; private set; } = null!;
        public bool Online { get; set; } = true;
        public bool HasFeature { get; set; } = true;
        public int PageCount { get; set; } = 20;

        /// <summary>By book and page; Note null: removed</summary>
        public Dictionary<(string BookId, int Page), (string? Note, DateTimeOffset Modified)> Stored { get; } = [];

        public IEnumerable<LoopbackRequest> BookmarkRequests => Server.Requests.Where(request => request.PathAndQuery.Contains("bookmarks", StringComparison.Ordinal));

        public static async Task<Context> CreateAsync(ServerType type = ServerType.StripWolf)
        {
            Context? context = null;
            // ReSharper disable once AccessToModifiedClosure
            var server = new LoopbackHttpServer(request => context!.Handle(request));
            var host = await TestServiceHost.CreateAsync(settings =>
            {
                settings.SyncReadProgress = true;
                settings.Servers.Add(new KomgaServer { Id = ServerId, Name = "Loopback", BaseUrl = server.BaseUrl, Username = "reader", Password = "secret", Type = type });
            });
            var service = new PageBookmarkService(host.Database, host.KomgaApiServiceFactory, host.Settings);
            context = new Context(host)
            {
                Server = server,
                Service = service,
                Sync = new KomgaSyncService(host.Library, host.KomgaApiServiceFactory, host.Settings, host.Database, service, new ReadingMarkService(host.Database, host.KomgaApiServiceFactory, host.Settings))
            };
            return context;
        }

        /// <summary>Another device changes a bookmark on the server</summary>
        public void ChangeOnServer(int page, string? note, DateTimeOffset? modified = null, string bookId = BookId)
        {
            Stored[(bookId, page)] = (note, modified ?? DateTimeOffset.UtcNow);
            _changedBooks.Add(bookId);
            _cursor++;
        }

        private JsonArray ListOf(string bookId) => new([.. Stored.Where(entry => entry.Key.BookId == bookId && entry.Value.Note is not null).OrderBy(entry => entry.Key.Page).Select(entry => Bookmark(entry.Key.Page, entry.Value))]);

        private static JsonNode? Bookmark(int page, (string? Note, DateTimeOffset Modified) stored) => stored.Note is null ? null : new JsonObject
        {
            ["page"] = page, ["note"] = stored.Note, ["created"] = stored.Modified, ["lastModified"] = stored.Modified
        };

        private LoopbackResponse Handle(LoopbackRequest request)
        {
            const string api = "/api/stripwolf/v1/";
            var path = request.PathAndQuery.Split('?')[0];
            if (!Online)
            {
                return LoopbackResponse.Status(503);
            }
            switch (request.Method, path)
            {
                case ("GET", api + "capabilities"):
                    return LoopbackResponse.Json($$"""{"server":"StripWolf","version":"0.1.0","api":1,"features":["sync"{{(HasFeature ? ",\"pageBookmarks\"" : "")}}],"limits":{} }""");
                case ("GET", api + "sync"):
                    var changed = request.PathAndQuery.Contains("since=", StringComparison.Ordinal) ? _changedBooks.Distinct().ToList() : [];
                    return LoopbackResponse.Json(new JsonObject
                    {
                        ["cursor"] = _cursor, ["hasMore"] = false, ["resync"] = false, ["full"] = false,
                        ["bookmarks"] = new JsonArray([.. changed.Select(book => new JsonObject { ["bookId"] = book, ["bookmarks"] = ListOf(book) })])
                    }.ToJsonString());
                case ("GET", api + "books/" + BookId + "/bookmarks"):
                    return LoopbackResponse.Json(ListOf(BookId).ToJsonString());
                case ("GET", api + "bookmarks"):
                    var books = string.Join(",", Stored.Keys.Select(key => key.BookId).Distinct().Where(book => ListOf(book).Count > 0)
                        .Select(book => $$"""{"book":{{KomgaJson.Book(book)}},"bookmarks":{{ListOf(book).ToJsonString()}}}"""));
                    return LoopbackResponse.Json($$"""{"content":[{{books}}],"last":true,"first":true,"number":0,"size":200,"totalPages":1,"totalElements":1,"empty":false}""");
                case ("PUT", api + "bookmarks"):
                    return LoopbackResponse.Json(new JsonObject { ["results"] = new JsonArray([.. JsonNode.Parse(request.Body)!["items"]!.AsArray().Select(Apply)]) }.ToJsonString());
                case ("POST", api + "books/list"):
                    return LoopbackResponse.Json("""{"content":[],"last":true,"first":true,"number":0,"size":200,"totalPages":0,"totalElements":0,"empty":true}""");
                default:
                    return LoopbackResponse.Status(404);
            }
        }

        private JsonNode? Apply(JsonNode? item)
        {
            var key = (item!["bookId"]!.GetValue<string>(), item["page"]!.GetValue<int>());
            var timestamp = item["timestamp"]!.GetValue<DateTimeOffset>();
            var status = key.Item2 > PageCount ? "invalid" : Stored.TryGetValue(key, out var known) && known.Modified > timestamp ? "stale" : "applied";
            if (status == "applied")
            {
                Stored[key] = (item["deleted"]?.GetValue<bool>() == true ? null : item["note"]?.GetValue<string>() ?? "", timestamp);
            }
            return new JsonObject { ["bookId"] = key.Item1, ["page"] = key.Item2, ["status"] = status, ["current"] = status == "invalid" ? null : Bookmark(key.Item2, Stored[key]) };
        }

        public async Task<Comic> AddComicAsync(bool fromServer = true)
        {
            var comic = new Comic { Title = "Wolf Strips 001", FilePath = Host.Temp.Combine("books", "book.cbz"), PageCount = 20, Format = ComicFormat.Cbz };
            if (fromServer)
            {
                (comic.Source, comic.RemoteBookId, comic.ServerId) = (ComicSource.Server, BookId, ServerId);
            }
            await Host.Database.SaveComicAsync(comic);
            return comic;
        }

        public async Task<string> PagesAsync(Comic comic) =>
            string.Join(", ", (await Service.GetAsync(comic.Id)).Select(bookmark => $"{bookmark.PageIndex}:{bookmark.Note}"));

        public async ValueTask DisposeAsync()
        {
            await Server.DisposeAsync();
            await Host.DisposeAsync();
        }
    }

    [Fact]
    public async Task WithoutServer_BookmarksStayOnTheDevice()
    {
        await using var context = await Context.CreateAsync();
        var comic = await context.AddComicAsync(fromServer: false);

        await context.Service.SetAsync(comic.Id, 7);
        await context.Service.SetAsync(comic.Id, 2, "  The harbor ");
        await context.Service.SetAsync(comic.Id, 4);
        await context.Service.SetAsync(comic.Id, 7, "The end");
        await context.Service.RemoveAsync(comic.Id, 4);
        await context.Service.SyncComicAsync(comic);
        await context.Service.SendAllAsync();

        Assert.Equal("2:The harbor, 7:The end", await context.PagesAsync(comic));
        Assert.Empty(context.Server.Requests);
        await context.Host.Database.DeleteComicAsync(comic);
        Assert.Empty(await context.Host.Database.GetPageBookmarksAsync(comic.Id));
    }

    [Fact]
    public async Task Komga_IsNeverAsked()
    {
        await using var context = await Context.CreateAsync(ServerType.Komga);
        var comic = await context.AddComicAsync();

        await context.Service.SetAsync(comic.Id, 3);
        await context.Service.SyncComicAsync(comic);
        await context.Service.SendAllAsync();

        Assert.Equal("3:", await context.PagesAsync(comic));
        Assert.Empty(context.Server.Requests);
    }

    [Fact]
    public async Task OlderServer_KeepsThemHere_AndTakesThemAfterItsUpdate()
    {
        await using var context = await Context.CreateAsync();
        context.HasFeature = false;
        var comic = await context.AddComicAsync();

        await context.Service.SetAsync(comic.Id, 3, "Here");
        await context.Service.SyncComicAsync(comic);
        Assert.Empty(context.BookmarkRequests);

        context.HasFeature = true;
        context.Host.KomgaApiServiceFactory.GetForServer(context.Host.Settings.LoadSettings().Servers.Single()).ForgetStripWolfCapabilities();
        await context.Service.SyncComicAsync(comic);
        Assert.Equal("Here", context.Stored[(BookId, 4)].Note);
    }

    [Fact]
    public async Task OpenComic_ExchangesBothSides()
    {
        await using var context = await Context.CreateAsync();
        var comic = await context.AddComicAsync();
        context.ChangeOnServer(12, "From the browser");
        await context.Service.SetAsync(comic.Id, 2, "From the app");
        var changed = new List<int>();
        context.Service.BookmarksChanged += (_, id) => changed.Add(id);

        await context.Service.SyncComicAsync(comic);

        Assert.Equal("2:From the app, 11:From the browser", await context.PagesAsync(comic));
        Assert.Equal("From the app", context.Stored[(BookId, 3)].Note);
        Assert.Equal([comic.Id], changed);

        // nothing changed: nothing is sent or told again
        await context.Service.SyncComicAsync(comic);
        Assert.Single(context.Server.Requests, request => request.Method == "PUT");
        Assert.Single(changed);

        // removed in the browser and in the app
        context.ChangeOnServer(12, null);
        await context.Service.RemoveAsync(comic.Id, 2);
        await context.Service.SyncComicAsync(comic);
        Assert.Empty(await context.Host.Database.GetPageBookmarksAsync(comic.Id));
        Assert.Null(context.Stored[(BookId, 3)].Note);
    }

    [Fact]
    public async Task Offline_ChangesAreSentLater_TheNewestWins()
    {
        await using var context = await Context.CreateAsync();
        var comic = await context.AddComicAsync();
        context.ChangeOnServer(3, "Old", DateTimeOffset.UtcNow.AddDays(-1));
        context.Online = false;
        await context.Service.SetAsync(comic.Id, 2, "Newer in the app");
        await context.Service.SetAsync(comic.Id, 5, "Older in the app");
        await context.Service.RemoveAsync(comic.Id, 6);
        await context.Service.SyncComicAsync(comic);
        Assert.Equal("2:Newer in the app, 5:Older in the app", await context.PagesAsync(comic));

        context.ChangeOnServer(6, "Newer on the server", DateTimeOffset.UtcNow.AddMinutes(1));
        context.ChangeOnServer(7, "Set again on the server", DateTimeOffset.UtcNow.AddMinutes(1));
        context.Online = true;
        await context.Service.SendAllAsync();

        Assert.Equal("2:Newer in the app, 5:Newer on the server, 6:Set again on the server", await context.PagesAsync(comic));
        Assert.Equal("Newer in the app", context.Stored[(BookId, 3)].Note);
        Assert.Empty(await context.Host.Database.GetPendingPageBookmarksAsync(ServerId));
    }

    [Fact]
    public async Task RefusedBookmark_StaysOnTheDevice()
    {
        await using var context = await Context.CreateAsync();
        context.PageCount = 10;
        var comic = await context.AddComicAsync();

        await context.Service.SetAsync(comic.Id, 15, "Only here");
        await context.Service.SyncComicAsync(comic);
        await context.Service.SyncComicAsync(comic);

        Assert.Equal("15:Only here", await context.PagesAsync(comic));
        Assert.Single(context.Server.Requests, request => request.Method == "PUT");
    }

    [Fact]
    public async Task ComicRemovedFromTheLibrary_ItsUnsentBookmarksAreStillSent()
    {
        await using var context = await Context.CreateAsync();
        var comic = await context.AddComicAsync();
        await context.Service.SetAsync(comic.Id, 2, "Sent before");
        await context.Service.SyncComicAsync(comic);
        await context.Service.SetAsync(comic.Id, 8, "Not sent");
        await context.Host.Database.DeleteComicAsync(comic);
        Assert.Single(await context.Host.Database.GetPageBookmarksAsync(comic.Id));

        await context.Service.SendAllAsync();

        Assert.Equal("Not sent", context.Stored[(BookId, 9)].Note);
        Assert.Equal("Sent before", context.Stored[(BookId, 3)].Note);
        Assert.Empty(await context.Host.Database.GetPageBookmarksAsync(comic.Id));
    }

    [Fact]
    public async Task FullSync_LoadsOnce_ThenFollowsTheChangeLog()
    {
        await using var context = await Context.CreateAsync();
        var comic = await context.AddComicAsync();
        context.ChangeOnServer(4, "Before the first sync");
        context.ChangeOnServer(1, "Another book", bookId: "0OTHER");
        await context.Host.Database.SaveStripWolfSyncStateAsync(ServerId, KomgaSyncService.GetSyncServerKey(context.Host.Settings.LoadSettings().Servers.Single()), 100);

        await context.Service.SetAsync(comic.Id, 9, "From the app");
        await context.Sync.SyncAllComicsAsync(force: true);

        Assert.Equal("3:Before the first sync, 9:From the app", await context.PagesAsync(comic));
        Assert.Equal("From the app", context.Stored[(BookId, 10)].Note);
        Assert.True((await context.Host.Database.GetComicAsync(comic.Id))!.ServerBookmarksLoaded);

        context.ChangeOnServer(4, null);
        context.ChangeOnServer(5, "Later");
        await context.Sync.SyncAllComicsAsync(force: true);

        Assert.Equal("4:Later, 9:From the app", await context.PagesAsync(comic));
        Assert.Single(context.Server.Requests, request => request.PathAndQuery.StartsWith("/api/stripwolf/v1/bookmarks?", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReplacedFile_IsLeftAlone()
    {
        await using var context = await Context.CreateAsync();
        var comic = await context.AddComicAsync();
        comic.RemoteFileReplaced = true;
        await context.Host.Database.SaveComicAsync(comic);

        await context.Service.SetAsync(comic.Id, 2, "Page of the old file");
        await context.Service.SyncComicAsync(comic);
        await context.Service.SendAllAsync();

        Assert.Equal("2:Page of the old file", await context.PagesAsync(comic));
        Assert.Empty(context.BookmarkRequests);
    }
}
