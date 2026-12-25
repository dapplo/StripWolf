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
using System.Text;
using StripWolf.Core.Controls;
using StripWolf.Core.Models;
using StripWolf.Core.Services;
using StripWolf.Core.ViewModels;
using StripWolf.Formats.Panels;
using Xunit;

namespace StripWolf.Core.Tests;

public sealed class PanelFixServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly KomgaServer Server = new() { Id = 1, Name = "Home", BaseUrl = "https://comics.example.org", ApiKey = "key", Type = ServerType.StripWolf };

    private static PanelFixService CreateService(TestServiceHost host) =>
        new(host.Database, host.Reader, new ComicPanelDataService(host.Reader), host.KomgaApiServiceFactory, host.Settings);

    private static async Task<Comic> AddComicAsync(TestServiceHost host, string path, int pageCount = 4, string? remoteBookId = null)
    {
        var comic = new Comic
        {
            Title = "Fixed",
            FilePath = path,
            PageCount = pageCount,
            Source = remoteBookId is null ? ComicSource.Local : ComicSource.Server,
            RemoteBookId = remoteBookId,
            ServerId = remoteBookId is null ? null : Server.Id
        };
        await host.Database.SaveComicAsync(comic);
        return comic;
    }

    private static string CreateCbz(TestServiceHost host, string name = "fix.cbz")
    {
        var path = host.Temp.Combine(name);
        TestFiles.CreateZip(path, TestFiles.ExpectedPageNames.Select(page => (page, TestFiles.PageBytes(page))).ToArray());
        return path;
    }

    [Fact]
    public async Task Fix_IsStored_AndReadBack_AsTheReadersPanels()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var comic = await AddComicAsync(host, CreateCbz(host));
        var service = CreateService(host);

        await service.SaveFixAsync(comic.Id, 1, "page2.png", [new Panel(0, 0, 1, 0.5), new Panel(0, 0.5, 1, 0.5)]);

        // A new service reads it from the database
        var info = await CreateService(host).GetPanelsAsync(comic.Id, 1);
        Assert.NotNull(info);
        Assert.True(info.IsFromComicPanelData);
        Assert.Equal(2, info.Panels.Count);
        Assert.Equal((0, 0.5, 1, 0.5), (info.Panels[1].X, info.Panels[1].Y, info.Panels[1].Width, info.Panels[1].Height));
        Assert.Null(await service.GetPanelsAsync(comic.Id, 0));
        Assert.True(await service.HasFixesAsync(comic.Id));
    }

    [Fact]
    public async Task Fix_WithoutPanels_ShowsTheWholePage()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var comic = await AddComicAsync(host, CreateCbz(host));
        var service = CreateService(host);

        await service.SaveFixAsync(comic.Id, 0, null, []);

        var info = await service.GetPanelsAsync(comic.Id, 0);
        Assert.NotNull(info);
        Assert.True(info.IsSplashPage);
        var panel = Assert.Single(info.Panels);
        Assert.Equal((0, 0, 1, 1), (panel.X, panel.Y, panel.Width, panel.Height));
    }

    [Fact]
    public async Task RemoveFix_And_DeletingTheComic_ForgetTheFixes()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var comic = await AddComicAsync(host, CreateCbz(host));
        var service = CreateService(host);
        await service.SaveFixAsync(comic.Id, 0, null, [new Panel(0, 0, 1, 1)]);
        await service.SaveFixAsync(comic.Id, 1, null, [new Panel(0, 0, 1, 1)]);

        await service.RemoveFixAsync(comic.Id, 0);
        Assert.Null(await service.GetPanelsAsync(comic.Id, 0));

        await host.Database.DeleteComicAsync(comic);
        Assert.Empty(await host.Database.GetPanelFixesAsync(comic.Id));
    }

    [Fact]
    public void Clean_ClampsToThePage_AndDropsTinyPanels()
    {
        var cleaned = PanelFixService.Clean([new Panel(-0.1, 0.5, 0.5, 0.8), new Panel(0.2, 0.2, 0.001, 0.5)]);

        var panel = Assert.Single(cleaned);
        Assert.Equal((0, 0.5, 0.5, 0.5), (panel.X, panel.Y, panel.Width, panel.Height));
    }

    [Fact]
    public async Task SaveIntoFile_WritesAnAcbfTheReaderUses_AndMarksTheFixesSaved()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var path = CreateCbz(host);
        var comic = await AddComicAsync(host, path);
        var service = CreateService(host);
        await service.SaveFixAsync(comic.Id, 1, "page2.png", [new Panel(0, 0, 1, 0.5), new Panel(0, 0.5, 1, 0.5)]);
        Assert.Equal(new PanelFixSummary(1, 1, 0, true, false), await service.GetSummaryAsync(comic));

        Assert.Equal(1, await service.SaveIntoFileAsync(comic, Ct));

        Assert.Contains("book.acbf", TestFiles.ZipEntryNames(path));
        Assert.False(File.Exists(path + ".panels.partial"));
        // The pages are untouched, the reader reads the panels from the file
        Assert.Equal(TestFiles.PageBytes("page2.png"), TestFiles.ReadZipEntry(path, "page2.png"));
        var fromFile = await new ComicPanelDataService(host.Reader).GetPanelsAsync(path, 1, TestFiles.PageBytes("page2.png"));
        Assert.NotNull(fromFile);
        Assert.Equal(2, fromFile.Panels.Count);
        Assert.Equal(0.5, fromFile.Panels[1].Y, 3);
        Assert.Equal(new PanelFixSummary(1, 0, 0, true, false), await service.GetSummaryAsync(comic));
        Assert.Equal(new FileInfo(path).Length, comic.FileSize);
    }

    [Fact]
    public async Task SaveIntoFile_OfAnotherFormat_IsRefused()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var comic = await AddComicAsync(host, TestFiles.Get(TestFiles.Cbt));
        var service = CreateService(host);
        await service.SaveFixAsync(comic.Id, 0, null, [new Panel(0, 0, 1, 1)]);

        Assert.False((await service.GetSummaryAsync(comic)).CanSaveIntoFile);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveIntoFileAsync(comic, Ct));
    }

    private static (KomgaApiService Api, FakeKomgaServer Fake) CreateApi(Func<RecordedRequest, HttpResponseMessage> responder)
    {
        var fake = new FakeKomgaServer(responder);
        var api = new KomgaApiService(fake.CreateHandler);
        api.Configure(Server);
        return (api, fake);
    }

    private static HttpResponseMessage Book(int pages) =>
        FakeKomgaServer.Json("""{"id": "B1", "seriesId": "S1", "name": "Fixed", "media": {"status": "READY", "pagesCount": """ + pages + "}}");

    [Fact]
    public async Task Send_PutsTheFixedPages_ByPageNumber_AndOnlyOnce()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var comic = await AddComicAsync(host, CreateCbz(host), remoteBookId: "B1");
        var service = CreateService(host);
        await service.SaveFixAsync(comic.Id, 2, null, [new Panel(0.5, 0, 0.5, 1), new Panel(0, 0, 0.5, 1)]);
        var (api, fake) = CreateApi(request => request.Method == HttpMethod.Get ? Book(4) : FakeKomgaServer.Json("""{"number": 3}"""));

        var result = await service.SendAsync(api, comic, null, Ct);

        Assert.Equal(new PanelSendResult(PanelSendOutcome.Sent, 1), result);
        var put = Assert.Single(fake.Requests, request => request.Method == HttpMethod.Put);
        Assert.Equal("/api/stripwolf/v1/books/B1/panels/3", put.Path);
        Assert.Contains("\"reviewed\":true", put.Body);
        Assert.Contains("\"x\":0.5", put.Body);

        // Sent already: nothing more to send
        Assert.Equal(new PanelSendResult(PanelSendOutcome.Sent, 0), await service.SendAsync(api, comic, null, Ct));
        Assert.Single(fake.Requests, request => request.Method == HttpMethod.Put);
    }

    [Fact]
    public async Task Send_WithoutTheRight_SaysSo_AndKeepsTheFixPending()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var comic = await AddComicAsync(host, CreateCbz(host), remoteBookId: "B1");
        var service = CreateService(host);
        await service.SaveFixAsync(comic.Id, 0, null, [new Panel(0, 0, 1, 1)]);
        var (api, _) = CreateApi(request => request.Method == HttpMethod.Get ? Book(4) : FakeKomgaServer.Status(HttpStatusCode.Forbidden));

        Assert.Equal(PanelSendOutcome.NotAllowed, (await service.SendAsync(api, comic, null, Ct)).Outcome);
        Assert.False((await service.GetFixesAsync(comic.Id))[0].SentToServer);
    }

    [Fact]
    public async Task Send_ToAServerFileWithOtherPages_IsRefused()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var comic = await AddComicAsync(host, CreateCbz(host), remoteBookId: "B1");
        var service = CreateService(host);
        await service.SaveFixAsync(comic.Id, 0, null, [new Panel(0, 0, 1, 1)]);
        var (api, fake) = CreateApi(_ => Book(5));

        Assert.Equal(PanelSendOutcome.OtherFile, (await service.SendAsync(api, comic, null, Ct)).Outcome);
        Assert.DoesNotContain(fake.Requests, request => request.Method == HttpMethod.Put);

        comic.RemoteFileReplaced = true;
        Assert.Equal(PanelSendOutcome.OtherFile, (await service.SendAsync(api, comic, null, Ct)).Outcome);
    }

    private const string InfoXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <ComicInfo><Title>Kept</Title><Pages><Page Image="1" DoublePage="true" Bookmark="Here" /><Page Image="3" Type="Story" /></Pages></ComicInfo>
        """;

    private static string CreateCbzWithInfo(TestServiceHost host)
    {
        var path = host.Temp.Combine("info.cbz");
        TestFiles.CreateZip(path, [.. TestFiles.ExpectedPageNames.Select(page => (page, TestFiles.PageBytes(page))), ("ComicInfo.xml", Encoding.UTF8.GetBytes(InfoXml))]);
        return path;
    }

    [Fact]
    public async Task PageType_IsStored_ReadBack_AndForgotten()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var comic = await AddComicAsync(host, CreateCbz(host));
        var service = CreateService(host);

        await service.SavePageTypeAsync(comic.Id, 3, "page4.png", ComicPageType.Advertisement);
        await service.SavePageTypeAsync(comic.Id, 0, null, null);

        // A new service reads them from the database; a type is no panel fix, so the comic doesn't open in guided reading for it
        var types = await CreateService(host).GetPageTypesAsync(comic.Id);
        Assert.Equal(ComicPageType.Advertisement, types[3]);
        Assert.Null(types[0]);
        Assert.Equal(2, types.Count);
        Assert.False(await service.HasFixesAsync(comic.Id));

        await service.RemoveFixAsync(comic.Id, 3);
        Assert.False((await service.GetPageTypesAsync(comic.Id)).ContainsKey(3));
        await host.Database.DeleteComicAsync(comic);
        Assert.Empty(await host.Database.GetPageTypeFixesAsync(comic.Id));
    }

    [Fact]
    public async Task SaveIntoFile_WritesPageTypes_IntoTheComicInfo_AndKeepsTheRest()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var path = CreateCbzWithInfo(host);
        var comic = await AddComicAsync(host, path);
        var service = CreateService(host);
        await service.SavePageTypeAsync(comic.Id, 1, null, ComicPageType.Advertisement);
        await service.SavePageTypeAsync(comic.Id, 3, null, null);
        Assert.Equal(new PanelFixSummary(2, 2, 0, true, false), await service.GetSummaryAsync(comic));

        Assert.Equal(2, await service.SaveIntoFileAsync(comic, Ct));

        var info = await host.Library.GetComicInfoAsync(path);
        Assert.Equal("Kept", info?.Title);
        var page = Assert.Single(info!.Pages!, page => page.Image == 1);
        Assert.Equal((ComicPageType.Advertisement, true, "Here"), (page.Type, page.DoublePage, page.Bookmark));
        Assert.Null(Assert.Single(info.Pages!, page => page.Image == 3).Type);
        Assert.DoesNotContain("book.acbf", TestFiles.ZipEntryNames(path));
        Assert.Equal(new PanelFixSummary(2, 0, 0, true, false), await service.GetSummaryAsync(comic));
    }

    [Fact]
    public async Task SaveIntoFile_WithoutAComicInfo_KeepsTheTypeInTheApp()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var path = CreateCbz(host);
        var comic = await AddComicAsync(host, path);
        var service = CreateService(host);
        await service.SavePageTypeAsync(comic.Id, 3, null, ComicPageType.Advertisement);

        Assert.Equal(new PanelFixSummary(1, 0, 0, true, false), await service.GetSummaryAsync(comic));
        Assert.Equal(0, await service.SaveIntoFileAsync(comic, Ct));

        // With panels to write the type still waits
        await service.SaveFixAsync(comic.Id, 1, null, [new Panel(0, 0, 1, 0.5)]);
        Assert.Equal(1, await service.SaveIntoFileAsync(comic, Ct));
        Assert.False(Assert.Single(await host.Database.GetPageTypeFixesAsync(comic.Id)).SavedInFile);
    }

    [Fact]
    public async Task Send_OfOnePage_SendsItsType_WithTheServersDoublePageFlag()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var comic = await AddComicAsync(host, CreateCbz(host), remoteBookId: "B1");
        var service = CreateService(host);
        await service.SavePageTypeAsync(comic.Id, 3, null, ComicPageType.Advertisement);
        await service.SaveFixAsync(comic.Id, 0, null, [new Panel(0, 0, 1, 1)]);
        var (api, fake) = CreateApi(request => request.Method == HttpMethod.Put ? FakeKomgaServer.Status(HttpStatusCode.NoContent)
            : request.Path.EndsWith("/pages", StringComparison.Ordinal) ? FakeKomgaServer.Json("""[{"number": 3}, {"number": 4, "doublePage": true}]""")
            : Book(4));

        Assert.Equal(new PanelSendResult(PanelSendOutcome.Sent, 1), await service.SendAsync(api, comic, 3, Ct));

        var put = Assert.Single(fake.Requests, request => request.Method == HttpMethod.Put);
        Assert.Equal("/api/stripwolf/v1/books/B1/pages/4/type", put.Path);
        Assert.Contains("\"type\":\"Advertisement\"", put.Body);
        Assert.Contains("\"doublePage\":true", put.Body);
        // The other page's fix waits until it is sent on request
        Assert.False((await service.GetFixesAsync(comic.Id))[0].SentToServer);
        Assert.True(Assert.Single(await host.Database.GetPageTypeFixesAsync(comic.Id)).SentToServer);
    }

    [Fact]
    public async Task Send_OfAPageChangedMeanwhile_KeepsTheNewChangePending()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var comic = await AddComicAsync(host, CreateCbz(host), remoteBookId: "B1");
        var service = CreateService(host);
        await service.SaveFixAsync(comic.Id, 0, null, [new Panel(0, 0, 1, 0.5)]);
        var (api, _) = CreateApi(request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return Book(4);
            }

            // The user changes the page again while the first change is on its way
            Task.Run(() => service.SaveFixAsync(comic.Id, 0, null, [new Panel(0, 0, 1, 1)]), Ct).GetAwaiter().GetResult();
            return FakeKomgaServer.Status(HttpStatusCode.NoContent);
        });

        Assert.Equal(PanelSendOutcome.Sent, (await service.SendAsync(api, comic, null, Ct)).Outcome);

        var stored = Assert.Single(await host.Database.GetPanelFixesAsync(comic.Id));
        Assert.False(stored.SentToServer);
        Assert.Equal(1, Assert.Single(PanelCodec.Decode(stored.Panels)).Height);
    }

    [Theory]
    [InlineData("""["USER", "PANEL_EDIT"]""", true)]
    [InlineData("""["ADMIN"]""", true)]
    [InlineData("""["USER"]""", false)]
    public async Task CanEditPages_IsTheUsersRight(string roles, bool expected)
    {
        var (api, fake) = CreateApi(_ => FakeKomgaServer.Json("""{"id": "U1", "roles": """ + roles + "}"));

        Assert.Equal(expected, await api.CanEditPagesAsync(Ct));
        Assert.Equal("/api/stripwolf/v1/users/me", Assert.Single(fake.Requests).Path);
    }

    [Fact]
    public async Task BackCover_IsNotAPageMarkedAsAdvertisementInTheApp()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var comic = await AddComicAsync(host, CreateCbz(host));
        comic.Format = ComicFormat.Cbz;
        var service = CreateService(host);
        await service.SavePageTypeAsync(comic.Id, 3, null, ComicPageType.Advertisement);

        var (types, hidden) = await new LocalComicCoverSource(comic, host.Library, host.Reader, service).PageFactsAsync();

        Assert.Equal(3, StripWolf.Formats.Images.BookCovers.BackCoverPage(types, hidden, skipAdvertisements: true));
    }

    [Fact]
    public void Editor_Load_IsNoChange_AndNeverReplacesTheUsersBoxes()
    {
        var editor = new PanelFixEditor(0, []);
        editor.Load([new PanelFixBox { Width = 1, Height = 0.5 }]);
        Assert.False(editor.IsChanged);
        Assert.Equal(0, editor.SelectedIndex);

        editor.Clear();
        editor.Load([new PanelFixBox { Width = 1, Height = 1 }]);
        Assert.Empty(editor.Boxes);
        Assert.True(editor.IsChanged);
    }

    [Fact]
    public void Editor_AddsMovesReordersAndDeletes_WithinThePage()
    {
        var editor = new PanelFixEditor(0, [new PanelFixBox { X = 0, Y = 0, Width = 1, Height = 0.5 }]);

        editor.Add(0.9, 0.9, 0.5, 0.5);
        Assert.Equal(1, editor.SelectedIndex);
        Assert.Equal((0.5, 0.5), (editor.Boxes[1].X, editor.Boxes[1].Y));

        editor.MoveSelected(-1);
        Assert.Equal(0, editor.SelectedIndex);
        Assert.Equal(0.5, editor.Boxes[0].X);
        Assert.False(editor.CanMoveEarlier);
        Assert.True(editor.CanMoveLater);

        Assert.Equal(0, editor.HitTest(0.75, 0.75));
        Assert.Equal(1, editor.HitTest(0.1, 0.1));
        Assert.Equal(-1, editor.HitTest(0.1, 0.9));

        editor.RemoveSelected();
        var panel = Assert.Single(editor.ToPanels());
        Assert.Equal((0, 0, 1, 0.5), (panel.X, panel.Y, panel.Width, panel.Height));
        Assert.True(editor.IsChanged);

        editor.Clear();
        Assert.Empty(editor.ToPanels());
        Assert.False(editor.HasSelection);
    }

    [Fact]
    public void Canvas_Resize_KeepsTheOppositeCorner()
    {
        var box = new PanelFixBox { X = 0.2, Y = 0.2, Width = 0.4, Height = 0.4 };

        var grown = PanelFixCanvas.Resize(box, 2, new Avalonia.Point(0.9, 0.7));
        Assert.Equal((0.2, 0.2, 0.7, 0.5), (grown.X, grown.Y, Math.Round(grown.Width, 6), Math.Round(grown.Height, 6)));

        // Dragged past the opposite corner: the box flips instead of turning negative
        var flipped = PanelFixCanvas.Resize(box, 0, new Avalonia.Point(0.8, 0.1));
        Assert.Equal((0.6, 0.1, 0.2, 0.5), (Math.Round(flipped.X, 6), flipped.Y, Math.Round(flipped.Width, 6), Math.Round(flipped.Height, 6)));
    }
}
