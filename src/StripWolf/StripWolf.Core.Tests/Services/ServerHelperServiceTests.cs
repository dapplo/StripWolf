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
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using StripWolf.Core.Helping;
using StripWolf.Core.Models;
using StripWolf.Core.Services;
using StripWolf.Core.TextRecognition;
using StripWolf.Core.ViewModels;
using StripWolf.Formats.Ocr;
using StripWolf.Helpers;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>"Help a server": the app as a helper of a StripWolf Server that is played by <see cref="FakeServer"/>, in the server's own messages</summary>
public sealed class ServerHelperServiceTests
{
    private const string Address = "http://nas:25600";
    private const string Isbn = "9789024579136";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A server that lends its books, again when a helper that started over does not hold them any more, and keeps the results</summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        private readonly ConcurrentDictionary<string, HelperBook> _books = new();

        public const string Key = "the-helpers-key";

        public ConcurrentDictionary<string, HelperResult> Results { get; } = new();
        public ConcurrentQueue<HelperWorkRequest> Requests { get; } = new();
        public Func<int, byte[]?> Page { get; set; } = _ => null;
        public int PagesSent;
        public HelperVersions Versions { get; set; } = HelperVersions.Of(ComicBarcodeService.ReaderVersion);
        public HelperFolder[] Folders { get; init; } = [new("Comics", "/comics")];
        public bool Forgotten { get; private set; }

        public void Lend(HelperBook book) => _books[book.Id] = book;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath[HelperProtocol.Path.Length..];
            if (path == "/pair")
            {
                var pair = await request.Content!.ReadFromJsonAsync(HelperJsonContext.Default.HelperPairRequest, cancellationToken);
                return pair!.Code == "ABCD-EFGH" ? Json(new HelperPairAnswer("1", Key, "StripWolf", "1.0"), HelperJsonContext.Default.HelperPairAnswer) : new HttpResponseMessage(HttpStatusCode.BadRequest);
            }
            Assert.Equal("Bearer " + Key, request.Headers.Authorization!.ToString());
            if (request.Method == HttpMethod.Delete)
            {
                Forgotten = true;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            if (path == "/folders")
            {
                return Json(new HelperFolders(Folders), HelperJsonContext.Default.HelperFolders);
            }
            if (path == "/work")
            {
                var work = (await request.Content!.ReadFromJsonAsync(HelperJsonContext.Default.HelperWorkRequest, cancellationToken))!;
                Requests.Enqueue(work);
                foreach (var result in work.Results ?? [])
                {
                    Results[result.BookId] = result;
                    _books.TryRemove(result.BookId, out _);
                }
                var refused = work.Versions == Versions ? null : HelperRefusals.Version;
                HelperBook[] books = refused is null ? [.. _books.Values.Where(book => work.Holding?.Contains(book.Id) != true).Take(work.Wanted)] : [];
                return Json(new HelperWorkAnswer(refused, Versions, "9.9.9+abc", books, [new HelperLibrary("library", [], [], 3, 960)], [], 1,
                    [new HelperWaiting("library", "Comics", _books.Count, 0)]), HelperJsonContext.Default.HelperWorkAnswer);
            }
            Interlocked.Increment(ref PagesSent);
            return Page(int.Parse(path[(path.LastIndexOf('/') + 1)..])) is { } page
                ? new HttpResponseMessage { Content = new ByteArrayContent(page) }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Json<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) =>
            new() { Content = JsonContent.Create(value, type) };
    }

    private sealed class FakeNetwork : IHomeNetwork
    {
        public bool IsHome { get; set; } = true;

        public Task<bool> IsHomeAsync(string server, IEnumerable<string> folders, CancellationToken cancellationToken) => Task.FromResult(IsHome);
    }

    private sealed class Setup : IAsyncDisposable
    {
        public required TestServiceHost Host { get; init; }
        public required FakeServer Server { get; init; }
        public required FakeNetwork Network { get; init; }
        public required TextRecognitionService Recognition { get; init; }
        public required TextRecognitionServiceTests.FakeRecognizer Recognizer { get; init; }
        public required ComicTextService Text { get; init; }
        public required ServerHelperService Helper { get; init; }

        /// <summary>The folder on this computer that is the server's /comics</summary>
        public string Share => Host.Temp.CreateDirectory("share");

        public static async Task<Setup> CreateAsync(string text = "", FakeServer? server = null)
        {
            var host = await TestServiceHost.CreateAsync();
            server ??= new FakeServer();
            var network = new FakeNetwork();
            var recognizer = new TextRecognitionServiceTests.FakeRecognizer { Text = text };
            var recognition = TextRecognitionServiceTests.Create(recognizer, new TextRecognitionServiceTests.FakeDownload(), host.Temp.Combine("app-data"));
            var barcodes = new ComicBarcodeService(host.Database, host.Reader, host.Library, host.Settings, host.AppEvents);
            var textService = new ComicTextService(host.Database, host.Reader, host.Settings, barcodes, recognition);
            return new Setup
            {
                Host = host,
                Server = server,
                Network = network,
                Recognition = recognition,
                Recognizer = recognizer,
                Text = textService,
                Helper = new ServerHelperService(host.Settings, textService, recognition, new ServerHelperProgram(host.PdfRenderer, recognition, host.Settings, network), TimeProvider.System, server)
            };
        }

        public async Task HelpAsync(bool readText = false, string? folder = null)
        {
            Helper.Start(Task.CompletedTask);
            await Helper.PairAsync("nas:25600", "ABCD-EFGH", readText, Ct);
            Assert.Null(Helper.State.Problem);
            if (readText)
            {
                await UntilAsync(() => Recognition.State == TextRecognitionState.Ready);
            }
            var folders = await Helper.FoldersAsync(Ct);
            Assert.All(await Helper.SetFoldersAsync([.. folders.Select(place => place with { Local = folder ?? Share })], Ct), place => Assert.True(place.Found || folder == ""));
        }

        /// <summary>A comic on the server, known by the checksums of its pages</summary>
        public HelperBook Book(string id, string file, string mediaType, IReadOnlyList<byte[]> pages, bool barcode = true, bool text = false)
        {
            var info = new FileInfo(Path.Combine(Share, file));
            return new HelperBook(id, "library", barcode, text, new HelperFile("/comics/" + file, info.Exists ? info.Length : 1, info.Exists ? info.LastWriteTimeUtc : DateTime.UnixEpoch), null,
                mediaType, false, [.. pages.Select((page, index) => new HelperBookPage(index + 1, "", "image/jpeg", null, null, page.Length, Crc32: System.IO.Hashing.Crc32.HashToUInt32(page)))], null, null, false);
        }

        public async Task<HelperResult> ResultAsync(string id)
        {
            await UntilAsync(() => Server.Results.ContainsKey(id));
            return Server.Results[id];
        }

        public async ValueTask DisposeAsync()
        {
            await Helper.StopAsync();
            Recognition.Dispose();
            await Host.DisposeAsync();
        }
    }

    private static async Task UntilAsync(Func<bool> done)
    {
        for (var tries = 0; !done(); tries++)
        {
            Assert.True(tries < 600, "Nothing happened in 30 seconds");
            await Task.Delay(50, Ct);
        }
    }

    /// <summary>Five pages without a code, or the last with one</summary>
    private static byte[][] Pages(bool barcode) =>
        [.. Enumerable.Range(0, 5).Select(page => ComicBarcodeServiceTests.Page(800, 1200 + page, page == 4 && barcode ? Isbn : null, true))];

    [Fact]
    public async Task A_comic_in_the_shared_folder_is_searched_there()
    {
        await using var setup = await Setup.CreateAsync();
        var pages = Pages(barcode: true);
        // the names say nothing about the order the server has the pages in
        TestFiles.CreateZip(Path.Combine(setup.Share, "a.cbz"), [.. pages.Select((page, index) => ($"{9 - index}.jpg", page))]);
        setup.Server.Lend(setup.Book("a", "a.cbz", "application/zip", pages));

        await setup.HelpAsync();
        var result = await setup.ResultAsync("a");

        Assert.Equal(Isbn, result.Barcode!.Code);
        Assert.Equal(5, result.Barcode.Page);
        Assert.Equal(0, setup.Server.PagesSent);
        // a guest of the server, nothing of the library here
        Assert.Empty(await setup.Host.Database.GetComicsAsync());
        Assert.StartsWith("StripWolf app ", setup.Server.Requests.First().Program);
    }

    [Fact]
    public async Task A_comic_that_is_not_here_is_read_through_the_server()
    {
        await using var setup = await Setup.CreateAsync();
        var pages = Pages(barcode: true);
        setup.Server.Page = number => pages[number - 1];
        setup.Server.Lend(setup.Book("a", "a.cbz", "application/zip", pages));

        await setup.HelpAsync(folder: "");

        Assert.Equal(Isbn, (await setup.ResultAsync("a")).Barcode!.Code);
        Assert.True(setup.Server.PagesSent > 0);
    }

    [Fact]
    public async Task A_pdf_is_drawn_here()
    {
        await using var setup = await Setup.CreateAsync();
        await File.WriteAllTextAsync(Path.Combine(setup.Share, "a.pdf"), "%PDF", Ct);
        setup.Server.Lend(setup.Book("a", "a.pdf", "application/pdf", setup.Host.PdfRenderer.Pages));

        await setup.HelpAsync();
        var result = await setup.ResultAsync("a");

        Assert.False(result.Unreadable);
        Assert.Equal(0, setup.Server.PagesSent);
        var session = Assert.Single(setup.Host.PdfRenderer.Sessions);
        Assert.NotEmpty(session.RenderedPages);
        Assert.True(session.IsDisposed);
    }

    [Fact]
    public async Task A_printed_isbn_is_read_with_the_downloaded_text_recognition()
    {
        await using var setup = await Setup.CreateAsync("ISBN 978-90-245-7913-6");
        byte[][] pages = [ComicTextServiceTests.Page(text: false), ComicTextServiceTests.Page(text: true), .. Pages(barcode: false)];
        TestFiles.CreateZip(Path.Combine(setup.Share, "a.cbz"), [.. pages.Select((page, index) => ($"{index}.jpg", page))]);
        setup.Server.Lend(setup.Book("a", "a.cbz", "application/zip", pages, text: true));

        await setup.HelpAsync(readText: true);
        var result = await setup.ResultAsync("a");

        Assert.Null(result.Barcode!.Code);
        Assert.Equal(Isbn, result.Text!.Isbn);
        Assert.True(setup.Server.Requests.Last().CanReadText);
        // it reads at the size the server does
        Assert.Equal(960, setup.Recognizer.DetectionSide);
        // the own library is another setting
        Assert.False(setup.Text.IsReady);
    }

    [Fact]
    public async Task The_text_recognition_goes_with_the_last_that_needs_it()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.HelpAsync(readText: true);
        await setup.Host.Settings.UpdateSettingsAsync(settings => settings.ReadImprintPages = false);
        await setup.Text.ApplySettingAsync();
        Assert.Equal(TextRecognitionState.Ready, setup.Recognition.State);

        await setup.Helper.LeaveAsync(Ct);

        await UntilAsync(() => setup.Recognition.State == TextRecognitionState.NotInstalled);
        Assert.True(setup.Server.Forgotten);
        Assert.Equal(HelperSetupStep.Pair, setup.Helper.State.Step);
        Assert.False(File.Exists(Path.Combine(setup.Host.AppDataDirectory, HelperKeyStore.FileName)));
    }

    [Fact]
    public async Task The_key_is_stored_encrypted_and_found_by_the_next_start()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.HelpAsync();

        var file = await File.ReadAllBytesAsync(Path.Combine(setup.Host.AppDataDirectory, HelperKeyStore.FileName), Ct);
        Assert.Equal(-1, file.AsSpan().IndexOf(Encoding.UTF8.GetBytes(FakeServer.Key)));
        Assert.Equal(-1, file.AsSpan().IndexOf("nas"u8));
        var stored = new HelperKeyStore(new SettingsService(setup.Host.AppDataDirectory)).Load()!;
        Assert.Equal((Address, FakeServer.Key), (stored.Server, stored.Key));
        Assert.Equal("/comics", Assert.Single(stored.Folders).Server);
    }

    [Fact]
    public async Task A_wrong_code_and_a_wrong_address_are_said()
    {
        await using var setup = await Setup.CreateAsync();
        setup.Helper.Start(Task.CompletedTask);

        await setup.Helper.PairAsync(Address, "WRONG", true, Ct);
        Assert.Equal(HelperProblem.Code, setup.Helper.State.Problem);
        await setup.Helper.PairAsync("ftp://nas", "ABCD-EFGH", true, Ct);
        Assert.Equal(HelperProblem.Address, setup.Helper.State.Problem);

        Assert.Equal(HelperSetupStep.Pair, setup.Helper.State.Step);
        // nothing is downloaded for a server that is not helped
        Assert.Equal(TextRecognitionState.NotInstalled, setup.Recognition.State);
        Assert.False(setup.Helper.ReadsText);
    }

    [Theory]
    [InlineData(1, HelperFit.HelperOlder)]
    [InlineData(-1, HelperFit.ServerOlder)]
    public async Task Versions_that_do_not_fit_name_the_older_side(int newer, HelperFit expected)
    {
        await using var setup = await Setup.CreateAsync();
        setup.Server.Versions = setup.Server.Versions with { Barcode = setup.Server.Versions.Barcode + newer };
        await setup.HelpAsync();

        await UntilAsync(() => setup.Helper.State.Phase == HelperPhase.OtherVersion);

        Assert.Equal(expected, setup.Helper.State.Fit);
        var view = new ServerHelperViewModel(setup.Helper, setup.Host.Settings, setup.Recognition, TimeProvider.System);
        view.Refresh();
        Assert.Contains("9.9.9", view.PhaseHint);
        Assert.DoesNotContain("abc", view.PhaseHint);
    }

    [Fact]
    public async Task Away_from_home_it_helps_only_when_that_is_allowed()
    {
        await using var setup = await Setup.CreateAsync();
        setup.Network.IsHome = false;
        await setup.HelpAsync();
        await UntilAsync(() => setup.Helper.State.Phase == HelperPhase.NotAllowedHere);
        Assert.Empty(setup.Server.Requests);
        var view = new ServerHelperViewModel(setup.Helper, setup.Host.Settings, setup.Recognition, TimeProvider.System);
        view.Refresh();
        Assert.False(view.OverInternet);
        Assert.NotNull(view.PhaseHint);

        view.OverInternet = true;

        await UntilAsync(() => !setup.Server.Requests.IsEmpty);
        view.Refresh();
        Assert.True(view.OverInternet);
        // the next server is asked about anew
        await setup.Helper.LeaveAsync(Ct);
        Assert.False(setup.Helper.HelpsOverInternet);
    }

    [Fact]
    public async Task The_settings_lead_through_pairing_folders_and_pause()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.Host.Settings.UpdateSettingsAsync(settings => settings.Servers = [new KomgaServer { Id = 1, Name = "NAS", BaseUrl = Address, Type = ServerType.StripWolf }]);
        setup.Helper.Start(Task.CompletedTask);
        var view = new ServerHelperViewModel(setup.Helper, setup.Host.Settings, setup.Recognition, TimeProvider.System);

        view.Show();
        Assert.True(view.IsUnpaired);
        Assert.Equal(Address, view.Address);
        Assert.False(view.PairCommand.CanExecute(null));
        view.ReadText = false;
        view.Code = "ABCD-EFGH";
        await view.PairCommand.ExecuteAsync(null);

        Assert.False(view.IsUnpaired);
        Assert.False(view.IsRunning);
        Assert.Equal("", view.Code);
        await UntilAsync(() => view.Folders.Count == 1);
        view.Folders[0].Local = Path.Combine(setup.Share, "nothing here");
        await view.SaveFoldersCommand.ExecuteAsync(null);
        Assert.NotNull(view.Folders[0].Problem);
        Assert.False(view.IsRunning);
        view.Folders[0].Local = setup.Share;
        await view.SaveFoldersCommand.ExecuteAsync(null);
        Assert.Null(view.Folders[0].Problem);
        Assert.True(view.IsRunning);

        await view.PauseOrResumeCommand.ExecuteAsync(null);
        Assert.True(setup.Helper.State.Paused);
        await view.PauseOrResumeCommand.ExecuteAsync(null);
        Assert.False(setup.Helper.State.Paused);
        view.SelectedSpeed = view.Speeds.Single(speed => speed.Value == SearchSpeeds.Quiet);
        await UntilAsync(() => setup.Helper.State.Speed == SearchSpeeds.Quiet && !view.IsBusy);
        view.Refresh();
        Assert.Equal(SearchSpeeds.Quiet, view.SelectedSpeed!.Value);
    }

    [Theory]
    [InlineData("nas", "http://nas")]
    [InlineData(" nas:25600/ ", "http://nas:25600")]
    [InlineData("https://comics.example.org/", "https://comics.example.org")]
    [InlineData("ftp://nas", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void An_address_may_be_typed_without_http(string? typed, string? expected) => Assert.Equal(expected, ServerHelperService.NormalizeAddress(typed));

    [Theory]
    [InlineData("HelpServer")]
    [InlineData("NextBooks")]
    [InlineData("RemoveReadDownloads")]
    public void Every_language_has_the_texts_with_the_same_values(string prefix)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "StripWolf.Core", "Resources")))
        {
            folder = folder.Parent;
        }
        Assert.NotNull(folder);
        Dictionary<string, string> Texts(string language) => XDocument.Load(Path.Combine(folder.FullName, "StripWolf.Core", "Resources", $"Strings{language}.resx")).Root!
            .Elements("data").Where(text => text.Attribute("name")!.Value.StartsWith(prefix, StringComparison.Ordinal))
            .ToDictionary(text => text.Attribute("name")!.Value, text => string.Join(' ', Regex.Matches(text.Element("value")!.Value, @"\{[^}]*\}").Select(match => match.Value)));
        var english = Texts("");
        Assert.NotEmpty(english);
        Assert.Equal(english.Keys.Order(), typeof(Resources.Loc).GetProperties().Select(property => property.Name).Where(name => name.StartsWith(prefix, StringComparison.Ordinal)).Order());
        foreach (var language in new[] { ".de", ".nl", ".fr", ".es" })
        {
            Assert.Equal(english.OrderBy(text => text.Key), Texts(language).OrderBy(text => text.Key));
        }
    }
}
