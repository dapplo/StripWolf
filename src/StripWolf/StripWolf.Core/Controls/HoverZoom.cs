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


using System;
using Avalonia;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace StripWolf.Core.Controls;

/// <summary>
/// Keeps the hover "grow" of a card inside the visible area of its scroll viewer.
/// The cards scale up around their centre on pointer over, which pushes them a few pixels past their layout bounds.
/// A ScrollViewer clips its content at the viewport, so a card in the first visible row (or at any other edge)
/// was cut off while growing. When the pointer enters a card, this moves the RenderTransformOrigin towards the
/// edge that has no room, so the card grows away from that edge instead. Cards with enough room keep growing
/// from their centre, so the look stays the same everywhere else.
/// </summary>
public class HoverZoom : AvaloniaObject
{
    /// <summary>
    /// Turns the viewport aware transform origin on for a card.
    /// </summary>
    public static readonly AttachedProperty<bool> KeepInViewportProperty =
        AvaloniaProperty.RegisterAttached<HoverZoom, Visual, bool>("KeepInViewport");

    /// <summary>
    /// The scale the card's pointerover style grows it to. Keep this in step with the style's scale().
    /// </summary>
    public static readonly AttachedProperty<double> ScaleProperty =
        AvaloniaProperty.RegisterAttached<HoverZoom, Visual, double>("Scale", 1.04);

    static HoverZoom()
    {
        KeepInViewportProperty.Changed.AddClassHandler<Visual>(OnKeepInViewportChanged);
    }

    public static bool GetKeepInViewport(Visual element) => element.GetValue(KeepInViewportProperty);

    public static void SetKeepInViewport(Visual element, bool value) => element.SetValue(KeepInViewportProperty, value);

    public static double GetScale(Visual element) => element.GetValue(ScaleProperty);

    public static void SetScale(Visual element, double value) => element.SetValue(ScaleProperty, value);

    private static void OnKeepInViewportChanged(Visual element, AvaloniaPropertyChangedEventArgs e)
    {
        if (element is not InputElement input)
        {
            return;
        }

        input.PointerEntered -= OnPointerEntered;
        if (e.NewValue is true)
        {
            input.PointerEntered += OnPointerEntered;
        }
    }

    private static void OnPointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is not Visual card)
        {
            return;
        }

        card.RenderTransformOrigin = ComputeOrigin(card);
    }

    /// <summary>
    /// Finds the transform origin that keeps the grown card inside the viewport of the nearest scroll viewer.
    /// </summary>
    private static RelativePoint ComputeOrigin(Visual card)
    {
        var centre = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
        var viewport = card.FindAncestorOfType<ScrollContentPresenter>();
        var parent = card.GetVisualParent();
        var size = card.Bounds.Size;
        var growth = GetScale(card) - 1;
        if (viewport is null || parent is null || growth <= 0 || size.Width <= 0 || size.Height <= 0)
        {
            return centre;
        }

        // Use the layout bounds, which exclude the card's own (possibly still animating) render transform.
        var topLeft = parent.TranslatePoint(card.Bounds.Position, viewport);
        if (topLeft is null)
        {
            return centre;
        }

        var viewportSize = viewport.Bounds.Size;
        var x = Fit(topLeft.Value.X, viewportSize.Width - topLeft.Value.X - size.Width, size.Width * growth);
        var y = Fit(topLeft.Value.Y, viewportSize.Height - topLeft.Value.Y - size.Height, size.Height * growth);
        return new RelativePoint(x, y, RelativeUnit.Relative);
    }

    /// <summary>
    /// Scaling around origin o (0..1) moves the near edge out by o * extra and the far edge by (1 - o) * extra.
    /// Returns the origin closest to the centre that keeps both edges inside the room there is.
    /// </summary>
    private static double Fit(double roomBefore, double roomAfter, double extra)
    {
        var min = 1 - Math.Max(roomAfter, 0) / extra;
        var max = Math.Max(roomBefore, 0) / extra;
        if (min > max)
        {
            // Not enough room on either side (the card is already partly scrolled out): split the overflow.
            return Math.Clamp((min + max) / 2, 0, 1);
        }

        return Math.Clamp(0.5, Math.Max(min, 0), Math.Min(max, 1));
    }
}
