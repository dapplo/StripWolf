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

using StripWolf.Core.Editing;

namespace StripWolf.Core.Reading;

/// <summary>
/// Finds the empty light border around a page, to show the page without it while reading. The browser reader of StripWolf Server uses the
/// same rules (<c>borders.js</c>). Careful on purpose: a side without a plain light border stays as it is, a page number or a balloon that
/// sticks out stops the crop, and no side loses more than a fifth of the page.
/// </summary>
public static class WhiteBorders
{
    /// <summary>The width a page is looked at: enough to find the border to about half a percent</summary>
    public const int SampleWidth = 400;

    /// <summary>The darkest paper (0-255): old paper is yellow, but a grey or coloured background belongs to the page</summary>
    private const int MinPaperLuminance = 180;

    /// <summary>How much darker than the paper a pixel can be: paper texture and JPEG noise</summary>
    private const int Tolerance = 28;

    /// <summary>The part of a line that can be darker: dust and specks</summary>
    private const double MaxSpecks = 0.005;

    /// <summary>The most a side can lose, so that a page with one small drawing in the middle isn't blown up</summary>
    private const double MaxCrop = 0.2;

    /// <summary>The part of the page kept around the content</summary>
    private const double Margin = 0.005;

    /// <summary>Less than this is not worth it</summary>
    private const double MinCrop = 0.01;

    /// <summary>The part of the page to show, the whole page when it has no light border</summary>
    /// <param name="luminance">The brightness of the page (0-255), one byte per pixel, row after row</param>
    /// <param name="width">The number of pixels in a row</param>
    /// <param name="height">The number of rows</param>
    public static NormalizedRect Find(ReadOnlySpan<byte> luminance, int width, int height)
    {
        if (width < 20 || height < 20 || luminance.Length < width * height)
        {
            return NormalizedRect.Full;
        }

        var top = CountBorderLines(luminance, 0, width, height, 1, width);
        if (top == height)
        {
            // an empty page
            return NormalizedRect.Full;
        }

        var bottom = CountBorderLines(luminance, (height - 1) * width, -width, height, 1, width);
        var left = CountBorderLines(luminance, 0, 1, width, width, height);
        var right = CountBorderLines(luminance, width - 1, -1, width, width, height);

        double x = Crop(left, width), y = Crop(top, height);
        return new NormalizedRect(x, y, 1 - x - Crop(right, width), 1 - y - Crop(bottom, height));
    }

    /// <summary>The number of lines from one side on that are only paper</summary>
    private static int CountBorderLines(ReadOnlySpan<byte> luminance, int start, int lineStep, int lineCount, int pixelStep, int pixelCount)
    {
        var paper = Median(luminance, start, pixelStep, pixelCount);
        if (paper < MinPaperLuminance)
        {
            return 0;
        }

        var maxSpecks = (int)(pixelCount * MaxSpecks);
        for (var line = 0; line < lineCount; line++)
        {
            var specks = 0;
            for (var i = 0; i < pixelCount; i++)
            {
                if (luminance[start + line * lineStep + i * pixelStep] < paper - Tolerance && ++specks > maxSpecks)
                {
                    return line;
                }
            }
        }

        return lineCount;
    }

    private static int Median(ReadOnlySpan<byte> luminance, int start, int step, int count)
    {
        Span<int> histogram = stackalloc int[256];
        for (var i = 0; i < count; i++)
        {
            histogram[luminance[start + i * step]]++;
        }

        int value = 0, seen = histogram[0];
        while (seen <= count / 2)
        {
            seen += histogram[++value];
        }

        return value;
    }

    private static double Crop(int lines, int size)
    {
        var crop = Math.Min(MaxCrop, lines / (double)size - Margin);
        return crop < MinCrop ? 0 : crop;
    }
}
