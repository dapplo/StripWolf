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


using System.Formats.Tar;
using System.Text;
using StripWolf.Core.Services;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>
/// ACBF (Advanced Comic Book Format) frames used as panels for guided reading.
/// The documents are synthetic, modelled after the ACBF sample comic (Craphound, ACBF 1.1): a cover page in
/// meta-data/book-info/coverpage, pages in body, frames as polygons in pixels of the page image.
/// </summary>
public sealed class AcbfServiceTests
{
    // The test pages are 300x450 (page1.jpg, page2.png, page10.jpg) and 600x450 (page3-4.jpg)
    private const string Acbf11 = """
        <?xml version="1.0" encoding="UTF-8"?>
        <ACBF xmlns="http://www.acbf.info/xml/acbf/1.1">
          <meta-data>
            <book-info>
              <book-title>The Wolf Strip</book-title>
              <coverpage>
                <image href="page1.jpg"/>
              </coverpage>
            </book-info>
          </meta-data>
          <body bgcolor="#ffffff">
            <page>
              <title>Two panels, the second one a polygon running off the page</title>
              <image href="page2.png"/>
              <text-layer lang="en"><text-area points="10,10 50,10 50,30 10,30"><p>Hello</p></text-area></text-layer>
              <frame points="0,0 300,0 300,225 0,225"/>
              <frame points="150,225 310,225 320,300 310,460 150,450 -9,400"/>
            </page>
            <page>
              <image href="page3-4.jpg"/>
              <frame points="300,0 600,0 600,450 300,450"/>
              <frame points="0,0 300,0 300,450 0,450"/>
              <frame points="1,1 2,2"/>
            </page>
          </body>
        </ACBF>
        """;

    private static readonly string[] PageNames = ["page1.jpg", "page2.png", "page3-4.jpg", "page10.jpg"];

    private static AcbfDocument Read(string xml)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        return AcbfService.Read(stream) ?? throw new InvalidOperationException("Could not read the ACBF document");
    }

    [Fact]
    public void Read_Acbf11_ReadsCoverAndBodyPagesWithFramesInOrder()
    {
        var document = Read(Acbf11);

        Assert.True(document.HasFrames);
        Assert.Equal(["page1.jpg", "page2.png", "page3-4.jpg"], document.Pages.Select(p => p.ImageHref));
        Assert.Empty(document.Pages[0].Frames);
        Assert.Equal(2, document.Pages[1].Frames.Count);
        Assert.Equal(6, document.Pages[1].Frames[1].Points.Count);
        Assert.Equal((-9d, 400d), document.Pages[1].Frames[1].Points[5]);
        // Reading order is the document order, also when it isn't left to right (e.g. manga)
        Assert.Equal(300, document.Pages[2].Frames[0].MinX);
    }

    [Fact]
    public void Read_Acbf10Namespace_IsReadToo()
    {
        var document = Read(Acbf11.Replace("http://www.acbf.info/xml/acbf/1.1", "http://www.fictionbook-lib.org/xml/acbf/1.0"));

        Assert.Equal(3, document.Pages.Count);
        Assert.True(document.HasFrames);
    }

    [Theory]
    [InlineData("<ComicInfo><Title>x</Title></ComicInfo>")]
    [InlineData("not xml at all")]
    [InlineData("<?xml version=\"1.0\"?><!DOCTYPE ACBF [<!ENTITY x \"y\">]><ACBF/>")]
    public void Read_NotAnAcbfDocument_ReturnsNull(string content)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));

        Assert.Null(AcbfService.Read(stream));
    }

    [Fact]
    public void Read_WithoutFrames_HasNoFrames()
    {
        var document = Read("""<ACBF xmlns="http://www.acbf.info/xml/acbf/1.1"><body><page><image href="page1.jpg"/></page></body></ACBF>""");

        Assert.Single(document.Pages);
        Assert.False(document.HasFrames);
    }

    [Theory]
    [InlineData("10,20 30,40", 2)]
    [InlineData("  10.5,20   30,40\n50,60 ", 3)]
    [InlineData("10,20 bad 30;40 50,60,70 80,90", 2)]
    [InlineData("", 0)]
    public void ParsePoints_SkipsMalformedPoints(string points, int expectedCount)
    {
        Assert.Equal(expectedCount, AcbfService.ParsePoints(points).Count);
    }

    [Fact]
    public void ToPagePanelInfo_UsesBoundingBoxesClippedToThePage()
    {
        var document = Read(Acbf11);

        var info = AcbfService.ToPagePanelInfo(1, document.Pages[1].Frames, 300, 450);

        Assert.False(info.IsSplashPage);
        Assert.True(info.IsFromComicPanelData);
        Assert.Equal(2, info.Panels.Count);
        Assert.All(info.Panels, panel => Assert.Equal(1, panel.PageIndex));
        Assert.Equal([0, 1], info.Panels.Select(p => p.PanelIndex));

        var first = info.Panels[0];
        Assert.Equal((0d, 0d, 1d, 0.5d), (first.X, first.Y, first.Width, first.Height));

        // The polygon runs off the left, right and bottom of the page: its bounding box is clipped
        var second = info.Panels[1];
        Assert.Equal(0, second.X);
        Assert.Equal(0.5, second.Y, 6);
        Assert.Equal(1, second.Width);
        Assert.Equal(0.5, second.Height, 6);
    }

    [Fact]
    public void ToPagePanelInfo_KeepsTheReadingOrder_DropsTinyFrames()
    {
        var document = Read(Acbf11);

        var info = AcbfService.ToPagePanelInfo(2, document.Pages[2].Frames, 600, 450);

        Assert.Equal(2, info.Panels.Count);
        Assert.Equal(0.5, info.Panels[0].X, 6);
        Assert.Equal(0, info.Panels[1].X, 6);
    }

    [Fact]
    public void ToPagePanelInfo_PageWithoutFrames_IsOneSplashPanel()
    {
        var info = AcbfService.ToPagePanelInfo(0, [], 0, 0);

        Assert.True(info.IsSplashPage);
        var panel = Assert.Single(info.Panels);
        Assert.Equal((0d, 0d, 1d, 1d), (panel.X, panel.Y, panel.Width, panel.Height));
    }

    [Fact]
    public void MapPages_MapsByImageHref_NotByPosition()
    {
        var document = Read(Acbf11);

        var pages = AcbfService.MapPages(document, "comic.acbf", PageNames);

        Assert.Equal([0, 1, 2], pages.Keys.Order());
        Assert.Empty(pages[0]);
        Assert.Equal(2, pages[1].Count);
        // page10.jpg isn't in the ACBF document, it's detected
        Assert.False(pages.ContainsKey(3));
    }

    [Fact]
    public void MapPages_HrefsAreRelativeToTheAcbfDocument()
    {
        var document = Read(Acbf11.Replace("href=\"page2.png\"", "href=\"./images/page2.png\"").Replace("href=\"page3-4.jpg\"", "href=\"../Comic/images/page3-4.jpg\""));
        string[] pageNames = ["Comic/images/page1.jpg", "Comic/images/page2.png", "Comic/images/page3-4.jpg"];

        var pages = AcbfService.MapPages(document, "Comic/comic.acbf", pageNames);

        // page1.jpg isn't relative to Comic/, but its file name is unique in the archive
        Assert.Equal([0, 1, 2], pages.Keys.Order());
    }

    [Fact]
    public void MapPages_AmbiguousFileName_IsNotMapped()
    {
        var document = Read(Acbf11);
        string[] pageNames = ["a/page1.jpg", "b/page1.jpg", "page2.png"];

        var pages = AcbfService.MapPages(document, "comic.acbf", pageNames);

        Assert.Equal([2], pages.Keys);
    }

    [Fact]
    public void MapPages_EmbeddedImages_AreNotMapped()
    {
        var document = Read(Acbf11.Replace("href=\"page2.png\"", "href=\"#page2.png\""));

        var pages = AcbfService.MapPages(document, "comic.acbf", PageNames);

        Assert.Equal([0, 2], pages.Keys.Order());
    }

    [Fact]
    public void Write_ThenRead_KeepsPagesAndFrames()
    {
        var document = new AcbfDocument(
        [
            new AcbfPage("page1.jpg", []),
            new AcbfPage("sub/page & 2.png", [AcbfService.FrameFromBox(0, 0, 1, 0.5, 300, 450), AcbfService.FrameFromBox(0.5, 0.5, 0.5, 0.5, 300, 450)])
        ]);
        using var stream = new MemoryStream();

        AcbfService.Write(stream, document, "The Wolf Strip");
        stream.Position = 0;
        var xml = Encoding.UTF8.GetString(stream.ToArray());
        var read = Read(xml);

        Assert.Contains("<coverpage>", xml);
        Assert.Contains("points=\"150,225 300,225 300,450 150,450\"", xml);
        Assert.Equal(["page1.jpg", "sub/page & 2.png"], read.Pages.Select(p => p.ImageHref));
        Assert.Empty(read.Pages[0].Frames);
        var info = AcbfService.ToPagePanelInfo(1, read.Pages[1].Frames, 300, 450);
        Assert.Equal(2, info.Panels.Count);
        Assert.Equal((0.5, 0.5, 0.5, 0.5), (info.Panels[1].X, info.Panels[1].Y, info.Panels[1].Width, info.Panels[1].Height));
    }

    private static (string Name, byte[] Content)[] ComicEntries(string acbfName = "The Wolf Strip.acbf") =>
    [
        .. PageNames.Select(name => (name, TestFiles.PageBytes(name))),
        (acbfName, Encoding.UTF8.GetBytes(Acbf11))
    ];

    [Fact]
    public async Task ComicPanelDataService_CbzWithAcbf_ReturnsTheFramesAsPanels()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var cbzPath = host.Temp.Combine("acbf.cbz");
        TestFiles.CreateZip(cbzPath, ComicEntries());
        var service = new ComicPanelDataService(host.Reader);

        Assert.True(await service.HasPanelDataAsync(cbzPath));

        var cover = await service.GetPanelsAsync(cbzPath, 0, TestFiles.PageBytes("page1.jpg"));
        Assert.NotNull(cover);
        Assert.True(cover.IsSplashPage);

        var page = await service.GetPanelsAsync(cbzPath, 1, TestFiles.PageBytes("page2.png"));
        Assert.NotNull(page);
        Assert.Equal(2, page.Panels.Count);
        Assert.Equal(0.5, page.Panels[0].Height, 6);

        // The wide page is 600 px, the first frame is its right half
        var wide = await service.GetPanelsAsync(cbzPath, 2, TestFiles.PageBytes("page3-4.jpg"));
        Assert.NotNull(wide);
        Assert.Equal(0.5, wide.Panels[0].X, 6);
        Assert.Equal(0.5, wide.Panels[0].Width, 6);

        // Not in the ACBF document: no panel data, the panels are detected
        Assert.Null(await service.GetPanelsAsync(cbzPath, 3, TestFiles.PageBytes("page10.jpg")));
    }

    [Fact]
    public async Task ComicPanelDataService_CbzWithoutAcbf_ReturnsNull()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var service = new ComicPanelDataService(host.Reader);
        var cbzPath = TestFiles.Get(TestFiles.CbzWithComicInfo);

        Assert.False(await service.HasPanelDataAsync(cbzPath));
        Assert.Null(await service.GetPanelsAsync(cbzPath, 0, TestFiles.PageBytes("page1.jpg")));
    }

    [Fact]
    public async Task ComicPanelDataService_AcbfInIgnoredFolder_IsNotUsed()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var cbzPath = host.Temp.Combine("ignored.cbz");
        TestFiles.CreateZip(cbzPath, ComicEntries("__MACOSX/._comic.acbf"));
        var service = new ComicPanelDataService(host.Reader);

        Assert.False(await service.HasPanelDataAsync(cbzPath));
    }

    [Fact]
    public async Task ConvertToCbzAsync_CbtWithAcbf_KeepsTheAcbfDocument()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var cbtPath = host.Temp.Combine("acbf.cbt");
        await using (var tarStream = File.Create(cbtPath))
        await using (var writer = new TarWriter(tarStream, TarEntryFormat.Ustar))
        {
            foreach (var (name, content) in ComicEntries())
            {
                var entry = new UstarTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(content) };
                await writer.WriteEntryAsync(entry);
            }
        }

        var service = new ComicPanelDataService(host.Reader);
        Assert.True(await service.HasPanelDataAsync(cbtPath));

        var cbzPath = await host.ComicConverter.ConvertToCbzAsync(cbtPath, host.Temp.Combine("converted"));

        Assert.Contains("The Wolf Strip.acbf", TestFiles.ZipEntryNames(cbzPath));
        var page = await service.GetPanelsAsync(cbzPath, 1, TestFiles.PageBytes("page2.png"));
        Assert.NotNull(page);
        Assert.Equal(2, page.Panels.Count);
    }
}
