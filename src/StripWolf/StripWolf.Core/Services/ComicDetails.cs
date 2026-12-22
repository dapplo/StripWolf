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
using StripWolf.Formats.Catalogues;

namespace StripWolf.Core.Services;

/// <summary>
/// The one rule for a comic's details, used by every place that shows or edits them (the comic information in the library and in the
/// reader, the metadata editor, "Edit as CBZ" and the upload): what the library knows comes first, as the user's changes and the details
/// found online are there; the ComicInfo.xml adds the rest; then the barcode found on the pages and what the online catalogues know.
/// </summary>
internal static class ComicDetails
{
    /// <param name="comic">The comic as it is in the library now</param>
    /// <param name="info">Its ComicInfo.xml: the saved one when the file can't take it, else the one in the file; changed and returned</param>
    /// <param name="isSavedInApp"><paramref name="info"/> was saved in the app: what is empty in it was left empty by the user</param>
    /// <param name="barcode">The code found on the comic's pages</param>
    /// <param name="lookup">What the online catalogues know about the comic's code</param>
    public static ComicInfo Merge(Comic comic, ComicInfo? info, bool isSavedInApp, string? barcode, CatalogueLookup? lookup)
    {
        info ??= new ComicInfo();
        info.Title = First(comic.Title, info.Title);
        info.Series = First(comic.SeriesName, info.Series);
        info.Summary = First(comic.Summary, info.Summary);
        info.Publisher = First(comic.Publisher, info.Publisher);
        if (comic.Number is { } number &&
            !(float.TryParse(info.Number, NumberStyles.Float, CultureInfo.InvariantCulture, out var inFile) && inFile == number))
        {
            info.Number = number.ToString(CultureInfo.InvariantCulture);
        }
        if (info.Year is null && comic.ReleaseDate is { } date)
        {
            info.Year = date.Year;
            // only the year known is stored as January 1st
            if (date is not { Month: 1, Day: 1 })
            {
                info.Month = date.Month;
                info.Day = date.Day;
            }
        }
        info.GTIN = First(info.GTIN, barcode);

        var record = lookup is not null && lookup.Code == CatalogueDetails.LookupCode(info.GTIN) ? lookup.Record : null;
        if (string.IsNullOrWhiteSpace(info.GetSimpleAuthors()) && !string.IsNullOrWhiteSpace(comic.Authors))
        {
            // the library has the names in one list; the catalogue they came from knows who did what
            var known = new ComicInfo();
            if (record is not null)
            {
                CatalogueDetails.FillCreators(known, record);
            }
            if (known.GetSimpleAuthors() == comic.Authors)
            {
                info.Writer = known.Writer;
                info.Penciller = known.Penciller;
            }
            else
            {
                info.Writer = comic.Authors;
            }
        }
        if (record is not null && !isSavedInApp)
        {
            CatalogueDetails.FillExtras(info, record, lookup!.Catalogues.Select(link => link.Url).OfType<string>());
        }
        return info;
    }

    private static string? First(string? first, string? second) => string.IsNullOrWhiteSpace(first) ? second : first;
}
