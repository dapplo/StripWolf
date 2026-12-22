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
using StripWolf.Core.Models;

namespace StripWolf.Core.Services;

/// <summary>
/// What the app shows about a comic, the same everywhere (<see cref="ComicDetailsService"/>). Null for what is not known.
/// </summary>
/// <param name="Code">The ISBN or barcode as shown: "ISBN 9789…" or the number</param>
/// <param name="Catalogues">The online catalogues that know the comic, with its page there</param>
public sealed record ComicDetails(string? Title, string? Series, string? Number, string? Creators, string? Publisher, string? Released,
    string? Genre, string? Language, string? Tags, string? Summary, string? Code, IReadOnlyList<CatalogueLink> Catalogues)
{
    public static ComicDetails Empty { get; } = new(null, null, null, null, null, null, null, null, null, null, null, []);

    public bool HasCatalogues => Catalogues.Count > 0;

    internal static ComicDetails From(ComicInfo info, IReadOnlyList<CatalogueLink> catalogues) => new(
        Text(info.Title), Text(info.Series), Text(info.Number), Text(info.GetAuthors()), Text(info.Publisher), Date(info),
        Text(info.Genre), Text(info.LanguageISO), Text(info.Tags), Text(info.Summary),
        StripWolf.Formats.Identifiers.Isbn.Normalize(info.GTIN) is { } isbn ? $"ISBN {isbn}" : Text(info.GTIN), catalogues);

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>As exact as it is known: often only the year is</summary>
    private static string? Date(ComicInfo info) =>
        info.Year is not { } year ? null
        : info.Month is null || info.GetReleaseDate() is not { } date ? year.ToString(CultureInfo.CurrentCulture)
        : date.ToString(info.Day is null ? "Y" : "d", CultureInfo.CurrentCulture);
}
