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

using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using StripWolf.Core.ViewModels;

namespace StripWolf.Core.Controls;

/// <summary>
/// The quick panel fix of the reader: the page with its panel boxes in reading order. Tap a box to select it, drag it to move it,
/// drag a corner of the selected box to resize it, drag on the page outside the boxes to draw a new one. Made for fingers: big corner
/// handles, no keyboard needed (the comic editor's <see cref="EditorCanvas"/> is the full tool with outlines).
/// </summary>
public sealed class PanelFixCanvas : Control
{
    public static readonly StyledProperty<Bitmap?> SourceProperty = AvaloniaProperty.Register<PanelFixCanvas, Bitmap?>(nameof(Source));

    public static readonly StyledProperty<PanelFixEditor?> EditorProperty = AvaloniaProperty.Register<PanelFixCanvas, PanelFixEditor?>(nameof(Editor));

    private static readonly Color[] PanelColours =
    [
        Color.FromRgb(0x29, 0x79, 0xFF), Color.FromRgb(0xFF, 0x6D, 0x00), Color.FromRgb(0x00, 0xC8, 0x53),
        Color.FromRgb(0xD5, 0x00, 0xF9), Color.FromRgb(0xFF, 0xD6, 0x00), Color.FromRgb(0x00, 0xB8, 0xD4)
    ];

    private static readonly IBrush Background = new SolidColorBrush(Color.FromRgb(0x10, 0x10, 0x10));
    private static readonly Typeface NumberTypeface = new(FontFamily.Default, FontStyle.Normal, FontWeight.Bold);

    /// <summary>How far from a corner (in screen pixels) a press grabs it: a finger is not a mouse</summary>
    private const double HandleReach = 28;

    /// <summary>A press that moves less than this (screen pixels) is a tap</summary>
    private const double TapDistance = 8;

    private enum DragMode { None, Draw, Move, Corner }

    private DragMode _drag;
    private Point _dragStart;
    private PanelFixBox? _dragOriginal;
    private PanelFixBox? _drawn;
    private int _dragIndex = -1;
    private int _corner;
    private bool _moved;

    static PanelFixCanvas()
    {
        AffectsRender<PanelFixCanvas>(SourceProperty, EditorProperty);
    }

    public PanelFixCanvas()
    {
        ClipToBounds = true;
    }

    public Bitmap? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public PanelFixEditor? Editor
    {
        get => GetValue(EditorProperty);
        set => SetValue(EditorProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == EditorProperty)
        {
            if (change.OldValue is PanelFixEditor old)
            {
                old.Changed -= OnEditorChanged;
                old.PropertyChanged -= OnEditorPropertyChanged;
            }

            if (change.NewValue is PanelFixEditor editor)
            {
                editor.Changed += OnEditorChanged;
                editor.PropertyChanged += OnEditorPropertyChanged;
            }

            _drag = DragMode.None;
            _drawn = null;
        }
    }

    private void OnEditorChanged(object? sender, EventArgs e) => InvalidateVisual();

    private void OnEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PanelFixEditor.SelectedIndex))
        {
            InvalidateVisual();
        }
    }

    #region Coordinates

    /// <summary>The rectangle the page is drawn in (fitted, centered)</summary>
    private Rect ImageRect()
    {
        if (Source is not { } image || Bounds.Width < 1 || Bounds.Height < 1 || image.Size.Width < 1 || image.Size.Height < 1)
        {
            return default;
        }

        const double padding = 12;
        double availableWidth = Math.Max(1, Bounds.Width - 2 * padding), availableHeight = Math.Max(1, Bounds.Height - 2 * padding);
        double scale = Math.Min(availableWidth / image.Size.Width, availableHeight / image.Size.Height);
        double width = image.Size.Width * scale, height = image.Size.Height * scale;
        return new Rect((Bounds.Width - width) / 2, (Bounds.Height - height) / 2, width, height);
    }

    private static Rect ToScreen(Rect page, PanelFixBox box) =>
        new(page.X + box.X * page.Width, page.Y + box.Y * page.Height, box.Width * page.Width, box.Height * page.Height);

    private static Point ToNormalized(Rect page, Point point) =>
        new(Math.Clamp((point.X - page.X) / page.Width, 0, 1), Math.Clamp((point.Y - page.Y) / page.Height, 0, 1));

    private static Point[] Corners(Rect rect) => [rect.TopLeft, rect.TopRight, rect.BottomRight, rect.BottomLeft];

    #endregion

    #region Rendering

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Background, new Rect(Bounds.Size));
        if (Source is not { } image || Editor is not { } editor)
        {
            return;
        }

        var page = ImageRect();
        context.DrawImage(image, new Rect(image.Size), page);
        for (int i = 0; i < editor.Boxes.Count; i++)
        {
            RenderBox(context, page, editor.Boxes[i], i, i == editor.SelectedIndex);
        }

        if (_drawn is not null)
        {
            RenderBox(context, page, _drawn, editor.Boxes.Count, true);
        }
    }

    private static void RenderBox(DrawingContext context, Rect page, PanelFixBox box, int index, bool selected)
    {
        var colour = PanelColours[index % PanelColours.Length];
        var rect = ToScreen(page, box);
        context.DrawRectangle(new SolidColorBrush(colour, selected ? 0.25 : 0.12), new Pen(new SolidColorBrush(colour), selected ? 4 : 2), rect);

        // The reading order number in the top left corner
        var text = new FormattedText((index + 1).ToString(CultureInfo.CurrentCulture), CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, NumberTypeface, 20, Brushes.White);
        var badge = new Rect(rect.TopLeft + new Point(6, 6), new Size(Math.Max(30, text.Width + 14), 30));
        context.FillRectangle(new SolidColorBrush(colour), badge, 15);
        context.DrawText(text, new Point(badge.X + (badge.Width - text.Width) / 2, badge.Y + (badge.Height - text.Height) / 2));

        if (selected)
        {
            var fill = new SolidColorBrush(colour);
            var pen = new Pen(Brushes.White, 2);
            foreach (var corner in Corners(rect))
            {
                context.DrawEllipse(fill, pen, corner, 11, 11);
            }
        }
    }

    #endregion

    #region Pointer

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Editor is not { } editor || Source is null)
        {
            return;
        }

        var page = ImageRect();
        var position = e.GetPosition(this);
        _dragStart = position;
        _moved = false;
        _drawn = null;

        // A corner of the selected box first: they reach a little outside the box
        if (editor.HasSelection)
        {
            var corners = Corners(ToScreen(page, editor.Boxes[editor.SelectedIndex]));
            for (int i = 0; i < corners.Length; i++)
            {
                if (Point.Distance(corners[i], position) <= HandleReach)
                {
                    StartDrag(e, DragMode.Corner, editor.SelectedIndex, editor.Boxes[editor.SelectedIndex]);
                    _corner = i;
                    return;
                }
            }
        }

        var normalized = ToNormalized(page, position);
        int hit = editor.HitTest(normalized.X, normalized.Y);
        if (hit >= 0)
        {
            editor.SelectedIndex = hit;
            StartDrag(e, DragMode.Move, hit, editor.Boxes[hit]);
            return;
        }

        StartDrag(e, DragMode.Draw, -1, null);
    }

    private void StartDrag(PointerPressedEventArgs e, DragMode mode, int index, PanelFixBox? original)
    {
        _drag = mode;
        _dragIndex = index;
        _dragOriginal = original?.Clone();
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_drag == DragMode.None || Editor is not { } editor)
        {
            return;
        }

        var position = e.GetPosition(this);
        if (!_moved && Point.Distance(position, _dragStart) < TapDistance)
        {
            return;
        }

        _moved = true;
        var page = ImageRect();
        var start = ToNormalized(page, _dragStart);
        var now = ToNormalized(page, position);
        switch (_drag)
        {
            case DragMode.Draw:
                _drawn = new PanelFixBox
                {
                    X = Math.Min(start.X, now.X), Y = Math.Min(start.Y, now.Y),
                    Width = Math.Abs(now.X - start.X), Height = Math.Abs(now.Y - start.Y)
                };
                InvalidateVisual();
                break;
            case DragMode.Move when _dragOriginal is not null:
                editor.Update(_dragIndex, new PanelFixBox
                {
                    X = _dragOriginal.X + now.X - start.X, Y = _dragOriginal.Y + now.Y - start.Y,
                    Width = _dragOriginal.Width, Height = _dragOriginal.Height
                });
                break;
            case DragMode.Corner when _dragOriginal is not null:
                editor.Update(_dragIndex, Resize(_dragOriginal, _corner, now));
                break;
        }

        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_drag == DragMode.None || Editor is not { } editor)
        {
            return;
        }

        if (_drag == DragMode.Draw)
        {
            if (_moved && _drawn is { Width: >= PanelFixEditor.MinimumSize, Height: >= PanelFixEditor.MinimumSize } drawn)
            {
                editor.Add(drawn.X, drawn.Y, drawn.Width, drawn.Height);
            }
            else if (!_moved)
            {
                // A tap beside the boxes deselects
                editor.SelectedIndex = -1;
            }
        }

        _drag = DragMode.None;
        _drawn = null;
        _dragIndex = -1;
        e.Pointer.Capture(null);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _drag = DragMode.None;
        _drawn = null;
        InvalidateVisual();
    }

    /// <summary>The box with one corner (0 top left, clockwise) moved to a point, the opposite corner kept</summary>
    internal static PanelFixBox Resize(PanelFixBox original, int corner, Point to)
    {
        double left = original.X, top = original.Y, right = original.X + original.Width, bottom = original.Y + original.Height;
        switch (corner)
        {
            case 0: left = to.X; top = to.Y; break;
            case 1: right = to.X; top = to.Y; break;
            case 2: right = to.X; bottom = to.Y; break;
            default: left = to.X; bottom = to.Y; break;
        }

        return new PanelFixBox
        {
            X = Math.Min(left, right), Y = Math.Min(top, bottom),
            Width = Math.Abs(right - left), Height = Math.Abs(bottom - top)
        };
    }

    #endregion
}
