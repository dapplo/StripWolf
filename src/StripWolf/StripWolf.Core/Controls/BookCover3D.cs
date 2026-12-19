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
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace StripWolf.Core.Controls;

/// <summary>
/// A cover drawn as a standing 3D book: the front cover, the block of pages on its right, the spine and the back cover. At rest it
/// is turned a little away, so the pages show. The user turns it by dragging it (mouse or finger) or turns it over with a click, a
/// tap, Enter or Space; when let go it settles on the front or the back, whichever is nearer. Each side is the bitmap drawn with
/// a perspective transform (a homography from the image to the projected face), so no 3D engine is involved.
/// </summary>
public class BookCover3D : Control
{
    /// <summary>The angle at rest, front facing: turned a little away so the pages on the right show</summary>
    private const double FrontRest = -22;

    /// <summary>The angle at rest, back facing: the pages then show on the left</summary>
    private const double BackRest = -158;

    /// <summary>A full drag across the book turns it this far</summary>
    private const double DegreesPerWidth = 180;

    /// <summary>A press that moves less than this (DIP) is a click or tap: it turns the book over</summary>
    private const double TapSlop = 6;

    private static readonly TimeSpan SettleDuration = TimeSpan.FromMilliseconds(450);
    private static readonly IBrush PageBrush = new SolidColorBrush(Color.FromRgb(0xFB, 0xFA, 0xF6));
    private static readonly IPen PageLinePen = new Pen(new SolidColorBrush(Color.FromRgb(0xDD, 0xD9, 0xCF)), 0.6);
    private static readonly IBrush CoverBoardBrush = new SolidColorBrush(Color.FromRgb(0x23, 0x26, 0x2D));

    public static readonly StyledProperty<Bitmap?> FrontProperty = AvaloniaProperty.Register<BookCover3D, Bitmap?>(nameof(Front));

    public static readonly StyledProperty<Bitmap?> BackProperty = AvaloniaProperty.Register<BookCover3D, Bitmap?>(nameof(Back));

    /// <summary>The book's thickness as a fraction of the cover's width (<see cref="Models.BookCoverPages.Depth"/>)</summary>
    public static readonly StyledProperty<double> DepthProperty = AvaloniaProperty.Register<BookCover3D, double>(nameof(Depth), 0.03);

    private double _angle = FrontRest;
    private Point? _pressPoint;
    private double _pressAngle;
    private bool _dragged;
    private double _settleFrom, _settleTo;
    private TimeSpan? _settleStart;
    private bool _settling;

    static BookCover3D()
    {
        AffectsRender<BookCover3D>(FrontProperty, BackProperty, DepthProperty);
        FocusableProperty.OverrideDefaultValue<BookCover3D>(true);
        FrontProperty.Changed.AddClassHandler<BookCover3D>((book, _) => book.ShowFront());
    }

    public Bitmap? Front { get => GetValue(FrontProperty); set => SetValue(FrontProperty, value); }

    public Bitmap? Back { get => GetValue(BackProperty); set => SetValue(BackProperty, value); }

    public double Depth { get => GetValue(DepthProperty); set => SetValue(DepthProperty, value); }

    /// <summary>True when the back cover faces the user (also while turning, past the half)</summary>
    public bool ShowsBack => Math.Cos(_angle * Math.PI / 180) < 0;

    /// <summary>A new book starts at its front, at rest</summary>
    private void ShowFront()
    {
        _settling = false;
        _pressPoint = null;
        _angle = FrontRest;
        InvalidateVisual();
    }

    /// <summary>Turns the book over: to the back when the front faces the user, else to the front</summary>
    public void TurnOver() => SettleTo(ShowsBack ? FrontRest : BackRest);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (Front is null)
        {
            return;
        }
        _settling = false;
        _pressPoint = e.GetPosition(this);
        _pressAngle = _angle;
        _dragged = false;
        e.Pointer.Capture(this);
        Focus();
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_pressPoint is not { } start)
        {
            return;
        }
        var dx = e.GetPosition(this).X - start.X;
        _dragged |= Math.Abs(dx) > TapSlop;
        if (_dragged)
        {
            _angle = _pressAngle + dx / Math.Max(1, Bounds.Width) * DegreesPerWidth;
            InvalidateVisual();
        }
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pressPoint is null)
        {
            return;
        }
        _pressPoint = null;
        e.Pointer.Capture(null);
        e.Handled = true;
        if (_dragged)
        {
            SettleTo(ShowsBack ? BackRest : FrontRest);
        }
        else
        {
            TurnOver();
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_pressPoint is not null)
        {
            _pressPoint = null;
            SettleTo(ShowsBack ? BackRest : FrontRest);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.Enter or Key.Space && Front is not null)
        {
            TurnOver();
            e.Handled = true;
        }
    }

    /// <summary>Turns to <paramref name="rest"/>, or to the same side a whole turn away, whichever is nearer, easing out</summary>
    private void SettleTo(double rest)
    {
        var target = rest + 360 * Math.Round((_angle - rest) / 360);
        if (Math.Abs(target - _angle) < 0.01)
        {
            _angle = target;
            InvalidateVisual();
            return;
        }
        _settleFrom = _angle;
        _settleTo = target;
        _settleStart = null;
        if (!_settling)
        {
            _settling = true;
            TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnAnimationFrame);
        }
    }

    private void OnAnimationFrame(TimeSpan time)
    {
        if (!_settling)
        {
            return;
        }
        _settleStart ??= time;
        var t = Math.Clamp((time - _settleStart.Value) / SettleDuration, 0, 1);
        var eased = 1 - Math.Pow(1 - t, 3);
        _angle = _settleFrom + (_settleTo - _settleFrom) * eased;
        InvalidateVisual();
        if (t < 1)
        {
            TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnAnimationFrame);
        }
        else
        {
            _settling = false;
        }
    }

    public override void Render(DrawingContext context)
    {
        if (Front is not { } front || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }
        var faces = BookGeometry.Faces(Bounds.Size, front.Size, Depth, _angle);
        foreach (var face in faces)
        {
            switch (face.Kind)
            {
                case BookFace.Front:
                    DrawImage(context, front, face);
                    break;
                case BookFace.Back when Back is { } back:
                    DrawImage(context, back, face, fill: CoverBoardBrush);
                    break;
                case BookFace.Back or BookFace.Spine:
                    Fill(context, CoverBoardBrush, face);
                    break;
                case BookFace.Pages:
                    DrawPages(context, face);
                    break;
            }
            // a side turned away from the light is darker
            var shade = (1 - face.Facing) * 0.45;
            if (shade > 0.01)
            {
                Fill(context, new SolidColorBrush(Colors.Black, shade), face);
            }
        }
    }

    /// <summary>Draws <paramref name="bitmap"/> over the face, fitted whole (a back cover of another shape gets the board around it)</summary>
    private static void DrawImage(DrawingContext context, Bitmap bitmap, ProjectedFace face, IBrush? fill = null)
    {
        if (fill is not null)
        {
            Fill(context, fill, face);
        }
        var size = bitmap.Size;
        var target = new Rect(0, 0, 1, 1);
        var faceAspect = face.Width / face.Height;
        var imageAspect = size.Width / size.Height;
        if (Math.Abs(faceAspect - imageAspect) > 0.01)
        {
            target = imageAspect > faceAspect
                ? new Rect(0, (1 - faceAspect / imageAspect) / 2, 1, faceAspect / imageAspect)
                : new Rect((1 - imageAspect / faceAspect) / 2, 0, imageAspect / faceAspect, 1);
        }
        // the image's pixels map to the unit square, the unit square to the face
        var toUnit = Matrix.CreateScale(target.Width / size.Width, target.Height / size.Height) * Matrix.CreateTranslation(target.X, target.Y);
        using (context.PushTransform(toUnit * face.Transform))
        {
            context.DrawImage(bitmap, new Rect(size), new Rect(size));
        }
    }

    private static void Fill(DrawingContext context, IBrush brush, ProjectedFace face)
    {
        using (context.PushTransform(face.Transform))
        {
            context.FillRectangle(brush, new Rect(0, 0, 1, 1));
        }
    }

    /// <summary>The page block: paper with a fine line per few pages along the book's depth</summary>
    private static void DrawPages(DrawingContext context, ProjectedFace face)
    {
        Fill(context, PageBrush, face);
        var lines = Math.Clamp((int)(face.Width / 2.5), 2, 40);
        for (var i = 1; i < lines; i++)
        {
            var u = (double)i / lines;
            context.DrawLine(PageLinePen, face.Project(u, 0), face.Project(u, 1));
        }
    }
}
