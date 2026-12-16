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

using StripWolf.Core.Services;
using Xunit;

namespace StripWolf.Core.Tests;

public sealed class PdfPictureCropTests
{
    [Theory]
    // Robin's Batman PDF: a 491×756 pt scan centered on US Letter (612×792)
    [InlineData(612, 792, 491.25, 756, true)]
    // A scan fitted to the page's width
    [InlineData(612, 792, 600, 700, true)]
    // Already (nearly) the whole page: nothing to cut
    [InlineData(612, 792, 612, 792, false)]
    [InlineData(612, 792, 605, 780, false)]
    // Fills neither side to 90 %
    [InlineData(612, 792, 500, 650, false)]
    // A strip across the page: fills the width, but not half of the page
    [InlineData(612, 792, 612, 300, false)]
    [InlineData(0, 792, 491, 756, false)]
    public void ShouldCrop(double pageWidth, double pageHeight, double pictureWidth, double pictureHeight, bool expected)
    {
        Assert.Equal(expected, PdfPictureCrop.ShouldCrop(pageWidth, pageHeight, pictureWidth, pictureHeight));
    }

    [Fact]
    public void FindPicture_ScanCenteredOnWhitePage()
    {
        // US Letter at 150 DPI, the scan at 1023×1575 in the middle
        var page = Page(1275, 1650, (126, 37, 1023, 1575));

        var picture = PdfPictureCrop.FindPicture(page, 1275, 1650, 1275 * 4);

        Assert.Equal(new PixelRect(126, 37, 1023, 1575), picture);
    }

    [Fact]
    public void FindPicture_ScanWithLightEdges_KeepsThem()
    {
        // The scan's own paper is light but not page white: it stays
        var page = Page(1275, 1650, (126, 37, 1023, 1575), colour: 240);

        Assert.Equal(new PixelRect(126, 37, 1023, 1575), PdfPictureCrop.FindPicture(page, 1275, 1650, 1275 * 4));
    }

    [Fact]
    public void FindPicture_RowsWithPadding()
    {
        // Stride larger than the row (iOS contexts may pad rows), the padding is not looked at
        const int width = 100, height = 120, stride = width * 4 + 16;
        var page = new byte[stride * height];
        Array.Fill(page, (byte)255);
        for (int y = 0; y < height; y++)
        {
            for (int x = 10; x < 90; x++)
            {
                page.AsSpan(y * stride + x * 4, 3).Fill(30);
            }

            page.AsSpan(y * stride + width * 4, 16).Clear();
        }

        Assert.Equal(new PixelRect(10, 0, 80, 120), PdfPictureCrop.FindPicture(page, width, height, stride));
    }

    [Fact]
    public void FindPicture_FullPage_ReturnsNull()
    {
        var page = Page(200, 300, (0, 0, 200, 300));

        Assert.Null(PdfPictureCrop.FindPicture(page, 200, 300, 200 * 4));
    }

    [Fact]
    public void FindPicture_SmallPictureOnPage_ReturnsNull()
    {
        // A text page with an illustration: not a scan, keep the page as it is
        var page = Page(200, 300, (50, 50, 100, 100));

        Assert.Null(PdfPictureCrop.FindPicture(page, 200, 300, 200 * 4));
    }

    [Fact]
    public void FindPicture_EmptyPage_ReturnsNull()
    {
        var page = new byte[200 * 300 * 4];
        Array.Fill(page, (byte)255);

        Assert.Null(PdfPictureCrop.FindPicture(page, 200, 300, 200 * 4));
    }

    [Fact]
    public void FindPicture_BufferTooSmall_ReturnsNull()
    {
        Assert.Null(PdfPictureCrop.FindPicture(new byte[10], 200, 300, 200 * 4));
    }

    private static byte[] Page(int width, int height, (int X, int Y, int Width, int Height) picture, byte colour = 60)
    {
        var page = new byte[width * height * 4];
        Array.Fill(page, (byte)255);
        for (int y = picture.Y; y < picture.Y + picture.Height; y++)
        {
            for (int x = picture.X; x < picture.X + picture.Width; x++)
            {
                var i = (y * width + x) * 4;
                page[i] = colour;
                page[i + 1] = colour;
                page[i + 2] = colour;
            }
        }

        return page;
    }
}
