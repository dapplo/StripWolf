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
using StripWolf.Core.Services;
using Xunit;

namespace StripWolf.Core.Tests;

public sealed class ImageSizeTests
{
    public static TheoryData<string> Formats => ["jpeg", "png", "gif", "webp", "bmp", "tiff"];

    [Theory]
    [MemberData(nameof(Formats))]
    public void TryRead_MatchesImageSharp(string format)
    {
        var data = Encode(format, 37, 23);

        Assert.True(ImageSize.TryRead(data, out int width, out int height, out string? mediaType));
        var info = Image.Identify(data);
        Assert.Equal((info.Width, info.Height), (width, height));
        Assert.Equal(info.Metadata.DecodedImageFormat!.DefaultMimeType, mediaType);
    }

    [Theory]
    [MemberData(nameof(Formats))]
    public void TryRead_Stream_RewindsAfterReading(string format)
    {
        var data = Encode(format, 41, 17);
        using var stream = new MemoryStream(data, writable: false);

        Assert.True(ImageSize.TryRead(stream, out int width, out int height));
        Assert.Equal((41, 17), (width, height));
        Assert.Equal(0, stream.Position);
    }

    [Fact]
    public void TryRead_NotAnImage_ReturnsFalse()
    {
        byte[] data = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];

        Assert.False(ImageSize.TryRead(data, out _, out _, out _));
        using var stream = new MemoryStream(data);
        Assert.False(ImageSize.TryRead(stream, out _, out _));
    }

    private static byte[] Encode(string format, int width, int height)
    {
        using var image = new Image<Rgba32>(width, height);
        using var stream = new MemoryStream();
        switch (format)
        {
            case "jpeg": image.SaveAsJpeg(stream); break;
            case "png": image.SaveAsPng(stream); break;
            case "gif": image.SaveAsGif(stream); break;
            case "webp": image.SaveAsWebp(stream); break;
            case "bmp": image.SaveAsBmp(stream); break;
            default: image.SaveAsTiff(stream); break;
        }

        return stream.ToArray();
    }
}
