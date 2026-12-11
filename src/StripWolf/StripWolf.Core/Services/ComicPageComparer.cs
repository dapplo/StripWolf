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
/// Comparer for comic page file paths.
/// Sorts directories first, then files within each directory.
/// Uses natural string ordering for proper numeric sorting.
/// </summary>
internal sealed class ComicPageComparer : IComparer<string>
{
    public static readonly ComicPageComparer Instance = new();

    private ComicPageComparer() { }

    public int Compare(string? x, string? y)
    {
        if (x == null && y == null) return 0;
        if (x == null) return -1;
        if (y == null) return 1;

        // Normalize path separators
        x = x.Replace('\\', '/');
        y = y.Replace('\\', '/');

        var xParts = x.Split('/');
        var yParts = y.Split('/');

        // Compare path components
        var minParts = Math.Min(xParts.Length, yParts.Length);
        
        for (var i = 0; i < minParts; i++)
        {
            var isLastX = i == xParts.Length - 1;
            var isLastY = i == yParts.Length - 1;
            
            // If one is a directory component and the other is a file, directory goes first
            if (!isLastX && isLastY)
            {
                // x has more path components (is in a subdirectory), compare at this level
                var cmp = NaturalCompare(xParts[i], yParts[i]);
                if (cmp != 0) return cmp;
                // If same prefix, directory path sorts before file at same level
                return -1;
            }
            if (isLastX && !isLastY)
            {
                var cmp = NaturalCompare(xParts[i], yParts[i]);
                if (cmp != 0) return cmp;
                // If same prefix, file sorts after directory at same level
                return 1;
            }

            // Both are at the same depth level, compare naturally
            var result = NaturalCompare(xParts[i], yParts[i]);
            if (result != 0)
            {
                return result;
            }
        }

        // If all compared parts are equal, shorter path comes first
        return xParts.Length.CompareTo(yParts.Length);
    }

    private static int NaturalCompare(string x, string y) => NaturalStringComparer.CompareNatural(x, y);
}
