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
/// Shows an image that is already decoded (a server thumbnail) as a cover: like <see cref="AsyncImage"/> it can fill the
/// box when the cover's shape is close, and round the corners of the visible cover instead of the box.
/// </summary>
public class CoverImage : Control
{
    public static readonly StyledProperty<IImage?> SourceProperty =
        AvaloniaProperty.Register<CoverImage, IImage?>(nameof(Source));

    public static readonly StyledProperty<Stretch> StretchProperty =
        AvaloniaProperty.Register<CoverImage, Stretch>(nameof(Stretch), Stretch.Uniform);

    public static readonly StyledProperty<double> MaxCropProperty =
        AvaloniaProperty.Register<CoverImage, double>(nameof(MaxCrop));

    public static readonly StyledProperty<double> CornerRadiusProperty =
        AvaloniaProperty.Register<CoverImage, double>(nameof(CornerRadius));

    public static readonly StyledProperty<bool> HasShadowProperty =
        AvaloniaProperty.Register<CoverImage, bool>(nameof(HasShadow));

    static CoverImage()
    {
        AffectsRender<CoverImage>(SourceProperty, StretchProperty, MaxCropProperty, CornerRadiusProperty, HasShadowProperty);
    }

    /// <summary>
    /// The image to show
    /// </summary>
    public IImage? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <summary>
    /// How to stretch the image
    /// </summary>
    public Stretch Stretch
    {
        get => GetValue(StretchProperty);
        set => SetValue(StretchProperty, value);
    }

    /// <summary>
    /// The largest part of the image that may be cut off to fill the box, see <see cref="CoverLayout.Calculate"/>
    /// </summary>
    public double MaxCrop
    {
        get => GetValue(MaxCropProperty);
        set => SetValue(MaxCropProperty, value);
    }

    /// <summary>
    /// Corner radius of the visible image
    /// </summary>
    public double CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    /// <summary>
    /// Draw a soft shadow under the image (only with a corner radius)
    /// </summary>
    public bool HasShadow
    {
        get => GetValue(HasShadowProperty);
        set => SetValue(HasShadowProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Source is { } source)
        {
            CoverLayout.Draw(context, source, new Rect(Bounds.Size), Stretch, MaxCrop, CornerRadius, HasShadow);
        }
    }
}
