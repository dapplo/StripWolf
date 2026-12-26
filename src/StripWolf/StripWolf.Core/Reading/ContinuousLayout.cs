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

using Avalonia;

namespace StripWolf.Core.Reading;

/// <summary>
/// Where the pages of continuous scrolling are: all in one column, below each other without a gap. Pages whose size is not known yet get
/// the usual shape of a comic page.
/// </summary>
public sealed class ContinuousLayout
{
    private const double UnknownAspect = 1.5;

    private readonly int[] _pages;
    private readonly double[] _tops;
    private readonly Dictionary<int, int> _positions;

    /// <param name="pages">The pages (indexes in the file) in the order they are read</param>
    /// <param name="getSize">The size of a page in pixels, null when it is not known yet</param>
    /// <param name="width">The width of the column</param>
    public ContinuousLayout(IEnumerable<int> pages, Func<int, PixelSize?> getSize, double width)
    {
        _pages = [.. pages];
        Width = Math.Max(1, width);
        _tops = new double[_pages.Length + 1];
        _positions = new Dictionary<int, int>(_pages.Length);
        for (var i = 0; i < _pages.Length; i++)
        {
            _positions[_pages[i]] = i;
            var aspect = getSize(_pages[i]) is { Width: > 0, Height: > 0 } size ? size.Height / (double)size.Width : UnknownAspect;
            _tops[i + 1] = _tops[i] + Width * aspect;
        }
    }

    public double Width { get; }

    /// <summary>The height of all pages together</summary>
    public double Height => _tops[^1];

    public bool IsEmpty => _pages.Length == 0;

    /// <summary>The top and height of a page, null when the page is not part of the column (skipped)</summary>
    public (double Top, double Height)? Find(int page) => _positions.TryGetValue(page, out var position)
        ? (_tops[position], _tops[position + 1] - _tops[position])
        : null;

    /// <summary>The page at a height; the first or last one outside the column</summary>
    public int PageAt(double y) => _pages[PositionAt(y)];

    /// <summary>The pages that are (partly) between two heights, in reading order</summary>
    public IEnumerable<int> PagesBetween(double top, double bottom)
    {
        if (IsEmpty || bottom <= 0 || top >= Height)
        {
            yield break;
        }

        for (var i = PositionAt(top); i < _pages.Length && _tops[i] < bottom; i++)
        {
            yield return _pages[i];
        }
    }

    /// <summary>
    /// The page being read: the one at the middle of the screen, but the first one at the very top and the last one at the very end, also
    /// when those are too short to reach the middle.
    /// </summary>
    public int PageInView(double offset, double viewportHeight)
    {
        if (offset <= 1)
        {
            return _pages[0];
        }

        return offset + viewportHeight >= Height - 1 ? _pages[^1] : PageAt(offset + viewportHeight / 2);
    }

    /// <summary>
    /// The offset that shows the same spot in another layout of the pages (other sizes, another width): the spot at the top of the screen stays
    /// </summary>
    public double Translate(double offset, ContinuousLayout target)
    {
        if (IsEmpty || target.IsEmpty)
        {
            return 0;
        }

        var page = PageAt(offset);
        var (top, height) = Find(page)!.Value;
        return target.Find(page) is { } found
            ? found.Top + (offset - top) / height * found.Height
            : Math.Min(offset, target.Height);
    }

    private int PositionAt(double y)
    {
        var index = Array.BinarySearch(_tops, y);
        return Math.Clamp(index >= 0 ? index : ~index - 1, 0, _pages.Length - 1);
    }
}
