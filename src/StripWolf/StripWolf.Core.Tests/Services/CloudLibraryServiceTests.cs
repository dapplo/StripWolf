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
using StripWolf.Core.Services;
using Xunit;

namespace StripWolf.Core.Tests;

public sealed class CloudLibraryServiceTests
{
    [Fact]
    public async Task HaveSameContentAsync_ComparesTheBytes()
    {
        using var temp = new TempDirectory("cloud");
        var a = temp.Combine("a.cbz");
        var b = temp.Combine("b.cbz");
        var c = temp.Combine("c.cbz");
        var d = temp.Combine("d.cbz");
        var content = new byte[200_000];
        Random.Shared.NextBytes(content);
        await File.WriteAllBytesAsync(a, content);
        await File.WriteAllBytesAsync(b, content);
        var changed = (byte[])content.Clone();
        changed[^1] ^= 0xFF;
        await File.WriteAllBytesAsync(c, changed);
        await File.WriteAllBytesAsync(d, content[..1000]);

        Assert.True(await CloudLibraryService.HaveSameContentAsync(a, b));
        Assert.False(await CloudLibraryService.HaveSameContentAsync(a, c));
        Assert.False(await CloudLibraryService.HaveSameContentAsync(a, d));
    }

    [Fact]
    public void DetectComicExtension_RecognizesTheArchiveAndDocumentTypes()
    {
        Assert.Equal(".cbz", Detect(CreateZip(("page1.jpg", "jpeg"))));
        Assert.Equal(".pdf", Detect(Encoding.ASCII.GetBytes("%PDF-1.7\n")));
        Assert.Equal(".cbr", Detect([0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00]));
        Assert.Equal(".cb7", Detect([0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0x00, 0x04]));
        var tar = new byte[1024];
        Encoding.ASCII.GetBytes("ustar").CopyTo(tar, 257);
        Assert.Equal(".cbt", Detect(tar));
        Assert.Null(Detect(Encoding.ASCII.GetBytes("<html></html>")));
        Assert.Null(Detect([]));
    }

    [Fact]
    public void DetectComicExtension_RecognizesAnEpubByItsMimetypeEntry()
    {
        // An EPUB must start with the stored (uncompressed) "mimetype" entry: a local file header of 30 bytes,
        // the name, then the content
        var header = new byte[30];
        Encoding.ASCII.GetBytes("PK\u0003\u0004").CopyTo(header, 0);
        header[26] = 8; // file name length, no extra field
        var epub = header.Concat(Encoding.ASCII.GetBytes("mimetypeapplication/epub+zip")).Concat(new byte[64]).ToArray();
        var expected = ComicConstants.ComicExtensions.Contains(".epub") ? ".epub" : null;
        Assert.Equal(expected, Detect(epub));
    }

    [Theory]
    [InlineData("1234", ".cbz", "1234.cbz")]
    [InlineData("Craphound-1.1", ".cbz", "Craphound-1.1.cbz")]
    [InlineData("comic.zip", ".cbz", "comic.cbz")]
    [InlineData("comic.RAR", ".cbr", "comic.cbr")]
    [InlineData(".zip", ".cbz", "comic.cbz")]
    public void WithComicExtension_AppendsOrReplacesArchiveExtensions(string fileName, string extension, string expected)
    {
        Assert.Equal(expected, ComicConstants.WithComicExtension(fileName, extension));
    }

    private static string? Detect(byte[] content)
    {
        using var stream = new MemoryStream(content);
        return ComicConstants.DetectComicExtension(stream);
    }

    private static byte[] CreateZip(params (string Name, string Content)[] entries)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
                using var entryStream = entry.Open();
                entryStream.Write(Encoding.ASCII.GetBytes(content));
            }
        }
        return memory.ToArray();
    }
}
