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
using StripWolf.Core.ViewModels;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>
/// Which books of a series are downloaded next, and which read downloads are removed. The loopback server has the series "S" with
/// the books B1 to B6.
/// </summary>
public sealed class NextBooksServiceTests
{
    private const int ServerId = 7;

    private sealed class Context : IAsyncDisposable
    {
        private Context(TestServiceHost host, LoopbackHttpServer server)
        {
            Host = host;
            Server = server;
            Sync = new KomgaSyncService(host.Library, host.KomgaApiServiceFactory, host.Settings, host.Database,
                new PageBookmarkService(host.Database, host.KomgaApiServiceFactory, host.Settings), new ReadingMarkService(host.Database, host.KomgaApiServiceFactory, host.Settings));
            Service = new NextBooksService(host.Library, host.Database, host.Settings, host.KomgaApiServiceFactory, Network, host.Trial, Sync) { ReaderDelay = TimeSpan.Zero };
            Service.DownloadsWanted += (_, request) => Requests.Add(request);
        }

        public TestServiceHost Host { get; }
        public LoopbackHttpServer Server { get; }
        public KomgaSyncService Sync { get; }
        public NextBooksService Service { get; }
        public FakeNetwork Network { get; } = new();
        public List<NextBooksRequest> Requests { get; } = [];
        public HashSet<string> ReadOnServer { get; } = [];
        public List<string> BooksOnServer { get; } = ["B1", "B2", "B3", "B4", "B5", "B6"];
        public bool IsOffline { get; set; }

        /// <summary>The ids of the wanted books, over all requests</summary>
        public string Wanted => string.Join(' ', Requests.SelectMany(request => request.Books).Select(book => book.Id));

        public static async Task<Context> CreateAsync(int nextBooks = 0, bool removeRead = false)
        {
            Context? context = null;
            // ReSharper disable once AccessToModifiedClosure
            var server = new LoopbackHttpServer(request => context!.Answer(request));
            var host = await TestServiceHost.CreateAsync(settings =>
            {
                settings.Servers.Add(new KomgaServer { Id = ServerId, Name = "Loopback", BaseUrl = server.BaseUrl, ApiKey = "key", Type = ServerType.Komga });
                settings.NextBooksToDownload = nextBooks;
                settings.RemoveReadDownloadsSince = removeRead ? DateTime.UtcNow.AddDays(-1) : null;
            });
            context = new Context(host, server);
            return context;
        }

        private LoopbackResponse Answer(LoopbackRequest request)
        {
            var path = request.PathAndQuery.Split('?')[0];
            if (IsOffline)
            {
                return LoopbackResponse.Status(503);
            }

            if (request.Method == "PATCH")
            {
                if (JsonDocument.Parse(request.Body).RootElement.GetProperty("completed").GetBoolean())
                {
                    ReadOnServer.Add(path.Split('/')[^2]);
                }
                return LoopbackResponse.Status(204);
            }

            if (path != "/api/v1/books/list")
            {
                return LoopbackResponse.Status(404);
            }

            var books = BooksOnServer.Select(id => $$"""
                {"id":"{{id}}","seriesId":"S","name":"{{id}}","readProgress":{{(ReadOnServer.Contains(id) ? KomgaJson.ReadProgress(20, true, DateTime.UtcNow) : "null")}}}
                """);
            return LoopbackResponse.Json($$"""{"content":[{{string.Join(',', books)}}],"last":true}""");
        }

        /// <summary>A downloaded book; read: opened an hour ago and, with completed, finished then</summary>
        public async Task<Comic> AddAsync(string bookId, bool read = false, bool completed = false, Action<Comic>? configure = null)
        {
            var file = Path.Combine(Host.Library.ComicsDirectory, bookId + ".cbz");
            await File.WriteAllTextAsync(file, bookId);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-3));
            var comic = new Comic
            {
                Title = bookId,
                FilePath = file,
                PageCount = 20,
                Source = ComicSource.Server,
                RemoteBookId = bookId,
                RemoteSeriesId = "S",
                ServerId = ServerId,
                AddedDate = DateTime.UtcNow.AddHours(-3),
                LastReadDate = read ? DateTime.UtcNow.AddHours(-1) : null,
                ReadProgressLastModified = read ? DateTime.UtcNow.AddHours(-1) : null,
                IsCompleted = completed
            };
            configure?.Invoke(comic);
            await Host.Database.SaveComicAsync(comic);
            if (completed)
            {
                ReadOnServer.Add(bookId);
            }
            return comic;
        }

        public async Task<bool> IsThereAsync(Comic comic)
        {
            var isInLibrary = await Host.Library.GetComicAsync(comic.Id) is not null;
            Assert.Equal(isInLibrary, File.Exists(comic.FilePath));
            return isInLibrary;
        }

        public async ValueTask DisposeAsync()
        {
            await Server.DisposeAsync();
            await Host.DisposeAsync();
        }
    }

    private sealed class FakeNetwork : INetworkConnectionService
    {
        public bool IsMetered { get; set; }
        public bool IsConnectionMetered() => IsMetered;
        public event EventHandler? NetworkRestored { add { } remove { } }
    }

    [Fact]
    public async Task Both_options_are_off_by_default()
    {
        await using var context = await Context.CreateAsync();
        var comic = await context.AddAsync("B1", read: true, completed: true);

        await context.Service.RunAsync();

        Assert.Empty(context.Server.Requests);
        Assert.True(await context.IsThereAsync(comic));
    }

    [Fact]
    public async Task The_next_unread_books_which_are_not_on_the_device_are_wanted()
    {
        await using var context = await Context.CreateAsync(nextBooks: 3);
        await context.AddAsync("B2", read: true);
        await context.AddAsync("B4");
        context.ReadOnServer.Add("B3");

        await context.Service.RunAsync();

        // B1 comes before, B3 is read, B4 is here
        Assert.Equal("B5 B6", context.Wanted);
        Assert.Equal(ServerId, context.Requests.Single().ServerId);
    }

    [Fact]
    public async Task A_series_that_is_not_read_downloads_nothing()
    {
        await using var context = await Context.CreateAsync(nextBooks: 2);
        await context.AddAsync("B1");
        await context.AddAsync("B2", read: true, configure: comic => comic.LastReadDate = DateTime.UtcNow.AddDays(-31));

        await context.Service.RunAsync();

        Assert.Empty(context.Requests);
    }

    [Fact]
    public async Task Opening_a_comic_in_the_reader_wants_the_books_after_it()
    {
        await using var context = await Context.CreateAsync(nextBooks: 1);
        var wanted = new TaskCompletionSource<NextBooksRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        context.Service.DownloadsWanted += (_, request) => wanted.TrySetResult(request);
        await context.AddAsync("B1", read: true);
        var opened = await context.AddAsync("B3");

        context.Sync.ReaderComicId = opened.Id;

        var request = await wanted.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Assert.Equal("B4", Assert.Single(request.Books).Id);
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "B2")]
    public async Task A_metered_connection_downloads_only_when_allowed(bool isAllowed, string wanted)
    {
        await using var context = await Context.CreateAsync(nextBooks: 1, removeRead: true);
        await context.Host.Settings.UpdateSettingsAsync(settings => settings.AllowMeteredKomgaDownloads = isAllowed);
        context.Network.IsMetered = true;
        var read = await context.AddAsync("B1", read: true, completed: true);
        context.Requests.Clear();

        await context.Service.RunAsync();

        Assert.Equal(wanted, string.Join(' ', context.Requests.SelectMany(request => request.Books).Select(book => book.Id).Distinct()));
        // It tells where the user is in the series until B2 is here
        Assert.True(await context.IsThereAsync(read));
    }

    [Fact]
    public async Task A_book_deleted_unread_does_not_come_back_until_it_is_downloaded_again()
    {
        await using var context = await Context.CreateAsync(nextBooks: 2);
        await context.AddAsync("B1", read: true);
        await context.Host.Library.DeleteComicAsync(await context.AddAsync("B2"));

        await context.Service.RunAsync();
        // Not B4 instead of B2
        Assert.Equal("B3", context.Wanted);

        await context.Host.Database.DeleteDismissedDownloadAsync(ServerId, "B2");
        context.Requests.Clear();
        await context.Service.RunAsync();
        Assert.Equal("B2 B3", context.Wanted);
    }

    [Fact]
    public async Task A_read_download_is_removed_once_the_next_books_are_there()
    {
        await using var context = await Context.CreateAsync(nextBooks: 1, removeRead: true);
        var read = await context.AddAsync("B1", read: true, completed: true);

        await context.Service.RunAsync();
        Assert.Equal("B2", context.Wanted);
        Assert.True(await context.IsThereAsync(read));

        var next = await context.AddAsync("B2");
        await context.Service.RunAsync();
        Assert.False(await context.IsThereAsync(read));
        Assert.True(await context.IsThereAsync(next));
    }

    [Fact]
    public async Task Progress_the_server_does_not_have_yet_is_sent_before_the_comic_is_removed()
    {
        await using var context = await Context.CreateAsync(removeRead: true);
        var comic = await context.AddAsync("B1");
        await context.Host.Library.UpdateReadingProgressAsync(comic, 19);

        context.IsOffline = true;
        await context.Service.RunAsync();
        Assert.True(await context.IsThereAsync(comic));

        context.IsOffline = false;
        await context.Service.RunAsync();
        Assert.Contains("B1", context.ReadOnServer);
        Assert.False(await context.IsThereAsync(comic));
    }

    [Fact]
    public async Task Only_read_downloads_the_server_still_has_are_removed()
    {
        await using var context = await Context.CreateAsync(removeRead: true);
        var kept = new Dictionary<string, Comic>
        {
            ["own comic"] = await context.AddAsync("B1", read: true, completed: true, configure: comic => comic.Source = ComicSource.Local),
            ["unread"] = await context.AddAsync("B2", read: true),
            ["favorite"] = await context.AddAsync("B3", read: true, completed: true, configure: comic => comic.IsFavorite = true),
            ["read before the option"] = await context.AddAsync("B4", read: true, completed: true, configure: comic =>
            {
                comic.AddedDate = DateTime.UtcNow.AddDays(-9);
                comic.ReadProgressLastModified = DateTime.UtcNow.AddDays(-2);
            }),
            ["read before the download"] = await context.AddAsync("B5", read: true, completed: true, configure: comic => comic.AddedDate = DateTime.UtcNow),
            ["not on the server"] = await context.AddAsync("B9", read: true, completed: true),
            ["server was removed"] = await context.AddAsync("B8", read: true, completed: true, configure: comic => comic.ServerId = null)
        };
        var inReader = await context.AddAsync("B6", read: true, completed: true);
        context.Sync.ReaderComicId = inReader.Id;

        await context.Service.RunAsync();

        foreach (var (reason, comic) in kept)
        {
            Assert.True(await context.IsThereAsync(comic), reason);
        }
        Assert.True(await context.IsThereAsync(inReader));
    }

    [Fact]
    public async Task A_read_download_changed_on_the_device_is_kept()
    {
        await using var context = await Context.CreateAsync(removeRead: true);
        var edited = await context.AddAsync("B1", read: true, completed: true);
        File.SetLastWriteTimeUtc(edited.FilePath, DateTime.UtcNow.AddHours(-2));
        var retyped = await context.AddAsync("B2", read: true, completed: true);
        await context.Host.Database.SavePageTypeFixAsync(new PageTypeFix { ComicId = retyped.Id, PageIndex = 1 });

        await context.Service.RunAsync();

        Assert.True(await context.IsThereAsync(edited));
        Assert.True(await context.IsThereAsync(retyped));
    }

    [Fact]
    public async Task Removing_a_read_download_does_not_dismiss_the_book()
    {
        await using var context = await Context.CreateAsync(removeRead: true);
        var read = await context.AddAsync("B1", read: true, completed: true);

        await context.Service.RunAsync();

        Assert.False(await context.IsThereAsync(read));
        Assert.Empty(await context.Host.Database.GetDismissedDownloadsAsync(ServerId));
    }

    [Fact]
    public async Task Wanted_books_are_queued_once_and_a_cancelled_one_is_dismissed()
    {
        await using var context = await Context.CreateAsync(nextBooks: 2);
        var host = context.Host;
        await context.AddAsync("B1", read: true);
        var viewModel = new KomgaViewModel(host.KomgaApiServiceFactory, host.Library, new ImportQueueService(), host.Settings, host.Database,
            new ExternalLinkService(), new StripWolfCatalogueService(host.Database), new ComicBookCoverViewModel(host.Settings, host.Library, host.Reader,
                new PanelFixService(host.Database, host.Reader, new ComicPanelDataService(host.Reader), host.KomgaApiServiceFactory, host.Settings)), new ReadingMarkService(host.Database, host.KomgaApiServiceFactory, host.Settings))
        {
            IsDownloadQueuePaused = true
        };
        await context.Service.RunAsync();
        var request = Assert.Single(context.Requests);

        viewModel.QueueNextBooks(request);
        viewModel.QueueNextBooks(request);

        Assert.Equal(["B2", "B3"], viewModel.DownloadQueueItems.Select(item => item.Id));
        Assert.All(viewModel.DownloadQueueItems, item => Assert.Equal("Loopback", item.ServerName));

        viewModel.CancelDownloadCommand.Execute(viewModel.DownloadQueueItems[0]);
        for (var attempt = 0; attempt < 100 && (await host.Database.GetDismissedDownloadsAsync(ServerId)).Count == 0; attempt++)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }
        context.Requests.Clear();
        await context.Service.RunAsync();
        Assert.Equal("B3", context.Wanted);
        viewModel.CancelAllDownloadsCommand.Execute(null);
    }
}
