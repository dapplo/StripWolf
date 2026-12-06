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


namespace StripWolf.Core.Editing;

/// <summary>
/// The geometry of page edits: rotating, cropping and combining pages, and moving their panels along.
/// Panels are normalized to the page they belong to, so scaling a page never changes them.
/// </summary>
public static class EditorGeometry
{
    /// <summary>
    /// Panels smaller than this part of the page width or height are dropped after a crop or split
    /// </summary>
    public const double MinimumPanelSize = 0.01;

    /// <summary>
    /// Normalizes an angle to 0, 90, 180 or 270
    /// </summary>
    public static int NormalizeRotation(int degrees) => ((degrees % 360) + 360) % 360 / 90 * 90;

    /// <summary>
    /// Where a point of a page ends up when the page is rotated clockwise
    /// </summary>
    public static PanelPoint Rotate(PanelPoint point, int degrees) => NormalizeRotation(degrees) switch
    {
        90 => new PanelPoint(1 - point.Y, point.X),
        180 => new PanelPoint(1 - point.X, 1 - point.Y),
        270 => new PanelPoint(point.Y, 1 - point.X),
        _ => point
    };

    public static NormalizedRect Rotate(NormalizedRect rect, int degrees) =>
        BoundingBox([Rotate(new PanelPoint(rect.X, rect.Y), degrees), Rotate(new PanelPoint(rect.Right, rect.Bottom), degrees)]);

    /// <summary>
    /// The size of an image after a clockwise rotation
    /// </summary>
    public static (int Width, int Height) Rotate((int Width, int Height) size, int degrees) =>
        NormalizeRotation(degrees) is 90 or 270 ? (size.Height, size.Width) : size;

    public static (int Width, int Height) Crop((int Width, int Height) size, NormalizedRect? crop) =>
        crop is null ? size : (Math.Max(1, (int)Math.Round(size.Width * crop.Width)), Math.Max(1, (int)Math.Round(size.Height * crop.Height)));

    /// <summary>
    /// The pixel rectangle of a crop, inside the image
    /// </summary>
    public static (int X, int Y, int Width, int Height) ToPixels(NormalizedRect crop, (int Width, int Height) size)
    {
        int x = Math.Clamp((int)Math.Round(crop.X * size.Width), 0, size.Width - 1);
        int y = Math.Clamp((int)Math.Round(crop.Y * size.Height), 0, size.Height - 1);
        int right = Math.Clamp((int)Math.Round(crop.Right * size.Width), x + 1, size.Width);
        int bottom = Math.Clamp((int)Math.Round(crop.Bottom * size.Height), y + 1, size.Height);
        return (x, y, right - x, bottom - y);
    }

    public static NormalizedRect BoundingBox(IReadOnlyCollection<PanelPoint> points)
    {
        double left = points.Min(p => p.X), top = points.Min(p => p.Y);
        return new NormalizedRect(left, top, points.Max(p => p.X) - left, points.Max(p => p.Y) - top);
    }

    /// <summary>
    /// Maps every point of a panel, a rectangle stays a rectangle (the bounding box of its mapped corners)
    /// </summary>
    public static EditorPanel Transform(EditorPanel panel, Func<PanelPoint, PanelPoint> map)
    {
        if (panel.IsPolygon)
        {
            return EditorPanel.FromPolygon(panel.Polygon!.Select(map));
        }

        var box = BoundingBox(panel.Outline.Select(map).ToList());
        return EditorPanel.FromRect(box.X, box.Y, box.Width, box.Height);
    }

    public static List<EditorPanel> Rotate(IEnumerable<EditorPanel> panels, int degrees) =>
        panels.Select(panel => Transform(panel, point => Rotate(point, degrees))).ToList();

    /// <summary>
    /// Moves panels from one frame of an image to another one (both normalized to that image), e.g. when the crop of a
    /// page changes. Panels are clipped to the new frame, panels outside of it are dropped.
    /// </summary>
    public static List<EditorPanel> Reframe(IEnumerable<EditorPanel> panels, NormalizedRect? from, NormalizedRect? to)
    {
        var source = from ?? NormalizedRect.Full;
        var target = to ?? NormalizedRect.Full;
        PanelPoint Map(PanelPoint point) => new(
            Math.Clamp((source.X + point.X * source.Width - target.X) / target.Width, 0, 1),
            Math.Clamp((source.Y + point.Y * source.Height - target.Y) / target.Height, 0, 1));

        return panels
            .Select(panel => Transform(panel, Map))
            .Where(panel => panel.Width >= MinimumPanelSize && panel.Height >= MinimumPanelSize)
            .ToList();
    }

    /// <summary>
    /// The size of two (or more) images placed side by side, scaled to the height of the tallest one
    /// </summary>
    public static (int Width, int Height, double[] Offsets, double[] Widths) SideBySide(IReadOnlyList<(int Width, int Height)> sizes)
    {
        int height = sizes.Max(size => size.Height);
        var scaledWidths = sizes.Select(size => size.Width * (double)height / size.Height).ToArray();
        double total = scaledWidths.Sum();
        var offsets = new double[sizes.Count];
        var widths = new double[sizes.Count];
        double offset = 0;
        for (int i = 0; i < sizes.Count; i++)
        {
            offsets[i] = offset / total;
            widths[i] = scaledWidths[i] / total;
            offset += scaledWidths[i];
        }

        return ((int)Math.Round(total), height, offsets, widths);
    }

    /// <summary>
    /// Places panels of one image into the part of a side by side image it occupies
    /// </summary>
    public static List<EditorPanel> IntoPart(IEnumerable<EditorPanel> panels, double offset, double width) =>
        panels.Select(panel => Transform(panel, point => new PanelPoint(offset + point.X * width, point.Y))).ToList();
}
