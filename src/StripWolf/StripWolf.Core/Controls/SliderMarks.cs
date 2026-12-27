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

namespace StripWolf.Core.Controls;

/// <summary>
/// Marks at values of a horizontal slider, drawn over it (the slider's own ticks are a pixel wide and always include both ends)
/// </summary>
public sealed class SliderMarks : Control
{
    /// <summary>The slider's thumb: its middle never reaches the ends of the track</summary>
    private const double ThumbWidth = 20;
    private const double MarkWidth = 4;
    private const double MarkHeight = 8;

    public static readonly StyledProperty<IReadOnlyList<double>?> ValuesProperty = AvaloniaProperty.Register<SliderMarks, IReadOnlyList<double>?>(nameof(Values));
    public static readonly StyledProperty<double> MaximumProperty = AvaloniaProperty.Register<SliderMarks, double>(nameof(Maximum));
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<SliderMarks, IBrush?>(nameof(Fill));

    public static readonly StyledProperty<bool> IsDirectionReversedProperty = AvaloniaProperty.Register<SliderMarks, bool>(nameof(IsDirectionReversed));

    static SliderMarks() => AffectsRender<SliderMarks>(ValuesProperty, MaximumProperty, FillProperty, IsDirectionReversedProperty);

    /// <summary>Where the marks are, from 0 to <see cref="Maximum"/></summary>
    public IReadOnlyList<double>? Values
    {
        get => GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    /// <summary>The slider's largest value</summary>
    public double Maximum
    {
        get => GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    /// <summary>The slider starts on the right (<see cref="Slider.IsDirectionReversed"/>)</summary>
    public bool IsDirectionReversed
    {
        get => GetValue(IsDirectionReversedProperty);
        set => SetValue(IsDirectionReversedProperty, value);
    }

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        foreach (var value in Values ?? [])
        {
            if (value >= 0 && value <= Maximum)
            {
                var middle = PositionOf(IsDirectionReversed ? Maximum - value : value, Maximum, Bounds.Width);
                context.DrawRectangle(Fill, null, new Rect(middle - MarkWidth / 2, 0, MarkWidth, MarkHeight), 2, 2);
            }
        }
    }

    /// <summary>The middle of the slider's thumb at a value</summary>
    internal static double PositionOf(double value, double maximum, double width) =>
        ThumbWidth / 2 + (maximum > 0 ? value / maximum : 0) * Math.Max(0, width - ThumbWidth);
}
