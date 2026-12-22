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
using StripWolf.Core.Models;
using StripWolf.Core.Services;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>The one source of a comic's details, for comics whose file can be changed (CBZ) and those whose file cannot</summary>
public sealed class ComicDetailsServiceTests
{
    private const string Isbn = "9789050560146";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class NoCatalogues : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });
    }

    private sealed class Details : IDisposable
    {
        private readonly ComicLookupService _lookup;

        public Details(TestServiceHost host)
        {
            var barcodes = new ComicBarcodeService(host.Database, host.Reader, host.Library, host.Settings, host.AppEvents);
            _lookup = new ComicLookupService(host.Database, host.Library, host.Settings, barcodes, new NoCatalogues(), TimeProvider.System, requestIntervalMilliseconds: 0);
            Service = new ComicDetailsService(host.Database, host.Library, barcodes, _lookup);
        }

        public ComicDetailsService Service { get; }

        public void Dispose() => _lookup.Dispose();
    }

    private static async Task<Comic> ImportCbtAsync(TestServiceHost host) =>
        await host.Library.ImportLocalComicAsync(host.Temp.CopyFixture(TestFiles.Cbt, "Adrianus 02.cbt"));

    [Fact]
    public async Task FoundIsbnAndCatalogueDetails_ShowWithoutAnyComicInfo()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var path = host.Temp.Combine("Adrianus 02.cbz");
        TestFiles.CreateZip(path, ("1.png", TestFiles.FakePdfPageBytes()[0]));
        var comic = await host.Library.ImportLocalComicAsync(path);
        await host.Database.SaveComicBarcodeAsync(new ComicBarcode { ComicId = comic.Id, Code = Isbn, Isbn = Isbn, Page = 4, FromText = true });
        await host.Database.SaveComicLookupAsync(new ComicLookup
        {
            ComicId = comic.Id, Code = Isbn, Result = ComicLookupResult.Found, Sources = "KB", Links = "https://example.org/1",
            Record = System.Text.Json.JsonSerializer.Serialize(new { Source = "KB", Language = "nl" })
        });
        // what the background lookup writes into the library's entry
        var entry = (await host.Database.GetComicAsync(comic.Id))!;
        (entry.Title, entry.SeriesName, entry.Authors, entry.Publisher, entry.ReleaseDate) = ("De 4 ballen van de duivel", "Adrianus", "Eric P. Schreurs", "Espee", new DateTime(1983, 1, 1));
        await host.Database.SaveComicAsync(entry);
        using var details = new Details(host);

        // the comic object is the one from before the lookup, as an open reader has it
        var shown = await details.Service.GetAsync(comic);

        Assert.Equal(("De 4 ballen van de duivel", "Adrianus", "Writer: Eric P. Schreurs", "Espee", "1983"), (shown.Title, shown.Series, shown.Creators, shown.Publisher, shown.Released));
        Assert.Equal("ISBN " + Isbn, shown.Code);
        Assert.Equal("https://example.org/1", Assert.Single(shown.Catalogues).Url);
        // the editor starts with the same
        Assert.Equal(shown with { Catalogues = [] }, ComicDetails.From(await details.Service.GetInfoAsync(comic), []));
    }

    [Fact]
    public async Task SavingAComicThatIsNoCbz_KeepsEverythingInTheApp_AndLeavesTheFileAlone()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var comic = await ImportCbtAsync(host);
        var file = await File.ReadAllBytesAsync(comic.FilePath, Ct);
        using var details = new Details(host);
        var info = await details.Service.GetInfoAsync(comic);
        (info.Title, info.Summary, info.Writer, info.Genre, info.LanguageISO, info.GTIN) = ("New title", "Text", "A Writer", "Humor", "nl", Isbn);
        var changed = 0;
        details.Service.Changed += (_, id) => changed += id == comic.Id ? 1 : 0;

        Assert.False(await details.Service.SaveAsync(comic, info));

        Assert.Equal(1, changed);
        Assert.Equal(file, await File.ReadAllBytesAsync(comic.FilePath, Ct));
        var shown = await details.Service.GetAsync(comic);
        Assert.Equal(("New title", "Text", "Writer: A Writer, Penciller: Bob Penciller", "Humor", "nl", "ISBN " + Isbn), (shown.Title, shown.Summary, shown.Creators, shown.Genre, shown.Language, shown.Code));

        // cleared details stay cleared, and the second edit starts with the first one's values
        info = await details.Service.GetInfoAsync(comic);
        Assert.Equal("Humor", info.Genre);
        info.Summary = null;
        await details.Service.SaveAsync(comic, info);
        shown = await details.Service.GetAsync(comic);
        Assert.Null(shown.Summary);
        Assert.Equal("Humor", shown.Genre);

        // "Edit as CBZ…" asks by file
        Assert.Equal("Humor", (await details.Service.GetInfoAsync(comic.FilePath))!.Genre);
        Assert.Null(await details.Service.GetInfoAsync(host.Temp.Combine("other.cbt")));

        await host.Database.DeleteComicAsync(comic);
        Assert.Null(await host.Database.GetStoredComicInfoAsync(comic.Id));
    }

    [Fact]
    public async Task SavingACbz_WritesTheFile_AndKeepsNothingInTheApp()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var comic = await host.Library.ImportLocalComicAsync(host.Temp.CopyFixture(TestFiles.CbzWithComicInfo, "a.cbz"));
        using var details = new Details(host);
        var info = await details.Service.GetInfoAsync(comic);
        info.Genre = "Adventure";

        Assert.True(await details.Service.SaveAsync(comic, info));

        Assert.Null(await host.Database.GetStoredComicInfoAsync(comic.Id));
        Assert.Equal("Adventure", (await host.Library.GetComicInfoAsync(comic.FilePath))!.Genre);
        Assert.Equal("Adventure", (await details.Service.GetAsync(comic)).Genre);
    }
}
