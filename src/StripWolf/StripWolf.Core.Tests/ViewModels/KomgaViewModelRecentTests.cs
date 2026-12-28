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

using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using StripWolf.Core.Models;
using StripWolf.Core.Services;
using StripWolf.Core.ViewModels;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>
/// "Recently added" of the servers tab: what is new since the user's mark on a StripWolf Server with recent lists, the latest
/// books and series of every other server
/// </summary>
public sealed class KomgaViewModelRecentTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 6, 0, 0, 123, TimeSpan.Zero);

    /// <summary>A server whose book n was added n minutes after <see cref="Start"/>; its clock moves on a second with every state it sends</summary>
    private sealed class RecentServer
    {
        private readonly bool _hasRecentLists;

        public RecentServer(int books, bool hasRecentLists = true)
        {
            Books = books;
            Now = Start.AddMinutes(books).AddSeconds(1);
            _hasRecentLists = hasRecentLists;
        }

        public int Books { get; set; }

        public DateTimeOffset Now { get; set; }

        public DateTimeOffset? Seen { get; set; }

        public bool RefusesMarks { get; set; }

        public ConcurrentQueue<string> Paths { get; } = [];

        public LoopbackResponse Answer(LoopbackRequest request)
        {
            var path = request.PathAndQuery.Split('?')[0];
            Paths.Enqueue($"{request.Method} {path}");
            return path switch
            {
                "/api/stripwolf/v1/capabilities" => LoopbackResponse.Json($$"""{"server":"StripWolf","version":"1","api":1,"features":[{{(_hasRecentLists ? "\"recentLists\"" : "")}}]}"""),
                "/api/stripwolf/v1/recent" when _hasRecentLists => State(),
                "/api/stripwolf/v1/recent/seen" when RefusesMarks => LoopbackResponse.Status(500),
                "/api/stripwolf/v1/recent/seen" when _hasRecentLists => Mark(request),
                "/api/stripwolf/v1/books/new" when _hasRecentLists => BooksPage(request, Seen),
                "/api/stripwolf/v1/books/latest" or "/api/v1/books/latest" => BooksPage(request, null),
                "/api/stripwolf/v1/libraries" or "/api/v1/libraries" => LoopbackResponse.Json("[]"),
                _ when path.EndsWith("/file", StringComparison.Ordinal) || path.Contains("/recent", StringComparison.Ordinal) => LoopbackResponse.Status(404),
                _ => LoopbackResponse.Json("""{"content":[],"totalElements":0,"totalPages":0,"first":true,"last":true}""")
            };
        }

        private LoopbackResponse Mark(LoopbackRequest request)
        {
            Seen = request.Method == "DELETE" ? null : JsonDocument.Parse(request.Body).RootElement.GetProperty("until").GetDateTimeOffset();
            return State();
        }

        private LoopbackResponse State()
        {
            var state = $$"""{"since":{{Json(Seen)}},"seen":{{Json(Seen)}},"now":{{Json(Now)}}}""";
            Now = Now.AddSeconds(1);
            return LoopbackResponse.Json(state);
        }

        private LoopbackResponse BooksPage(LoopbackRequest request, DateTimeOffset? since)
        {
            var query = request.PathAndQuery.Split('?')[1].Split('&').Select(part => part.Split('=')).ToDictionary(part => part[0], part => int.Parse(part[1], CultureInfo.InvariantCulture));
            var newBooks = Enumerable.Range(1, Books).Reverse().Where(n => since is null || Start.AddMinutes(n) > since).ToList();
            var content = newBooks.Skip(query["page"] * query["size"]).Take(query["size"]).Select(n => $$"""{"id":"B{{n}}","seriesId":"S","name":"Book {{n}}"}""");
            return LoopbackResponse.Json($$"""{"content":[{{string.Join(",", content)}}],"totalElements":{{newBooks.Count}},"totalPages":{{(newBooks.Count + query["size"] - 1) / query["size"]}}}""");
        }

        private static string Json(DateTimeOffset? time) => time is { } value ? $"\"{value:O}\"" : "null";
    }

    private static async Task RunAsync(RecentServer server, ServerType type, Func<KomgaViewModel, Task> test)
    {
        await using var http = new LoopbackHttpServer(server.Answer);
        await using var host = await TestServiceHost.CreateAsync(settings =>
        {
            settings.Servers = [new KomgaServer { Id = 1, Name = "Test", BaseUrl = http.BaseUrl, ApiKey = "key", Type = type }];
            settings.ActiveServerId = 1;
            settings.KomgaSmartListSize = 10;
        });
        var viewModel = new KomgaViewModel(host.KomgaApiServiceFactory, host.Library, new ImportQueueService(), host.Settings, host.Database,
            new ExternalLinkService(), new StripWolfCatalogueService(host.Database), new ComicBookCoverViewModel(host.Settings, host.Library, host.Reader,
                new PanelFixService(host.Database, host.Reader, new ComicPanelDataService(host.Reader), host.KomgaApiServiceFactory, host.Settings)), new ReadingMarkService(host.Database, host.KomgaApiServiceFactory, host.Settings));
        await viewModel.EnsureInitializedAsync();
        await test(viewModel);
    }

    private static string[] Ids(KomgaViewModel viewModel) => [.. viewModel.RecentlyAddedBooks.Select(book => book.Id)];

    [Fact]
    public Task NewBooks_ArePagedFromNewestToOldest() => RunAsync(new RecentServer(books: 23), ServerType.StripWolf, async viewModel =>
    {
        Assert.Equal("B23", Ids(viewModel)[0]);
        Assert.True(viewModel.RecentBooksPager.HasPages);
        Assert.False(viewModel.RecentBooksPager.PreviousCommand.CanExecute(null));

        await viewModel.RecentBooksPager.NextCommand.ExecuteAsync(null);
        await viewModel.RecentBooksPager.NextCommand.ExecuteAsync(null);

        Assert.Equal(["B3", "B2", "B1"], Ids(viewModel));
        Assert.False(viewModel.RecentBooksPager.NextCommand.CanExecute(null));

        await viewModel.RecentBooksPager.PreviousCommand.ExecuteAsync(null);
        Assert.Equal("B13", Ids(viewModel)[0]);
    });

    [Fact]
    public async Task MarkAsSeen_OnlyShowsWhatComesLater_AndCanBeUndone()
    {
        var server = new RecentServer(books: 3);
        await RunAsync(server, ServerType.StripWolf, async viewModel =>
        {
            Assert.True(viewModel.CanMarkRecentSeen);
            Assert.Equal(string.Empty, viewModel.RecentBooksPager.NewText);

            await viewModel.MarkRecentSeenCommand.ExecuteAsync(null);
            Assert.Empty(Ids(viewModel));
            Assert.False(viewModel.CanMarkRecentSeen);
            Assert.True(viewModel.CanUndoRecentSeen);

            server.Books = 5;
            server.Now = Start.AddMinutes(6);
            await viewModel.RefreshSmartListsCommand.ExecuteAsync(null);
            Assert.Equal(["B5", "B4"], Ids(viewModel));
            Assert.Contains("2", viewModel.RecentBooksPager.NewText, StringComparison.Ordinal);

            await viewModel.UndoRecentSeenCommand.ExecuteAsync(null);
            Assert.Null(server.Seen);
            Assert.Equal(5, Ids(viewModel).Length);
            Assert.False(viewModel.CanUndoRecentSeen);
        });
    }

    [Fact]
    public async Task UndoOfALaterMark_GoesBackToTheEarlierOne()
    {
        var earlier = Start.AddMinutes(2);
        var server = new RecentServer(books: 3) { Seen = earlier };
        await RunAsync(server, ServerType.StripWolf, async viewModel =>
        {
            await viewModel.MarkRecentSeenCommand.ExecuteAsync(null);
            await viewModel.UndoRecentSeenCommand.ExecuteAsync(null);

            Assert.Equal(earlier, server.Seen);
            Assert.Equal(["B3"], Ids(viewModel));
        });
    }

    [Fact]
    public async Task BooksAddedAfterTheListWasLoaded_StayNew()
    {
        var server = new RecentServer(books: 3);
        await RunAsync(server, ServerType.StripWolf, async viewModel =>
        {
            server.Books = 4;
            server.Now = Start.AddMinutes(5);

            await viewModel.MarkRecentSeenCommand.ExecuteAsync(null);

            Assert.Equal(["B4"], Ids(viewModel));
        });
    }

    [Fact]
    public async Task ARefusedMark_KeepsTheListAndTellsTheUser()
    {
        var server = new RecentServer(books: 3) { RefusesMarks = true };
        await RunAsync(server, ServerType.StripWolf, async viewModel =>
        {
            await viewModel.MarkRecentSeenCommand.ExecuteAsync(null);

            Assert.Equal(3, Ids(viewModel).Length);
            Assert.False(viewModel.CanUndoRecentSeen);
            Assert.False(string.IsNullOrEmpty(viewModel.ErrorMessage));
        });
    }

    [Fact]
    public async Task APageThatIsGone_ShowsTheLastOne()
    {
        var server = new RecentServer(books: 23);
        await RunAsync(server, ServerType.StripWolf, async viewModel =>
        {
            await viewModel.RecentBooksPager.NextCommand.ExecuteAsync(null);
            // marked as seen on another device
            server.Seen = Start.AddMinutes(18);

            await viewModel.RecentBooksPager.NextCommand.ExecuteAsync(null);

            Assert.Equal(["B23", "B22", "B21", "B20", "B19"], Ids(viewModel));
            Assert.Equal(0, viewModel.RecentBooksPager.Page);
        });
    }

    [Theory]
    [InlineData(ServerType.StripWolf, "GET /api/stripwolf/v1/books/latest")]
    [InlineData(ServerType.Komga, "GET /api/v1/books/latest")]
    public async Task WithoutRecentLists_TheLatestBooksAreShown(ServerType type, string expectedPath)
    {
        var server = new RecentServer(books: 23, hasRecentLists: false);
        await RunAsync(server, type, viewModel =>
        {
            Assert.Equal(10, Ids(viewModel).Length);
            Assert.False(viewModel.RecentBooksPager.HasPages);
            Assert.False(viewModel.ShowRecentSeenBar);
            Assert.Contains(expectedPath, server.Paths);
            Assert.DoesNotContain(server.Paths, path => path.Contains("/recent", StringComparison.Ordinal) || path.EndsWith("/new", StringComparison.Ordinal));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task AStripWolfServer_IsNeverAskedOnTheKomgaApi()
    {
        var server = new RecentServer(books: 3);
        await RunAsync(server, ServerType.StripWolf, async viewModel =>
        {
            await viewModel.MarkRecentSeenCommand.ExecuteAsync(null);
            await viewModel.RefreshCommand.ExecuteAsync(null);

            Assert.All(server.Paths, path => Assert.Contains(" /api/stripwolf/v1/", path, StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task Refresh_FindsTheRecentListsOfAnUpdatedServer()
    {
        var old = new RecentServer(books: 3, hasRecentLists: false);
        var updated = new RecentServer(books: 3);
        var current = old;
        await using var http = new LoopbackHttpServer(request => current.Answer(request));
        using var service = new KomgaApiService();
        service.Configure(new KomgaServer { Id = 1, Name = "Test", BaseUrl = http.BaseUrl, ApiKey = "key", Type = ServerType.StripWolf });
        Assert.False(await service.SupportsRecentListsAsync());

        current = updated;
        Assert.False(await service.SupportsRecentListsAsync());
        service.ForgetStripWolfCapabilities();

        Assert.True(await service.SupportsRecentListsAsync());
    }
}
