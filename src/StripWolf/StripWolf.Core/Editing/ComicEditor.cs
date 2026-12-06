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
/// The page and panel operations of the comic editor on a <see cref="ComicEditProject"/>, with undo.
/// Single source pages are rotated and cropped on their part, so two pages can always be combined; combined pages
/// are rotated and cropped as a whole.
/// </summary>
public sealed class ComicEditor
{
    private const int MaximumUndoSteps = 200;

    private readonly List<List<EditorPage>> _undo = [];
    private readonly List<List<EditorPage>> _redo = [];

    public ComicEditor(ComicEditProject project)
    {
        Project = project;
    }

    public ComicEditProject Project { get; }

    public List<EditorPage> Pages => Project.Pages;

    /// <summary>
    /// Raised after every change of the pages or panels
    /// </summary>
    public event EventHandler? Changed;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    #region Sizes

    public (int Width, int Height) SourceSize(int sourceIndex) =>
        sourceIndex >= 0 && sourceIndex < Project.SourceSizes.Count ? Project.SourceSizes[sourceIndex].ToTuple() : (1, 1);

    public (int Width, int Height) PartSize(PagePart part) =>
        EditorGeometry.Crop(EditorGeometry.Rotate(SourceSize(part.SourceIndex), part.Rotation), part.Crop);

    /// <summary>
    /// The size of the parts side by side, before the page rotation and crop
    /// </summary>
    public (int Width, int Height) ComposedSize(EditorPage page)
    {
        if (page.Parts.Count == 1)
        {
            return PartSize(page.Parts[0]);
        }

        var (width, height, _, _) = EditorGeometry.SideBySide(page.Parts.Select(PartSize).ToList());
        return (width, height);
    }

    /// <summary>
    /// The size of the page as it is saved (before scaling to a screen size)
    /// </summary>
    public (int Width, int Height) PageSize(EditorPage page) =>
        EditorGeometry.Crop(EditorGeometry.Rotate(ComposedSize(page), page.Rotation), page.Crop);

    #endregion

    #region Undo

    /// <summary>
    /// Records the current state, call before a change
    /// </summary>
    private void Checkpoint()
    {
        _undo.Add(Snapshot());
        if (_undo.Count > MaximumUndoSteps)
        {
            _undo.RemoveAt(0);
        }

        _redo.Clear();
    }

    private List<EditorPage> Snapshot() => Pages.Select(page => page.Clone()).ToList();

    private void Restore(List<EditorPage> pages)
    {
        Pages.Clear();
        Pages.AddRange(pages);
    }

    public bool Undo()
    {
        if (_undo.Count == 0)
        {
            return false;
        }

        _redo.Add(Snapshot());
        Restore(_undo[^1]);
        _undo.RemoveAt(_undo.Count - 1);
        OnChanged();
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0)
        {
            return false;
        }

        _undo.Add(Snapshot());
        Restore(_redo[^1]);
        _redo.RemoveAt(_redo.Count - 1);
        OnChanged();
        return true;
    }

    /// <summary>
    /// Runs a change as one undo step
    /// </summary>
    public void Change(Action change)
    {
        Checkpoint();
        change();
        OnChanged();
    }

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);

    #endregion

    #region Page operations

    /// <summary>
    /// Rotates a page clockwise by 90, 180 or 270 degrees (negative for counter clockwise), its panels turn along
    /// </summary>
    public void Rotate(int pageIndex, int degrees) => Change(() => RotateCore(Pages[pageIndex], degrees));

    public void Rotate(IEnumerable<int> pageIndices, int degrees) => Change(() =>
    {
        foreach (var index in pageIndices.Distinct())
        {
            RotateCore(Pages[index], degrees);
        }
    });

    private static void RotateCore(EditorPage page, int degrees)
    {
        degrees = EditorGeometry.NormalizeRotation(degrees);
        if (degrees == 0)
        {
            return;
        }

        if (page.Parts.Count == 1)
        {
            var part = page.Parts[0];
            part.Crop = part.Crop is null ? null : EditorGeometry.Rotate(part.Crop, degrees);
            part.Rotation = EditorGeometry.NormalizeRotation(part.Rotation + degrees);
        }
        else
        {
            page.Crop = page.Crop is null ? null : EditorGeometry.Rotate(page.Crop, degrees);
            page.Rotation = EditorGeometry.NormalizeRotation(page.Rotation + degrees);
        }

        page.Panels = EditorGeometry.Rotate(page.Panels, degrees);
    }

    /// <summary>
    /// The current crop of a page, normalized to the page before cropping (null = not cropped)
    /// </summary>
    public static NormalizedRect? GetCrop(EditorPage page) => page.Parts.Count == 1 ? page.Parts[0].Crop : page.Crop;

    /// <summary>
    /// Sets the crop of a page, normalized to the page before cropping (null removes it). Panels are moved and clipped.
    /// </summary>
    public void SetCrop(int pageIndex, NormalizedRect? crop) => Change(() => SetCropCore(Pages[pageIndex], crop));

    private static void SetCropCore(EditorPage page, NormalizedRect? crop)
    {
        if (crop is not null && crop.X <= 0.0005 && crop.Y <= 0.0005 && crop.Right >= 0.9995 && crop.Bottom >= 0.9995)
        {
            crop = null;
        }

        var old = GetCrop(page);
        page.Panels = EditorGeometry.Reframe(page.Panels, old, crop);
        if (page.Parts.Count == 1)
        {
            page.Parts[0].Crop = crop;
        }
        else
        {
            page.Crop = crop;
        }
    }

    /// <summary>
    /// True when the page and the next one can be combined into one image (both are single pages)
    /// </summary>
    public bool CanCombine(int pageIndex) =>
        pageIndex >= 0 && pageIndex + 1 < Pages.Count && Pages[pageIndex].Parts.Count == 1 && Pages[pageIndex + 1].Parts.Count == 1;

    /// <summary>
    /// Combines a page with the next one into one image, side by side (right to left for manga). The combined page
    /// counts as one page; its panels are the panels of both pages, in reading order.
    /// </summary>
    public void Combine(int pageIndex)
    {
        if (!CanCombine(pageIndex))
        {
            return;
        }

        Change(() =>
        {
            var first = Pages[pageIndex];
            var second = Pages[pageIndex + 1];
            var visual = Project.RightToLeft ? new[] { second, first } : new[] { first, second };
            var (_, _, offsets, widths) = EditorGeometry.SideBySide(visual.Select(page => PartSize(page.Parts[0])).ToList());
            int firstSlot = Array.IndexOf(visual, first), secondSlot = Array.IndexOf(visual, second);

            var combined = new EditorPage
            {
                Parts = visual.Select(page => page.Parts[0].Clone()).ToList(),
                Filters = first.Filters,
                Type = first.Type,
                Bookmark = first.Bookmark ?? second.Bookmark,
                PanelsReviewed = first.PanelsReviewed && second.PanelsReviewed,
                Panels =
                [
                    .. EditorGeometry.IntoPart(first.Panels, offsets[firstSlot], widths[firstSlot]),
                    .. EditorGeometry.IntoPart(second.Panels, offsets[secondSlot], widths[secondSlot])
                ]
            };

            Pages[pageIndex] = combined;
            Pages.RemoveAt(pageIndex + 1);
        });
    }

    /// <summary>
    /// Splits a page in two at a vertical line (0-1 of the page width, null = the middle or, for a combined page
    /// that wasn't rotated or cropped, the seam between its pages). The halves are in reading order.
    /// </summary>
    public void Split(int pageIndex, double? at = null)
    {
        var page = Pages[pageIndex];
        Change(() =>
        {
            List<EditorPage> halves;
            if (page.Parts.Count > 1 && page.Rotation == 0 && page.Crop is null && at is null)
            {
                halves = Uncombine(page);
            }
            else
            {
                halves = SplitAt(page, Math.Clamp(at ?? 0.5, 0.05, 0.95));
            }

            Pages.RemoveAt(pageIndex);
            Pages.InsertRange(pageIndex, halves);
        });
    }

    private List<EditorPage> Uncombine(EditorPage page)
    {
        var (_, _, offsets, widths) = EditorGeometry.SideBySide(page.Parts.Select(PartSize).ToList());
        var result = new List<EditorPage>();
        for (int i = 0; i < page.Parts.Count; i++)
        {
            var slot = new NormalizedRect(offsets[i], 0, widths[i], 1);
            result.Add(new EditorPage
            {
                Parts = [page.Parts[i].Clone()],
                Filters = page.Filters,
                PanelsReviewed = page.PanelsReviewed,
                Panels = EditorGeometry.Reframe(page.Panels.Where(panel => IsCenterIn(panel, slot)), null, slot)
            });
        }

        if (Project.RightToLeft)
        {
            result.Reverse();
        }

        result[0].Type = page.Type;
        result[0].Bookmark = page.Bookmark;
        return result;
    }

    private List<EditorPage> SplitAt(EditorPage page, double at)
    {
        var crop = GetCrop(page) ?? NormalizedRect.Full;
        var left = new NormalizedRect(0, 0, at, 1);
        var right = new NormalizedRect(at, 0, 1 - at, 1);
        var halves = new List<EditorPage>();
        foreach (var frame in new[] { left, right })
        {
            var half = page.Clone();
            half.Panels = EditorGeometry.Reframe(page.Panels.Where(panel => IsCenterIn(panel, frame)), null, frame);
            var newCrop = crop.Compose(frame);
            if (half.Parts.Count == 1)
            {
                half.Parts[0].Crop = newCrop;
            }
            else
            {
                half.Crop = newCrop;
            }

            halves.Add(half);
        }

        if (Project.RightToLeft)
        {
            halves.Reverse();
        }

        halves[1].Type = null;
        halves[1].Bookmark = null;
        return halves;
    }

    private static bool IsCenterIn(EditorPanel panel, NormalizedRect frame)
    {
        double x = panel.X + panel.Width / 2, y = panel.Y + panel.Height / 2;
        return x >= frame.X && x < frame.Right && y >= frame.Y && y <= frame.Bottom;
    }

    public void Delete(IEnumerable<int> pageIndices) => Change(() =>
    {
        foreach (var index in pageIndices.Distinct().OrderDescending())
        {
            Pages.RemoveAt(index);
        }
    });

    /// <summary>
    /// Moves a page to another position (the index it gets after the move)
    /// </summary>
    public void Move(int from, int to)
    {
        if (from == to || from < 0 || from >= Pages.Count)
        {
            return;
        }

        Change(() =>
        {
            var page = Pages[from];
            Pages.RemoveAt(from);
            Pages.Insert(Math.Clamp(to, 0, Pages.Count), page);
        });
    }

    public void SetFilters(IEnumerable<int> pageIndices, PageFilters filters) => Change(() =>
    {
        foreach (var index in pageIndices.Distinct())
        {
            Pages[index].Filters = filters;
        }
    });

    #endregion

    #region Panel operations

    /// <summary>
    /// Inserts a panel at a position in the reading order (null = at the end), the page counts as reviewed
    /// </summary>
    public void InsertPanel(int pageIndex, EditorPanel panel, int? at = null) => Change(() =>
    {
        var panels = Pages[pageIndex].Panels;
        panels.Insert(Math.Clamp(at ?? panels.Count, 0, panels.Count), panel);
        Pages[pageIndex].PanelsReviewed = true;
    });

    public void RemovePanel(int pageIndex, int panelIndex) => Change(() =>
    {
        Pages[pageIndex].Panels.RemoveAt(panelIndex);
        Pages[pageIndex].PanelsReviewed = true;
    });

    public void ReplacePanel(int pageIndex, int panelIndex, EditorPanel panel) => Change(() =>
    {
        Pages[pageIndex].Panels[panelIndex] = panel;
        Pages[pageIndex].PanelsReviewed = true;
    });

    /// <summary>
    /// Moves a panel to another position in the reading order
    /// </summary>
    public void MovePanel(int pageIndex, int from, int to)
    {
        var panels = Pages[pageIndex].Panels;
        if (from == to || from < 0 || from >= panels.Count)
        {
            return;
        }

        Change(() =>
        {
            var panel = panels[from];
            panels.RemoveAt(from);
            panels.Insert(Math.Clamp(to, 0, panels.Count), panel);
            Pages[pageIndex].PanelsReviewed = true;
        });
    }

    /// <summary>
    /// Sets all panels of a page at once, e.g. a new reading order or the detection result
    /// </summary>
    public void SetPanels(int pageIndex, IEnumerable<EditorPanel> panels, bool reviewed) => Change(() =>
    {
        Pages[pageIndex].Panels = panels.ToList();
        Pages[pageIndex].PanelsReviewed = reviewed;
    });

    /// <summary>
    /// Splits a panel in two at a vertical (or horizontal) line through it, the halves follow each other
    /// </summary>
    public void SplitPanel(int pageIndex, int panelIndex, double at, bool vertical) => Change(() =>
    {
        var page = Pages[pageIndex];
        var panel = page.Panels[panelIndex];
        var first = vertical
            ? new NormalizedRect(0, 0, Math.Clamp(at, 0, 1), 1)
            : new NormalizedRect(0, 0, 1, Math.Clamp(at, 0, 1));
        var second = vertical
            ? new NormalizedRect(first.Right, 0, 1 - first.Width, 1)
            : new NormalizedRect(0, first.Bottom, 1, 1 - first.Height);
        var box = new NormalizedRect(panel.X, panel.Y, panel.Width, panel.Height);
        var halves = new[] { box.Compose(first), box.Compose(second) }
            .Where(rect => rect.Width >= EditorGeometry.MinimumPanelSize && rect.Height >= EditorGeometry.MinimumPanelSize)
            .Select(rect => EditorPanel.FromRect(rect.X, rect.Y, rect.Width, rect.Height))
            .ToList();
        if (Project.RightToLeft && vertical)
        {
            halves.Reverse();
        }

        page.Panels.RemoveAt(panelIndex);
        page.Panels.InsertRange(panelIndex, halves);
        page.PanelsReviewed = true;
    });

    /// <summary>
    /// Merges two panels into one rectangle covering both, at the position of the first in the reading order
    /// </summary>
    public void MergePanels(int pageIndex, int first, int second)
    {
        if (first == second)
        {
            return;
        }

        Change(() =>
        {
            var panels = Pages[pageIndex].Panels;
            var a = panels[first];
            var b = panels[second];
            var box = EditorGeometry.BoundingBox([.. a.Outline, .. b.Outline]);
            int keep = Math.Min(first, second);
            panels[keep] = EditorPanel.FromRect(box.X, box.Y, box.Width, box.Height);
            panels.RemoveAt(Math.Max(first, second));
            Pages[pageIndex].PanelsReviewed = true;
        });
    }

    public void SetReviewed(int pageIndex, bool reviewed) => Change(() => Pages[pageIndex].PanelsReviewed = reviewed);

    /// <summary>
    /// Sorts the panels row by row: the top most panel and everything overlapping its vertical center is a row, read
    /// left to right (right to left for manga). Same rule as the bench label editor.
    /// </summary>
    public static List<EditorPanel> SortRows(IEnumerable<EditorPanel> panels, bool rightToLeft)
    {
        var remaining = panels.OrderBy(panel => panel.Y).ToList();
        var result = new List<EditorPanel>();
        while (remaining.Count > 0)
        {
            var top = remaining[0];
            double center = top.Y + top.Height / 2;
            var row = remaining.Where(panel => panel.Y < center && panel.Y + panel.Height > center).ToList();
            if (row.Count == 0)
            {
                row = [top];
            }

            row = rightToLeft ? row.OrderByDescending(panel => panel.X + panel.Width).ToList() : row.OrderBy(panel => panel.X).ToList();
            foreach (var panel in row)
            {
                result.Add(panel);
                remaining.Remove(panel);
            }
        }

        return result;
    }

    #endregion
}
