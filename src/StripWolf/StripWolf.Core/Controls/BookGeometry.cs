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

namespace StripWolf.Core.Controls;

/// <summary>The sides of the 3D book (<see cref="BookCover3D"/>)</summary>
public enum BookFace
{
    Front,
    Back,
    Pages,
    Spine,
}

/// <summary>
/// One side of the book as seen on screen: <see cref="Transform"/> maps the unit square (u to the right of the side's picture, v
/// down) onto it with perspective, so a bitmap or a fill drawn into (0,0)-(1,1) under it lands on the side.
/// </summary>
/// <param name="Kind">Which side</param>
/// <param name="Transform">The unit square to the side on screen (a homography)</param>
/// <param name="Facing">How much the side faces the user: 1 straight on, towards 0 edge-on</param>
/// <param name="Width">The side's width in the book (before projection), for fitting a picture</param>
/// <param name="Height">The side's height in the book</param>
public readonly record struct ProjectedFace(BookFace Kind, Matrix Transform, double Facing, double Width, double Height)
{
    /// <summary>The screen point of (<paramref name="u"/>, <paramref name="v"/>) on the side</summary>
    public Point Project(double u, double v) => BookGeometry.Apply(Transform, new Point(u, v));
}

/// <summary>
/// The geometry of the 3D book: a box as wide and tall as the cover and <c>depth</c> times its width thick, turned about its
/// vertical axis and seen in perspective from in front of its centre. Positive angles turn the right edge away from the user.
/// Pure arithmetic, so it is tested without a renderer.
/// </summary>
public static class BookGeometry
{
    /// <summary>
    /// The book, turned any way, fills at most this share of the space: the edge turning towards the user comes nearer and looks
    /// bigger, so the cover at rest is smaller than this
    /// </summary>
    public const double Fill = 0.96;

    /// <summary>The viewer's distance from the book's centre, in book widths: smaller is a stronger perspective</summary>
    public const double ViewDistance = 4;

    /// <summary>The pages are this much shorter than the covers, at the top and at the bottom (a share of the height)</summary>
    private const double PageInset = 0.012;

    /// <summary>
    /// The visible sides of the book in <paramref name="space"/> (a box is convex, so they never overlap), for a cover of
    /// <paramref name="imageSize"/> turned by <paramref name="angle"/> degrees.
    /// </summary>
    /// <param name="rightToLeft">The spine is on the right and the page block on the left (a right-to-left book)</param>
    public static IReadOnlyList<ProjectedFace> Faces(Size space, Size imageSize, double depth, double angle, bool rightToLeft = false)
    {
        if (space.Width <= 0 || space.Height <= 0 || imageSize.Width <= 0 || imageSize.Height <= 0)
        {
            return [];
        }
        var scale = FitScale(space, imageSize, depth);
        var w = imageSize.Width * scale / 2;
        var h = imageSize.Height * scale / 2;
        var d = Math.Max(0, depth) * imageSize.Width * scale / 2;
        var inset = imageSize.Height * scale * PageInset;
        var radians = angle * Math.PI / 180;
        var (sin, cos) = Math.SinCos(radians);
        var distance = ViewDistance * w * 2;
        var center = new Point(space.Width / 2, space.Height / 2);

        // (x right, y down, z towards the user) in the book, turned, then seen from (0, 0, distance)
        Point See(double x, double y, double z)
        {
            var tx = x * cos + z * sin;
            var tz = -x * sin + z * cos;
            var s = distance / (distance - tz);
            return new Point(center.X + tx * s, center.Y + y * s);
        }

        var faces = new List<ProjectedFace>(4);
        void Add(BookFace kind, (double X, double Y, double Z) topLeft, (double X, double Y, double Z) topRight,
            (double X, double Y, double Z) bottomRight, (double X, double Y, double Z) bottomLeft, double normalX, double normalZ,
            double width, double height)
        {
            // the side's outward normal, turned: its z part says how much it faces the user
            var facing = -normalX * sin + normalZ * cos;
            var p0 = See(topLeft.X, topLeft.Y, topLeft.Z);
            var p1 = See(topRight.X, topRight.Y, topRight.Z);
            var p2 = See(bottomRight.X, bottomRight.Y, bottomRight.Z);
            var p3 = See(bottomLeft.X, bottomLeft.Y, bottomLeft.Z);
            // seen from its back (its corners run anticlockwise on screen) a side is hidden behind the others
            var area = (p1.X - p0.X) * (p2.Y - p0.Y) - (p1.Y - p0.Y) * (p2.X - p0.X);
            if (area <= 0.01 || facing <= 0)
            {
                return;
            }
            faces.Add(new ProjectedFace(kind, UnitSquareTo(p0, p1, p2, p3), Math.Clamp(facing, 0, 1), width, height));
        }

        Add(BookFace.Front, (-w, -h, d), (w, -h, d), (w, h, d), (-w, h, d), 0, 1, w * 2, h * 2);
        // seen from behind, the back cover's left edge is the book's right edge
        Add(BookFace.Back, (w, -h, -d), (-w, -h, -d), (-w, h, -d), (w, h, -d), 0, -1, w * 2, h * 2);
        if (d > 0)
        {
            // the right side runs from the front to the back, the left side from the back to the front (u to the right as seen)
            var pagesX = rightToLeft ? -w + 0.5 : w - 0.5;
            if (rightToLeft)
            {
                Add(BookFace.Pages, (pagesX, -h + inset, -d), (pagesX, -h + inset, d), (pagesX, h - inset, d), (pagesX, h - inset, -d), -1, 0,
                    d * 2, (h - inset) * 2);
                Add(BookFace.Spine, (w, -h, d), (w, -h, -d), (w, h, -d), (w, h, d), 1, 0, d * 2, h * 2);
            }
            else
            {
                Add(BookFace.Pages, (pagesX, -h + inset, d), (pagesX, -h + inset, -d), (pagesX, h - inset, -d), (pagesX, h - inset, d), 1, 0,
                    d * 2, (h - inset) * 2);
                Add(BookFace.Spine, (-w, -h, -d), (-w, -h, d), (-w, h, d), (-w, h, -d), -1, 0, d * 2, h * 2);
            }
        }
        return faces;
    }

    /// <summary>
    /// The scale from image pixels to the space at which the book fits whatever its angle: a corner of the box is at most
    /// <c>r</c> (half its diagonal seen from above) from the axis, comes at most that near and is then enlarged by
    /// <c>distance / (distance - r)</c>, so the book stays within <c>r</c> wide and half its height high times that, each side of
    /// the centre.
    /// </summary>
    public static double FitScale(Size space, Size imageSize, double depth)
    {
        var halfWidth = imageSize.Width / 2;
        var radius = Math.Sqrt(halfWidth * halfWidth + Math.Pow(Math.Max(0, depth) * halfWidth, 2));
        var distance = ViewDistance * imageSize.Width;
        var enlarge = distance / (distance - radius);
        return Math.Min(space.Width * Fill / (2 * radius * enlarge), space.Height * Fill / (imageSize.Height * enlarge));
    }

    /// <summary>The homography that maps the unit square's corners (0,0), (1,0), (1,1), (0,1) to <paramref name="p0"/> .. <paramref name="p3"/></summary>
    public static Matrix UnitSquareTo(Point p0, Point p1, Point p2, Point p3)
    {
        double a, b, c = p0.X, d, e, f = p0.Y, g, h;
        var dx3 = p0.X - p1.X + p2.X - p3.X;
        var dy3 = p0.Y - p1.Y + p2.Y - p3.Y;
        if (Math.Abs(dx3) < 1e-9 && Math.Abs(dy3) < 1e-9)
        {
            (a, b, d, e, g, h) = (p1.X - p0.X, p3.X - p0.X, p1.Y - p0.Y, p3.Y - p0.Y, 0, 0);
        }
        else
        {
            var dx1 = p1.X - p2.X;
            var dx2 = p3.X - p2.X;
            var dy1 = p1.Y - p2.Y;
            var dy2 = p3.Y - p2.Y;
            var den = dx1 * dy2 - dx2 * dy1;
            g = (dx3 * dy2 - dx2 * dy3) / den;
            h = (dx1 * dy3 - dx3 * dy1) / den;
            a = p1.X - p0.X + g * p1.X;
            b = p3.X - p0.X + h * p3.X;
            d = p1.Y - p0.Y + g * p1.Y;
            e = p3.Y - p0.Y + h * p3.Y;
        }
        // row vectors: x' = (x M11 + y M21 + M31) / (x M13 + y M23 + M33)
        return new Matrix(a, d, g, b, e, h, c, f, 1);
    }

    /// <summary>A point through a matrix with perspective (the division by w included)</summary>
    public static Point Apply(Matrix m, Point p)
    {
        var w = p.X * m.M13 + p.Y * m.M23 + m.M33;
        return new Point((p.X * m.M11 + p.Y * m.M21 + m.M31) / w, (p.X * m.M12 + p.Y * m.M22 + m.M32) / w);
    }
}
