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

using StripWolf.Core.Data;
using StripWolf.Core.Models;
using StripWolf.Core.Services;
using StripWolf.Formats.Catalogues;
using Xunit;

namespace StripWolf.Core.Tests;

/// <summary>One source for a comic's details: the library, the reader, the metadata editor and "Edit as CBZ" all use it</summary>
public sealed class ComicDetailsTests
{
    private const string Isbn = "9789069694429";

    private static readonly BookRecord Record = new()
    {
        Source = LookupSources.Dnb,
        Title = "Atena",
        Publisher = "Arboris",
        Summary = "From the catalogue",
        Language = "nl",
        Authors = [new BookRecordAuthor("Autor", "writer"), new BookRecordAuthor("Zeichner", "penciller"), new BookRecordAuthor("Bunt", "colorist")]
    };

    private static CatalogueLookup Lookup(string code) => new(code, Record, [new CatalogueLink(LookupSources.Dnb, "https://d-nb.info/1")], []);

    [Fact]
    public void Merge_TheLibraryComesFirst_TheFileAddsTheRest()
    {
        var comic = new Comic { Title = "Library title", SeriesName = "Library series", Number = 2, Summary = "Library summary", FilePath = "a.cbz" };

        var details = ComicDetails.Merge(comic, new ComicInfo { Title = "File title", Series = "File series", Number = "02", Publisher = "File publisher", Genre = "Humor", Writer = "File writer" }, false, null, null);

        Assert.Equal("Library title", details.Title);
        Assert.Equal("Library series", details.Series);
        Assert.Equal("02", details.Number);
        Assert.Equal("Library summary", details.Summary);
        Assert.Equal("File publisher", details.Publisher);
        Assert.Equal("Humor", details.Genre);
        Assert.Equal("File writer", details.Writer);
    }

    [Fact]
    public void Merge_WithoutComicInfo_TakesTheBarcodeAndWhoDidWhatFromTheCatalogue()
    {
        var comic = new Comic { Title = "Atena", Authors = "Autor, Zeichner", FilePath = "a.cbr", ReleaseDate = new DateTime(1992, 1, 1) };

        var details = ComicDetails.Merge(comic, null, false, Isbn, Lookup(Isbn));

        Assert.Equal(Isbn, details.GTIN);
        Assert.Equal("Autor", details.Writer);
        Assert.Equal("Zeichner", details.Penciller);
        Assert.Equal("Bunt", details.Colorist);
        Assert.Equal("nl", details.LanguageISO);
        Assert.Equal("https://d-nb.info/1", details.Web);
        Assert.Equal(1992, details.Year);
        Assert.Null(details.Month);
        // the summary was filled into the library when it was found: empty there means the user removed it
        Assert.Null(details.Summary);
    }

    [Fact]
    public void Merge_ALookupOfAnotherCodeIsNotUsed()
    {
        var details = ComicDetails.Merge(new Comic { Title = "A", Authors = "Someone", FilePath = "a.cbr" }, new ComicInfo { GTIN = "9783868690101" }, false, Isbn, Lookup(Isbn));

        Assert.Equal("9783868690101", details.GTIN);
        Assert.Equal("Someone", details.Writer);
        Assert.Null(details.LanguageISO);
    }

    [Fact]
    public async Task Cbr_KeepsEveryDetailInTheApp_AndLeavesTheFileAlone()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var path = host.Temp.CopyFixture(TestFiles.Cbr, "details.cbr");
        var comic = await host.Library.ImportLocalComicAsync(path);
        var file = await File.ReadAllBytesAsync(comic.FilePath, TestContext.Current.CancellationToken);
        var editing = await host.Library.GetComicDetailsAsync(comic);
        Assert.Equal(comic.Title, editing.Title);
        editing.Summary = null;
        editing.Genre = null;
        editing.Writer = "Autor";
        editing.Colorist = "Bunt";
        editing.GTIN = Isbn;

        Assert.False(await host.Library.UpdateComicMetadataAsync(comic, editing));

        // as the reader and "Edit as CBZ" ask for them
        foreach (var details in new[] { await host.Library.GetComicDetailsAsync((await host.Database.GetComicAsync(comic.Id))!), await host.Library.GetComicDetailsAsync(comic.FilePath) })
        {
            Assert.NotNull(details);
            Assert.Equal("Autor", details.Writer);
            Assert.Equal("Bunt", details.Colorist);
            Assert.Equal(Isbn, details.GTIN);
            // what the user removed does not come back from the file
            Assert.True(string.IsNullOrEmpty(details.Summary));
            Assert.True(string.IsNullOrEmpty(details.Genre));
        }
        Assert.Equal(file, await File.ReadAllBytesAsync(comic.FilePath, TestContext.Current.CancellationToken));

        await host.Database.DeleteComicAsync(comic);
        Assert.Null(await host.Database.GetSavedComicInfoAsync(comic.Id));
    }

    [Fact]
    public async Task Cbz_TakesTheDetailsItself()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var comic = await host.Library.ImportLocalComicAsync(host.Temp.CopyFixture(TestFiles.CbzWithComicInfo, "details.cbz"));
        var editing = await host.Library.GetComicDetailsAsync(comic);
        editing.GTIN = Isbn;

        Assert.True(await host.Library.UpdateComicMetadataAsync(comic, editing));

        Assert.Null(await host.Database.GetSavedComicInfoAsync(comic.Id));
        Assert.Equal(Isbn, (await host.Library.GetComicInfoAsync(comic.FilePath))!.GTIN);
        Assert.Equal(Isbn, (await host.Library.GetComicDetailsAsync(comic)).GTIN);
    }

    [Fact]
    public async Task MissingFile_StillHasTheLibrarysDetails()
    {
        await using var host = await TestServiceHost.CreateAsync();
        var comic = await host.Library.ImportLocalComicAsync(host.Temp.CopyFixture(TestFiles.CbzWithComicInfo, "gone.cbz"));
        File.Delete(comic.FilePath);

        Assert.Equal(comic.Title, (await host.Library.GetComicDetailsAsync(comic)).Title);
    }

    [Fact]
    public async Task ComicThatIsNotInTheLibrary_HasNoDetailsByPath()
    {
        await using var host = await TestServiceHost.CreateAsync();

        Assert.Null(await host.Library.GetComicDetailsAsync(host.Temp.Combine("other.cbz")));
    }
}
