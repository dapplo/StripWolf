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

using StripWolf.Formats.Naming;

namespace StripWolf.Core.Services;

/// <summary>
/// Names of local comics that have no (or an incomplete) ComicInfo.xml, read from their file names the same way StripWolf Server
/// does (<see cref="BookNameParser"/> of the Dapplo.StripWolf.Formats package, all languages' rules together): series, number,
/// title, publisher and year. ComicInfo values always win; this only fills what they leave empty, and only when a comic is imported.
/// </summary>
internal static class LocalComicNames
{
    /// <summary>What the comic's file name says about it</summary>
    public static ParsedBookName Parse(string filePath) =>
        BookNameParser.Parse(Path.GetFileNameWithoutExtension(filePath), NamingRules.FitsMost);

    /// <summary>The release date from a year (and month) in the file name, null when it has none</summary>
    public static DateTime? ReleaseDate(ParsedBookName name) =>
        name.Year is { } year ? new DateTime(year, name.Month ?? 1, 1, 0, 0, 0, DateTimeKind.Unspecified) : null;

    /// <summary>
    /// The series of a comic without a ComicInfo series. The fallback (a folder name or a name the user typed) is kept as it is,
    /// except when the file name spells the same name with accents the fallback lacks ("Die Schiffbrüchigen von Ythaq" for
    /// "die schiffbruechigen von ythaq"). Without a fallback the series is the text before the number in the file name
    /// ("Asterix" from "Asterix 05 - Die Tour de France"), none when the name has no number. When the library already has a series
    /// of that name in another spelling, that spelling is used, so the comic joins it instead of starting a second series.
    /// </summary>
    /// <param name="fallback">The series to use when ComicInfo has none, null when there is none</param>
    /// <param name="name">The comic's parsed file name</param>
    /// <param name="existingSeries">The series names already in the library</param>
    public static string? ChooseSeries(string? fallback, ParsedBookName name, IEnumerable<string> existingSeries)
    {
        var rules = NamingRules.FitsMost;
        var candidate = fallback;
        if (candidate is null)
        {
            candidate = name.Series;
        }
        else if (name.Series is { } fromFileName && rules.Fold(fromFileName) == rules.Fold(candidate) && Accents(fromFileName) > Accents(candidate))
        {
            candidate = fromFileName;
        }
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return null;
        }

        var key = rules.Fold(candidate);
        if (key.Length == 0)
        {
            return candidate;
        }
        string? existing = null;
        foreach (var series in existingSeries)
        {
            if (string.Equals(series, candidate, StringComparison.OrdinalIgnoreCase))
            {
                return series;
            }
            if (existing is null && rules.Fold(series) == key)
            {
                existing = series;
            }
        }
        return existing ?? candidate;
    }

    private static int Accents(string text) => text.Count(c => c > 127 && char.IsLetter(c));
}
