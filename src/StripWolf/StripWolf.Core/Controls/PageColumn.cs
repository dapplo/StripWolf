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
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using StripWolf.Core.Reading;

namespace StripWolf.Core.Controls;

/// <summary>
/// Draws the pages of continuous scrolling below each other. It is as high as all pages together, but only draws the pages it was given a
/// bitmap for; the others are dark until then.
/// </summary>
public sealed class PageColumn : Control
{
    private static readonly IImmutableSolidColorBrush MissingPage = new ImmutableSolidColorBrush(Color.FromRgb(0x18, 0x18, 0x18));

    private readonly SortedDictionary<double, (double Height, Bitmap Bitmap)> _drawn = [];

    public PageColumn() => RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);

    /// <summary>Where the pages are, null without a comic</summary>
    public ContinuousLayout? Layout { get; private set; }

    /// <summary>The page bitmaps to draw, by page. They stay the property of the caller.</summary>
    public void Show(ContinuousLayout? layout, IEnumerable<KeyValuePair<int, Bitmap>> bitmaps)
    {
        if (!ReferenceEquals(Layout, layout))
        {
            Layout = layout;
            InvalidateMeasure();
        }

        _drawn.Clear();
        foreach (var (page, bitmap) in bitmaps)
        {
            if (layout?.Find(page) is { } place)
            {
                _drawn[place.Top] = (place.Height, bitmap);
            }
        }

        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => Layout is { IsEmpty: false } layout ? new Size(layout.Width, layout.Height) : default;

    public override void Render(DrawingContext context)
    {
        if (Layout is not { IsEmpty: false } layout)
        {
            return;
        }

        context.FillRectangle(MissingPage, new Rect(0, 0, layout.Width, layout.Height));
        // A page reaches one pixel under the next one, otherwise a thin dark line shows between the strips of a webtoon
        var overlap = 1 / (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        foreach (var (top, (height, bitmap)) in _drawn)
        {
            context.DrawImage(bitmap, new Rect(0, top, layout.Width, Math.Min(height + overlap, layout.Height - top)));
        }
    }
}
