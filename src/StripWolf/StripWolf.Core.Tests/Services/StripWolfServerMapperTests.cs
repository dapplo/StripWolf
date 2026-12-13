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

using StripWolf.Core.Services;
using StripWolf.Server.Contracts.Komga;
using Xunit;

namespace StripWolf.Core.Tests;

public sealed class StripWolfServerMapperTests
{
    [Fact]
    public void ToBook_TakesOverTheServersBook()
    {
        var readAt = new DateTime(2026, 12, 13, 10, 0, 0, 123, DateTimeKind.Utc);
        var book = new BookDto
        {
            Id = "0BOOK1",
            SeriesId = "0SER1",
            SeriesTitle = "Blacksad",
            LibraryId = "0LIB1",
            Name = "Blacksad 01",
            Url = "Blacksad 01.cbz",
            Number = 1,
            FileLastModified = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
            SizeBytes = 2048,
            Size = "2 KiB",
            Media = new MediaDto { Status = "READY", MediaType = "application/zip", PagesCount = 56 },
            Metadata = new BookMetadataDto
            {
                Title = "Somewhere Within the Shadows",
                Number = "1",
                NumberSort = 1,
                ReleaseDate = new DateOnly(2000, 11, 1),
                Authors = [new AuthorDto("Juan Díaz Canales", "writer")],
                Tags = ["noir"],
                Isbn = "9782205050356",
                Links = [new WebLinkDto("Publisher", "https://example.org")]
            },
            ReadProgress = new ReadProgressDto { Page = 12, Completed = false, ReadDate = readAt, LastModified = readAt, DeviceName = "Tablet" },
            FileHash = "abc",
            ThumbnailId = "T1"
        };

        var mapped = StripWolfServerMapper.ToBook(book);

        Assert.Equal(("0BOOK1", "0SER1", "Blacksad", "0LIB1"), (mapped.Id, mapped.SeriesId, mapped.SeriesTitle, mapped.LibraryId));
        Assert.Equal(1f, mapped.Number);
        Assert.Equal(2048, mapped.SizeBytes);
        Assert.Equal(book.FileLastModified, mapped.FileLastModified);
        Assert.Equal(56, mapped.Media!.PagesCount);
        Assert.Equal("2000-11-01", mapped.Metadata!.ReleaseDate);
        Assert.Equal("Juan Díaz Canales", Assert.Single(mapped.Metadata.Authors).Name);
        Assert.Equal(["noir"], mapped.Metadata.Tags);
        Assert.Equal("https://example.org", Assert.Single(mapped.Metadata.Links).Url);
        Assert.Equal(12, mapped.ReadProgress!.Page);
        // The milliseconds decide which device wins: they are kept
        Assert.Equal(readAt, mapped.ReadProgress.LastModified);
        Assert.Equal(("abc", "T1"), (mapped.FileHash, mapped.ThumbnailId));
    }

    [Fact]
    public void ToReadProgress_WithoutReadDate_HasNone()
    {
        Assert.Null(StripWolfServerMapper.ToReadProgress(null));
        Assert.Null(StripWolfServerMapper.ToReadProgress(new ReadProgressDto { Page = 1 })!.ReadDate);
    }

    [Fact]
    public void ToSeries_TakesOverTheServersSeries()
    {
        var series = new SeriesDto
        {
            Id = "0SER1",
            LibraryId = "0LIB1",
            Name = "Blacksad",
            BooksCount = 7,
            BooksInProgressCount = 1,
            Metadata = new SeriesMetadataDto
            {
                Title = "Blacksad",
                TitleSort = "Blacksad",
                ReadingDirection = "",
                Language = "fr",
                AgeRating = 16,
                AlternateTitles = [new AlternateTitleDto("de", "Blacksad")]
            },
            ThumbnailId = "T2"
        };

        var mapped = StripWolfServerMapper.ToSeries(series);

        Assert.Equal(("0SER1", "0LIB1", "Blacksad", 7, 1), (mapped.Id, mapped.LibraryId, mapped.Name, mapped.BooksCount, mapped.BooksInProgressCount));
        Assert.Null(mapped.Metadata!.ReadingDirection);
        Assert.Equal(("fr", 16), (mapped.Metadata.Language, mapped.Metadata.AgeRating));
        Assert.Equal("de", Assert.Single(mapped.Metadata.AlternateTitles).Label);
        Assert.Equal("T2", mapped.ThumbnailId);
    }
}
