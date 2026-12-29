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
using StripWolf.Core.ViewModels;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>
/// "Want to read", series set aside and the reading history: on this device alone, and with a StripWolf Server
/// </summary>
public sealed class ReadingMarkServiceTests
{
    private const int ServerId = 7;

    /// <summary>A StripWolf Server with one user's marks and history</summary>
    private sealed class Context(TestServiceHost host, LoopbackHttpServer server) : IAsyncDisposable
    {
        public TestServiceHost Host { get; } = host;
        public LoopbackHttpServer Server { get; } = server;
        public ReadingMarkService Marks { get; } = new(host.Database, host.KomgaApiServiceFactory, host.Settings);
        public ReadingHistoryService History { get; } = new(host.Database, host.KomgaApiServiceFactory, host.Settings);
        public bool Online { get; set; } = true;
        public bool HasFeature { get; set; } = true;

        /// <summary>"mark id" and when it was set</summary>
        public Dictionary<string, DateTimeOffset> Stored { get; } = [];
        public List<string> HistoryEntries { get; } = [];

        public static async Task<Context> CreateAsync(ServerType type = ServerType.StripWolf, bool sync = true)
        {
            Context? context = null;
            // ReSharper disable once AccessToModifiedClosure
            var server = new LoopbackHttpServer(request => context!.Handle(request));
            var host = await TestServiceHost.CreateAsync(settings =>
            {
                settings.SyncReadProgress = sync;
                settings.Servers.Add(new KomgaServer { Id = ServerId, Name = "Loopback", BaseUrl = server.BaseUrl, Username = "reader", Password = "secret", Type = type });
                settings.ActiveServerId = ServerId;
            });
            return context = new Context(host, server);
        }

        private LoopbackResponse Handle(LoopbackRequest request)
        {
            const string api = "/api/stripwolf/v1/";
            var path = request.PathAndQuery.Split('?')[0];
            if (!Online)
            {
                return LoopbackResponse.Status(503);
            }

            lock (Stored)
            {
                switch (request.Method, path)
                {
                    case ("GET", api + "capabilities"):
                        return LoopbackResponse.Json($$"""{"server":"StripWolf","version":"0.1.0","api":1,"features":[{{(HasFeature ? "\"readingMarks\",\"readingHistory\"" : "")}}],"limits":{} }""");
                    case ("GET", api + "reading-marks"):
                        return LoopbackResponse.Json(new JsonArray([.. Stored.Select(mark => new JsonObject
                        {
                            ["mark"] = mark.Key.Split(' ')[0], [mark.Key.Contains(" S", StringComparison.Ordinal) ? "seriesId" : "bookId"] = mark.Key.Split(' ')[1], ["date"] = mark.Value
                        })]).ToJsonString());
                    case ("PUT", api + "reading-marks"):
                        var items = JsonNode.Parse(request.Body)!["items"]!.AsArray();
                        foreach (var item in items)
                        {
                            var key = $"{item!["mark"]} {item["seriesId"] ?? item["bookId"]}";
                            if (item["set"]!.GetValue<bool>())
                            {
                                Stored[key] = item["timestamp"]!.GetValue<DateTimeOffset>();
                            }
                            else
                            {
                                Stored.Remove(key);
                            }
                        }
                        return LoopbackResponse.Json(new JsonObject { ["results"] = new JsonArray([.. items.Select(_ => (JsonNode)"applied")]) }.ToJsonString());
                    case ("GET", api + "want-to-read"):
                        return Page(Stored.Keys.Where(key => key.StartsWith("wantToRead B", StringComparison.Ordinal)).Select(key => $$"""{"book":{{Book(key.Split(' ')[1])}},"series":null,"added":"2026-12-28T10:00:00Z"}"""));
                    case ("GET", api + "books/keep-reading"):
                        return Page(Stored.ContainsKey("setAside 0SER1") ? [] : [Book("B1")]);
                    case ("GET", api + "reading-history"):
                        return Page(HistoryEntries);
                    case ("DELETE", api + "reading-history") or ("DELETE", api + "reading-history/h1"):
                        HistoryEntries.Clear();
                        return LoopbackResponse.Status(204);
                    case ("GET", api + "libraries"):
                        return LoopbackResponse.Json("[]");
                    default:
                        return path.EndsWith("/file", StringComparison.Ordinal) ? LoopbackResponse.Status(404) : Page([]);
                }
            }
        }

        /// <summary>The server's book numbers are whole</summary>
        public static string Book(string id) => KomgaJson.Book(id).Replace("\"number\": 1.5,", "\"number\": 1,", StringComparison.Ordinal);

        private static LoopbackResponse Page(IEnumerable<string> content)
        {
            var list = content.ToList();
            return LoopbackResponse.Json($$"""{"content":[{{string.Join(",", list)}}],"last":true,"first":true,"number":0,"size":30,"totalPages":1,"totalElements":{{list.Count}},"empty":false}""");
        }

        public async Task<Comic> AddAsync(string title, string? series = "Wolf Strips", string? bookId = null, float? number = null)
        {
            var comic = new Comic { Title = title, SeriesName = series, Number = number, FilePath = Host.Temp.Combine("books", title + ".cbz"), PageCount = 20, Format = ComicFormat.Cbz };
            if (bookId is not null)
            {
                (comic.Source, comic.RemoteBookId, comic.RemoteSeriesId, comic.ServerId) = (ComicSource.Server, bookId, "S1", ServerId);
            }
            await Host.Database.SaveComicAsync(comic);
            return comic;
        }

        public Task ReadAsync(Comic comic, int page, bool completed = false, DateTime? at = null) => Host.Database.UpdateReadingProgressAsync(comic.Id, page, completed, at, readHere: true);

        public async Task MarkAsync(ReadingMarkKind kind, Comic comic, bool series, bool set = true)
        {
            var state = await Marks.GetStateAsync();
            await Marks.SetAsync(kind, series ? state.SeriesOf(comic) : state.BookOf(comic), set);
        }

        public async Task<string> WantedAsync() => string.Join(", ", (await Marks.GetStateAsync()).WantToRead().Select(comic => comic.Title));

        public async Task<bool> IsSetAsideAsync(Comic comic)
        {
            var state = await Marks.GetStateAsync();
            return state.IsSetAside(state.SeriesOf(comic));
        }

        public async ValueTask DisposeAsync()
        {
            await Server.DisposeAsync();
            await Host.DisposeAsync();
        }
    }

    [Fact]
    public async Task A_wanted_comic_leaves_the_list_when_it_is_read()
    {
        await using var context = await Context.CreateAsync();
        var one = await context.AddAsync("One");
        var two = await context.AddAsync("Two");
        await context.MarkAsync(ReadingMarkKind.WantToRead, one, series: false);
        await context.MarkAsync(ReadingMarkKind.WantToRead, two, series: false);
        Assert.Equal("Two, One", await context.WantedAsync());

        await context.ReadAsync(two, 5);
        Assert.Equal("Two, One", await context.WantedAsync());
        await context.ReadAsync(two, 19, completed: true);
        Assert.Equal("One", await context.WantedAsync());

        // Once more, although it was read: marked again it is on the list again
        await context.MarkAsync(ReadingMarkKind.WantToRead, two, series: false);
        Assert.Equal("Two, One", await context.WantedAsync());
        await context.MarkAsync(ReadingMarkKind.WantToRead, two, series: false, set: false);
        Assert.Equal("One", await context.WantedAsync());
        Assert.Empty(context.Server.Requests);
    }

    [Fact]
    public async Task A_wanted_series_shows_the_next_comic_and_comes_back_with_a_new_one()
    {
        await using var context = await Context.CreateAsync();
        var second = await context.AddAsync("Second", number: 2);
        var first = await context.AddAsync("First", " wolf  strips", number: 1);
        await context.MarkAsync(ReadingMarkKind.WantToRead, second, series: true);

        Assert.Equal("First", await context.WantedAsync());
        await context.ReadAsync(first, 19, completed: true);
        Assert.Equal("Second", await context.WantedAsync());
        await context.ReadAsync(second, 19, completed: true);
        Assert.Equal("", await context.WantedAsync());

        await context.AddAsync("Third", number: 3);
        Assert.Equal("Third", await context.WantedAsync());
    }

    [Fact]
    public async Task A_series_set_aside_returns_when_it_is_read_again()
    {
        await using var context = await Context.CreateAsync(ServerType.Komga);
        var one = await context.AddAsync("One", bookId: "B1");
        var two = await context.AddAsync("Two", bookId: "B2");
        var loose = await context.AddAsync("Loose", series: null);
        await context.MarkAsync(ReadingMarkKind.SetAside, one, series: true);

        Assert.True(await context.IsSetAsideAsync(two));
        Assert.False(await context.IsSetAsideAsync(loose));
        await context.ReadAsync(two, 3);
        Assert.False(await context.IsSetAsideAsync(one));
        // Komga has no marks: nothing is sent there
        Assert.Empty(context.Server.Requests);
    }

    [Fact]
    public async Task Marks_are_the_same_as_on_the_server()
    {
        await using var context = await Context.CreateAsync();
        context.Online = false;
        var one = await context.AddAsync("One", bookId: "B1");
        await context.MarkAsync(ReadingMarkKind.WantToRead, one, series: false);
        await context.MarkAsync(ReadingMarkKind.SetAside, one, series: true);
        context.Stored["wantToRead B2"] = DateTimeOffset.UtcNow.AddMinutes(-5);
        await context.Marks.SyncAllAsync();
        Assert.Equal("One", await context.WantedAsync());

        // Back online: the changes of this device are sent, those of the server come
        context.Online = true;
        await context.AddAsync("Two", bookId: "B2");
        await context.Marks.SyncAllAsync();
        Assert.Equal(["setAside S1", "wantToRead B1", "wantToRead B2"], context.Stored.Keys.Order());
        Assert.Equal("One, Two", await context.WantedAsync());

        // Taken away here, and on the server
        await context.MarkAsync(ReadingMarkKind.WantToRead, one, series: false, set: false);
        context.Stored.Remove("wantToRead B2");
        await context.Marks.SyncAllAsync();
        Assert.Equal("setAside S1", Assert.Single(context.Stored.Keys));
        Assert.Equal("", await context.WantedAsync());
        Assert.True(await context.IsSetAsideAsync(one));
        Assert.Single(await context.Host.Database.GetReadingMarksAsync());
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Without_sync_or_an_older_server_the_marks_stay_here(bool sync, bool hasFeature)
    {
        await using var context = await Context.CreateAsync(sync: sync);
        context.HasFeature = hasFeature;
        var one = await context.AddAsync("One", bookId: "B1");
        await context.MarkAsync(ReadingMarkKind.WantToRead, one, series: false);
        await context.Marks.SyncAllAsync();

        Assert.Equal("One", await context.WantedAsync());
        Assert.Empty(context.Stored);
        Assert.DoesNotContain(context.Server.Requests, request => request.PathAndQuery.Contains("reading-marks", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_server_tab_follows_the_marks()
    {
        await using var context = await Context.CreateAsync();
        var host = context.Host;
        var viewModel = new KomgaViewModel(host.KomgaApiServiceFactory, host.Library, new ImportQueueService(), host.Settings, host.Database,
            new ExternalLinkService(), new StripWolfCatalogueService(host.Database), new ComicBookCoverViewModel(host.Settings, host.Library, host.Reader,
                new PanelFixService(host.Database, host.Reader, new ComicPanelDataService(host.Reader), host.KomgaApiServiceFactory, host.Settings)), context.Marks);
        await viewModel.EnsureInitializedAsync();
        Assert.Equal("B1", Assert.Single(viewModel.KeepReadingBooks).Id);
        Assert.False(viewModel.ShowWantToReadSection);

        await context.Marks.SetAsync(ReadingMarkKind.WantToRead, ReadingTarget.ServerBook(ServerId, "B5"), true);
        await context.Marks.SetAsync(ReadingMarkKind.SetAside, ReadingTarget.ServerSeries(ServerId, "0SER1"), true);
        await context.Marks.SyncAllAsync();
        await viewModel.RefreshSmartListsCommand.ExecuteAsync(null);

        Assert.Equal("B5", Assert.Single(viewModel.WantToReadBooks).Id);
        Assert.True(viewModel.ShowWantToReadSection);
        Assert.Empty(viewModel.KeepReadingBooks);
    }

    [Fact]
    public async Task The_history_joins_one_reading_and_outlives_the_comic()
    {
        await using var context = await Context.CreateAsync();
        var one = await context.AddAsync("One");
        var start = DateTime.UtcNow.AddDays(-1);
        await context.ReadAsync(one, 4, at: start);
        await context.ReadAsync(one, 4, at: start.AddMinutes(1));
        await context.ReadAsync(one, 9, at: start.AddMinutes(20));
        await context.ReadAsync(one, 19, completed: true, at: start.AddHours(5));
        // Synced or marked as read by hand: not read on this device
        await context.Host.Database.UpdateReadingProgressAsync(one.Id, 2, false, start.AddHours(9));
        await context.Host.Database.DeleteComicAsync(one);

        var (entries, hasMore) = await context.History.GetAsync(10);
        Assert.Equal(["10-20 True", "1-10 False"], entries.Select(entry => $"{entry.FromPage}-{entry.ToPage} {entry.Completed}"));
        Assert.All(entries, entry => Assert.Null(entry.Comic));
        Assert.Equal(start.AddMinutes(20), entries[1].EndedUtc);
        Assert.False(hasMore);
        Assert.True((await context.History.GetAsync(1)).HasMore);

        await context.History.RemoveAsync(entries[0]);
        Assert.Single((await context.History.GetAsync(10)).Entries);
    }

    [Fact]
    public async Task The_history_of_the_server_is_joined_with_this_device()
    {
        await using var context = await Context.CreateAsync();
        var one = await context.AddAsync("One", bookId: "B1");
        var start = DateTime.UtcNow.AddHours(-1);
        await context.ReadAsync(one, 4, at: start);
        context.HistoryEntries.Add($$"""{"id":"h1","book":{{Context.Book("B1")}},"started":"{{start:O}}","ended":"{{start.AddMinutes(30):O}}","fromPage":1,"toPage":12,"completed":false}""");

        var entry = Assert.Single((await context.History.GetAsync(10)).Entries);
        Assert.Equal((12, one.Id, "0SER1"), (entry.ToPage, entry.Comic!.Id, entry.SeriesId));

        // Without a connection the device's own part is left, and nothing is removed only here
        context.Online = false;
        Assert.Equal(5, Assert.Single((await context.History.GetAsync(10)).Entries).ToPage);
        await Assert.ThrowsAsync<HttpRequestException>(() => context.History.RemoveAsync(entry));
        await Assert.ThrowsAsync<HttpRequestException>(context.History.ClearAsync);
        Assert.Single((await context.History.GetAsync(10)).Entries);

        context.Online = true;
        await context.History.RemoveAsync(entry);
        Assert.Empty((await context.History.GetAsync(10)).Entries);
        Assert.Empty(context.HistoryEntries);
    }
}
