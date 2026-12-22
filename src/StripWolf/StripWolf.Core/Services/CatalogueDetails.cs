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
using StripWolf.Formats.Identifiers;

namespace StripWolf.Core.Services;

/// <summary>The details a catalogue adds to a comic of the library; null values stay as they are</summary>
public sealed record ComicDetailsFill(string? Title, string? SeriesName, float? Number, string? Summary, string? Publisher, string? Authors, DateTime? ReleaseDate)
{
    public bool IsEmpty => this == new ComicDetailsFill(null, null, null, null, null, null, null);
}

/// <summary>
/// Puts what the online catalogues know about a comic into its details, by the rules StripWolf Server uses: only empty values are
/// filled, a title only replaces the plain file name, and a number only counts when the catalogue means the same series
/// </summary>
internal static class CatalogueDetails
{
    /// <summary>
    /// The code a GTIN is looked up by: an ISBN (also with its price add-on), or the UPC of a single issue with its five-digit
    /// add-on; null for a code no catalogue knows (a UPC alone names only the series)
    /// </summary>
    public static string? LookupCode(string? gtin)
    {
        if (string.IsNullOrWhiteSpace(gtin))
        {
            return null;
        }
        var code = gtin.Trim();
        if (Isbn.Normalize(code) is { } isbn)
        {
            return isbn;
        }
        var space = code.LastIndexOf(' ');
        if (space > 0 && Isbn.Normalize(code[..space]) is { } withAddOn)
        {
            return withAddOn;
        }
        return Gtin.DuplicateKey(code) is { } key && IssueCodes.IsUpc(key) ? key : null;
    }

    /// <summary>What <paramref name="record"/> adds to a comic of the library</summary>
    /// <param name="existingSeries">The series names already in the library: a found series takes the spelling used there</param>
    public static ComicDetailsFill For(Comic comic, BookRecord record, IEnumerable<string> existingSeries)
    {
        var name = LocalComicNames.Parse(comic.FilePath);
        var series = string.IsNullOrWhiteSpace(comic.SeriesName) && !string.IsNullOrWhiteSpace(record.Series)
            ? LocalComicNames.ChooseSeries(record.Series, name, existingSeries)
            : null;
        var writers = Names(record, "writer").Concat(Names(record, "penciller")).Distinct().ToList();
        return new ComicDetailsFill(
            IsPlaceholder(comic.Title, comic.FilePath) && record.Title != comic.Title ? record.Title : null,
            series,
            comic.Number is null && NumberFits(record, comic.SeriesName) && float.TryParse(record.Number, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null,
            string.IsNullOrWhiteSpace(comic.Summary) ? record.Summary : null,
            string.IsNullOrWhiteSpace(comic.Publisher) ? record.Publisher : null,
            string.IsNullOrWhiteSpace(comic.Authors) && writers.Count > 0 ? string.Join(", ", writers) : null,
            comic.ReleaseDate is null ? record.ReleaseDate?.ToDateTime(TimeOnly.MinValue) : null);
    }

    /// <summary>
    /// Fills the empty fields of <paramref name="info"/> (the metadata editor, saved into the comic's ComicInfo.xml) from
    /// <paramref name="record"/>; returns whether anything was filled
    /// </summary>
    /// <param name="links">The comic's pages in the catalogues</param>
    public static bool FillInto(ComicInfo info, string filePath, BookRecord record, IEnumerable<string> links)
    {
        var filled = false;
        string? Fill(string? current, string? value)
        {
            if (!string.IsNullOrWhiteSpace(current) || string.IsNullOrWhiteSpace(value))
            {
                return current;
            }
            filled = true;
            return value;
        }

        if (record.Title is { } title && title != info.Title && IsPlaceholder(info.Title, filePath))
        {
            info.Title = title;
            filled = true;
        }
        if (NumberFits(record, info.Series))
        {
            info.Number = Fill(info.Number, record.Number);
        }
        info.Series = Fill(info.Series, record.Series);
        info.Summary = Fill(info.Summary, record.Summary);
        info.Publisher = Fill(info.Publisher, record.Publisher);
        info.LanguageISO = Fill(info.LanguageISO, record.Language);
        filled |= FillNames(info, record);
        info.Web = Fill(info.Web, string.Join(' ', links));
        if (info.Year is null && record.ReleaseDate is { } date)
        {
            info.Year = date.Year;
            // a catalogue that knows only the year gives January 1st
            if (date is not { Month: 1, Day: 1 })
            {
                info.Month = date.Month;
                info.Day = date.Day;
            }
            filled = true;
        }
        return filled;
    }

    /// <summary>
    /// Fills what the library has no field of its own for: the language, the catalogue pages and, with <paramref name="names"/>, who did
    /// what. Only for a comic whose ComicInfo names nobody, so names a person entered are never mixed with others.
    /// </summary>
    public static void FillUnlisted(ComicInfo info, BookRecord record, IEnumerable<string> links, bool names)
    {
        info.LanguageISO = string.IsNullOrWhiteSpace(info.LanguageISO) ? record.Language : info.LanguageISO;
        info.Web = string.IsNullOrWhiteSpace(info.Web) ? string.Join(' ', links) : info.Web;
        if (names && string.IsNullOrEmpty(info.GetAuthors()))
        {
            FillNames(info, record);
        }
    }

    /// <summary>Fills the roles nobody is named for; returns whether anyone was</summary>
    private static bool FillNames(ComicInfo info, BookRecord record)
    {
        var filled = false;
        string? Fill(string? current, string role)
        {
            if (!string.IsNullOrWhiteSpace(current) || Joined(record, role) is not { Length: > 0 } names)
            {
                return current;
            }
            filled = true;
            return names;
        }
        info.Writer = Fill(info.Writer, "writer");
        info.Penciller = Fill(info.Penciller, "penciller");
        info.Inker = Fill(info.Inker, "inker");
        info.Colorist = Fill(info.Colorist, "colorist");
        info.Letterer = Fill(info.Letterer, "letterer");
        info.CoverArtist = Fill(info.CoverArtist, "cover");
        info.Editor = Fill(info.Editor, "editor");
        info.Translator = Fill(info.Translator, "translator");
        return filled;
    }

    /// <summary>The title is empty or only the file name made readable ("Asterix 05"), not one the file name or a person gave</summary>
    private static bool IsPlaceholder(string? title, string filePath)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return true;
        }
        var name = LocalComicNames.Parse(filePath);
        return name.Title is null && title == name.CleanName || title == Path.GetFileNameWithoutExtension(filePath);
    }

    /// <summary>The catalogue's number is the comic's: it has no series yet, or the catalogue means the same one (not a publisher's collection)</summary>
    private static bool NumberFits(BookRecord record, string? series) =>
        record.Number is not null && (string.IsNullOrWhiteSpace(series) ? record.Series is not null : BookRecordMerge.SameSeries(record.Series, series));

    private static IEnumerable<string> Names(BookRecord record, string role) => record.Authors.Where(author => author.Role == role).Select(author => author.Name);

    private static string Joined(BookRecord record, string role) => string.Join(", ", Names(record, role).Distinct());
}
