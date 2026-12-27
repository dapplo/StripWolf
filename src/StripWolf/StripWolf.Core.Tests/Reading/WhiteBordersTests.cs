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

using StripWolf.Core.Editing;
using StripWolf.Core.Reading;
using Xunit;

namespace StripWolf.Core.Tests;

public sealed class WhiteBordersTests
{
    private const int Width = 200, Height = 300;

    /// <summary>A page of paper with a dark drawing on it</summary>
    private static byte[] Page(byte paper, int left, int top, int right, int bottom, byte drawing = 60)
    {
        var page = new byte[Width * Height];
        Array.Fill(page, paper);
        for (var y = top; y < bottom; y++)
        {
            Array.Fill(page, drawing, y * Width + left, right - left);
        }

        return page;
    }

    private static NormalizedRect Find(byte[] page) => WhiteBorders.Find(page, Width, Height);

    [Theory]
    [InlineData(255)]
    [InlineData(215)] // old, yellow paper
    public void LightBorder_IsCutOff_WithALittleMargin(byte paper)
    {
        var part = Find(Page(paper, 20, 30, 170, 270));

        Assert.Equal(0.095, part.X, 3);
        Assert.Equal(0.095, part.Y, 3);
        Assert.Equal(0.76, part.Width, 3);
        Assert.Equal(0.81, part.Height, 3);
    }

    [Fact]
    public void DarkBorder_Stays() => Assert.Equal(NormalizedRect.Full, Find(Page(20, 20, 30, 180, 270, drawing: 200)));

    [Fact]
    public void EmptyPage_Stays() => Assert.Equal(NormalizedRect.Full, Find(Page(255, 0, 0, 0, 0)));

    [Fact]
    public void DrawingToTheEdge_KeepsThatSide()
    {
        var part = Find(Page(255, 0, 30, 180, 300));

        Assert.Equal(0, part.X);
        Assert.Equal(0.905, part.Width, 3);
        Assert.Equal(1, part.Y + part.Height, 6);
    }

    [Fact]
    public void SmallDrawing_LosesNoMoreThanAFifthPerSide()
    {
        var part = Find(Page(255, 90, 140, 110, 160));

        Assert.Equal(new NormalizedRect(0.2, 0.2, 0.6, 0.6), new NormalizedRect(Math.Round(part.X, 6), Math.Round(part.Y, 6), Math.Round(part.Width, 6), Math.Round(part.Height, 6)));
    }

    [Fact]
    public void PageNumber_IsKept_DustIsNot()
    {
        var page = Page(255, 20, 30, 180, 240);
        for (var y = 270; y < 276; y++)
        {
            Array.Fill(page, (byte)0, y * Width + 96, 8);
        }

        page[5 * Width + 5] = 0;
        var part = Find(page);

        Assert.InRange(part.Y + part.Height, 276.0 / Height, 0.93);
        Assert.Equal(0.095, part.Y, 3);
    }
}
