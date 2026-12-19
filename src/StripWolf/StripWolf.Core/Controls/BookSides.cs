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
using Avalonia.Media.Imaging;

namespace StripWolf.Core.Controls;

/// <summary>
/// What the 3D book (<see cref="BookCover3D"/>) is made of: the front cover, the back cover and, for a wrap-around scan (back
/// cover, spine and front cover on one page), the spine, each as a part of a bitmap. The rules that find them are the Formats
/// package's <c>BookCovers</c>, shared with StripWolf Server's browser UI.
/// </summary>
/// <param name="Front">The bitmap the front cover is in</param>
/// <param name="FrontSource">The front cover's part of <paramref name="Front"/>, in pixels</param>
/// <param name="Back">The bitmap the back cover is in (the same as <paramref name="Front"/> for a wrap-around scan); null for a plain back</param>
/// <param name="BackSource">The back cover's part of <paramref name="Back"/>, in pixels</param>
/// <param name="SpineSource">The scanned spine's part of <paramref name="Front"/>, in pixels; null when the book's side is plain</param>
/// <param name="RightToLeft">The spine is on the front cover's right and the page block on its left (a right-to-left book)</param>
/// <param name="Depth">The book's thickness as a part of the front cover's width</param>
/// <param name="SideColour">The colour of the plain side of a book without a scanned spine (the front cover's edge); null: dark grey</param>
public sealed record BookSides(Bitmap Front, Rect FrontSource, Bitmap? Back, Rect BackSource, Rect? SpineSource, bool RightToLeft, double Depth,
    Avalonia.Media.Color? SideColour = null)
{
    /// <summary>The whole of <paramref name="bitmap"/></summary>
    public static Rect Whole(Bitmap bitmap) => new(0, 0, bitmap.PixelSize.Width, bitmap.PixelSize.Height);

    /// <summary>
    /// At rest the book is turned to show its left side: the scanned spine of a left-to-right book, or the page block of a
    /// right-to-left one without a spine; else its right side
    /// </summary>
    public bool ShowsLeftSide => SpineSource is not null ^ RightToLeft;

    /// <summary>Releases the bitmaps (a bitmap shared by front and back once)</summary>
    public void Dispose()
    {
        Front.Dispose();
        if (Back is not null && !ReferenceEquals(Back, Front))
        {
            Back.Dispose();
        }
    }
}
