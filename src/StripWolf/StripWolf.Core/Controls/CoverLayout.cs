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

namespace StripWolf.Core.Controls;

/// <summary>
/// Where a cover is drawn inside its box, and how it looks there; shared by <see cref="AsyncImage"/> (local covers)
/// and <see cref="CoverImage"/> (server thumbnails).
/// </summary>
public static class CoverLayout
{
    /// <summary>
    /// Shadow under a cover drawn with rounded corners, so it reads as a book lying on the card
    /// </summary>
    public static readonly BoxShadows CoverShadow = BoxShadows.Parse("0 1 4 0 #40000000");

    /// <summary>
    /// The rectangle the image is drawn in.
    /// With <see cref="Stretch.Uniform"/> and a <paramref name="maxCrop"/> above 0, an image whose shape is close to
    /// the box fills it: covers vary a little (US comics ~0.65, albums ~0.73, manga ~0.70 width/height) and a few
    /// percent cropped off two edges looks better than two empty strips. Anything further off is fitted whole.
    /// </summary>
    /// <param name="bounds">The box</param>
    /// <param name="sourceSize">The image size</param>
    /// <param name="stretch">How to stretch</param>
    /// <param name="maxCrop">The largest part (0..1) of the image's width or height that may be cut off to fill the box</param>
    public static Rect Calculate(Rect bounds, Size sourceSize, Stretch stretch, double maxCrop = 0)
    {
        if (sourceSize.Width <= 0 || sourceSize.Height <= 0 || bounds.Width <= 0 || bounds.Height <= 0)
        {
            return bounds;
        }

        var scaleX = bounds.Width / sourceSize.Width;
        var scaleY = bounds.Height / sourceSize.Height;
        double scale;
        switch (stretch)
        {
            case Stretch.None:
                return new Rect(bounds.X, bounds.Y, sourceSize.Width, sourceSize.Height);
            case Stretch.Fill:
                return bounds;
            case Stretch.UniformToFill:
                scale = Math.Max(scaleX, scaleY);
                break;
            case Stretch.Uniform:
                var fit = Math.Min(scaleX, scaleY);
                var fill = Math.Max(scaleX, scaleY);
                // Filling cuts off this part of the image in the direction that overflows
                var crop = 1 - fit / fill;
                scale = maxCrop > 0 && crop <= maxCrop ? fill : fit;
                break;
            default:
                return bounds;
        }

        var width = sourceSize.Width * scale;
        var height = sourceSize.Height * scale;
        return new Rect(bounds.X + (bounds.Width - width) / 2, bounds.Y + (bounds.Height - height) / 2, width, height);
    }

    /// <summary>
    /// Draw a bitmap into the box: the visible part of the image gets the rounded corners (and the shadow), not the box,
    /// so a fitted cover with empty strips beside it still looks like a cover and not like a cut off rectangle.
    /// </summary>
    public static void Draw(DrawingContext context, IImage image, Rect bounds, Stretch stretch, double maxCrop, double cornerRadius, bool shadow)
    {
        var destRect = Calculate(bounds, image.Size, stretch, maxCrop);
        // What is visible of the image: a filled cover overflows the box
        var visible = destRect.Intersect(bounds);
        if (visible.Width <= 0 || visible.Height <= 0)
        {
            return;
        }

        if (cornerRadius <= 0)
        {
            using (context.PushClip(bounds))
            {
                context.DrawImage(image, destRect);
            }
            return;
        }

        var rounded = new RoundedRect(visible, cornerRadius);
        if (shadow)
        {
            context.DrawRectangle(Brushes.Black, null, rounded, CoverShadow);
        }
        using (context.PushClip(rounded))
        {
            context.DrawImage(image, destRect);
        }
    }
}
