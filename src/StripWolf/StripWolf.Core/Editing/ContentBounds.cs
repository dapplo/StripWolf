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

namespace StripWolf.Core.Editing;

/// <summary>
/// Finds the content of a scanned page: the area that differs from the colour of the page border (scanner bed,
/// paper margin), for the automatic crop of the editor.
/// </summary>
public static class ContentBounds
{
    /// <summary>
    /// The content rectangle, normalized to the image, with a small margin. The whole image when nothing is found.
    /// </summary>
    /// <param name="image">The page</param>
    /// <param name="tolerance">The difference (0-255, per channel) from the border colour that counts as content</param>
    /// <param name="margin">Margin kept around the content, as part of the image size</param>
    public static NormalizedRect Find(Image<Rgba32> image, int tolerance = 40, double margin = 0.005)
    {
        int width = image.Width, height = image.Height;
        if (width < 8 || height < 8)
        {
            return NormalizedRect.Full;
        }

        var border = BorderColour(image);
        // A row or column counts as content when more than 0.5% of its pixels differ, so dust and scanner noise don't
        var rows = new int[height];
        var columns = new int[width];
        image.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < accessor.Height; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (int x = 0; x < row.Length; x++)
                {
                    var pixel = row[x];
                    if (Math.Abs(pixel.R - border.R) > tolerance || Math.Abs(pixel.G - border.G) > tolerance || Math.Abs(pixel.B - border.B) > tolerance)
                    {
                        rows[y]++;
                        columns[x]++;
                    }
                }
            }
        });

        int rowLimit = Math.Max(1, width / 200), columnLimit = Math.Max(1, height / 200);
        int top = Array.FindIndex(rows, count => count > rowLimit);
        int bottom = Array.FindLastIndex(rows, count => count > rowLimit);
        int left = Array.FindIndex(columns, count => count > columnLimit);
        int right = Array.FindLastIndex(columns, count => count > columnLimit);
        if (top < 0 || left < 0 || bottom <= top || right <= left)
        {
            return NormalizedRect.Full;
        }

        double x0 = Math.Max(0, left / (double)width - margin);
        double y0 = Math.Max(0, top / (double)height - margin);
        double x1 = Math.Min(1, (right + 1) / (double)width + margin);
        double y1 = Math.Min(1, (bottom + 1) / (double)height + margin);
        return new NormalizedRect(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>
    /// The median colour of the outermost pixels
    /// </summary>
    private static Rgba32 BorderColour(Image<Rgba32> image)
    {
        var r = new List<byte>();
        var g = new List<byte>();
        var b = new List<byte>();
        void Add(Rgba32 pixel)
        {
            r.Add(pixel.R);
            g.Add(pixel.G);
            b.Add(pixel.B);
        }

        for (int x = 0; x < image.Width; x += 2)
        {
            Add(image[x, 0]);
            Add(image[x, image.Height - 1]);
        }

        for (int y = 0; y < image.Height; y += 2)
        {
            Add(image[0, y]);
            Add(image[image.Width - 1, y]);
        }

        static byte Median(List<byte> values)
        {
            values.Sort();
            return values[values.Count / 2];
        }

        return new Rgba32(Median(r), Median(g), Median(b));
    }
}
