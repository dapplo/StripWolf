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
using Xunit;

namespace StripWolf.Core.Tests;

public sealed class LocalComicNamesTests
{
    [Fact]
    public void ChooseSeries_KeepsTheFallback()
    {
        var name = LocalComicNames.Parse("Asterix 05 - Die Tour de France.cbz");

        Assert.Equal("My Asterix", LocalComicNames.ChooseSeries("My Asterix", name, []));
    }

    [Fact]
    public void ChooseSeries_FallbackSpelledWithoutUmlauts_TakesTheFileNameSpelling()
    {
        var name = LocalComicNames.Parse("Die Schiffbrüchigen von Ythaq 12 - Die Schlüssel des Nichts.cbz");

        Assert.Equal("Die Schiffbrüchigen von Ythaq", LocalComicNames.ChooseSeries("Die Schiffbruechigen von Ythaq", name, []));
    }

    [Fact]
    public void ChooseSeries_WithoutFallback_UsesTheTextBeforeTheNumber()
    {
        Assert.Equal("Asterix", LocalComicNames.ChooseSeries(null, LocalComicNames.Parse("Asterix Band 5 - Die Tour de France.cbz"), []));
        Assert.Null(LocalComicNames.ChooseSeries(null, LocalComicNames.Parse("the.long.halloween.(dc.2011).cbz"), []));
    }

    [Fact]
    public void ChooseSeries_ExistingSeriesSpelledAlike_JoinsIt()
    {
        var name = LocalComicNames.Parse("Blacksad Tome 3.cbz");

        Assert.Equal("BLACKSAD", LocalComicNames.ChooseSeries(null, name, ["Asterix", "BLACKSAD"]));
        Assert.Equal("Spirou und Fantasio", LocalComicNames.ChooseSeries("Spirou_und_Fantasio", name, ["Spirou und Fantasio"]));
    }
}
