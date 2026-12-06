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

using System.IO.Compression;
using SixLabors.ImageSharp;
using StripWolf.Core.Editing;
using StripWolf.Core.Models;
using StripWolf.Core.Services;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>
/// Opening comics in the editor and saving them as a new CBZ with ComicInfo.xml and ACBF panels.
/// </summary>
public sealed class ComicEditorServiceTests
{
    private static ComicEditorService CreateService(TestServiceHost host) =>
        new(host.Reader, host.ComicConverter, host.PdfConverter, host.EpubConverter, host.AppDataDirectory);

    private static Dictionary<string, byte[]> ReadEntries(string cbzPath)
    {
        using var archive = ZipFile.OpenRead(cbzPath);
        return archive.Entries.ToDictionary(entry => entry.FullName, entry =>
        {
            using var stream = entry.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        });
    }

    [Fact]
    public async Task OpenAsync_Cbz_ExtractsPagesSizesAndMetadata()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var service = CreateService(host);

        var workspace = await service.OpenAsync(TestFiles.Get(TestFiles.CbzWithComicInfo));

        Assert.Equal(TestFiles.ExpectedPageNames, workspace.Project.SourcePageNames);
        Assert.Equal(4, workspace.Project.Pages.Count);
        Assert.Equal(new PixelSize(600, 450), workspace.Project.SourceSizes[2]);
        Assert.Equal(TestFiles.ComicInfoTitle, workspace.Project.ComicInfo.Title);
        Assert.All(Enumerable.Range(0, 4), index => Assert.True(File.Exists(workspace.SourceFilePath(index))));

        var resumed = Assert.Single(service.FindWorkspaces());
        Assert.Equal(workspace.DirectoryPath, resumed.DirectoryPath);
        Assert.Equal(TestFiles.ComicInfoTitle, resumed.Project.ComicInfo.Title);
        Assert.Equal(new PixelSize(600, 450), resumed.Project.SourceSizes[2]);

        service.Discard(resumed);
        Assert.Empty(service.FindWorkspaces());
    }

    [Fact]
    public async Task FindWorkspaces_SavedSession_IsNotResumed()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var service = CreateService(host);
        var workspace = await service.OpenAsync(TestFiles.Get(TestFiles.CbzWithComicInfo));

        // Saved and the editor not closed normally (e.g. the app was stopped): editing the original again starts over
        workspace.Project.IsSaved = true;
        workspace.Save();
        Assert.Empty(service.FindWorkspaces());
        Assert.True(Directory.Exists(workspace.DirectoryPath));

        // A day later the left over session is removed
        File.SetLastWriteTime(Path.Combine(workspace.DirectoryPath, EditorWorkspace.ProjectFileName), DateTime.Now.AddDays(-2));
        Assert.Empty(service.FindWorkspaces());
        Assert.False(Directory.Exists(workspace.DirectoryPath));
    }

    [Theory]
    [InlineData(TestFiles.Cbr)]
    [InlineData(TestFiles.Cb7Solid)]
    [InlineData(TestFiles.Pdf)]
    public async Task OpenAsync_OtherFormats_CanBeSavedAsCbz(string fixture)
    {
        await using var host = await TestServiceHost.CreateAsync();
        var service = CreateService(host);
        var workspace = await service.OpenAsync(TestFiles.Get(fixture));
        var output = host.Temp.Combine("out.cbz");

        await service.SaveAsync(workspace, output, new EditorSaveOptions());

        var entries = ReadEntries(output);
        Assert.Equal(workspace.Project.Pages.Count, entries.Keys.Count(name => name != "ComicInfo.xml"));
        Assert.True(entries.ContainsKey("ComicInfo.xml"));
    }

    [Fact]
    public async Task SaveAsync_EditedComic_WritesPagesComicInfoAndAcbf()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var service = CreateService(host);
        var workspace = await service.OpenAsync(TestFiles.Get(TestFiles.CbzWithComicInfo));
        var editor = workspace.Editor;
        editor.Rotate(1, 90);
        editor.Combine(2); // page3-4 (600x450) + page10 (300x450) = 900x450
        editor.SetPanels(0, [EditorPanel.FromRect(0, 0, 1, 0.5), EditorPanel.FromRect(0, 0.5, 1, 0.5)], reviewed: true);
        editor.SetPanels(1, [EditorPanel.FromPolygon([new(0, 0), new(1, 0), new(0.5, 1)])], reviewed: true);
        workspace.Project.ComicInfo.Title = "Edited";
        var output = host.Temp.Combine("edited.cbz");

        await service.SaveAsync(workspace, output, new EditorSaveOptions());

        var entries = ReadEntries(output);
        Assert.Equal(["0001.jpg", "0002.png", "0003.jpg", "ComicInfo.xml", "edited.acbf"], entries.Keys.Order(StringComparer.Ordinal));

        // An unchanged page is copied byte for byte
        Assert.Equal(await File.ReadAllBytesAsync(workspace.SourceFilePath(0)), entries["0001.jpg"]);
        Assert.Equal((450, 300), Size(entries["0002.png"]));
        Assert.Equal((900, 450), Size(entries["0003.jpg"]));

        using var infoStream = new MemoryStream(entries["ComicInfo.xml"]);
        var info = ComicInfoXmlService.Read(infoStream)!;
        Assert.Equal("Edited", info.Title);
        Assert.Equal(3, info.PageCount);
        Assert.Equal(ComicPageType.FrontCover, info.Pages![0].Type);
        Assert.True(info.Pages[2].DoublePage);
        Assert.Equal(900, info.Pages[2].ImageWidth);

        using var acbfStream = new MemoryStream(entries["edited.acbf"]);
        var acbf = AcbfService.Read(acbfStream)!;
        Assert.Equal(["0001.jpg", "0002.png"], acbf.Pages.Select(page => page.ImageHref));
        Assert.Equal(2, acbf.Pages[0].Frames.Count);
        Assert.Equal((300, 225), (acbf.Pages[0].Frames[0].MaxX, acbf.Pages[0].Frames[0].MaxY));
        Assert.Equal(3, acbf.Pages[1].Frames[0].Points.Count);

        // The saved CBZ opens with its panels again (from the ACBF document), the polygon stays a polygon
        var reopened = await service.OpenAsync(output);
        Assert.True(reopened.Project.Pages[0].PanelsReviewed);
        Assert.False(reopened.Project.Pages[0].Panels[0].IsPolygon);
        Assert.Equal(0.5, reopened.Project.Pages[0].Panels[1].Y, 3);
        Assert.True(reopened.Project.Pages[1].Panels[0].IsPolygon);
        Assert.False(reopened.Project.Pages[2].PanelsReviewed);
    }

    [Fact]
    public async Task SaveAsync_ScreenPreset_ReducesPagesAndConvertsTheFormat()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var service = CreateService(host);
        var workspace = await service.OpenAsync(TestFiles.Get(TestFiles.CbzWithComicInfo));
        var output = host.Temp.Combine("small.cbz");

        await service.SaveAsync(workspace, output, new EditorSaveOptions { MaxWidth = 200, MaxHeight = 400, Format = EditorImageFormat.WebP, Quality = 70 });

        var entries = ReadEntries(output);
        Assert.Equal((200, 300), Size(entries["0001.webp"]));
        Assert.Equal((267, 200), Size(entries["0003.webp"])); // the 600x450 spread uses the screen sideways
        Assert.DoesNotContain(entries.Keys, name => name.EndsWith(".acbf", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SaveAsync_OverTheOriginal_IsRefused()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var service = CreateService(host);
        var comic = host.Temp.CopyFixture(TestFiles.CbzWithComicInfo);
        var before = await File.ReadAllBytesAsync(comic);
        var workspace = await service.OpenAsync(comic);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(workspace, comic, new EditorSaveOptions()));

        Assert.Equal(before, await File.ReadAllBytesAsync(comic));
    }

    [Fact]
    public async Task OpenAsync_PanelLabelsNextToTheComic_AreImported()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var service = CreateService(host);
        var comic = host.Temp.CopyFixture(TestFiles.CbzWithoutComicInfo);
        await File.WriteAllTextAsync(comic + ".panels.json", """
            { "version": 1, "comic": "comic_no_info.cbz", "pages": [
              { "name": "page2.png", "reviewed": true, "panels": [ { "x": 0, "y": 0, "w": 1, "h": 0.5 }, { "x": 0, "y": 0.5, "w": 1, "h": 0.5 } ] },
              { "name": "page10.jpg", "reviewed": false, "panels": [ { "x": 0, "y": 0, "w": 1, "h": 1 } ] } ] }
            """);

        var workspace = await service.OpenAsync(comic);

        Assert.True(workspace.Project.Pages[1].PanelsReviewed);
        Assert.Equal(2, workspace.Project.Pages[1].Panels.Count);
        Assert.False(workspace.Project.Pages[3].PanelsReviewed);
        Assert.Single(workspace.Project.Pages[3].Panels);
        Assert.Equal("comic_no_info", workspace.Project.ComicInfo.Title);
    }

    [Fact]
    public async Task RenderPage_WithFilters_KeepsTheSize()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var service = CreateService(host);
        var workspace = await service.OpenAsync(TestFiles.Get(TestFiles.CbzWithComicInfo));
        workspace.Editor.SetFilters([0], new PageFilters { Brightness = 1.2, Contrast = 1.1, Sharpen = 1, Grayscale = true, AutoLevels = true, Despeckle = true });

        using var image = workspace.RenderPage(0);
        using var preview = workspace.RenderPage(0, (100, 100));

        Assert.Equal((300, 450), (image.Width, image.Height));
        Assert.True(preview.Width <= 100 && preview.Height <= 100);
    }

    private static (int Width, int Height) Size(byte[] data)
    {
        var info = Image.Identify(data);
        return (info.Width, info.Height);
    }
}
