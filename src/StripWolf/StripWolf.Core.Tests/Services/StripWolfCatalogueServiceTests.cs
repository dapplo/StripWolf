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

using StripWolf.Core.Models;
using StripWolf.Core.Services;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>
/// The local catalogue of a StripWolf Server, filled and updated over <c>GET api/stripwolf/v1/sync</c> from a loopback server
/// </summary>
public sealed class StripWolfCatalogueServiceTests
{
    private const int ServerId = 11;

    private const string Capabilities = """
        {"server":"StripWolf","version":"0.1.0","api":1,"features":["sync","readProgressBatch"],
         "limits":{"syncDefaultLimit":500,"syncMaxLimit":5000}}
        """;

    private sealed class Context : IAsyncDisposable
    {
        private Context(TestServiceHost host, LoopbackHttpServer server)
        {
            Host = host;
            Server = server;
            Catalogue = new StripWolfCatalogueService(host.Database);
        }

        public TestServiceHost Host { get; }

        public LoopbackHttpServer Server { get; }

        public StripWolfCatalogueService Catalogue { get; }

        public Func<LoopbackRequest, LoopbackResponse> SyncResponder { get; set; } = _ => Page(100);

        public string LibrariesJson { get; set; } = """[{"id":"0LIB1","name":"Comics","root":"/comics"},{"id":"0LIB2","name":"Manga","root":"/manga"}]""";

        public List<string> SyncQueries => Server.Requests
            .Where(request => request.PathAndQuery.StartsWith("/api/stripwolf/v1/sync", StringComparison.Ordinal))
            .Select(request => request.PathAndQuery)
            .ToList();

        public static async Task<Context> CreateAsync(ServerType type = ServerType.StripWolf)
        {
            Context? context = null;
            // ReSharper disable once AccessToModifiedClosure
            var server = new LoopbackHttpServer(request => context!.Handle(request));
            var host = await TestServiceHost.CreateAsync(settings => settings.Servers.Add(new KomgaServer
            {
                Id = ServerId,
                Name = "Loopback",
                BaseUrl = server.BaseUrl,
                ApiKey = "key-1",
                Type = type
            }));
            context = new Context(host, server);
            return context;
        }

        public KomgaServer ServerSettings => Host.Settings.LoadSettings().Servers.Single(server => server.Id == ServerId);

        public Task<StripWolfCatalogueSyncResult> SyncAsync()
        {
            var server = ServerSettings;
            return Catalogue.SyncAsync(server, Host.KomgaApiServiceFactory.GetForServer(server));
        }

        private LoopbackResponse Handle(LoopbackRequest request)
        {
            var path = request.PathAndQuery.Split('?')[0];
            return path switch
            {
                "/api/stripwolf/v1/capabilities" => LoopbackResponse.Json(Capabilities),
                "/api/stripwolf/v1/libraries" => LoopbackResponse.Json(LibrariesJson),
                "/api/stripwolf/v1/sync" => SyncResponder(request),
                _ => LoopbackResponse.Status(404)
            };
        }

        public async ValueTask DisposeAsync()
        {
            await Server.DisposeAsync();
            await Host.DisposeAsync();
        }
    }

    private static LoopbackResponse Page(long cursor, string series = "", string books = "", string readProgress = "",
        string deletedSeries = "", string deletedBooks = "", string deletedReadProgress = "", string? continuation = null, bool resync = false, bool full = false)
    {
        var continuationJson = continuation is null ? "null" : $"\"{continuation}\"";
        return LoopbackResponse.Json($$"""
            {"cursor":{{cursor}},"hasMore":{{(continuation is null ? "false" : "true")}},"resync":{{(resync ? "true" : "false")}},"full":{{(full ? "true" : "false")}},
             "continuation":{{continuationJson}},
             "series":[{{series}}],"books":[{{books}}],"readProgress":[{{readProgress}}],"readLists":[],"collections":[],
             "deleted":{"series":[{{deletedSeries}}],"books":[{{deletedBooks}}],"readProgress":[{{deletedReadProgress}}],"readLists":[],"collections":[]} }
            """);
    }

    private static string Series(string id, string title, string libraryId = "0LIB1", string lastModified = "2026-12-01T10:00:00Z") => $$"""
        {"id":"{{id}}","libraryId":"{{libraryId}}","name":"{{title}}","url":"/comics/{{title}}","created":"2026-12-01T10:00:00Z",
         "lastModified":"{{lastModified}}","fileLastModified":"2026-12-01T10:00:00Z","booksCount":2,"booksReadCount":0,"booksUnreadCount":2,
         "booksInProgressCount":0,"metadata":{"status":"ONGOING","title":"{{title}}","titleSort":"{{title}}","summary":"","publisher":"",
         "language":"","genres":[],"tags":[],"sharingLabels":[],"links":[],"alternateTitles":[]},"deleted":false,"oneshot":false,"thumbnailId":"T{{id}}"}
        """;

    private static string Book(string id, string seriesId, string seriesTitle, string title, double number, string? readProgress = null,
        string created = "2026-12-01T10:00:00Z", string libraryId = "0LIB1") => $$"""
        {"id":"{{id}}","seriesId":"{{seriesId}}","seriesTitle":"{{seriesTitle}}","libraryId":"{{libraryId}}","name":"{{title}}.cbz","url":"/comics/{{title}}.cbz",
         "number":{{number.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"created":"{{created}}","lastModified":"{{created}}","fileLastModified":"{{created}}",
         "sizeBytes":100,"size":"100 B","media":{"status":"READY","mediaType":"application/zip","pagesCount":20,"comment":""},
         "metadata":{"title":"{{title}}","summary":"","number":"{{number.ToString(System.Globalization.CultureInfo.InvariantCulture)}}",
         "numberSort":{{number.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"authors":[{"name":"René Goscinny","role":"writer"}],"tags":[],"isbn":"9783770400010","links":[]},
         "readProgress":{{readProgress ?? "null"}},"deleted":false,"fileHash":"h{{id}}","oneshot":false,"thumbnailId":"T{{id}}"}
        """;

    private static string Progress(int page, bool completed, string readDate) => $$"""
        {"page":{{page}},"completed":{{(completed ? "true" : "false")}},"readDate":"{{readDate}}","created":"{{readDate}}","lastModified":"{{readDate}}","deviceId":"","deviceName":""}
        """;

    private static string QueryValue(string pathAndQuery, string name)
    {
        var query = pathAndQuery.Split('?', 2) is [_, var q] ? q : string.Empty;
        return query.Split('&').Select(part => part.Split('=', 2)).Where(part => part[0] == name).Select(part => Uri.UnescapeDataString(part[1])).SingleOrDefault() ?? string.Empty;
    }

    /// <summary>
    /// A full pass in two pages (Astérix and Blacksad), then the changes since its cursor (none)
    /// </summary>
    private static LoopbackResponse TwoPagePass(LoopbackRequest request)
    {
        if (QueryValue(request.PathAndQuery, "since") is { Length: > 0 })
        {
            return Page(long.Parse(QueryValue(request.PathAndQuery, "since"), System.Globalization.CultureInfo.InvariantCulture));
        }

        return QueryValue(request.PathAndQuery, "continuation") switch
        {
            "" => Page(500, full: true, continuation: "500.1.X",
                series: string.Join(",", Series("S1", "Astérix"), Series("S2", "Blacksad", "0LIB2"), Series("S3", "1984 Graphic"))),
            "500.1.X" => Page(500, full: true,
                books: string.Join(",",
                    Book("B2", "S1", "Astérix", "Astérix le Gaulois 2", 2),
                    Book("B1", "S1", "Astérix", "Astérix le Gaulois", 1, Progress(5, false, "2026-12-10T08:00:00Z")),
                    Book("B3", "S2", "Blacksad", "Quelque part entre les ombres", 1, created: "2026-12-11T08:00:00Z", libraryId: "0LIB2"))),
            _ => LoopbackResponse.Status(400)
        };
    }

    [Fact]
    public async Task Komga_GetsNoCatalogue_AndNoRequest()
    {
        await using var context = await Context.CreateAsync(ServerType.Komga);

        var result = await context.SyncAsync();

        Assert.Equal(StripWolfCatalogueSyncResult.NotSupported, result);
        Assert.Empty(context.Server.Requests);
        Assert.False(await context.Catalogue.IsAvailableAsync(context.ServerSettings));
    }

    [Fact]
    public async Task FirstSync_FillsTheCatalogue_WithAFullPass_ThenFollowsItsCursor()
    {
        await using var context = await Context.CreateAsync();
        context.SyncResponder = TwoPagePass;
        var changed = new List<int>();
        context.Catalogue.CatalogueChanged += (_, serverId) => changed.Add(serverId);

        var result = await context.SyncAsync();

        Assert.Equal(StripWolfCatalogueSyncResult.Updated, result);
        Assert.True(await context.Catalogue.IsAvailableAsync(context.ServerSettings));
        Assert.Equal([ServerId], changed);
        var queries = context.SyncQueries;
        Assert.Equal(3, queries.Count);
        Assert.Equal("", QueryValue(queries[0], "continuation"));
        Assert.Equal("500.1.X", QueryValue(queries[1], "continuation"));
        Assert.Equal("500", QueryValue(queries[2], "since"));

        // Series of a library, by first letter, sorted
        var comics = await context.Catalogue.GetSeriesAsync(ServerId, 0, 10, "0LIB1", null);
        Assert.Equal(["1984 Graphic", "Astérix"], comics.Content.Select(series => series.Metadata!.Title));
        Assert.True(comics.Last);
        var a = await context.Catalogue.GetSeriesAsync(ServerId, 0, 10, "0LIB1", "A");
        Assert.Equal(["S1"], a.Content.Select(series => series.Id));
        var digits = await context.Catalogue.GetSeriesAsync(ServerId, 0, 10, null, "0-9");
        Assert.Equal(["S3"], digits.Content.Select(series => series.Id));
        Assert.Equal("TS1", a.Content[0].ThumbnailId);

        // Paging: one more row than asked tells whether there is a next page
        var firstPage = await context.Catalogue.GetSeriesAsync(ServerId, 0, 2, null, null);
        Assert.False(firstPage.Last);
        var secondPage = await context.Catalogue.GetSeriesAsync(ServerId, 1, 2, null, null);
        Assert.True(secondPage.Last);
        Assert.Equal(["S2"], secondPage.Content.Select(series => series.Id));

        // Books by number, with their read progress
        var books = await context.Catalogue.GetBooksForSeriesAsync(ServerId, "S1");
        Assert.Equal(["B1", "B2"], books.Content.Select(book => book.Id));
        Assert.Equal(5, books.Content[0].ReadProgress!.Page);

        // Libraries are kept for offline browsing
        var libraries = await context.Catalogue.GetLibrariesAsync(ServerId);
        Assert.Equal(["Comics", "Manga"], libraries!.Select(library => library.Name));
    }

    [Fact]
    public async Task Search_IgnoresCaseAndAccents_AndNeedsEveryWord()
    {
        await using var context = await Context.CreateAsync();
        context.SyncResponder = TwoPagePass;
        await context.SyncAsync();

        var series = await context.Catalogue.SearchSeriesAsync(ServerId, "ASTERIX", 10);
        Assert.Equal(["S1"], series.Content.Select(entry => entry.Id));

        var books = await context.Catalogue.SearchBooksAsync(ServerId, "gaulois  astérix", 10);
        Assert.Equal(["B1", "B2"], books.Content.Select(entry => entry.Id));

        var byAuthor = await context.Catalogue.SearchBooksAsync(ServerId, "goscinny ombres", 10);
        Assert.Equal(["B3"], byAuthor.Content.Select(entry => entry.Id));

        var byIsbn = await context.Catalogue.SearchBooksAsync(ServerId, "9783770400010", 2);
        Assert.Equal(2, byIsbn.Content.Count);

        var wildcard = await context.Catalogue.SearchBooksAsync(ServerId, "%", 10);
        Assert.Empty(wildcard.Content);
    }

    [Fact]
    public async Task SmartLists_ComeFromTheCatalogue()
    {
        await using var context = await Context.CreateAsync();
        context.SyncResponder = TwoPagePass;
        await context.SyncAsync();

        var inProgress = await context.Catalogue.GetBooksInProgressAsync(ServerId, 10);
        Assert.Equal(["B1"], inProgress.Content.Select(book => book.Id));

        var latest = await context.Catalogue.GetBooksLatestAsync(ServerId, 1);
        Assert.Equal(["B3"], latest.Content.Select(book => book.Id));
    }

    [Fact]
    public async Task InterruptedFullPass_IsNotUsed_AndContinuesWhereItStopped()
    {
        await using var context = await Context.CreateAsync();
        var failSecondPage = true;
        context.SyncResponder = request => failSecondPage && QueryValue(request.PathAndQuery, "continuation") == "500.1.X"
            ? LoopbackResponse.Status(503)
            : TwoPagePass(request);

        Assert.Equal(StripWolfCatalogueSyncResult.Failed, await context.SyncAsync());
        Assert.False(await context.Catalogue.IsAvailableAsync(context.ServerSettings));

        failSecondPage = false;
        Assert.Equal(StripWolfCatalogueSyncResult.Updated, await context.SyncAsync());

        Assert.True(await context.Catalogue.IsAvailableAsync(context.ServerSettings));
        var queries = context.SyncQueries;
        // first pass: page 1, page 2 (503); second sync: page 2 again, then the changes since the pass cursor
        Assert.Equal(4, queries.Count);
        Assert.Equal("500.1.X", QueryValue(queries[2], "continuation"));
        Assert.Equal("500", QueryValue(queries[3], "since"));
        Assert.Equal(3, (await context.Host.Database.CountStripWolfCatalogueSeriesAsync(ServerId)));
    }

    [Fact]
    public async Task Changes_AreApplied_UpsertsReadProgressAndDeletions()
    {
        await using var context = await Context.CreateAsync();
        context.SyncResponder = TwoPagePass;
        await context.SyncAsync();

        context.SyncResponder = request => QueryValue(request.PathAndQuery, "since") == "500"
            ? Page(600,
                series: Series("S4", "Calvin"),
                books: Book("B4", "S4", "Calvin", "Calvin 1", 1),
                readProgress: $$"""{"bookId":"B2","progress":{{Progress(3, false, "2026-12-12T09:00:00Z")}}}""",
                deletedReadProgress: "\"B1\"",
                deletedSeries: "\"S2\"")
            : Page(600);

        Assert.Equal(StripWolfCatalogueSyncResult.Updated, await context.SyncAsync());

        var books = await context.Catalogue.GetBooksForSeriesAsync(ServerId, "S1");
        Assert.Null(books.Content.Single(book => book.Id == "B1").ReadProgress);
        Assert.Equal(3, books.Content.Single(book => book.Id == "B2").ReadProgress!.Page);
        Assert.Equal(["B2"], (await context.Catalogue.GetBooksInProgressAsync(ServerId, 10)).Content.Select(book => book.Id));
        Assert.Null(await context.Catalogue.GetSeriesAsync(ServerId, "S2"));
        Assert.Null(await context.Catalogue.GetBookAsync(ServerId, "B3"));
        Assert.NotNull(await context.Catalogue.GetBookAsync(ServerId, "B4"));

        // Nothing new: no change event, one request
        var changed = 0;
        context.Catalogue.CatalogueChanged += (_, _) => changed++;
        Assert.Equal(StripWolfCatalogueSyncResult.Unchanged, await context.SyncAsync());
        Assert.Equal(0, changed);
        Assert.Equal("600", QueryValue(context.SyncQueries[^1], "since"));
    }

    [Fact]
    public async Task Resync_KeepsTheOldCatalogueUntilTheNewPassIsDone_ThenDropsWhatIsGone()
    {
        await using var context = await Context.CreateAsync();
        context.SyncResponder = TwoPagePass;
        await context.SyncAsync();

        // The server lost its change log: a new pass that no longer has Blacksad, interrupted after the first page
        var interrupt = true;
        context.SyncResponder = request =>
        {
            if (QueryValue(request.PathAndQuery, "since") == "500")
            {
                return Page(900, resync: true);
            }

            return QueryValue(request.PathAndQuery, "continuation") switch
            {
                "" => Page(900, full: true, continuation: "900.1.Y", series: Series("S1", "Astérix")),
                "900.1.Y" when interrupt => LoopbackResponse.Status(503),
                "900.1.Y" => Page(900, full: true, books: Book("B1", "S1", "Astérix", "Astérix le Gaulois", 1)),
                _ => Page(900)
            };
        };

        Assert.Equal(StripWolfCatalogueSyncResult.Failed, await context.SyncAsync());
        Assert.True(await context.Catalogue.IsAvailableAsync(context.ServerSettings));
        Assert.NotNull(await context.Catalogue.GetSeriesAsync(ServerId, "S2"));

        interrupt = false;
        Assert.Equal(StripWolfCatalogueSyncResult.Updated, await context.SyncAsync());

        Assert.Null(await context.Catalogue.GetSeriesAsync(ServerId, "S2"));
        Assert.Null(await context.Catalogue.GetSeriesAsync(ServerId, "S3"));
        Assert.Null(await context.Catalogue.GetBookAsync(ServerId, "B2"));
        Assert.NotNull(await context.Catalogue.GetBookAsync(ServerId, "B1"));
        Assert.Equal("900", QueryValue(context.SyncQueries[^1], "since"));
    }

    [Fact]
    public async Task AnotherAccount_DropsTheCatalogue()
    {
        await using var context = await Context.CreateAsync();
        context.SyncResponder = TwoPagePass;
        await context.SyncAsync();

        await context.Host.Settings.UpdateSettingsAsync(settings => settings.Servers.Single(server => server.Id == ServerId).ApiKey = "key-2");
        Assert.False(await context.Catalogue.IsAvailableAsync(context.ServerSettings));

        context.SyncResponder = request => Page(42, series: Series("S9", "Other"));
        Assert.Equal(StripWolfCatalogueSyncResult.Updated, await context.SyncAsync());

        Assert.Null(await context.Catalogue.GetSeriesAsync(ServerId, "S1"));
        Assert.NotNull(await context.Catalogue.GetSeriesAsync(ServerId, "S9"));
    }

    [Fact]
    public async Task DeletingTheServer_RemovesItsCatalogue()
    {
        await using var context = await Context.CreateAsync();
        context.SyncResponder = TwoPagePass;
        await context.SyncAsync();

        await context.Host.Database.DetachKomgaServerAsync(ServerId);

        Assert.Null(await context.Host.Database.GetStripWolfCatalogueStateAsync(ServerId));
        Assert.Equal(0, await context.Host.Database.CountStripWolfCatalogueSeriesAsync(ServerId));
        Assert.Equal(0, await context.Host.Database.CountStripWolfCatalogueBooksAsync(ServerId));
    }

    [Theory]
    [InlineData("Astérix  le   Gaulois", "asterix le gaulois")]
    [InlineData("Straße", "strasse")]
    [InlineData("ÇA", "ca")]
    [InlineData(null, "")]
    public void Fold_LowersAndRemovesAccents(string? text, string expected)
    {
        Assert.Equal(expected, StripWolfCatalogueService.Fold(text));
    }
}
