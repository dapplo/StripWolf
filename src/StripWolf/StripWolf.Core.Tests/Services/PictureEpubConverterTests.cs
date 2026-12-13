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
using System.Text;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using StripWolf.Core.Models;
using StripWolf.Core.Services;
using Xunit;

namespace StripWolf.Core.Tests;

public sealed class PictureEpubConverterTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "StripWolf_PictureEpub_" + Guid.NewGuid().ToString("N"));

    public PictureEpubConverterTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, true);
        }
    }

    [Fact]
    public void TryConvert_PictureBook_CopiesThePageImagesInSpineOrder()
    {
        byte[][] images = [Png(30, 40), Png(31, 41), Png(32, 42)];
        var epub = Write("comic.epub", Epub(images, textPages: 0, rightToLeft: true));
        var cbz = Path.Combine(_directory, "comic.cbz");

        using var result = PictureEpubConverter.TryConvert(epub, cbz);

        Assert.NotNull(result);
        Assert.Equal(ComicFormat.Cbz, result.Format);
        Assert.Equal(3, result.PageCount);
        Assert.Equal("Wolf Pictures", result.ComicInfo!.Title);
        Assert.Equal("Wolf Series", result.ComicInfo.Series);
        Assert.Equal(Manga.YesAndRightToLeft, result.ComicInfo.Manga);
        Assert.NotNull(result.CoverImageStream);
        using var zip = ZipFile.OpenRead(cbz);
        Assert.Equal(["0001.png", "0002.png", "0003.png", "ComicInfo.xml"], zip.Entries.Select(entry => entry.FullName));
        for (var index = 0; index < images.Length; index++)
        {
            // the original bytes, not a re-rendering
            using var stream = zip.Entries[index].Open();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            Assert.Equal(images[index], copy.ToArray());
        }
    }

    [Fact]
    public void TryConvert_TextBook_ReturnsNullAndWritesNothing()
    {
        var epub = Write("novel.epub", Epub([Png(30, 40)], textPages: 1, rightToLeft: false));
        var cbz = Path.Combine(_directory, "novel.cbz");

        Assert.Null(PictureEpubConverter.TryConvert(epub, cbz));
        Assert.False(File.Exists(cbz));
    }

    [Fact]
    public void TryConvert_MostlyPicturesWithOneTextPage_ReturnsNullSoTheTextIsNotLost()
    {
        // 9 of 10 pages are pictures: the shared check calls that a comic, but copying the images would drop the text page
        var images = Enumerable.Range(0, 10).Select(index => Png(30 + index, 40)).ToArray();
        var epub = Write("mixed.epub", Epub(images, textPages: 1, rightToLeft: false));
        var cbz = Path.Combine(_directory, "mixed.cbz");

        Assert.Null(PictureEpubConverter.TryConvert(epub, cbz));
        Assert.False(File.Exists(cbz));
    }

    [Fact]
    public void TryConvert_NotAnEpub_ReturnsNull()
    {
        var epub = Write("broken.epub", Encoding.UTF8.GetBytes("not a zip"));

        Assert.Null(PictureEpubConverter.TryConvert(epub, Path.Combine(_directory, "broken.cbz")));
    }

    private string Write(string name, byte[] data)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllBytes(path, data);
        return path;
    }

    private static byte[] Png(int width, int height)
    {
        using var image = new Image<Rgba32>(width, height);
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        return stream.ToArray();
    }

    private static byte[] Epub(IReadOnlyList<byte[]> images, int textPages, bool rightToLeft)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, byte[] data)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(data);
            }

            Add("mimetype", "application/epub+zip"u8.ToArray());
            Add("META-INF/container.xml", Encoding.UTF8.GetBytes("""
                <?xml version="1.0"?>
                <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                  <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
                </container>
                """));
            var manifest = new StringBuilder();
            var spine = new StringBuilder();
            var story = "<p>" + string.Concat(Enumerable.Repeat("Once upon a time there was a wolf. ", 10)) + "</p>";
            for (var index = 0; index < images.Count; index++)
            {
                Add($"OEBPS/images/p{index + 1}.png", images[index]);
                Add($"OEBPS/pages/p{index + 1}.xhtml", Encoding.UTF8.GetBytes(
                    $"""<?xml version="1.0"?><html xmlns="http://www.w3.org/1999/xhtml"><head><title>p</title></head><body><img src="../images/p{index + 1}.png" alt=""/>{(index < textPages ? story : "")}</body></html>"""));
                manifest.Append($"""<item id="i{index}" href="images/p{index + 1}.png" media-type="image/png"/><item id="p{index}" href="pages/p{index + 1}.xhtml" media-type="application/xhtml+xml"/>""");
                spine.Append($"""<itemref idref="p{index}"/>""");
            }

            Add("OEBPS/content.opf", Encoding.UTF8.GetBytes($"""
                <?xml version="1.0"?>
                <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="id">
                  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:opf="http://www.idpf.org/2007/opf">
                    <dc:identifier id="id">x</dc:identifier><dc:title>Wolf Pictures</dc:title>
                    <meta name="calibre:series" content="Wolf Series"/>
                  </metadata>
                  <manifest>{manifest}</manifest>
                  <spine{(rightToLeft ? " page-progression-direction=\"rtl\"" : "")}>{spine}</spine>
                </package>
                """));
        }

        return buffer.ToArray();
    }
}
