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
using StripWolf.Core.Editing;
using StripWolf.Core.ViewModels;

namespace StripWolf.Core.Controls;

/// <summary>
/// The page canvas of the comic editor: shows the page with its panels in reading order and lets them be drawn,
/// moved and resized (rectangles and polygons), and shows the crop rectangle in the crop tool.
/// Works with mouse, pen and touch; the wheel zooms at the pointer, the right or middle button pans.
/// The DataContext is the <see cref="EditorViewModel"/>.
/// </summary>
public sealed class EditorCanvas : Control
{
    private static readonly Color[] PanelColours =
    [
        Color.FromRgb(0x29, 0x79, 0xFF), Color.FromRgb(0xFF, 0x6D, 0x00), Color.FromRgb(0x00, 0xC8, 0x53),
        Color.FromRgb(0xD5, 0x00, 0xF9), Color.FromRgb(0xFF, 0xD6, 0x00), Color.FromRgb(0x00, 0xB8, 0xD4)
    ];

    private static readonly IBrush Background = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20));
    private static readonly IBrush Dim = new SolidColorBrush(Color.FromArgb(0xA0, 0, 0, 0));
    private static readonly IBrush HandleFill = Brushes.White;
    private static readonly Typeface NumberTypeface = new(FontFamily.Default, FontStyle.Normal, FontWeight.Bold);

    private enum DragMode { None, Draw, Move, Corner, Vertex, Pan }

    private EditorViewModel? _viewModel;
    private double _zoom = 1;
    private Vector _pan;
    private DragMode _drag;
    private Point _dragStart;
    private Point _dragStartNormalized;
    private EditorPanel? _dragOriginal;
    private EditorPanel? _dragPanel;
    private NormalizedRect? _dragCropOriginal;
    private int _dragHandle;
    private int _dragPanelIndex = -1;
    private Vector _panStart;
    private readonly List<PanelPoint> _polygon = [];
    private Point? _hover;

    private readonly HashSet<IPointer> _touches = [];
    private double _pinchStartZoom = 1;
    private bool _isPinching;

    public EditorCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        // Two fingers zoom (tablets)
        GestureRecognizers.Add(new PinchGestureRecognizer());
        AddHandler(PinchEvent, OnPinch);
        AddHandler(PinchEndedEvent, OnPinchEnded);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.CanvasChanged -= OnCanvasChanged;
        }

        _viewModel = DataContext as EditorViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.CanvasChanged += OnCanvasChanged;
        }

        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.CanvasChanged -= OnCanvasChanged;
            _viewModel = null;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_viewModel is null && DataContext is EditorViewModel viewModel)
        {
            _viewModel = viewModel;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.CanvasChanged += OnCanvasChanged;
        }
    }

    private void OnCanvasChanged(object? sender, EventArgs e) => InvalidateVisual();

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(EditorViewModel.SelectedPageIndex):
                _zoom = 1;
                _pan = default;
                _polygon.Clear();
                InvalidateVisual();
                break;
            case nameof(EditorViewModel.Tool):
                _polygon.Clear();
                InvalidateVisual();
                break;
            case nameof(EditorViewModel.PageImage):
            case nameof(EditorViewModel.CropRect):
            case nameof(EditorViewModel.SelectedPanelIndex):
                InvalidateVisual();
                break;
        }
    }

    /// <summary>
    /// Resets zoom and pan
    /// </summary>
    public void ResetZoom()
    {
        _zoom = 1;
        _pan = default;
        InvalidateVisual();
    }

    /// <summary>
    /// Closes the polygon being drawn (Enter), returns false when there is none
    /// </summary>
    public bool FinishPolygon()
    {
        if (_viewModel is null || _polygon.Count < 3)
        {
            return false;
        }

        _viewModel.AddPanel(EditorPanel.FromPolygon(_polygon));
        _polygon.Clear();
        InvalidateVisual();
        return true;
    }

    /// <summary>
    /// Cancels the polygon being drawn (Escape), or removes its last point (Backspace)
    /// </summary>
    public bool CancelPolygon(bool lastPointOnly = false)
    {
        if (_polygon.Count == 0)
        {
            return false;
        }

        if (lastPointOnly)
        {
            _polygon.RemoveAt(_polygon.Count - 1);
        }
        else
        {
            _polygon.Clear();
        }

        InvalidateVisual();
        return true;
    }

    #region Coordinates

    /// <summary>
    /// The rectangle the page image is drawn in
    /// </summary>
    private Rect ImageRect()
    {
        var image = _viewModel?.PageImage;
        if (image is null || Bounds.Width < 1 || Bounds.Height < 1)
        {
            return default;
        }

        const double padding = 16;
        double availableWidth = Math.Max(1, Bounds.Width - 2 * padding), availableHeight = Math.Max(1, Bounds.Height - 2 * padding);
        double scale = Math.Min(availableWidth / image.Size.Width, availableHeight / image.Size.Height) * _zoom;
        double width = image.Size.Width * scale, height = image.Size.Height * scale;
        return new Rect((Bounds.Width - width) / 2 + _pan.X, (Bounds.Height - height) / 2 + _pan.Y, width, height);
    }

    private static Point ToScreen(Rect rect, double x, double y) => new(rect.X + x * rect.Width, rect.Y + y * rect.Height);

    private static Point ToScreen(Rect rect, PanelPoint point) => ToScreen(rect, point.X, point.Y);

    private static PanelPoint ToNormalized(Rect rect, Point point, bool clamp = true)
    {
        double x = (point.X - rect.X) / rect.Width, y = (point.Y - rect.Y) / rect.Height;
        return clamp ? new PanelPoint(Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1)) : new PanelPoint(x, y);
    }

    private static Rect ToScreen(Rect rect, NormalizedRect value) =>
        new(ToScreen(rect, value.X, value.Y), ToScreen(rect, value.Right, value.Bottom));

    #endregion

    #region Rendering

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Background, new Rect(Bounds.Size));
        if (_viewModel?.PageImage is not { } image)
        {
            return;
        }

        var rect = ImageRect();
        context.DrawImage(image, new Rect(image.Size), rect);

        if (_viewModel.Tool == EditorTool.Crop)
        {
            RenderCrop(context, rect);
            return;
        }

        var page = _viewModel.CurrentPage;
        if (page is null)
        {
            return;
        }

        var dashed = !page.PanelsReviewed;
        for (int i = 0; i < page.Panels.Count; i++)
        {
            var panel = i == _dragPanelIndex && _dragPanel is not null ? _dragPanel : page.Panels[i];
            RenderPanel(context, rect, panel, i, i == _viewModel.SelectedPanelIndex, dashed);
        }

        if (_drag == DragMode.Draw && _dragPanel is not null)
        {
            RenderPanel(context, rect, _dragPanel, page.Panels.Count, true, false);
        }

        RenderPolygonInProgress(context, rect);
    }

    private void RenderPanel(DrawingContext context, Rect rect, EditorPanel panel, int index, bool selected, bool dashed)
    {
        var colour = PanelColours[index % PanelColours.Length];
        var fill = new SolidColorBrush(colour, selected ? 0.22 : 0.12);
        var pen = new Pen(new SolidColorBrush(colour), selected ? 3 : 2, dashed ? new DashStyle([4, 3], 0) : null);
        var geometry = new StreamGeometry();
        using (var geometryContext = geometry.Open())
        {
            var outline = panel.Outline;
            geometryContext.BeginFigure(ToScreen(rect, outline[0]), true);
            foreach (var point in outline.Skip(1))
            {
                geometryContext.LineTo(ToScreen(rect, point));
            }

            geometryContext.EndFigure(true);
        }

        context.DrawGeometry(fill, pen, geometry);

        // Reading order number in the top left corner of the panel
        var text = new FormattedText((index + 1).ToString(CultureInfo.CurrentCulture), CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, NumberTypeface, 18, Brushes.White);
        var badgeOrigin = ToScreen(rect, panel.X, panel.Y) + new Point(6, 6);
        var badge = new Rect(badgeOrigin, new Size(Math.Max(26, text.Width + 12), 26));
        context.FillRectangle(new SolidColorBrush(colour), badge, 13);
        context.DrawText(text, new Point(badge.X + (badge.Width - text.Width) / 2, badge.Y + (badge.Height - text.Height) / 2));

        if (selected)
        {
            foreach (var handle in Handles(panel))
            {
                DrawHandle(context, ToScreen(rect, handle), colour);
            }
        }
    }

    private void RenderCrop(DrawingContext context, Rect rect)
    {
        var crop = _viewModel?.CropRect ?? NormalizedRect.Full;
        var cropRect = ToScreen(rect, crop);
        // Dim everything outside of the crop
        context.FillRectangle(Dim, new Rect(rect.X, rect.Y, rect.Width, Math.Max(0, cropRect.Y - rect.Y)));
        context.FillRectangle(Dim, new Rect(rect.X, cropRect.Bottom, rect.Width, Math.Max(0, rect.Bottom - cropRect.Bottom)));
        context.FillRectangle(Dim, new Rect(rect.X, cropRect.Y, Math.Max(0, cropRect.X - rect.X), cropRect.Height));
        context.FillRectangle(Dim, new Rect(cropRect.Right, cropRect.Y, Math.Max(0, rect.Right - cropRect.Right), cropRect.Height));
        context.DrawRectangle(new Pen(Brushes.White, 2, new DashStyle([5, 3], 0)), cropRect);
        foreach (var handle in RectangleHandles(crop.X, crop.Y, crop.Width, crop.Height))
        {
            DrawHandle(context, ToScreen(rect, handle), Colors.White);
        }
    }

    private void RenderPolygonInProgress(DrawingContext context, Rect rect)
    {
        if (_polygon.Count == 0)
        {
            return;
        }

        var pen = new Pen(Brushes.Yellow, 2);
        for (int i = 1; i < _polygon.Count; i++)
        {
            context.DrawLine(pen, ToScreen(rect, _polygon[i - 1]), ToScreen(rect, _polygon[i]));
        }

        if (_hover is { } hover)
        {
            context.DrawLine(new Pen(Brushes.Yellow, 1, new DashStyle([3, 3], 0)), ToScreen(rect, _polygon[^1]), hover);
        }

        foreach (var point in _polygon)
        {
            DrawHandle(context, ToScreen(rect, point), Colors.Yellow);
        }
    }

    private static void DrawHandle(DrawingContext context, Point center, Color colour)
    {
        context.DrawEllipse(HandleFill, new Pen(new SolidColorBrush(colour), 2), center, 6, 6);
    }

    /// <summary>
    /// The handles of a panel: the vertices of a polygon, the 4 corners of a rectangle
    /// </summary>
    private static IReadOnlyList<PanelPoint> Handles(EditorPanel panel) =>
        panel.IsPolygon ? panel.Polygon! : RectangleHandles(panel.X, panel.Y, panel.Width, panel.Height);

    private static IReadOnlyList<PanelPoint> RectangleHandles(double x, double y, double width, double height) =>
        [new(x, y), new(x + width, y), new(x + width, y + height), new(x, y + height)];

    #endregion

    #region Input

    private static double Tolerance(PointerEventArgs e) => e.Pointer.Type == PointerType.Mouse ? 10 : 20;

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var rect = ImageRect();
        if (rect.Width <= 0)
        {
            return;
        }

        // Like image editors: Ctrl+wheel zooms (touchpad pinch arrives as that too), the wheel pans a zoomed page and
        // turns the page otherwise (like the reader)
        bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (!control)
        {
            if (_zoom > 1.0001)
            {
                bool sideways = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
                double dx = sideways ? e.Delta.Y : e.Delta.X, dy = sideways ? 0 : e.Delta.Y;
                _pan += new Vector(dx * 60, dy * 60);
                InvalidateVisual();
            }
            else if (_viewModel is { } viewModel && _drag == DragMode.None)
            {
                TurnPageByWheel(viewModel, e.Delta.Y);
            }

            e.Handled = true;
            return;
        }

        // Zoom at the pointer: the point under it stays in place
        var position = e.GetPosition(this);
        var before = ToNormalized(rect, position, clamp: false);
        _zoom = Math.Clamp(_zoom * (e.Delta.Y > 0 ? 1.2 : 1 / 1.2), 1, 12);
        if (_zoom <= 1.0001)
        {
            _pan = default;
        }
        else
        {
            var after = ImageRect();
            var moved = ToScreen(after, before.X, before.Y);
            _pan += position - moved;
        }

        InvalidateVisual();
        e.Handled = true;
    }

    private double _wheelAccumulated;
    private DateTime _lastWheelTurn;

    /// <summary>
    /// One page per wheel notch; a touchpad sends many small steps, those are added up and turn at most 4 pages a second
    /// </summary>
    private void TurnPageByWheel(EditorViewModel viewModel, double delta)
    {
        _wheelAccumulated += delta;
        if (Math.Abs(_wheelAccumulated) < 1)
        {
            return;
        }

        var now = DateTime.UtcNow;
        bool next = _wheelAccumulated < 0;
        _wheelAccumulated = 0;
        if (now - _lastWheelTurn < TimeSpan.FromMilliseconds(250))
        {
            return;
        }

        _lastWheelTurn = now;
        (next ? viewModel.NextPageCommand : viewModel.PreviousPageCommand).Execute(null);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (_viewModel is not { PageImage: not null } viewModel)
        {
            return;
        }

        var properties = e.GetCurrentPoint(this).Properties;
        var position = e.GetPosition(this);
        if (e.Pointer.Type == PointerType.Touch)
        {
            _touches.Add(e.Pointer);
            if (_touches.Count > 1)
            {
                // A second finger: a pinch, not a drag
                CancelDrag();
                return;
            }
        }

        if (properties.IsEraser && viewModel.Tool == EditorTool.Panels)
        {
            // The eraser end of a pen removes the panel it touches
            EraseAt(viewModel, ToNormalized(ImageRect(), position));
            e.Handled = true;
            return;
        }

        if (properties.IsRightButtonPressed || properties.IsMiddleButtonPressed || properties.IsBarrelButtonPressed)
        {
            _drag = DragMode.Pan;
            Cursor = MoveCursor;
            _dragStart = position;
            _panStart = _pan;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        var rect = ImageRect();
        var point = ToNormalized(rect, position);
        double tolerance = Tolerance(e);
        _dragStart = position;
        _dragStartNormalized = new Point(point.X, point.Y);

        switch (viewModel.Tool)
        {
            case EditorTool.Polygon:
                if (_polygon.Count >= 3 && (Distance(ToScreen(rect, _polygon[0]), position) <= tolerance || e.ClickCount >= 2))
                {
                    FinishPolygon();
                }
                else
                {
                    _polygon.Add(point);
                }

                InvalidateVisual();
                e.Handled = true;
                return;

            case EditorTool.Crop:
                _dragCropOriginal = viewModel.CropRect ?? NormalizedRect.Full;
                var cropHandles = RectangleHandles(_dragCropOriginal.X, _dragCropOriginal.Y, _dragCropOriginal.Width, _dragCropOriginal.Height);
                _dragHandle = IndexOfHandle(rect, cropHandles, position, tolerance);
                _drag = _dragHandle >= 0
                    ? DragMode.Corner
                    : ToScreen(rect, _dragCropOriginal).Contains(position) ? DragMode.Move : DragMode.Draw;
                break;

            default:
                StartPanelDrag(viewModel, rect, point, position, tolerance, e);
                break;
        }

        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private void StartPanelDrag(EditorViewModel viewModel, Rect rect, PanelPoint point, Point position, double tolerance, PointerPressedEventArgs e)
    {
        var page = viewModel.CurrentPage;
        if (page is null)
        {
            return;
        }

        // A handle of the selected panel
        int selected = viewModel.SelectedPanelIndex;
        if (selected >= 0 && selected < page.Panels.Count)
        {
            var panel = page.Panels[selected];
            _dragHandle = IndexOfHandle(rect, Handles(panel), position, tolerance);
            if (_dragHandle >= 0)
            {
                if (panel.IsPolygon && e.KeyModifiers.HasFlag(KeyModifiers.Alt) && panel.Polygon!.Count > 3)
                {
                    // Alt+click removes a vertex
                    var changed = panel.Clone();
                    changed.Polygon!.RemoveAt(_dragHandle);
                    changed.UpdateBoundsFromPolygon();
                    viewModel.UpdatePanel(selected, changed);
                    _drag = DragMode.None;
                    return;
                }

                Begin(panel.IsPolygon ? DragMode.Vertex : DragMode.Corner, selected, panel);
                return;
            }

            if (e.ClickCount >= 2 && InsertVertex(viewModel, rect, selected, panel, position, tolerance))
            {
                return;
            }
        }

        // The smallest panel under the pointer (the selected one first)
        int hit = -1;
        if (selected >= 0 && selected < page.Panels.Count && Contains(page.Panels[selected], point))
        {
            hit = selected;
        }
        else
        {
            double area = double.MaxValue;
            for (int i = 0; i < page.Panels.Count; i++)
            {
                if (Contains(page.Panels[i], point) && page.Panels[i].Width * page.Panels[i].Height < area)
                {
                    hit = i;
                    area = page.Panels[i].Width * page.Panels[i].Height;
                }
            }
        }

        if (hit >= 0 && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            viewModel.SelectedPanelIndex = hit;
            Begin(DragMode.Move, hit, page.Panels[hit]);
            return;
        }

        // Shift+drag always draws, also on top of a panel (e.g. an inset)
        _drag = DragMode.Draw;
        _dragPanel = EditorPanel.FromRect(point.X, point.Y, 0, 0);
        _dragPanelIndex = -1;
    }

    private void Begin(DragMode mode, int index, EditorPanel panel)
    {
        _drag = mode;
        _dragPanelIndex = index;
        _dragOriginal = panel.Clone();
        _dragPanel = panel.Clone();
    }

    /// <summary>
    /// Double click on an edge of the selected panel adds a corner there; a rectangle becomes a polygon
    /// </summary>
    private static bool InsertVertex(EditorViewModel viewModel, Rect rect, int index, EditorPanel panel, Point position, double tolerance)
    {
        var points = Handles(panel);
        for (int i = 0; i < points.Count; i++)
        {
            var a = ToScreen(rect, points[i]);
            var b = ToScreen(rect, points[(i + 1) % points.Count]);
            if (DistanceToSegment(position, a, b) <= tolerance)
            {
                var changed = panel.Clone();
                changed.Polygon ??= [.. points];
                changed.Polygon.Insert(i + 1, ToNormalized(rect, position));
                changed.UpdateBoundsFromPolygon();
                viewModel.UpdatePanel(index, changed);
                return true;
            }
        }

        return false;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var position = e.GetPosition(this);
        if (_viewModel is not { } viewModel)
        {
            return;
        }

        if (_isPinching || _touches.Count > 1)
        {
            return;
        }

        if (_drag == DragMode.Pan)
        {
            _pan = _panStart + (position - _dragStart);
            InvalidateVisual();
            return;
        }

        var rect = ImageRect();
        if (rect.Width <= 0)
        {
            return;
        }

        if (viewModel.Tool == EditorTool.Polygon)
        {
            _hover = position;
            if (_polygon.Count > 0)
            {
                InvalidateVisual();
            }

            return;
        }

        if (_drag == DragMode.None)
        {
            if (e.Pointer.Type != PointerType.Touch)
            {
                UpdateHoverCursor(viewModel, rect, position, Tolerance(e), e.KeyModifiers);
            }

            return;
        }

        var point = ToNormalized(rect, position);
        var start = new PanelPoint(_dragStartNormalized.X, _dragStartNormalized.Y);
        double dx = point.X - start.X, dy = point.Y - start.Y;

        if (viewModel.Tool == EditorTool.Crop && _dragCropOriginal is { } crop)
        {
            viewModel.UpdateCrop(_drag switch
            {
                DragMode.Draw => FromCorners(start, point),
                DragMode.Move => MoveInside(crop, dx, dy),
                _ => DragCorner(crop, _dragHandle, point)
            });
            return;
        }

        switch (_drag)
        {
            case DragMode.Draw:
                var box = FromCorners(start, point);
                _dragPanel = EditorPanel.FromRect(box.X, box.Y, box.Width, box.Height);
                break;
            case DragMode.Move when _dragOriginal is not null:
                // Kept inside the page
                double moveX = Math.Clamp(dx, -_dragOriginal.X, 1 - _dragOriginal.X - _dragOriginal.Width);
                double moveY = Math.Clamp(dy, -_dragOriginal.Y, 1 - _dragOriginal.Y - _dragOriginal.Height);
                _dragPanel = EditorGeometry.Transform(_dragOriginal, p => new PanelPoint(p.X + moveX, p.Y + moveY));
                break;
            case DragMode.Corner when _dragOriginal is not null:
                var resized = DragCorner(new NormalizedRect(_dragOriginal.X, _dragOriginal.Y, _dragOriginal.Width, _dragOriginal.Height), _dragHandle, point);
                _dragPanel = EditorPanel.FromRect(resized.X, resized.Y, resized.Width, resized.Height);
                break;
            case DragMode.Vertex when _dragOriginal is not null:
                var moved = _dragOriginal.Clone();
                moved.Polygon![_dragHandle] = point;
                moved.UpdateBoundsFromPolygon();
                _dragPanel = moved;
                break;
        }

        InvalidateVisual();
    }

    private void CancelDrag()
    {
        _drag = DragMode.None;
        _dragPanel = null;
        _dragOriginal = null;
        _dragPanelIndex = -1;
        _dragCropOriginal = null;
        InvalidateVisual();
    }

    private static void EraseAt(EditorViewModel viewModel, PanelPoint point)
    {
        var page = viewModel.CurrentPage;
        if (page is null)
        {
            return;
        }

        for (int i = page.Panels.Count - 1; i >= 0; i--)
        {
            if (Contains(page.Panels[i], point))
            {
                viewModel.SelectedPanelIndex = i;
                viewModel.DeletePanelCommand.Execute(null);
                return;
            }
        }
    }

    private void OnPinch(object? sender, PinchEventArgs e)
    {
        if (!_isPinching)
        {
            _isPinching = true;
            _pinchStartZoom = _zoom;
            CancelDrag();
        }

        _zoom = Math.Clamp(_pinchStartZoom * e.Scale, 1, 12);
        if (_zoom <= 1.0001)
        {
            _pan = default;
        }

        InvalidateVisual();
        e.Handled = true;
    }

    private void OnPinchEnded(object? sender, PinchEndedEventArgs e) => _isPinching = false;

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _touches.Remove(e.Pointer);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        bool wasMultiTouch = _touches.Count > 1 || _isPinching;
        _touches.Remove(e.Pointer);
        e.Pointer.Capture(null);
        if (wasMultiTouch)
        {
            CancelDrag();
            return;
        }

        var viewModel = _viewModel;
        var mode = _drag;
        var panel = _dragPanel;
        var index = _dragPanelIndex;
        bool moved = Distance(e.GetPosition(this), _dragStart) > 3;
        _drag = DragMode.None;
        _dragPanel = null;
        _dragOriginal = null;
        _dragPanelIndex = -1;
        _dragCropOriginal = null;

        if (viewModel is null || viewModel.Tool == EditorTool.Crop || mode is DragMode.None or DragMode.Pan)
        {
            InvalidateVisual();
            return;
        }

        if (mode == DragMode.Draw)
        {
            if (moved && panel is not null)
            {
                viewModel.AddPanel(panel);
            }
            else
            {
                // A click on an empty spot deselects
                viewModel.SelectedPanelIndex = -1;
            }
        }
        else if (moved && panel is not null && index >= 0)
        {
            viewModel.UpdatePanel(index, panel);
        }

        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = null;
        if (_drag == DragMode.None)
        {
            Cursor = null;
        }

        if (_polygon.Count > 0)
        {
            InvalidateVisual();
        }
    }

    #endregion

    #region Geometry helpers

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static double DistanceToSegment(Point p, Point a, Point b)
    {
        double length = (b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y);
        if (length <= 0)
        {
            return Distance(p, a);
        }

        double t = Math.Clamp(((p.X - a.X) * (b.X - a.X) + (p.Y - a.Y) * (b.Y - a.Y)) / length, 0, 1);
        return Distance(p, new Point(a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y)));
    }

    #region Cursors

    private static readonly Cursor MoveCursor = new(StandardCursorType.SizeAll);
    private static readonly Cursor DrawCursor = new(StandardCursorType.Cross);
    private static readonly Cursor VertexCursor = new(StandardCursorType.Hand);
    private static readonly Cursor TopLeftCursor = new(StandardCursorType.TopLeftCorner);
    private static readonly Cursor TopRightCursor = new(StandardCursorType.TopRightCorner);
    private static readonly Cursor BottomRightCursor = new(StandardCursorType.BottomRightCorner);
    private static readonly Cursor BottomLeftCursor = new(StandardCursorType.BottomLeftCorner);

    private static Cursor CornerCursor(int corner) => corner switch
    {
        0 => TopLeftCursor,
        1 => TopRightCursor,
        2 => BottomRightCursor,
        _ => BottomLeftCursor
    };

    /// <summary>
    /// Shows what a press would do: resize arrows on a corner, a hand on a polygon point, the move cursor on a panel
    /// (or the crop area) and a cross where a new panel can be drawn
    /// </summary>
    private void UpdateHoverCursor(EditorViewModel viewModel, Rect rect, Point position, double tolerance, KeyModifiers modifiers)
    {
        Cursor = HoverCursor(viewModel, rect, position, tolerance, modifiers);
    }

    private Cursor? HoverCursor(EditorViewModel viewModel, Rect rect, Point position, double tolerance, KeyModifiers modifiers)
    {
        if (viewModel.PageImage is null)
        {
            return null;
        }

        var point = ToNormalized(rect, position);
        switch (viewModel.Tool)
        {
            case EditorTool.Polygon:
                return DrawCursor;

            case EditorTool.Crop:
                var crop = viewModel.CropRect ?? NormalizedRect.Full;
                int cropHandle = IndexOfHandle(rect, RectangleHandles(crop.X, crop.Y, crop.Width, crop.Height), position, tolerance);
                if (cropHandle >= 0)
                {
                    return CornerCursor(cropHandle);
                }

                return ToScreen(rect, crop).Contains(position) ? MoveCursor : DrawCursor;
        }

        var page = viewModel.CurrentPage;
        if (page is null)
        {
            return null;
        }

        int selected = viewModel.SelectedPanelIndex;
        if (selected >= 0 && selected < page.Panels.Count)
        {
            var panel = page.Panels[selected];
            int handle = IndexOfHandle(rect, Handles(panel), position, tolerance);
            if (handle >= 0)
            {
                return panel.IsPolygon ? VertexCursor : CornerCursor(handle);
            }
        }

        if (modifiers.HasFlag(KeyModifiers.Shift))
        {
            return DrawCursor;
        }

        foreach (var panel in page.Panels)
        {
            if (Contains(panel, point))
            {
                return MoveCursor;
            }
        }

        return rect.Contains(position) ? DrawCursor : null;
    }

    #endregion

    private static int IndexOfHandle(Rect rect, IReadOnlyList<PanelPoint> handles, Point position, double tolerance)
    {
        int best = -1;
        double bestDistance = tolerance;
        for (int i = 0; i < handles.Count; i++)
        {
            double distance = Distance(ToScreen(rect, handles[i]), position);
            if (distance <= bestDistance)
            {
                best = i;
                bestDistance = distance;
            }
        }

        return best;
    }

    private static bool Contains(EditorPanel panel, PanelPoint point)
    {
        if (!panel.IsPolygon)
        {
            return point.X >= panel.X && point.X <= panel.X + panel.Width && point.Y >= panel.Y && point.Y <= panel.Y + panel.Height;
        }

        // Even-odd rule
        var polygon = panel.Polygon!;
        bool inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            if ((polygon[i].Y > point.Y) != (polygon[j].Y > point.Y) &&
                point.X < (polygon[j].X - polygon[i].X) * (point.Y - polygon[i].Y) / (polygon[j].Y - polygon[i].Y) + polygon[i].X)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private static NormalizedRect FromCorners(PanelPoint a, PanelPoint b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    private static NormalizedRect MoveInside(NormalizedRect rect, double dx, double dy) =>
        rect with
        {
            X = Math.Clamp(rect.X + dx, 0, 1 - rect.Width),
            Y = Math.Clamp(rect.Y + dy, 0, 1 - rect.Height)
        };

    /// <summary>
    /// Moves a corner (0 top left, clockwise) of a rectangle, the opposite corner stays
    /// </summary>
    private static NormalizedRect DragCorner(NormalizedRect rect, int corner, PanelPoint point)
    {
        var opposite = corner switch
        {
            0 => new PanelPoint(rect.Right, rect.Bottom),
            1 => new PanelPoint(rect.X, rect.Bottom),
            2 => new PanelPoint(rect.X, rect.Y),
            _ => new PanelPoint(rect.Right, rect.Y)
        };
        return FromCorners(opposite, point);
    }

    #endregion
}
