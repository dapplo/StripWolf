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

using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace StripWolf.Core.Controls;

/// <summary>
/// The pixels of a decoded cover for the 3D book: its brightness, for finding a wrap-around scan's spine fold (Formats
/// <c>CoverCrop.AlignToFold</c>), and the colour of a strip of it, for the plain side of a book without a scanned spine.
/// </summary>
public static class CoverPixels
{
    /// <summary>The bitmap as 32-bit pixels (blue, green, red, alpha, or red first for an RGBA bitmap), row after row</summary>
    private static (byte[] Pixels, bool RedFirst) Read(Bitmap bitmap)
    {
        var size = bitmap.PixelSize;
        var stride = size.Width * 4;
        var pixels = new byte[stride * size.Height];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            bitmap.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), pixels.Length, stride);
        }
        finally
        {
            handle.Free();
        }
        return (pixels, bitmap.Format == PixelFormats.Rgba8888);
    }

    /// <summary>The bitmap's brightness (0-255), one byte per pixel, row after row</summary>
    public static byte[] Luminance(Bitmap bitmap)
    {
        var (pixels, redFirst) = Read(bitmap);
        var luminance = new byte[pixels.Length / 4];
        for (var i = 0; i < luminance.Length; i++)
        {
            var p = i * 4;
            int r = pixels[p + (redFirst ? 0 : 2)], g = pixels[p + 1], b = pixels[p + (redFirst ? 2 : 0)];
            luminance[i] = (byte)((r * 77 + g * 150 + b * 29) >> 8);
        }
        return luminance;
    }

    /// <summary>
    /// The colour of the book's plain side: the average of a strip 3 % as wide as <paramref name="front"/> (pixels) at its left edge (its
    /// right edge with <paramref name="rightEdge"/>), a little darker, as a side in the shade
    /// </summary>
    public static Color SideColour(Bitmap bitmap, Rect front, bool rightEdge)
    {
        var (pixels, redFirst) = Read(bitmap);
        var size = bitmap.PixelSize;
        var strip = Math.Max(1, (int)(front.Width * 0.03));
        var left = Math.Clamp((int)(rightEdge ? front.Right - strip : front.X), 0, size.Width - 1);
        var right = Math.Clamp(left + strip, left + 1, size.Width);
        var top = Math.Clamp((int)front.Y, 0, size.Height - 1);
        var bottom = Math.Clamp((int)front.Bottom, top + 1, size.Height);
        long r = 0, g = 0, b = 0, n = 0;
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                var p = (y * size.Width + x) * 4;
                r += pixels[p + (redFirst ? 0 : 2)];
                g += pixels[p + 1];
                b += pixels[p + (redFirst ? 2 : 0)];
                n++;
            }
        }
        const double shade = 0.8;
        return Color.FromRgb((byte)(r / n * shade), (byte)(g / n * shade), (byte)(b / n * shade));
    }
}
