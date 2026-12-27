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

using StripWolf.Core.Reading;
using Xunit;

namespace StripWolf.Core.Tests;

public sealed class PageSpreadsTests
{
    private static PageSpreads Build(int pageCount, bool startsAtBack = false, bool rightToLeft = false, bool coverAlone = true, int[]? skipped = null, int[]? wide = null) =>
        PageSpreads.Build(pageCount, startsAtBack, rightToLeft, coverAlone, (skipped ?? []).Contains, (wide ?? []).Contains);

    private static string Describe(PageSpreads spreads) =>
        string.Join(" ", spreads.Spreads.Select(spread => string.Join("-", spread.Pages)));

    [Theory]
    [InlineData(6, true, "0 1-2 3-4 5")]
    [InlineData(5, true, "0 1-2 3-4")]
    [InlineData(6, false, "0-1 2-3 4-5")]
    [InlineData(5, false, "0-1 2-3 4")]
    [InlineData(1, true, "0")]
    [InlineData(0, true, "")]
    public void Pairs(int pageCount, bool coverAlone, string expected) => Assert.Equal(expected, Describe(Build(pageCount, coverAlone: coverAlone)));

    [Fact]
    public void ReadFromTheBack_PairsFromThere() => Assert.Equal("0 1-2 3-4 5", Describe(Build(6, startsAtBack: true, rightToLeft: true)));

    [Fact]
    public void ReadFromTheBack_LeftToRight_ShowsTheFirstReadPageOnTheLeft() => Assert.Equal("0 2-1 4-3 5", Describe(Build(6, startsAtBack: true)));

    [Fact]
    public void RightToLeft_ShowsTheFirstReadPageOnTheRight()
    {
        var spreads = Build(6, rightToLeft: true);

        Assert.Equal("0 2-1 4-3 5", Describe(spreads));
        Assert.Equal(new PageSpread(2, 1), spreads.Find(1));
        Assert.Equal(new PageSpread(2, 1), spreads.Find(2));
        Assert.Equal(new PageSpread(4, 3), spreads.Neighbour(1, 1));
        Assert.Equal(new PageSpread(4, 3), spreads.Neighbour(2, 1));
        Assert.Equal(new PageSpread(0), spreads.Neighbour(2, -1));
        Assert.Equal(new PageSpread(2, 1), spreads.Neighbour(3, -1));
    }

    [Fact]
    public void ReadFromTheBack_UnevenPageIsTheLastRead() => Assert.Equal("0 1-2 3-4 5-6 7", Describe(Build(8, startsAtBack: true, rightToLeft: true)));

    [Fact]
    public void WidePage_IsAlone_AndPairsStartAgain() => Assert.Equal("0 1-2 3 4 5-6 7", Describe(Build(8, wide: [4])));

    [Fact]
    public void WideCover_IsAlone() => Assert.Equal("0 1-2 3", Describe(Build(4, coverAlone: false, wide: [0])));

    [Fact]
    public void SkippedPages_AreLeftOut() => Assert.Equal("1 2-4 5-6", Describe(Build(7, skipped: [0, 3])));

    [Fact]
    public void Find_GivesTheSpreadOfBothPages()
    {
        var spreads = Build(6);

        Assert.Equal(new PageSpread(1, 2), spreads.Find(1));
        Assert.Equal(new PageSpread(1, 2), spreads.Find(2));
        Assert.Equal(new PageSpread(5), spreads.Find(5));
    }

    [Fact]
    public void Neighbour_GoesSpreadBySpread()
    {
        var spreads = Build(6);

        Assert.Equal(new PageSpread(3, 4), spreads.Neighbour(1, 1));
        Assert.Equal(new PageSpread(3, 4), spreads.Neighbour(2, 1));
        Assert.Equal(new PageSpread(0), spreads.Neighbour(2, -1));
        Assert.Null(spreads.Neighbour(0, -1));
        Assert.Null(spreads.Neighbour(5, 1));
    }

    [Fact]
    public void SkippedPageOpenedOnPurpose_IsAlone_AndTurningLeavesIt()
    {
        var spreads = Build(7, skipped: [3]);

        // 0 | 1 2 | 4 5 | 6
        Assert.Equal(new PageSpread(3), spreads.Find(3));
        Assert.Equal(new PageSpread(4, 5), spreads.Neighbour(3, 1));
        Assert.Equal(new PageSpread(1, 2), spreads.Neighbour(3, -1));
    }

    [Fact]
    public void FirstRead_IsTheRightPage_WhenReadingRightToLeft()
    {
        Assert.Equal(1, new PageSpread(1, 2).FirstRead(rightToLeft: false));
        Assert.Equal(2, new PageSpread(1, 2).FirstRead(rightToLeft: true));
        Assert.Equal(1, new PageSpread(1).FirstRead(rightToLeft: true));
    }
}
