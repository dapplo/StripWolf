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


using System.Text.Json.Serialization;
using StripWolf.Core.Models;

namespace StripWolf.Core.Editing;

/// <summary>
/// A point normalized to 0-1 of the page size.
/// </summary>
public sealed record PanelPoint(double X, double Y);

/// <summary>
/// The size of an image in pixels
/// </summary>
public sealed record PixelSize(int Width, int Height)
{
    public (int Width, int Height) ToTuple() => (Width, Height);
}

/// <summary>
/// A rectangle normalized to 0-1 of the image it belongs to.
/// </summary>
public sealed record NormalizedRect(double X, double Y, double Width, double Height)
{
    public static readonly NormalizedRect Full = new(0, 0, 1, 1);

    [JsonIgnore]
    public double Right => X + Width;
    [JsonIgnore]
    public double Bottom => Y + Height;

    /// <summary>
    /// A rectangle inside this one (relative to it) as a rectangle relative to the image this one belongs to
    /// </summary>
    public NormalizedRect Compose(NormalizedRect inner) =>
        new(X + inner.X * Width, Y + inner.Y * Height, inner.Width * Width, inner.Height * Height);
}

/// <summary>
/// A panel of an edited page, normalized to 0-1 of the page as it is saved (after combining, rotating and cropping).
/// A rectangle by default; a polygon when <see cref="Polygon"/> is set, the rectangle is then its bounding box.
/// </summary>
public sealed class EditorPanel
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }

    /// <summary>
    /// The outline of a polygon panel (at least 3 points), null for a rectangle
    /// </summary>
    public List<PanelPoint>? Polygon { get; set; }

    [JsonIgnore]
    public bool IsPolygon => Polygon is { Count: >= 3 };

    public EditorPanel Clone() => new()
    {
        X = X, Y = Y, Width = Width, Height = Height,
        Polygon = Polygon?.ToList()
    };

    /// <summary>
    /// The outline of the panel: the polygon, or the 4 corners of the rectangle (clockwise from top left)
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<PanelPoint> Outline => IsPolygon
        ? Polygon!
        : [new(X, Y), new(X + Width, Y), new(X + Width, Y + Height), new(X, Y + Height)];

    public static EditorPanel FromRect(double x, double y, double width, double height) =>
        new() { X = x, Y = y, Width = width, Height = height };

    public static EditorPanel FromPolygon(IEnumerable<PanelPoint> points)
    {
        var panel = new EditorPanel { Polygon = points.ToList() };
        panel.UpdateBoundsFromPolygon();
        return panel;
    }

    /// <summary>
    /// Sets the rectangle to the bounding box of the polygon
    /// </summary>
    public void UpdateBoundsFromPolygon()
    {
        if (Polygon is not { Count: > 0 })
        {
            return;
        }

        X = Polygon.Min(p => p.X);
        Y = Polygon.Min(p => p.Y);
        Width = Polygon.Max(p => p.X) - X;
        Height = Polygon.Max(p => p.Y) - Y;
    }
}

/// <summary>
/// One source page (or a part of it) placed on an edited page.
/// </summary>
public sealed class PagePart
{
    /// <summary>
    /// The index of the page in the source comic
    /// </summary>
    public int SourceIndex { get; set; }

    /// <summary>
    /// Clockwise rotation in degrees: 0, 90, 180 or 270, applied first
    /// </summary>
    public int Rotation { get; set; }

    /// <summary>
    /// The part of the (rotated) source page that is used, null for all of it
    /// </summary>
    public NormalizedRect? Crop { get; set; }

    public PagePart Clone() => new() { SourceIndex = SourceIndex, Rotation = Rotation, Crop = Crop };
}

/// <summary>
/// Image filters, applied last when the page is saved. The defaults change nothing.
/// </summary>
public sealed record PageFilters
{
    /// <summary>1 = unchanged, below darker, above brighter</summary>
    public double Brightness { get; init; } = 1;

    /// <summary>1 = unchanged, below less contrast, above more</summary>
    public double Contrast { get; init; } = 1;

    /// <summary>0 = off, otherwise the sigma of the gaussian sharpen</summary>
    public double Sharpen { get; init; }

    public bool Grayscale { get; init; }

    /// <summary>Stretches the tones (histogram equalization), for faded scans</summary>
    public bool AutoLevels { get; init; }

    /// <summary>Removes scanner dust and noise (median filter)</summary>
    public bool Despeckle { get; init; }

    public static readonly PageFilters None = new();

    [JsonIgnore]
    public bool IsNone => this == None;
}

/// <summary>
/// A page of the edited comic: one source page, or two combined side by side, then rotated, cropped and filtered.
/// </summary>
public sealed class EditorPage
{
    /// <summary>
    /// The source pages, left to right as they appear on the page
    /// </summary>
    public List<PagePart> Parts { get; set; } = [];

    /// <summary>
    /// Clockwise rotation of the combined page in degrees: 0, 90, 180 or 270
    /// </summary>
    public int Rotation { get; set; }

    /// <summary>
    /// The part of the (combined and rotated) page that is kept, null for all of it
    /// </summary>
    public NormalizedRect? Crop { get; set; }

    public PageFilters Filters { get; set; } = PageFilters.None;

    /// <summary>
    /// The panels in reading order, normalized to the page as it is saved
    /// </summary>
    public List<EditorPanel> Panels { get; set; } = [];

    /// <summary>
    /// True when somebody checked the panels (or they came from an ACBF document): only those are written to ACBF
    /// </summary>
    public bool PanelsReviewed { get; set; }

    /// <summary>
    /// The page type for ComicInfo.xml (the first page is the front cover unless set otherwise)
    /// </summary>
    public ComicPageType? Type { get; set; }

    public string? Bookmark { get; set; }

    /// <summary>
    /// True when the page is a source page as it is, it can then be copied without decoding
    /// </summary>
    [JsonIgnore]
    public bool IsUnchanged => Parts.Count == 1 && Parts[0].Rotation == 0 && Parts[0].Crop is null &&
                               Rotation == 0 && Crop is null && Filters.IsNone;

    public EditorPage Clone() => new()
    {
        Parts = Parts.Select(part => part.Clone()).ToList(),
        Rotation = Rotation,
        Crop = Crop,
        Filters = Filters,
        Panels = Panels.Select(panel => panel.Clone()).ToList(),
        PanelsReviewed = PanelsReviewed,
        Type = Type,
        Bookmark = Bookmark
    };

    public static EditorPage FromSource(int sourceIndex) => new() { Parts = [new PagePart { SourceIndex = sourceIndex }] };
}

/// <summary>
/// The state of an edit session, saved as a project file so a long session can be resumed.
/// </summary>
public sealed class ComicEditProject
{
    public int Version { get; set; } = 1;

    /// <summary>
    /// The comic that is edited, it is never changed
    /// </summary>
    public string SourcePath { get; set; } = string.Empty;

    /// <summary>
    /// The entry names of the source pages (index = source index), the extracted copies keep their extension
    /// </summary>
    public List<string> SourcePageNames { get; set; } = [];

    /// <summary>
    /// The file names of the extracted source pages in the workspace (index = source index)
    /// </summary>
    public List<string> SourceFiles { get; set; } = [];

    /// <summary>
    /// The pixel sizes of the source pages (index = source index)
    /// </summary>
    public List<PixelSize> SourceSizes { get; set; } = [];

    public List<EditorPage> Pages { get; set; } = [];

    public ComicInfo ComicInfo { get; set; } = new();

    /// <summary>
    /// The Komga library and folder the comic came from (null for a local comic)
    /// </summary>
    public EditorKomgaContext? Komga { get; set; }

    /// <summary>
    /// Pages are combined right to left (manga)
    /// </summary>
    public bool RightToLeft { get; set; }

    /// <summary>
    /// The session was saved as a comic and not changed since: it is finished, it isn't offered to be continued
    /// </summary>
    public bool IsSaved { get; set; }
}
