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
using System.Text.RegularExpressions;
using StripWolf.Core.Models;

namespace StripWolf.Core.Services;

/// <summary>
/// The order of the comics in a series. The ComicInfo Number wins, comics without one use the number in their title
/// or file name ("Asterix 12", "Saga #3", "Vol. 2", "Tome 1.5"), remaining ties are sorted naturally by title.
/// </summary>
internal static partial class ComicSeriesOrder
{
    /// <summary>
    /// Orders the comics of one series.
    /// </summary>
    public static IOrderedEnumerable<Comic> Order(IEnumerable<Comic> comics) => comics
        .OrderBy(SortNumber)
        .ThenBy(comic => comic.Title, NaturalStringComparer.Instance)
        .ThenBy(comic => Path.GetFileNameWithoutExtension(comic.FilePath), NaturalStringComparer.Instance)
        .ThenBy(comic => comic.Id);

    /// <summary>
    /// The number the comic is sorted by: the ComicInfo Number, else the number from the title or file name,
    /// comics without any number go last.
    /// </summary>
    public static float SortNumber(Comic comic) =>
        comic.Number
        ?? GuessNumber(comic.Title, comic.SeriesName)
        ?? GuessNumber(Path.GetFileNameWithoutExtension(comic.FilePath), comic.SeriesName)
        ?? float.MaxValue;

    /// <summary>
    /// Finds the issue or volume number in a title or file name, null when there is none.
    /// </summary>
    public static float? GuessNumber(string? text, string? seriesName)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        // A number in the series name ("2000 AD", "Spider-Man 2099") is not the issue number
        if (!string.IsNullOrWhiteSpace(seriesName))
        {
            text = Regex.Replace(text, @"^\s*" + Regex.Escape(seriesName.Trim()).Replace(@"\ ", @"\s+"), " ", RegexOptions.IgnoreCase);
        }

        // Years and release groups in brackets: "Saga (2012) #3", "[Scanner]"
        text = BracketsRegex().Replace(text, " ");

        var match = MarkedNumberRegex().Match(text);
        if (!match.Success)
        {
            match = FirstNumberRegex().Match(text);
        }

        return match.Success && float.TryParse(match.Groups["number"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number
            : null;
    }

    [GeneratedRegex(@"[\(\[\{][^\)\]\}]*[\)\]\}]")]
    private static partial Regex BracketsRegex();

    // "#12", "No. 12", "Nr 12", "Issue 12", "Vol. 3", "Volume 3", "Tome 3", "Band 3", "Deel 3", "Chapter 3", "Part 3", "T03"
    [GeneratedRegex(@"(?:#|\b(?:no|nr|issue|vol|volume|tome|tom|band|bd|deel|chapter|ch|part|t)\.?)\s*(?<number>\d+(?:\.\d+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex MarkedNumberRegex();

    // A number on its own, not part of a word such as "X2" or "1st"
    [GeneratedRegex(@"(?<![\p{L}\d.])(?<number>\d+(?:\.\d+)?)(?![\p{L}\d])")]
    private static partial Regex FirstNumberRegex();
}
