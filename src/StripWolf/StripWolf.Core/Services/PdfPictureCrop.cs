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


namespace StripWolf.Core.Services;

/// <summary>
/// Scanned comics are often stored in a PDF as one picture drawn on a page of another shape, for example a scan
/// centered on a US Letter page. Such a page is shown cut to the picture, without the white bars around it. The rule is
/// the one of StripWolf Server: the picture covers at least half of the page and fills at least 90 % of its height or
/// its width; a page that is already about 98 % covered is left whole.
/// </summary>
public static class PdfPictureCrop
{
    private const double MinimumAreaShare = 0.5;
    private const double MinimumSideShare = 0.9;
    private const double WholePageShare = 0.98;

    /// <summary>
    /// The lightest colour value (per channel) that still counts as the white page around a picture: renderers fill the
    /// page white, a JPEG scan seldom has rows of pure white at its very edge
    /// </summary>
    private const byte PageWhite = 254;

    /// <summary>
    /// True when a picture of <paramref name="pictureWidth"/> by <paramref name="pictureHeight"/> on a page of
    /// <paramref name="pageWidth"/> by <paramref name="pageHeight"/> (any unit, the picture lying inside the page) is
    /// worth cutting the page to
    /// </summary>
    public static bool ShouldCrop(double pageWidth, double pageHeight, double pictureWidth, double pictureHeight)
    {
        if (pageWidth <= 0 || pageHeight <= 0 || pictureWidth <= 0 || pictureHeight <= 0)
        {
            return false;
        }

        double widthShare = Math.Min(1, pictureWidth / pageWidth), heightShare = Math.Min(1, pictureHeight / pageHeight);
        if (widthShare >= WholePageShare && heightShare >= WholePageShare)
        {
            return false;
        }

        return widthShare * heightShare >= MinimumAreaShare &&
               (widthShare >= MinimumSideShare || heightShare >= MinimumSideShare);
    }

    /// <summary>
    /// For renderers that cannot tell where the pictures of a page are (Android, iOS): finds the part of a rendered
    /// page that is not the white page around it, and returns it when the page should be cut to it (see
    /// <see cref="ShouldCrop"/>), else null.
    /// </summary>
    /// <param name="pixels">The rendered page, 4 bytes a pixel with the colour in the first three (RGBA, BGRA)</param>
    /// <param name="width">Width in pixels</param>
    /// <param name="height">Height in pixels</param>
    /// <param name="stride">Bytes per row</param>
    public static PixelRect? FindPicture(ReadOnlySpan<byte> pixels, int width, int height, int stride)
    {
        if (width <= 0 || height <= 0 || stride < width * 4 || pixels.Length < (long)stride * (height - 1) + width * 4)
        {
            return null;
        }

        int top = 0;
        while (top < height && IsWhiteRow(pixels, stride, top, 0, width))
        {
            top++;
        }

        if (top == height)
        {
            return null; // An empty page
        }

        int bottom = height - 1;
        while (bottom > top && IsWhiteRow(pixels, stride, bottom, 0, width))
        {
            bottom--;
        }

        int left = 0;
        while (left < width && IsWhiteColumn(pixels, stride, left, top, bottom))
        {
            left++;
        }

        int right = width - 1;
        while (right > left && IsWhiteColumn(pixels, stride, right, top, bottom))
        {
            right--;
        }

        var picture = new PixelRect(left, top, right - left + 1, bottom - top + 1);
        return ShouldCrop(width, height, picture.Width, picture.Height) ? picture : null;
    }

    private static bool IsWhiteRow(ReadOnlySpan<byte> pixels, int stride, int y, int fromX, int toX)
    {
        var row = pixels.Slice(y * stride + fromX * 4, (toX - fromX) * 4);
        for (int i = 0; i < row.Length; i += 4)
        {
            if (row[i] < PageWhite || row[i + 1] < PageWhite || row[i + 2] < PageWhite)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsWhiteColumn(ReadOnlySpan<byte> pixels, int stride, int x, int fromY, int toY)
    {
        for (int y = fromY, i = fromY * stride + x * 4; y <= toY; y++, i += stride)
        {
            if (pixels[i] < PageWhite || pixels[i + 1] < PageWhite || pixels[i + 2] < PageWhite)
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// A rectangle in pixels, from the top left corner
/// </summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height);
