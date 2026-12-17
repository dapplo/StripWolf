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
using Avalonia.Media;
using StripWolf.Core.Controls;
using Xunit;

namespace StripWolf.Core.Tests;

public sealed class CoverLayoutTests
{
    // The library card's cover box: 138 x 194 (0.71)
    private static readonly Rect Box = new(0, 0, 138, 194);

    [Fact]
    public void Uniform_WithoutMaxCrop_FitsWhole()
    {
        // An album cover (0.73) is a little wider than the box: fitted, empty strips above and below
        var rect = CoverLayout.Calculate(Box, new Size(730, 1000), Stretch.Uniform);
        Assert.Equal(138, rect.Width, 3);
        Assert.True(rect.Height < 194);
        Assert.Equal((194 - rect.Height) / 2, rect.Y, 3);
    }

    [Theory]
    [InlineData(730, 1000)] // album, 2.7% cut off
    [InlineData(700, 1000)] // manga, 1.3% cut off
    public void Uniform_CloseShape_FillsTheBox(double width, double height)
    {
        var rect = CoverLayout.Calculate(Box, new Size(width, height), Stretch.Uniform, 0.08);
        Assert.True(rect.Width >= Box.Width - 0.001);
        Assert.True(rect.Height >= Box.Height - 0.001);
        Assert.Equal(Box.Center, rect.Center);
    }

    [Theory]
    [InlineData(1400, 1000)] // a landscape cover
    [InlineData(600, 1000)] // narrower than a US comic, 15% would be cut off
    public void Uniform_DifferentShape_FitsWhole(double width, double height)
    {
        var rect = CoverLayout.Calculate(Box, new Size(width, height), Stretch.Uniform, 0.08);
        Assert.True(rect.Width <= Box.Width + 0.001);
        Assert.True(rect.Height <= Box.Height + 0.001);
        Assert.True(rect.Width < Box.Width - 1 || rect.Height < Box.Height - 1);
    }

    [Fact]
    public void Offset_Bounds_AreRespected()
    {
        var rect = CoverLayout.Calculate(new Rect(10, 20, 100, 100), new Size(50, 100), Stretch.Uniform);
        Assert.Equal(new Rect(35, 20, 50, 100), rect);
    }

    [Fact]
    public void EmptySource_ReturnsBounds()
    {
        Assert.Equal(Box, CoverLayout.Calculate(Box, new Size(0, 0), Stretch.Uniform, 0.08));
    }
}
