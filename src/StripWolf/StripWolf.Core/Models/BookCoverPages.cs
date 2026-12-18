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

namespace StripWolf.Core.Models;

/// <summary>
/// The pages and the thickness of the 3D book in the comic information (<see cref="Controls.BookCover3D"/>), the same rules as
/// StripWolf Server's book page: the back cover is the last BackCover page, else the last page a reader shows; the book is thicker
/// with more pages.
/// </summary>
public static class BookCoverPages
{
    /// <summary>The thinnest book, as a fraction of the cover's width</summary>
    public const double MinDepth = 0.02;

    /// <summary>The thickest book (about 400 pages and more), as a fraction of the cover's width</summary>
    public const double MaxDepth = 0.12;

    /// <summary>The page count assumed when it is unknown: a 48-page album</summary>
    public const int UnknownPages = 48;

    /// <summary>The book's thickness as a fraction of the cover's width</summary>
    public static double Depth(int pageCount) =>
        Math.Clamp(0.0125 + (pageCount > 0 ? pageCount : UnknownPages) * 0.00027, MinDepth, MaxDepth);

    /// <summary>
    /// The index (from 0) of the back cover: the last page ComicInfo.xml calls BackCover, else the last page a reader shows (not
    /// Deleted, not a page the server marks as skipped). Null when there is no such page apart from the front cover (the first
    /// FrontCover page, else the first page).
    /// </summary>
    public static int? BackCoverIndex(int pageCount, IReadOnlyDictionary<int, ComicPageType> types, IReadOnlySet<int> serverSkipped)
    {
        if (pageCount < 2)
        {
            return null;
        }
        var front = types.Where(type => type.Value == ComicPageType.FrontCover).Select(type => (int?)type.Key).Min() ?? 0;
        bool Shown(int index) => !serverSkipped.Contains(index) && !(types.TryGetValue(index, out var type) && type == ComicPageType.Deleted);
        int? back = types.Where(type => type.Value == ComicPageType.BackCover && type.Key < pageCount && Shown(type.Key))
            .Select(type => (int?)type.Key).Max();
        back ??= Enumerable.Range(0, pageCount).Reverse().Cast<int?>().FirstOrDefault(index => Shown(index!.Value));
        return back is null || back == front ? null : back;
    }
}
