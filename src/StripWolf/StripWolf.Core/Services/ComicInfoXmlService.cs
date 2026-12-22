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

using System.Text;
using StripWolf.Core.Models;
using FormatsComicInfo = StripWolf.Formats.Metadata.ComicInfo;
using FormatsComicInfoPage = StripWolf.Formats.Metadata.ComicInfoPage;
using FormatsYesNo = StripWolf.Formats.Metadata.YesNo;
using ComicInfoParser = StripWolf.Formats.Metadata.ComicInfoParser;
using ComicInfoWriter = StripWolf.Formats.Metadata.ComicInfoWriter;

namespace StripWolf.Core.Services;

/// <summary>
/// Reads and writes ComicInfo.xml with the shared Dapplo.StripWolf.Formats package (the parser and writer the server uses:
/// AOT safe, bounded, no DTDs, every v2.1 element) and maps it to and from the app's <see cref="ComicInfo"/> model.
/// </summary>
public static class ComicInfoXmlService
{
    /// <summary>
    /// Reads ComicInfo metadata from a stream; null when it is not a readable ComicInfo.xml.
    /// </summary>
    public static ComicInfo? Read(Stream stream)
    {
        try
        {
            return ComicInfoParser.Parse(stream) is { } parsed ? ToApp(parsed) : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            Logger.Warning($"ComicInfoXmlService: could not read ComicInfo.xml: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Writes ComicInfo metadata to a stream (UTF-8, schema v2.1 element order, empty values left out). The stream stays open.
    /// </summary>
    public static void Write(Stream stream, ComicInfo info) => stream.Write(ComicInfoWriter.Write(ToFormats(info)));

    /// <summary>The ComicInfo.xml as text, to keep it in the database</summary>
    public static string ToXml(ComicInfo info) => Encoding.UTF8.GetString(ComicInfoWriter.Write(ToFormats(info)));

    /// <summary>Reads the text of <see cref="ToXml"/></summary>
    public static ComicInfo? FromXml(string xml)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        return Read(stream);
    }

    /// <summary>
    /// Writes ComicInfo metadata to a file
    /// </summary>
    public static void Write(string path, ComicInfo info) => File.WriteAllBytes(path, ComicInfoWriter.Write(ToFormats(info)));

    internal static ComicInfo ToApp(FormatsComicInfo source) => new()
    {
        Title = source.Title,
        Series = source.Series,
        Number = source.Number,
        Count = source.Count,
        Volume = source.Volume,
        AlternateSeries = source.AlternateSeries,
        AlternateNumber = source.AlternateNumber,
        AlternateCount = source.AlternateCount,
        Summary = source.Summary,
        Notes = source.Notes,
        Year = source.Year,
        Month = source.Month,
        Day = source.Day,
        Writer = source.Writer,
        Penciller = source.Penciller,
        Inker = source.Inker,
        Colorist = source.Colorist,
        Letterer = source.Letterer,
        CoverArtist = source.CoverArtist,
        Editor = source.Editor,
        Translator = source.Translator,
        Publisher = source.Publisher,
        Imprint = source.Imprint,
        Genre = source.Genre,
        Tags = source.Tags,
        Web = source.Web,
        PageCount = source.PageCount,
        LanguageISO = source.LanguageISO,
        Format = source.Format,
        BlackAndWhite = source.BlackAndWhite switch
        {
            FormatsYesNo.Yes => YesNo.Yes,
            FormatsYesNo.No => YesNo.No,
            FormatsYesNo.Unknown => YesNo.Unknown,
            _ => null
        },
        Manga = source.Manga,
        PageProgressionDirection = source.PageProgressionDirection,
        Characters = source.Characters,
        Teams = source.Teams,
        Locations = source.Locations,
        StoryArc = source.StoryArc,
        StoryArcNumber = source.StoryArcNumber,
        SeriesGroup = source.SeriesGroup,
        AgeRating = TryParseAgeRating(source.AgeRating, out var rating) ? rating : null,
        CommunityRating = source.CommunityRating,
        ScanInformation = source.ScanInformation,
        GTIN = source.GTIN,
        MainCharacterOrTeam = source.MainCharacterOrTeam,
        Review = source.Review,
        Pages = source.Pages.Count == 0 ? null : source.Pages.Select(page => new ComicPageInfo
        {
            Image = page.Image ?? 0,
            TypeString = page.Type,
            DoublePage = page.DoublePage,
            ImageWidth = page.ImageWidth ?? 0,
            ImageHeight = page.ImageHeight ?? 0,
            ImageSize = page.ImageSize ?? 0,
            Bookmark = page.Bookmark,
            Key = page.Key
        }).ToList()
    };

    internal static FormatsComicInfo ToFormats(ComicInfo source) => new()
    {
        Title = source.Title,
        Series = source.Series,
        Number = source.Number,
        Count = source.Count,
        Volume = source.Volume,
        AlternateSeries = source.AlternateSeries,
        AlternateNumber = source.AlternateNumber,
        AlternateCount = source.AlternateCount,
        Summary = source.Summary,
        Notes = source.Notes,
        Year = source.Year,
        Month = source.Month,
        Day = source.Day,
        Writer = source.Writer,
        Penciller = source.Penciller,
        Inker = source.Inker,
        Colorist = source.Colorist,
        Letterer = source.Letterer,
        CoverArtist = source.CoverArtist,
        Editor = source.Editor,
        Translator = source.Translator,
        Publisher = source.Publisher,
        Imprint = source.Imprint,
        Genre = source.Genre,
        Tags = source.Tags,
        Web = source.Web,
        PageCount = source.PageCount,
        LanguageISO = source.LanguageISO,
        Format = source.Format,
        BlackAndWhite = source.BlackAndWhite switch
        {
            YesNo.Yes => FormatsYesNo.Yes,
            YesNo.No => FormatsYesNo.No,
            YesNo.Unknown => FormatsYesNo.Unknown,
            _ => null
        },
        Manga = source.Manga,
        PageProgressionDirection = source.PageProgressionDirection,
        Characters = source.Characters,
        Teams = source.Teams,
        Locations = source.Locations,
        StoryArc = source.StoryArc,
        StoryArcNumber = source.StoryArcNumber,
        SeriesGroup = source.SeriesGroup,
        AgeRating = source.AgeRating is { } ageRating ? GetAgeRatingString(ageRating) : null,
        CommunityRating = source.CommunityRating,
        ScanInformation = source.ScanInformation,
        GTIN = source.GTIN,
        MainCharacterOrTeam = source.MainCharacterOrTeam,
        Review = source.Review,
        Pages = source.Pages?.Select(page => new FormatsComicInfoPage
        {
            Image = page.Image,
            Type = page.TypeString,
            DoublePage = page.DoublePage,
            ImageWidth = page.ImageWidth > 0 ? page.ImageWidth : null,
            ImageHeight = page.ImageHeight > 0 ? page.ImageHeight : null,
            ImageSize = page.ImageSize > 0 ? page.ImageSize : null,
            Bookmark = page.Bookmark,
            Key = page.Key
        }).ToList() ?? []
    };

    /// <summary>
    /// The AgeRating values as written in ComicInfo.xml (ComicInfo schema v2.0).
    /// </summary>
    private static readonly (AgeRating Rating, string SchemaValue)[] AgeRatingSchemaValues =
    [
        (AgeRating.Unknown, "Unknown"),
        (AgeRating.AdultsOnly18Plus, "Adults Only 18+"),
        (AgeRating.EarlyChildhood, "Early Childhood"),
        (AgeRating.Everyone, "Everyone"),
        (AgeRating.Everyone10Plus, "Everyone 10+"),
        (AgeRating.G, "G"),
        (AgeRating.KidsToAdults, "Kids to Adults"),
        (AgeRating.M, "M"),
        (AgeRating.MA15Plus, "MA15+"),
        (AgeRating.Mature17Plus, "Mature 17+"),
        (AgeRating.PG, "PG"),
        (AgeRating.R18Plus, "R18+"),
        (AgeRating.RatingPending, "Rating Pending"),
        (AgeRating.Teen, "Teen"),
        (AgeRating.X18Plus, "X18+")
    ];

    /// <summary>
    /// Previously MA15+, R18+ and X18+ were written as "MA15Plus" etc., and reading removed the spaces and parsed the
    /// enum case sensitively, so "Adults Only 18+", "Kids to Adults" and all "+" values were lost.
    /// </summary>
    internal static string GetAgeRatingString(AgeRating rating)
    {
        foreach (var (candidate, schemaValue) in AgeRatingSchemaValues)
        {
            if (candidate == rating)
            {
                return schemaValue;
            }
        }

        return rating.ToString();
    }

    internal static bool TryParseAgeRating(string? value, out AgeRating rating)
    {
        rating = AgeRating.Unknown;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        foreach (var (candidate, schemaValue) in AgeRatingSchemaValues)
        {
            if (string.Equals(schemaValue, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                rating = candidate;
                return true;
            }
        }

        // Also accept the enum names (e.g. "MA15Plus") which older StripWolf versions wrote
        var enumName = trimmed.Replace(" ", string.Empty, StringComparison.Ordinal).Replace("+", "Plus", StringComparison.Ordinal);
        return Enum.TryParse(enumName, ignoreCase: true, out rating) && Enum.IsDefined(rating);
    }
}
