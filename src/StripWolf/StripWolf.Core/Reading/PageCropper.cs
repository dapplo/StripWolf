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
using Avalonia.Media.Imaging;
using StripWolf.Core.Controls;
using StripWolf.Core.Editing;

namespace StripWolf.Core.Reading;

/// <summary>
/// Cuts the white border off a page while it is read (<see cref="WhiteBorders"/>). The file is never changed.
/// </summary>
internal static class PageCropper
{
    /// <summary>The part of the page to show, the whole page when it has no light border. The page is only decoded small for this.</summary>
    /// <param name="image">The page as it is in the file, a seekable stream at its start; it is at its start again afterwards</param>
    /// <param name="width">The width of the page in pixels</param>
    public static NormalizedRect Find(Stream image, int width)
    {
        using var sample = Bitmap.DecodeToWidth(image, Math.Min(width, WhiteBorders.SampleWidth), BitmapInterpolationMode.MediumQuality);
        image.Position = 0;
        return sample.Format is { BitsPerPixel: 32 }
            ? WhiteBorders.Find(CoverPixels.Luminance(sample), sample.PixelSize.Width, sample.PixelSize.Height)
            : NormalizedRect.Full;
    }

    /// <summary>The part of the page as a bitmap of its own, <paramref name="page"/> is disposed then</summary>
    public static Bitmap Crop(Bitmap page, NormalizedRect part)
    {
        var size = page.PixelSize;
        int left = (int)(part.X * size.Width), top = (int)(part.Y * size.Height);
        var area = new PixelRect(left, top,
            Math.Clamp((int)Math.Round(part.Width * size.Width), 1, size.Width - left),
            Math.Clamp((int)Math.Round(part.Height * size.Height), 1, size.Height - top));
        if (area.Size == size || page.Format is not { BitsPerPixel: 32 } format)
        {
            return page;
        }

        var stride = area.Width * 4;
        var length = stride * area.Height;
        var pixels = Marshal.AllocHGlobal(length);
        try
        {
            page.CopyPixels(area, pixels, length, stride);
            return new Bitmap(format, page.AlphaFormat ?? Avalonia.Platform.AlphaFormat.Premul, pixels, area.Size, page.Dpi, stride);
        }
        finally
        {
            Marshal.FreeHGlobal(pixels);
            page.Dispose();
        }
    }
}
