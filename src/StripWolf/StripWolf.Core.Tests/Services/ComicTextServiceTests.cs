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

using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using StripWolf.Core.Models;
using StripWolf.Core.Services;
using StripWolf.Core.TextRecognition;
using StripWolf.Formats.Ocr;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>The search for a printed ISBN in comics without a barcode, with a text recognition that reads a fixed line</summary>
public sealed class ComicTextServiceTests
{
    private const string Isbn = "9789024579136";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BackgroundSearch_StoresThePrintedIsbn_AsTheComicsCode()
    {
        await using var host = await TestServiceHost.CreateAsync(settings => settings.ReadImprintPages = true);
        var comic = await ImportAsync(host);
        var barcodes = CreateBarcodes(host);
        Assert.Null(await barcodes.SearchNowAsync(comic, Ct));
        using var recognition = CreateRecognition(host, "ISBN 978-90-245-7913-6");
        var service = new ComicTextService(host.Database, host.Reader, host.Settings, barcodes, recognition);

        await RunAsync(barcodes, comic.Id, service.ApplySettingAsync);

        var stored = (await barcodes.GetAsync(comic.Id))!;
        Assert.Equal(Isbn, stored.Code);
        Assert.Equal(Isbn, stored.Isbn);
        Assert.Equal(2, stored.Page);
        Assert.True(stored.FromText);
        Assert.Equal(ImprintPages.Version, stored.TextVersion);
        Assert.Empty(await host.Database.GetComicsWithoutTextSearchAsync(ImprintPages.Version, 10));

        // a later barcode search that finds nothing keeps it
        Assert.Null(await barcodes.SearchNowAsync(comic, Ct));
        Assert.Equal(Isbn, (await barcodes.GetAsync(comic.Id))!.Code);
    }

    [Fact]
    public async Task NothingFound_IsNotSearchedAgain_ByTheSameVersion()
    {
        await using var host = await TestServiceHost.CreateAsync(settings => settings.ReadImprintPages = true);
        var comic = await ImportAsync(host);
        var barcodes = CreateBarcodes(host);
        // not before the barcode search
        Assert.Empty(await host.Database.GetComicsWithoutTextSearchAsync(ImprintPages.Version, 10));
        await barcodes.SearchNowAsync(comic, Ct);
        Assert.Single(await host.Database.GetComicsWithoutTextSearchAsync(ImprintPages.Version, 10));
        using var recognition = CreateRecognition(host, "Printed in Belgium");
        var service = new ComicTextService(host.Database, host.Reader, host.Settings, barcodes, recognition);

        await recognition.ApplyAsync(true);
        Assert.Null(await service.SearchNowAsync(comic, Ct));

        Assert.Empty(await host.Database.GetComicsWithoutTextSearchAsync(ImprintPages.Version, 10));
        Assert.Single(await host.Database.GetComicsWithoutTextSearchAsync(ImprintPages.Version + 1, 10));
    }

    [Fact]
    public async Task SettingOff_ReadsNothing()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var comic = await ImportAsync(host);
        var barcodes = CreateBarcodes(host);
        await barcodes.SearchNowAsync(comic, Ct);
        using var recognition = CreateRecognition(host, "ISBN 978-90-245-7913-6");
        var service = new ComicTextService(host.Database, host.Reader, host.Settings, barcodes, recognition);

        await service.ApplySettingAsync();

        Assert.False(new AppSettings().ReadImprintPages);
        Assert.False(service.IsReady);
        Assert.Equal(TextRecognitionState.NotInstalled, recognition.State);
        Assert.Null((await barcodes.GetAsync(comic.Id))!.Code);
    }

    private static ComicBarcodeService CreateBarcodes(TestServiceHost host) =>
        new(host.Database, host.Reader, host.Library, host.Settings, host.AppEvents);

    private static TextRecognitionService CreateRecognition(TestServiceHost host, string text) =>
        TextRecognitionServiceTests.Create(new TextRecognitionServiceTests.FakeRecognizer { Text = text }, new TextRecognitionServiceTests.FakeDownload(), host.Temp.Combine("app-data"));

    private static async Task RunAsync(ComicBarcodeService barcodes, int comicId, Func<Task> start)
    {
        var searched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        barcodes.Searched += (_, id) =>
        {
            if (id == comicId)
            {
                searched.TrySetResult();
            }
        };
        await start();
        await searched.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
    }

    /// <summary>A picture, an imprint page, and four more pictures</summary>
    private static async Task<Comic> ImportAsync(TestServiceHost host)
    {
        var path = host.Temp.Combine("album.cbz");
        TestFiles.CreateZip(path, [("1.png", Page(text: false)), ("2.png", Page(text: true)), .. Enumerable.Range(3, 4).Select(page => ($"{page}.png", Page(text: false)))]);
        return await host.Library.ImportLocalComicAsync(path);
    }

    /// <summary>Lines of small dark strokes on white, which count as text, or a grey area, which does not</summary>
    internal static byte[] Page(bool text)
    {
        using var page = new Image<L8>(1200, 1700, new L8(text ? (byte)255 : (byte)110));
        for (var line = 200; text && line < 1000; line += 40)
        {
            for (var x = 200; x < 1000; x += 12)
            {
                for (var y = 0; y < 18; y++)
                {
                    for (var stroke = 0; stroke < 4; stroke++)
                    {
                        page[x + stroke, line + y] = new L8(0);
                    }
                }
            }
        }
        using var output = new MemoryStream();
        page.SaveAsPng(output);
        return output.ToArray();
    }
}
