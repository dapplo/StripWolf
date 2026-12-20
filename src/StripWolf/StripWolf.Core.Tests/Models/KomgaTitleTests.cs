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

using StripWolf.Core.Models.Komga;
using Xunit;

namespace StripWolf.Core.Tests;

public sealed class KomgaTitleTests
{
    [Theory]
    [InlineData("Lustiges Taschenbuch Crime 001", "Lustiges Taschenbuch Crime 001")]
    [InlineData("", "Lustiges_Taschenbuch_Crime_001_(2023)_(digital)")]
    [InlineData("  ", "Lustiges_Taschenbuch_Crime_001_(2023)_(digital)")]
    [InlineData(null, "Lustiges_Taschenbuch_Crime_001_(2023)_(digital)")]
    public void Book_ShowsTheMetadataTitle_AndTheFileNameOnlyWithoutOne(string? metadataTitle, string expected)
    {
        var book = new KomgaBook
        {
            Name = "Lustiges_Taschenbuch_Crime_001_(2023)_(digital)",
            Metadata = metadataTitle is null ? null : new KomgaBookMetadata { Title = metadataTitle }
        };

        Assert.Equal(expected, book.Title);
        Assert.Equal(expected, new KomgaBookDisplay { Book = book }.Title);
    }

    [Theory]
    [InlineData("Tamara", "Tamara")]
    [InlineData("", "Tamara (ic) 1-12")]
    [InlineData(null, "Tamara (ic) 1-12")]
    public void Series_ShowsTheMetadataTitle_AndTheFolderNameOnlyWithoutOne(string? metadataTitle, string expected)
    {
        var series = new KomgaSeries
        {
            Name = "Tamara (ic) 1-12",
            Metadata = metadataTitle is null ? null : new KomgaSeriesMetadata { Title = metadataTitle }
        };

        Assert.Equal(expected, series.Title);
        Assert.Equal(expected, new KomgaSeriesDisplay { Series = series }.Title);
    }

    [Fact]
    public void Book_TitleIsNotSerialized()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new KomgaBook { Name = "file" }, StripWolf.Core.Data.StripWolfJsonContext.Default.KomgaBook);

        Assert.DoesNotContain("\"title\"", json, System.StringComparison.OrdinalIgnoreCase);
    }
}
