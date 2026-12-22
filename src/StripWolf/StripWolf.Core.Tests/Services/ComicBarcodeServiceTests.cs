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
using Xunit;
using ZXing;
using ZXing.Common;

namespace StripWolf.Core.Tests;

/// <summary>
/// The barcode search of local comics with the shared reader (Dapplo.StripWolf.Barcodes): pages drawn with an EAN-13 of ZXing's
/// writer, so the tests need no real scans
/// </summary>
public sealed class ComicBarcodeServiceTests
{
    /// <summary>A Dutch ISBN-13 (978-90-…) with a valid check digit</summary>
    private const string Isbn = "9789024579136";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void FindInImage_LargeJpegPage_ReadsTheIsbn()
    {
        // larger than ComicBarcodes.MinLongEdge twice over: decoded at half size with the scaled IDCT
        using var page = new MemoryStream(Page(2400, 3600, Isbn, jpeg: true));

        var found = ComicBarcodeService.FindInImage(page);

        Assert.NotNull(found);
        Assert.Equal(Isbn, found.Code);
        Assert.Equal(Isbn, found.Isbn);
    }

    [Fact]
    public void FindInImage_PageWithoutBarcode_FindsNothing()
    {
        using var page = new MemoryStream(Page(1200, 1800, barcode: null, jpeg: false));

        Assert.Null(ComicBarcodeService.FindInImage(page));
    }

    [Theory]
    [InlineData(1000, 1)]
    [InlineData(3600, 2)]
    [InlineData(7200, 4)]
    [InlineData(40000, 8)]
    public void HalvingDivisor_KeepsTheLongEdgeAboveTheMinimum(int longEdge, int expected) =>
        Assert.Equal(expected, ComicBarcodeService.HalvingDivisor(longEdge, 1800));

    [Fact]
    public async Task BackgroundSearch_FindsTheBarcodeOnTheBackCover()
    {
        await using var host = await TestServiceHost.CreateAsync(settings => settings.ReadBarcodes = false);
        var comic = await ImportAsync(host, "with-barcode.cbz", ("1.png", Page(800, 1200, null, false)), ("2.png", Page(800, 1200, null, false)),
            ("3.png", Page(800, 1200, null, false)), ("4.png", Page(800, 1200, null, false)), ("5.jpg", Page(1600, 2400, Isbn, true)));
        var service = CreateService(host);

        var stored = await SearchInBackgroundAsync(host, service, comic.Id);

        Assert.Equal(Isbn, stored.Code);
        Assert.Equal(Isbn, stored.Isbn);
        Assert.Equal(5, stored.Page);
        Assert.Equal(ComicBarcodeService.ReaderVersion, stored.Version);
        Assert.False(stored.FromComicInfo);
        Assert.Empty(await host.Database.GetComicsWithoutBarcodeSearchAsync(ComicBarcodeService.ReaderVersion, 10));
    }

    [Fact]
    public async Task BackgroundSearch_ComicInfoGtin_SkipsThePages()
    {
        await using var host = await TestServiceHost.CreateAsync(settings => settings.ReadBarcodes = false);
        var comic = await ImportAsync(host, "known.cbz", ("ComicInfo.xml", System.Text.Encoding.UTF8.GetBytes(
            "<?xml version=\"1.0\"?><ComicInfo><Title>Known</Title><GTIN>" + Isbn + "</GTIN></ComicInfo>")), ("1.png", Page(800, 1200, null, false)),
            ("2.jpg", Page(1600, 2400, Isbn, true)));
        var service = CreateService(host);

        var stored = await SearchInBackgroundAsync(host, service, comic.Id);

        Assert.True(stored.FromComicInfo);
        Assert.Null(stored.Code);
    }

    [Fact]
    public async Task SearchNow_NothingFound_IsStoredWithTheReaderVersion()
    {
        await using var host = await TestServiceHost.CreateAsync(settings => settings.ReadBarcodes = false);
        var comic = await ImportAsync(host, "plain.cbz", ("1.png", Page(800, 1200, null, false)), ("2.png", Page(800, 1200, null, false)));
        var service = CreateService(host);

        Assert.Null(await service.SearchNowAsync(comic, Ct));

        var stored = await service.GetAsync(comic.Id);
        Assert.NotNull(stored);
        Assert.Null(stored.Code);
        Assert.Equal(ComicBarcodeService.ReaderVersion, stored.Version);
        // searched again only by a newer reader
        Assert.Empty(await host.Database.GetComicsWithoutBarcodeSearchAsync(ComicBarcodeService.ReaderVersion, 10));
        Assert.Single(await host.Database.GetComicsWithoutBarcodeSearchAsync(ComicBarcodeService.ReaderVersion + 1, 10));
    }

    private static ComicBarcodeService CreateService(TestServiceHost host) =>
        new(host.Database, host.Reader, host.Library, host.Settings, host.AppEvents);

    private static async Task<Comic> ImportAsync(TestServiceHost host, string name, params (string Name, byte[] Content)[] entries)
    {
        var path = host.Temp.Combine(name);
        TestFiles.CreateZip(path, entries);
        return await host.Library.ImportLocalComicAsync(path);
    }

    private static async Task<ComicBarcode> SearchInBackgroundAsync(TestServiceHost host, ComicBarcodeService service, int comicId)
    {
        var searched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Searched += (_, id) =>
        {
            if (id == comicId)
            {
                searched.TrySetResult();
            }
        };
        await host.Settings.UpdateSettingsAsync(settings => settings.ReadBarcodes = true);
        service.StartBackgroundSearch();
        await searched.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var stored = await service.GetAsync(comicId);
        Assert.NotNull(stored);
        return stored;
    }

    /// <summary>A white page, with an EAN-13 of <paramref name="barcode"/> in its lower right corner when given</summary>
    internal static byte[] Page(int width, int height, string? barcode, bool jpeg)
    {
        using var page = new Image<Rgb24>(width, height, Color.White.ToPixel<Rgb24>());
        if (barcode is not null)
        {
            var writer = new BarcodeWriterPixelData
            {
                Format = BarcodeFormat.EAN_13,
                // about 3 px per module at the page's full size, as on a 300 dpi scan
                Options = new EncodingOptions { Width = 330, Height = 200, Margin = 12 }
            };
            var pixels = writer.Write(barcode);
            var left = width - pixels.Width - width / 10;
            var top = height - pixels.Height - height / 12;
            for (var y = 0; y < pixels.Height; y++)
            {
                for (var x = 0; x < pixels.Width; x++)
                {
                    // BGRA
                    var blue = pixels.Pixels[(y * pixels.Width + x) * 4];
                    page[left + x, top + y] = new Rgb24(blue, blue, blue);
                }
            }
        }
        using var output = new MemoryStream();
        if (jpeg)
        {
            page.SaveAsJpeg(output);
        }
        else
        {
            page.SaveAsPng(output);
        }
        return output.ToArray();
    }
}
