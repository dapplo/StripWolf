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
using Xunit;

namespace StripWolf.Core.Tests;

public sealed class ComicSeriesOrderTests
{
    [Theory]
    [InlineData("Asterix 12", "Asterix", 12f)]
    [InlineData("Asterix 012 - Asterix bei den Olympischen Spielen", "Asterix", 12f)]
    [InlineData("Saga (2012) #3", "Saga", 3f)]
    [InlineData("Saga 003 (2012) (digital)", "Saga", 3f)]
    [InlineData("Batman Vol. 2 #15", "Batman", 2f)]
    [InlineData("Tome 1.5", null, 1.5f)]
    [InlineData("Spirou T03", "Spirou", 3f)]
    [InlineData("2000 AD 1234", "2000 AD", 1234f)]
    [InlineData("Spider-Man 2099 #7", "Spider-Man 2099", 7f)]
    [InlineData("Watchmen Chapter 4", "Watchmen", 4f)]
    [InlineData("Issue 21 [Scanner 2019]", null, 21f)]
    public void GuessNumber_FindsIssueNumber(string text, string? series, float expected)
    {
        Assert.Equal(expected, ComicSeriesOrder.GuessNumber(text, series));
    }

    [Theory]
    [InlineData("The Secret of the Unicorn", "Tintin")]
    [InlineData("X2 Special", null)]
    [InlineData("The 1st Adventure", null)]
    [InlineData("", null)]
    public void GuessNumber_NoNumber_ReturnsNull(string text, string? series)
    {
        Assert.Null(ComicSeriesOrder.GuessNumber(text, series));
    }

    [Fact]
    public void Order_UsesMetadataNumberThenTitleNumberThenFileName()
    {
        var comics = new[]
        {
            new Comic { Id = 1, SeriesName = "Asterix", Title = "Asterix 10", FilePath = "a.cbz" },
            new Comic { Id = 2, SeriesName = "Asterix", Title = "Asterix 2", FilePath = "b.cbz" },
            new Comic { Id = 3, SeriesName = "Asterix", Title = "Asterix der Gallier", Number = 1, FilePath = "c.cbz" },
            new Comic { Id = 4, SeriesName = "Asterix", Title = "Tour de France", FilePath = "Asterix 05 - Tour de France.cbz" },
            new Comic { Id = 5, SeriesName = "Asterix", Title = "Special", FilePath = "special.cbz" },
            new Comic { Id = 6, SeriesName = "Asterix", Title = "Asterix 3", Number = 30, FilePath = "d.cbz" },
        };

        var ordered = ComicSeriesOrder.Order(comics).Select(comic => comic.Id).ToArray();

        Assert.Equal([3, 2, 4, 1, 6, 5], ordered);
    }

    [Fact]
    public void Order_SameNumber_SortsTitleNaturally()
    {
        var comics = new[]
        {
            new Comic { Id = 1, Title = "Batman Vol. 2 #10", SeriesName = "Batman" },
            new Comic { Id = 2, Title = "Batman Vol. 2 #9", SeriesName = "Batman" },
            new Comic { Id = 3, Title = "Batman Vol. 1 #50", SeriesName = "Batman" },
        };

        Assert.Equal([3, 2, 1], ComicSeriesOrder.Order(comics).Select(comic => comic.Id).ToArray());
    }
}
