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
using System.Text;
using StripWolf.Core.Models;
using StripWolf.Core.Services;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>The catalogue lookup of local comics, against catalogues that answer from memory</summary>
public sealed class ComicLookupServiceTests
{
    private const string Isbn = "9783868690101";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The Deutsche Nationalbibliothek and Open Library; every other host fails the test</summary>
    private sealed class FakeCatalogues : HttpMessageHandler
    {
        public ConcurrentQueue<Uri> Requests { get; } = [];
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public bool Known { get; set; } = true;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(request.RequestUri!);
            var (content, type) = request.RequestUri!.Host switch
            {
                "services.dnb.de" => (Dnb(Known), "application/xml"),
                "openlibrary.org" => ("{}", "application/json"),
                var host => throw new InvalidOperationException("Not expected to be asked: " + host)
            };
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(content, Encoding.UTF8, type), RequestMessage = request });
        }

        private static string Dnb(bool known) => $"""
            <searchRetrieveResponse xmlns="http://www.loc.gov/zing/srw/"><version>1.1</version><numberOfRecords>{(known ? 1 : 0)}</numberOfRecords>
            {(known ? $"""
            <records><record><recordSchema>MARC21-xml</recordSchema><recordData><record xmlns="http://www.loc.gov/MARC21/slim" type="Bibliographic">
              <leader>00000nam a2200000 c 4500</leader><controlfield tag="001">994000001</controlfield>
              <datafield tag="020" ind1=" " ind2=" "><subfield code="a">{Isbn}</subfield></datafield>
              <datafield tag="100" ind1="1" ind2=" "><subfield code="a">Arleston, Christophe</subfield><subfield code="4">aut</subfield></datafield>
              <datafield tag="245" ind1="0" ind2="0"><subfield code="a">Terra incognita</subfield></datafield>
              <datafield tag="264" ind1=" " ind2="1"><subfield code="a">Bielefeld</subfield><subfield code="b">Splitter</subfield><subfield code="c">2009</subfield></datafield>
              <datafield tag="490" ind1="0" ind2=" "><subfield code="a">Ythaq</subfield><subfield code="v">1</subfield></datafield>
            </record></recordData></record></records>
            """ : "")}
            </searchRetrieveResponse>
            """;
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task BackgroundLookup_FillsTheLibrary_AndLeavesTheFileAlone()
    {
        await using var host = await TestServiceHost.CreateAsync(settings => settings.LookUpComicDetails = true);
        var catalogues = new FakeCatalogues();
        using var service = CreateService(host, catalogues);
        var comic = await ImportWithBarcodeAsync(host, "scan0001.cbz");
        var file = await File.ReadAllBytesAsync(comic.FilePath, Ct);

        await LookUpAsync(service, comic.Id);

        var filled = (await host.Database.GetComicAsync(comic.Id))!;
        Assert.Equal("Terra incognita", filled.Title);
        Assert.Equal("Ythaq", filled.SeriesName);
        Assert.Equal(1, filled.Number);
        Assert.Equal("Splitter", filled.Publisher);
        Assert.Equal("Christophe Arleston", filled.Authors);
        Assert.Equal(new DateTime(2009, 1, 1), filled.ReleaseDate);
        Assert.Equal(file, await File.ReadAllBytesAsync(comic.FilePath, Ct));
        var stored = await service.GetAsync(comic.Id);
        Assert.Equal("Deutsche Nationalbibliothek", Assert.Single(stored!.Catalogues).Name);
        // only the ISBN goes out: no file name, and Google Books and Metron are not asked without a key
        Assert.All(catalogues.Requests, request => Assert.DoesNotContain("scan0001", request.ToString()));
    }

    [Fact]
    public async Task BackgroundLookup_SettingOff_AsksNobody()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var catalogues = new FakeCatalogues();
        using var service = CreateService(host, catalogues);
        await ImportWithBarcodeAsync(host, "a.cbz");

        service.StartBackgroundLookup();
        await Task.Delay(300, Ct);

        Assert.False(new AppSettings().LookUpComicDetails);
        Assert.Empty(catalogues.Requests);
    }

    [Fact]
    public async Task BackgroundLookup_UnknownCode_IsAskedAgainAfterAMonth()
    {
        await using var host = await TestServiceHost.CreateAsync(settings => settings.LookUpComicDetails = true);
        var catalogues = new FakeCatalogues { Known = false };
        var clock = new Clock();
        using var service = CreateService(host, catalogues, clock);
        var comic = await ImportWithBarcodeAsync(host, "a.cbz");

        await LookUpAsync(service, comic.Id);
        Assert.Equal(ComicLookupResult.Unknown, (await host.Database.GetComicLookupAsync(comic.Id))!.Result);
        Assert.Null(await service.GetAsync(comic.Id));
        var asked = catalogues.Requests.Count;

        clock.Now += TimeSpan.FromDays(29);
        service.StartBackgroundLookup();
        await Task.Delay(300, Ct);
        Assert.Equal(asked, catalogues.Requests.Count);

        clock.Now += TimeSpan.FromDays(2);
        catalogues.Known = true;
        await LookUpAsync(service, comic.Id);
        Assert.Equal("Terra incognita", (await host.Database.GetComicAsync(comic.Id))!.Title);
    }

    [Fact]
    public async Task Lookup_CatalogueDown_IsFailedAndNamesIt()
    {
        await using var host = await TestServiceHost.CreateAsync();
        using var service = CreateService(host, new FakeCatalogues { Status = HttpStatusCode.InternalServerError });

        var lookup = await service.LookupAsync(Isbn, Ct);

        Assert.Equal(ComicLookupResult.Failed, lookup.Result);
        Assert.Contains("DNB", lookup.Unavailable);
    }

    [Fact]
    public async Task Lookup_UpcWithoutMetronToken_SaysSo()
    {
        await using var host = await TestServiceHost.CreateAsync();
        using var service = CreateService(host, new FakeCatalogues());

        var lookup = await service.LookupAsync("0761941306414+00111", Ct);

        Assert.True(lookup.NeedsMetron);
        Assert.Null(lookup.Record);
    }

    [Fact]
    public async Task FillComicDetails_ValueEnteredMeanwhile_Stays()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var comic = await ImportWithBarcodeAsync(host, "a.cbz");
        var before = (await host.Database.GetComicAsync(comic.Id))!;
        comic.Title = "Typed";
        comic.Publisher = "Typed too";
        await host.Database.SaveComicAsync(comic);

        await host.Database.FillComicDetailsAsync(before, new ComicDetailsFill("Found", "Series", 2, null, "Found", null, null));

        var after = (await host.Database.GetComicAsync(comic.Id))!;
        Assert.Equal("Typed", after.Title);
        Assert.Equal("Typed too", after.Publisher);
        Assert.Equal("Series", after.SeriesName);
    }

    [Fact]
    public async Task DeletedComic_TakesItsLookupAlong()
    {
        await using var host = await TestServiceHost.CreateAsync();
        using var service = CreateService(host, new FakeCatalogues());
        var comic = await ImportWithBarcodeAsync(host, "a.cbz");
        await service.LookupNowAsync(comic.Id, Isbn, Ct);
        Assert.NotNull(await service.GetAsync(comic.Id));

        await host.Database.DeleteComicAsync(comic);

        Assert.Null(await host.Database.GetComicLookupAsync(comic.Id));
    }

    [Fact]
    public async Task CatalogueKeys_AreKeptEncryptedOutsideTheSettingsFile()
    {
        using var temp = new TempDirectory("keys");
        var path = temp.CreateDirectory("AppData");
        await new SettingsService(path).UpdateSettingsAsync(settings => settings.CatalogueKeys = new CatalogueKeys("google-key", "metron-token"));

        foreach (var file in Directory.GetFiles(path))
        {
            var text = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(file, Ct));
            Assert.DoesNotContain("google-key", text);
            Assert.DoesNotContain("metron-token", text);
        }
        var service = new SettingsService(path);
        Assert.Equal(new CatalogueKeys("google-key", "metron-token"), service.LoadSettings().CatalogueKeys);

        await service.UpdateSettingsAsync(settings => settings.CatalogueKeys = new CatalogueKeys(null, null));
        Assert.True(new SettingsService(path).LoadSettings().CatalogueKeys.IsEmpty);
        Assert.False(File.Exists(Path.Combine(path, "catalogues.dat")));
    }

    private static ComicLookupService CreateService(TestServiceHost host, HttpMessageHandler catalogues, TimeProvider? clock = null) =>
        new(host.Database, host.Library, host.Settings, new ComicBarcodeService(host.Database, host.Reader, host.Library, host.Settings, host.AppEvents),
            catalogues, clock ?? TimeProvider.System, requestIntervalMilliseconds: 0);

    private static async Task<Comic> ImportWithBarcodeAsync(TestServiceHost host, string name)
    {
        var path = host.Temp.Combine(name);
        TestFiles.CreateZip(path, ("1.png", TestFiles.FakePdfPageBytes()[0]));
        var comic = await host.Library.ImportLocalComicAsync(path);
        await host.Database.SaveComicBarcodeAsync(new ComicBarcode { ComicId = comic.Id, Code = Isbn, Isbn = Isbn, Page = 1, Version = ComicBarcodeService.ReaderVersion });
        return comic;
    }

    private static async Task LookUpAsync(ComicLookupService service, int comicId)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnLookedUp(object? sender, int id)
        {
            if (id == comicId)
            {
                done.TrySetResult();
            }
        }
        service.LookedUp += OnLookedUp;
        service.StartBackgroundLookup();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        service.LookedUp -= OnLookedUp;
    }
}
