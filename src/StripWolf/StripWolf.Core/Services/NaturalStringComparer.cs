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
/// Case-insensitive string comparer that compares embedded numbers by value: "Issue 2" sorts before "Issue 10".
/// </summary>
internal sealed class NaturalStringComparer : IComparer<string>
{
    public static readonly NaturalStringComparer Instance = new();

    private NaturalStringComparer() { }

    public int Compare(string? x, string? y)
    {
        if (x == null && y == null) return 0;
        if (x == null) return -1;
        if (y == null) return 1;
        return CompareNatural(x, y);
    }

    /// <summary>
    /// Natural string comparison that handles numbers correctly.
    /// "page2" comes before "page10".
    /// </summary>
    public static int CompareNatural(string x, string y)
    {
        var xi = 0;
        var yi = 0;

        while (xi < x.Length && yi < y.Length)
        {
            var xc = x[xi];
            var yc = y[yi];

            // If both are digits, compare as numbers
            if (char.IsDigit(xc) && char.IsDigit(yc))
            {
                // Extract the full number from both strings
                var xNumStart = xi;
                while (xi < x.Length && char.IsDigit(x[xi])) xi++;
                if (!long.TryParse(x.AsSpan(xNumStart, xi - xNumStart), out var xNum))
                {
                    // Fallback to string comparison if number is too large
                    return string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
                }

                var yNumStart = yi;
                while (yi < y.Length && char.IsDigit(y[yi])) yi++;
                if (!long.TryParse(y.AsSpan(yNumStart, yi - yNumStart), out var yNum))
                {
                    // Fallback to string comparison if number is too large
                    return string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
                }

                var numCmp = xNum.CompareTo(yNum);
                if (numCmp != 0) return numCmp;
            }
            else
            {
                // Compare as characters (case-insensitive)
                var charCmp = char.ToLowerInvariant(xc).CompareTo(char.ToLowerInvariant(yc));
                if (charCmp != 0) return charCmp;
                xi++;
                yi++;
            }
        }

        // If we've exhausted one string, the shorter one comes first
        return (x.Length - xi).CompareTo(y.Length - yi);
    }
}
