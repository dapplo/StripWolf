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

using Avalonia;
using StripWolf.Core.Reading;
using Xunit;

namespace StripWolf.Core.Tests;

public sealed class ContinuousLayoutTests
{
    /// <summary>Three pages: 100 x 200, 100 x 100 and 100 x 400, shown 50 wide</summary>
    private static readonly PixelSize[] Sizes = [new(100, 200), new(100, 100), new(100, 400)];

    private static ContinuousLayout Create(double width = 50) => new([0, 1, 2], page => Sizes[page], width);

    [Fact]
    public void PagesFollowEachOtherWithoutAGap()
    {
        var layout = Create();

        Assert.Equal((0, 100), layout.Find(0));
        Assert.Equal((100, 50), layout.Find(1));
        Assert.Equal((150, 200), layout.Find(2));
        Assert.Equal(350, layout.Height);
        Assert.Null(layout.Find(3));
    }

    [Theory]
    [InlineData(-10, 0)]
    [InlineData(0, 0)]
    [InlineData(99, 0)]
    [InlineData(100, 1)]
    [InlineData(349, 2)]
    [InlineData(1000, 2)]
    public void PageAt(double y, int expected) => Assert.Equal(expected, Create().PageAt(y));

    [Fact]
    public void PagesBetween_GivesThoseOnTheScreen()
    {
        Assert.Equal([0, 1], Create().PagesBetween(50, 120));
        Assert.Equal([0, 1, 2], Create().PagesBetween(-100, 1000));
        Assert.Empty(Create().PagesBetween(400, 500));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(80, 1)]
    [InlineData(110, 2)]
    [InlineData(250, 2)]
    public void PageInView_IsTheOneInTheMiddle_ButTheFirstAndLastAtTheEnds(double offset, int expected) =>
        Assert.Equal(expected, Create().PageInView(offset, 100));

    [Fact]
    public void Translate_KeepsTheSpot_WhenThePageSizesBecomeKnown()
    {
        // Without sizes every page is 75 high: a quarter into the second one
        var estimated = new ContinuousLayout([0, 1, 2], _ => null, 50);

        Assert.Equal(112.5, estimated.Translate(93.75, Create()), 3);
    }

    [Fact]
    public void Translate_KeepsTheSpot_InAnotherWidth() => Assert.Equal(250, Create().Translate(125, Create(100)), 3);

    [Fact]
    public void ReadFromTheBack_TheLastPageIsOnTop()
    {
        var layout = new ContinuousLayout([2, 1, 0], page => Sizes[page], 50);

        Assert.Equal((0, 200), layout.Find(2));
        Assert.Equal(0, layout.PageAt(300));
    }
}
