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

using CommunityToolkit.Mvvm.ComponentModel;
using StripWolf.Formats.Panels;

namespace StripWolf.Core.ViewModels;

/// <summary>One panel box while it is being fixed, normalized to 0..1 of the page</summary>
public sealed class PanelFixBox
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }

    public PanelFixBox Clone() => new() { X = X, Y = Y, Width = Width, Height = Height };
}

/// <summary>
/// The quick panel fix of one page in the reader: boxes in reading order that can be moved, resized, added, removed and reordered.
/// Only boxes: a panel with an outline (an ACBF polygon) becomes its bounding box here; the comic editor keeps outlines.
/// </summary>
public sealed partial class PanelFixEditor : ObservableObject
{
    /// <summary>The smallest box a drag makes or leaves, as a part of the page (smaller than this is a tap)</summary>
    public const double MinimumSize = 0.02;

    private readonly List<PanelFixBox> _boxes;

    public PanelFixEditor(int pageIndex, IEnumerable<PanelFixBox> boxes)
    {
        PageIndex = pageIndex;
        _boxes = boxes.Select(box => box.Clone()).ToList();
        _selectedIndex = _boxes.Count > 0 ? 0 : -1;
    }

    public int PageIndex { get; }

    /// <summary>The boxes in reading order</summary>
    public IReadOnlyList<PanelFixBox> Boxes => _boxes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(CanMoveEarlier))]
    [NotifyPropertyChangedFor(nameof(CanMoveLater))]
    private int _selectedIndex;

    [ObservableProperty]
    private bool _isChanged;

    public bool HasSelection => SelectedIndex >= 0 && SelectedIndex < _boxes.Count;

    public bool CanMoveEarlier => HasSelection && SelectedIndex > 0;

    public bool CanMoveLater => HasSelection && SelectedIndex < _boxes.Count - 1;

    public string CountDisplay => _boxes.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>Raised when a box changed, was added, removed or reordered (the canvas redraws)</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Sets the page's own boxes, found after the editor opened. Not a change by the user, and nothing happens once there is one.
    /// </summary>
    public void Load(IEnumerable<PanelFixBox> boxes)
    {
        if (IsChanged)
        {
            return;
        }

        _boxes.Clear();
        _boxes.AddRange(boxes.Select(box => box.Clone()));
        SelectedIndex = _boxes.Count > 0 ? 0 : -1;
        RaiseChanged();
    }

    /// <summary>Adds a box (at the end of the reading order) and selects it</summary>
    public void Add(double x, double y, double width, double height)
    {
        var box = Normalize(new PanelFixBox { X = x, Y = y, Width = width, Height = height });
        _boxes.Add(box);
        SelectedIndex = _boxes.Count - 1;
        OnChanged();
    }

    /// <summary>Adds a box in the middle of the page, for a page where dragging is awkward</summary>
    public void AddCentered() => Add(0.25, 0.25, 0.5, 0.5);

    public void RemoveSelected()
    {
        if (!HasSelection)
        {
            return;
        }

        _boxes.RemoveAt(SelectedIndex);
        SelectedIndex = Math.Min(SelectedIndex, _boxes.Count - 1);
        OnChanged();
    }

    /// <summary>No panels: the page is shown whole (a text page or a splash)</summary>
    public void Clear()
    {
        _boxes.Clear();
        SelectedIndex = -1;
        OnChanged();
    }

    public void MoveSelected(int offset)
    {
        int target = SelectedIndex + offset;
        if (!HasSelection || target < 0 || target >= _boxes.Count)
        {
            return;
        }

        (_boxes[SelectedIndex], _boxes[target]) = (_boxes[target], _boxes[SelectedIndex]);
        SelectedIndex = target;
        OnChanged();
    }

    /// <summary>Replaces a box during a drag (move or resize); kept within the page and at least <see cref="MinimumSize"/></summary>
    public void Update(int index, PanelFixBox box)
    {
        if (index < 0 || index >= _boxes.Count)
        {
            return;
        }

        _boxes[index] = Normalize(box);
        OnChanged();
    }

    /// <summary>The boxes as panels to store</summary>
    public IReadOnlyList<Panel> ToPanels() => _boxes.Select(box => new Panel(box.X, box.Y, box.Width, box.Height)).ToList();

    /// <summary>The topmost box at a point of the page (the selected one first, then the last drawn), -1 for none</summary>
    public int HitTest(double x, double y)
    {
        static bool Contains(PanelFixBox box, double x, double y) =>
            x >= box.X && x <= box.X + box.Width && y >= box.Y && y <= box.Y + box.Height;

        if (HasSelection && Contains(_boxes[SelectedIndex], x, y))
        {
            return SelectedIndex;
        }

        for (int i = _boxes.Count - 1; i >= 0; i--)
        {
            if (Contains(_boxes[i], x, y))
            {
                return i;
            }
        }

        return -1;
    }

    internal static PanelFixBox Normalize(PanelFixBox box)
    {
        double width = Math.Clamp(box.Width, MinimumSize, 1), height = Math.Clamp(box.Height, MinimumSize, 1);
        return new PanelFixBox
        {
            X = Math.Clamp(box.X, 0, 1 - width),
            Y = Math.Clamp(box.Y, 0, 1 - height),
            Width = width,
            Height = height
        };
    }

    private void OnChanged()
    {
        IsChanged = true;
        RaiseChanged();
    }

    private void RaiseChanged()
    {
        OnPropertyChanged(nameof(CanMoveEarlier));
        OnPropertyChanged(nameof(CanMoveLater));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CountDisplay));
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
