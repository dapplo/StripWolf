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

/// <summary>A column per minute, the newest at the right; the highest fills the height</summary>
public sealed class MinuteBars : Control
{
    /// <summary>The columns there is room for: half an hour</summary>
    private const int Columns = 30;

    public static readonly StyledProperty<IReadOnlyList<double>?> ValuesProperty = AvaloniaProperty.Register<MinuteBars, IReadOnlyList<double>?>(nameof(Values));

    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<MinuteBars, IBrush?>(nameof(Fill));

    static MinuteBars() => AffectsRender<MinuteBars>(ValuesProperty, FillProperty);

    public IReadOnlyList<double>? Values
    {
        get => GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Values is not { Count: > 0 } values || Fill is not { } fill)
        {
            return;
        }
        var highest = values.Max();
        var width = Bounds.Width / Columns;
        var left = Bounds.Width - values.Count * width;
        for (var i = 0; i < values.Count; i++)
        {
            // a line at the bottom also for a minute without anything, so the time axis shows
            var height = Math.Max(1, highest > 0 ? values[i] / highest * Bounds.Height : 0);
            context.FillRectangle(fill, new Rect(left + i * width, Bounds.Height - height, Math.Max(1, width - 2), height));
        }
    }
}
