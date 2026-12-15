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

using System.Globalization;

namespace StripWolf.Core.Models;

/// <summary>
/// Reads and writes <see cref="Comic.ServerSkippedPages"/>: 0-based page indexes, comma separated
/// </summary>
public static class ServerSkippedPageList
{
    public static string Format(IEnumerable<int> pageIndexes) =>
        string.Join(',', pageIndexes.Where(index => index >= 0).Distinct().Order().Select(index => index.ToString(CultureInfo.InvariantCulture)));

    /// <summary>
    /// The page indexes in the stored text; parts that aren't a page index are left out
    /// </summary>
    public static HashSet<int> Parse(string? value)
    {
        var pages = new HashSet<int>();
        if (string.IsNullOrEmpty(value))
        {
            return pages;
        }

        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            {
                pages.Add(index);
            }
        }

        return pages;
    }
}
