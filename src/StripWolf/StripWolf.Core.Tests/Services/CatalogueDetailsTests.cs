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

using StripWolf.Core.Models;
using StripWolf.Core.Services;
using StripWolf.Formats.Catalogues;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>Which details of a comic the online catalogues may fill in</summary>
public sealed class CatalogueDetailsTests
{
    private static readonly BookRecord Record = new()
    {
        Source = LookupSources.Dnb,
        Title = "Die Schlacht",
        Series = "Ythaq",
        Number = "3",
        Publisher = "Splitter",
        Summary = "Drei Freunde.",
        Language = "de",
        ReleaseDate = new DateOnly(2009, 1, 1),
        Authors = [new BookRecordAuthor("Zeichner", "penciller"), new BookRecordAuthor("Autor", "writer"), new BookRecordAuthor("Bunt", "colorist")]
    };

    [Theory]
    [InlineData("9789024579136", "9789024579136")]
    [InlineData("978-90-245-7913-6", "9789024579136")]
    [InlineData("9789024579136 01295", "9789024579136")]
    [InlineData("0761941306414 00111", "0761941306414+00111")]
    [InlineData("0761941306414", null)]
    [InlineData("9771234567003", null)]
    [InlineData("nonsense", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void LookupCode_IsAnIsbnOrTheUpcOfASingleIssue(string? gtin, string? expected) => Assert.Equal(expected, CatalogueDetails.LookupCode(gtin));

    [Fact]
    public void For_OnlyAFileName_FillsEverything()
    {
        const string Scan = "/comics/scan ythaq [group].cbz";
        var fill = CatalogueDetails.For(new Comic { FilePath = Scan, Title = LocalComicNames.Parse(Scan).DisplayTitle }, Record, []);

        Assert.Equal(new ComicDetailsFill("Die Schlacht", "Ythaq", 3, "Drei Freunde.", "Splitter", "Autor, Zeichner", new DateTime(2009, 1, 1)), fill);
    }

    [Fact]
    public void For_KnownDetails_StayAsTheyAre()
    {
        var comic = new Comic
        {
            FilePath = "/comics/a.cbz", Title = "My title", SeriesName = "My series", Number = 7, Summary = "Mine", Publisher = "Me", Authors = "I",
            ReleaseDate = new DateTime(2001, 2, 3)
        };

        Assert.True(CatalogueDetails.For(comic, Record, []).IsEmpty);
    }

    [Fact]
    public void For_NumberOfAnotherSeries_IsNotTaken()
    {
        // the catalogue names the publisher's collection, its number is not the comic's
        var fill = CatalogueDetails.For(new Comic { FilePath = "/comics/a.cbz", Title = "My title", SeriesName = "Asterix" }, Record, []);

        Assert.Null(fill.SeriesName);
        Assert.Null(fill.Number);
        Assert.Equal("Splitter", fill.Publisher);
    }

    [Fact]
    public void For_SeriesTheLibraryHas_TakesItsSpelling() =>
        Assert.Equal("YTHAQ", CatalogueDetails.For(new Comic { FilePath = "/comics/a.cbz", Title = "a" }, Record, ["YTHAQ"]).SeriesName);

    [Fact]
    public void FillInto_EmptyFields_AreFilledAndEnteredOnesKept()
    {
        var info = new ComicInfo { Title = "a", Publisher = "Mine", GTIN = "9783868690101" };

        Assert.True(CatalogueDetails.FillInto(info, "/comics/a.cbz", Record, ["https://d-nb.info/1", "https://openlibrary.org/books/OL1M"]));

        Assert.Equal("Die Schlacht", info.Title);
        Assert.Equal("Ythaq", info.Series);
        Assert.Equal("3", info.Number);
        Assert.Equal("Mine", info.Publisher);
        Assert.Equal("Autor", info.Writer);
        Assert.Equal("Zeichner", info.Penciller);
        Assert.Equal("Bunt", info.Colorist);
        Assert.Equal("de", info.LanguageISO);
        Assert.Equal("https://d-nb.info/1 https://openlibrary.org/books/OL1M", info.Web);
        // the catalogue knows only the year
        Assert.Equal(2009, info.Year);
        Assert.Null(info.Month);
        Assert.False(CatalogueDetails.FillInto(info, "/comics/a.cbz", Record, []));
    }
}
