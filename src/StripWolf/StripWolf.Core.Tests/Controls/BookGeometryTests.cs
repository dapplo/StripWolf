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
using StripWolf.Core.Controls;
using Xunit;

namespace StripWolf.Core.Tests;

public sealed class BookGeometryTests
{
    private static readonly Size Space = new(150, 200);
    private static readonly Size Cover = new(1920, 2524);

    [Fact]
    public void The_homography_maps_the_unit_square_onto_the_corners()
    {
        Point[] corners = [new(10, 20), new(110, 5), new(120, 190), new(5, 170)];
        var m = BookGeometry.UnitSquareTo(corners[0], corners[1], corners[2], corners[3]);
        Point[] unit = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];
        for (var i = 0; i < 4; i++)
        {
            var p = BookGeometry.Apply(m, unit[i]);
            Assert.Equal(corners[i].X, p.X, 6);
            Assert.Equal(corners[i].Y, p.Y, 6);
        }
    }

    [Fact]
    public void Turned_a_little_away_the_front_and_the_pages_show()
    {
        var faces = BookGeometry.Faces(Space, Cover, 0.03, -22);
        Assert.Equal([BookFace.Front, BookFace.Pages], faces.Select(face => face.Kind).Order());
    }

    [Fact]
    public void Turned_over_the_back_and_the_pages_show()
    {
        var faces = BookGeometry.Faces(Space, Cover, 0.03, -158);
        Assert.Equal([BookFace.Back, BookFace.Pages], faces.Select(face => face.Kind).Order());
    }

    [Fact]
    public void Turned_the_other_way_the_spine_shows()
    {
        var faces = BookGeometry.Faces(Space, Cover, 0.03, 30);
        Assert.Equal([BookFace.Front, BookFace.Spine], faces.Select(face => face.Kind).Order());
    }

    [Fact]
    public void The_book_stays_inside_its_space_at_every_angle()
    {
        for (var angle = -360.0; angle <= 360; angle += 3)
        {
            foreach (var face in BookGeometry.Faces(Space, Cover, BookCoverPagesMax, angle))
            {
                foreach (var (u, v) in new[] { (0.0, 0.0), (1.0, 0.0), (1.0, 1.0), (0.0, 1.0) })
                {
                    var p = face.Project(u, v);
                    Assert.InRange(p.X, 0, Space.Width);
                    Assert.InRange(p.Y, 0, Space.Height);
                }
            }
        }
    }

    [Fact]
    public void Without_space_or_picture_nothing_is_drawn()
    {
        Assert.Empty(BookGeometry.Faces(new Size(0, 0), Cover, 0.03, -22));
        Assert.Empty(BookGeometry.Faces(Space, new Size(0, 0), 0.03, -22));
    }

    private const double BookCoverPagesMax = StripWolf.Formats.Images.BookCovers.MaxDepth;

    [Fact]
    public void A_right_to_left_book_has_its_spine_on_the_right_and_its_pages_on_the_left()
    {
        Assert.Equal([BookFace.Front, BookFace.Spine], BookGeometry.Faces(Space, Cover, 0.03, -22, rightToLeft: true).Select(face => face.Kind).Order());
        Assert.Equal([BookFace.Front, BookFace.Pages], BookGeometry.Faces(Space, Cover, 0.03, 22, rightToLeft: true).Select(face => face.Kind).Order());
    }
}
