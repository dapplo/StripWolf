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
    /// <summary>The turn at rest, front facing: a little, so a side of the book shows (<see cref="BookSides.ShowsLeftSide"/>)</summary>
    private const double RestTurn = 22;

    /// <summary>
    /// A drag turns the book this many degrees per pixel (DIP), whatever its size: as StripWolf Server's browser UI (app.js
    /// <c>dragDegreesPerPixel</c>), so a small book does not spin under a short drag
    /// </summary>
    private const double DegreesPerPixel = 0.6;

    /// <summary>A press that moves less than this (DIP) is a click or tap: it turns the book over</summary>
    private const double TapSlop = 6;

    private static readonly TimeSpan SettleDuration = TimeSpan.FromMilliseconds(450);
    private static readonly IBrush PageBrush = new SolidColorBrush(Color.FromRgb(0xFB, 0xFA, 0xF6));
    private static readonly IPen PageLinePen = new Pen(new SolidColorBrush(Color.FromRgb(0xDD, 0xD9, 0xCF)), 0.6);
    private static readonly IBrush CoverBoardBrush = new SolidColorBrush(Color.FromRgb(0x23, 0x26, 0x2D));

    /// <summary>The front, back and spine of the book; nothing is drawn without</summary>
    public static readonly StyledProperty<BookSides?> BookProperty = AvaloniaProperty.Register<BookCover3D, BookSides?>(nameof(Book));

    private double _angle = -RestTurn;
    private Point? _pressPoint;
    private double _pressAngle;
    private bool _dragged;
    private double _settleFrom, _settleTo;
    private TimeSpan? _settleStart;
    private bool _settling;

    static BookCover3D()
    {
        AffectsRender<BookCover3D>(BookProperty);
        FocusableProperty.OverrideDefaultValue<BookCover3D>(true);
        BookProperty.Changed.AddClassHandler<BookCover3D>((book, change) =>
        {
            // the same book at another size (full screen: the dialog's covers until the larger ones are read) keeps its turn
            var (oldBook, newBook) = change.GetOldAndNewValue<BookSides?>();
            if (oldBook is null || newBook is null || oldBook.ShowsLeftSide != newBook.ShowsLeftSide)
            {
                book.ShowFront();
            }
        });
    }

    public BookSides? Book { get => GetValue(BookProperty); set => SetValue(BookProperty, value); }

    /// <summary>The angle at rest with the front facing the user</summary>
    private double FrontRest => Book?.ShowsLeftSide == true ? RestTurn : -RestTurn;

    /// <summary>The angle at rest with the back facing the user: the same side of the book shows, now on the other edge</summary>
    private double BackRest => Book?.ShowsLeftSide == true ? 180 - RestTurn : RestTurn - 180;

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
        if (Book is null)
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
            _angle = _pressAngle + dx * DegreesPerPixel;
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
        // a drag leaves the book where it was turned to (as the browser's finger drag), a tap turns it over
        if (!_dragged)
        {
            TurnOver();
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        // the book stays where the drag left it
        _pressPoint = null;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.Enter or Key.Space && Book is not null)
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
        if (Book is not { } book || Bounds.Width <= 0 || Bounds.Height <= 0 || book.FrontSource.Width <= 0 || book.FrontSource.Height <= 0)
        {
            return;
        }
        foreach (var face in BookGeometry.Faces(Bounds.Size, book.FrontSource.Size, book.Depth, _angle, book.RightToLeft))
        {
            switch (face.Kind)
            {
                case BookFace.Front:
                    DrawPart(context, book.Front, book.FrontSource, face);
                    break;
                case BookFace.Back when book.Back is { } back:
                    DrawPart(context, back, book.BackSource, face, fill: CoverBoardBrush);
                    break;
                case BookFace.Spine when book.SpineSource is { } spine:
                    DrawPart(context, book.Front, spine, face, stretch: true);
                    break;
                case BookFace.Spine when book.SideColour is { } colour:
                    // no scanned spine: a plain side in the colour of the front cover's edge, so the book is not hollow
                    Fill(context, new SolidColorBrush(colour), face);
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

    /// <summary>
    /// Draws the <paramref name="source"/> part of <paramref name="bitmap"/> (pixels) over the face, fitted whole: a back cover of
    /// another shape gets the board around it. A scanned spine is stretched over the side instead (<paramref name="stretch"/>): the
    /// book's thickness is kept within limits, the spine is the side all the same.
    /// </summary>
    private static void DrawPart(DrawingContext context, Bitmap bitmap, Rect source, ProjectedFace face, IBrush? fill = null, bool stretch = false)
    {
        if (fill is not null)
        {
            Fill(context, fill, face);
        }
        if (source.Width <= 0 || source.Height <= 0)
        {
            return;
        }
        // the bitmap's pixels and the source in them are in physical pixels, Avalonia draws images in DIPs
        var scale = new Vector(bitmap.Size.Width / bitmap.PixelSize.Width, bitmap.Size.Height / bitmap.PixelSize.Height);
        var part = new Rect(source.X * scale.X, source.Y * scale.Y, source.Width * scale.X, source.Height * scale.Y);
        var target = new Rect(0, 0, 1, 1);
        var faceAspect = face.Width / face.Height;
        var imageAspect = part.Width / part.Height;
        if (!stretch && Math.Abs(faceAspect - imageAspect) > 0.01)
        {
            target = imageAspect > faceAspect
                ? new Rect(0, (1 - faceAspect / imageAspect) / 2, 1, faceAspect / imageAspect)
                : new Rect((1 - imageAspect / faceAspect) / 2, 0, imageAspect / faceAspect, 1);
        }
        // the part's own size maps to its place in the unit square, the unit square to the face
        var toUnit = Matrix.CreateScale(target.Width / part.Width, target.Height / part.Height) * Matrix.CreateTranslation(target.X, target.Y);
        using (context.PushTransform(toUnit * face.Transform))
        {
            context.DrawImage(bitmap, part, new Rect(part.Size));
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
