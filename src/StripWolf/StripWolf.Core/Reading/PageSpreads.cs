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

namespace StripWolf.Core.Reading;

/// <summary>
/// What two-page mode shows at once: one page, or two side by side
/// </summary>
/// <param name="Left">The page (index in the file), of two pages the left one</param>
/// <param name="Right">The page beside it, null when the page is shown alone</param>
public readonly record struct PageSpread(int Left, int? Right = null)
{
    public bool Contains(int page) => page == Left || page == Right;

    /// <summary>The pages of the spread, from left to right</summary>
    public IEnumerable<int> Pages => Right is { } right ? [Left, right] : [Left];

    /// <summary>The page that is read first</summary>
    /// <param name="rightToLeft">The next page is on the left</param>
    public int FirstRead(bool rightToLeft) => rightToLeft && Right is { } right ? right : Left;
}

/// <summary>
/// Pairs the pages of a comic for two-page mode, by the same rules as the browser reader of StripWolf Server: skipped pages are left
/// out, the cover can be shown alone, a wide page (a double page in one image) is always shown alone, and the pairs start again after it.
/// </summary>
public sealed class PageSpreads
{
    private readonly PageSpread[] _spreads;

    private PageSpreads(PageSpread[] spreads) => _spreads = spreads;

    /// <summary>The spreads in the order of the file</summary>
    public IReadOnlyList<PageSpread> Spreads => _spreads;

    /// <param name="pageCount">The number of pages in the file</param>
    /// <param name="startsAtBack">The cover is the last page of the file: pairs are made from there</param>
    /// <param name="rightToLeft">Of two pages the first one that is read is on the right</param>
    /// <param name="coverAlone">The first page that is read is shown alone</param>
    /// <param name="isSkipped">The page is not shown</param>
    /// <param name="isWide">The page is a double page in one image</param>
    public static PageSpreads Build(int pageCount, bool startsAtBack, bool rightToLeft, bool coverAlone, Func<int, bool> isSkipped, Func<int, bool> isWide)
    {
        var pages = Enumerable.Range(0, Math.Max(0, pageCount)).Where(page => !isSkipped(page)).ToList();
        if (startsAtBack)
        {
            pages.Reverse();
        }

        var spreads = new List<PageSpread>(pages.Count / 2 + 2);
        for (var i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            var isAlone = (i == 0 && coverAlone) || i + 1 == pages.Count || isWide(page) || isWide(pages[i + 1]);
            if (isAlone)
            {
                spreads.Add(new PageSpread(page));
                continue;
            }

            var next = pages[++i];
            spreads.Add(rightToLeft ? new PageSpread(next, page) : new PageSpread(page, next));
        }

        if (startsAtBack)
        {
            spreads.Reverse();
        }

        return new PageSpreads([.. spreads]);
    }

    /// <summary>The spread a page is shown in. A skipped page that was opened on purpose is shown alone.</summary>
    public PageSpread Find(int page)
    {
        var index = IndexFrom(page);
        return index < _spreads.Length && _spreads[index].Contains(page) ? _spreads[index] : new PageSpread(page);
    }

    /// <summary>The spread beside the one of a page, null when there is none</summary>
    /// <param name="page">The page shown now</param>
    /// <param name="step">1 for the spread after it in the file, -1 for the one before it</param>
    public PageSpread? Neighbour(int page, int step)
    {
        var index = IndexFrom(page);
        if (step < 0)
        {
            index--;
        }
        else if (index < _spreads.Length && _spreads[index].Contains(page))
        {
            index++;
        }

        return index >= 0 && index < _spreads.Length ? _spreads[index] : null;
    }

    /// <summary>The first spread that ends at or after the page</summary>
    private int IndexFrom(int page)
    {
        int low = 0, high = _spreads.Length;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_spreads[middle].Pages.Max() < page)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }
}
