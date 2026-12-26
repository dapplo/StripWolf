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
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using StripWolf.Core.Reading;
using StripWolf.Core.ViewModels;

namespace StripWolf.Core.Views;

/// <summary>
/// Continuous scrolling: all pages below each other. Only the pages near the screen are decoded and kept.
/// </summary>
public partial class ContinuousReadingView : UserControl
{
    /// <summary>A window that is wider than high shows the column about as wide as the window is high; a phone held sideways uses all of it</summary>
    private const double MinWideColumn = 800;

    /// <summary>The part of the screen a page key or a tap at the side scrolls</summary>
    private const double ScreenStep = 0.9;

    /// <summary>The part of the screen an arrow key scrolls</summary>
    private const double SmallStep = 0.15;

    /// <summary>How far to pull at the end of the comic to get what comes next</summary>
    private const double PullAtEnd = 80;

    private static readonly TimeSpan ScrollDuration = TimeSpan.FromMilliseconds(200);

    private sealed record LoadedPage(Bitmap Bitmap, int PixelWidth);

    private readonly Dictionary<int, LoadedPage> _loaded = [];
    private readonly Dictionary<int, CancellationTokenSource> _loading = [];
    private readonly HashSet<int> _failed = [];
    private readonly WheelPageTurner _wheelPageTurner = new();
    private readonly Dictionary<int, (Point Position, IPointer Pointer)> _touches = [];
    private readonly DispatcherTimer _sharpenTimer;
    private ReaderViewModel? _viewModel;
    private ContinuousLayout? _layout;
    private Size _viewport;

    /// <summary>The page to scroll to once the view has a size</summary>
    private int? _pendingPage;

    /// <summary>The offset the view chose itself: the current page only follows once the reader scrolls away from it</summary>
    private double _ownOffset = double.NaN;

    /// <summary>The pages have their new places, but the offset is still that of the old ones: it says nothing about the page being read</summary>
    private bool _isLayingOut;

    /// <summary>The number of the scroll animation running; a new one or the reader's own scrolling ends it</summary>
    private int _animation;

    private double _pinchDistance;
    private double _pinchZoom = 1;
    private bool _wasPinching;
    private double _pulledAtEnd;

    public ContinuousReadingView()
    {
        InitializeComponent();
        // A page decoded for another width stays until the zoom or the window has come to rest
        _sharpenTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _sharpenTimer.Tick += (_, _) =>
        {
            _sharpenTimer.Stop();
            UpdatePages(sharpen: true);
        };

        Scroller.ScrollChanged += (_, _) => OnScrolled();
        Scroller.PropertyChanged += (_, e) =>
        {
            if (e.Property == ScrollViewer.ViewportProperty)
            {
                OnViewportChanged();
            }
        };
        Scroller.Tapped += OnTapped;
        Scroller.AddHandler(PointerWheelChangedEvent, OnPointerWheelChanged, RoutingStrategies.Tunnel);
        Scroller.AddHandler(PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        Scroller.AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        Scroller.AddHandler(PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        Scroller.PointerCaptureLost += (_, e) => EndTouch(e.Pointer);
        Scroller.AddHandler(ScrollGestureEvent, OnScrollGesture, RoutingStrategies.Bubble, handledEventsToo: true);
        Scroller.AddHandler(ScrollGestureEndedEvent, (_, _) => _pulledAtEnd = 0, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
        {
            _viewModel.ContinuousLayoutChanged -= OnLayoutChanged;
            _viewModel.ContinuousPageRequested -= OnPageRequested;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as ReaderViewModel;
        if (_viewModel is not null)
        {
            _viewModel.ContinuousLayoutChanged += OnLayoutChanged;
            _viewModel.ContinuousPageRequested += OnPageRequested;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        LayOutPages();
    }

    private double Offset => Scroller.Offset.Y;

    private bool IsAtEnd => _layout is null || Offset + _viewport.Height >= _layout.Height - 1;

    /// <summary>Scrolls by (almost) a screen, at the end of the comic it asks what to read next</summary>
    /// <param name="direction">1 towards the end, -1 towards the start</param>
    public void ScrollByScreen(int direction) => ScrollBy(direction * ScreenStep * _viewport.Height);

    /// <summary>Scrolls a little</summary>
    /// <param name="direction">1 towards the end, -1 towards the start</param>
    public void ScrollByStep(int direction) => ScrollBy(direction * SmallStep * _viewport.Height);

    private void ScrollBy(double distance)
    {
        if (_viewModel is null || _layout is not { IsEmpty: false } layout)
        {
            return;
        }

        if (distance > 0 && IsAtEnd)
        {
            _viewModel.GoToNextPageCommand.Execute(null);
            return;
        }

        var from = Offset;
        var to = Math.Clamp(from + distance, 0, Math.Max(0, layout.Height - _viewport.Height));
        var animation = ++_animation;
        TimeSpan? start = null;
        void Step(TimeSpan time)
        {
            if (animation != _animation)
            {
                return;
            }

            start ??= time;
            var progress = Math.Min(1, (time - start.Value) / ScrollDuration);
            // Fast at first, then slowing down
            Scroller.Offset = Scroller.Offset.WithY(from + (to - from) * (1 - Math.Pow(1 - progress, 3)));
            if (progress < 1)
            {
                TopLevel.GetTopLevel(this)?.RequestAnimationFrame(Step);
            }
        }

        if (TopLevel.GetTopLevel(this) is { } topLevel)
        {
            topLevel.RequestAnimationFrame(Step);
        }
    }

    #region Layout

    private void OnLayoutChanged(object? sender, EventArgs e) => LayOutPages();

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReaderViewModel.ZoomLevel))
        {
            // Zooming stays on what is in the middle of the screen
            LayOutPages(_viewport.Height / 2);
        }
    }

    private void OnViewportChanged()
    {
        if (_viewport == Scroller.Viewport)
        {
            return;
        }

        _viewport = Scroller.Viewport;
        LayOutPages();
        if (_pendingPage is { } page && _viewport is { Width: > 0, Height: > 0 })
        {
            ScrollToPage(page);
        }
    }

    private double GetColumnWidth()
    {
        var width = Math.Min(_viewport.Width, Math.Max(_viewport.Height, MinWideColumn));
        return width * (_viewModel?.ZoomLevel ?? 1);
    }

    /// <summary>Lays the pages out for the current sizes, the spot being read stays where it is</summary>
    /// <param name="anchor">The height on the screen that stays, from its top</param>
    private void LayOutPages(double anchor = 0)
    {
        var pages = _viewModel?.GetContinuousPages() ?? [];
        if (pages.Count == 0)
        {
            Clear();
            return;
        }

        if (_viewport.Width <= 0 || _viewport.Height <= 0)
        {
            return;
        }

        var layout = new ContinuousLayout(pages, _viewModel!.GetPageSize, GetColumnWidth());
        var offset = _layout is null || Offset <= 1 ? 0 : _layout.Translate(Offset + anchor, layout) - anchor;
        var overflow = Scroller.Extent.Width - _viewport.Width;
        var side = overflow > 1 ? Scroller.Offset.X / overflow : 0.5;
        _layout = layout;
        ShowPages();
        // The new height must be known before scrolling there, the offset is cut to the old one otherwise
        _isLayingOut = true;
        Scroller.UpdateLayout();
        SetOwnOffset(offset, Math.Max(0, layout.Width - _viewport.Width) * side);
        _isLayingOut = false;
        UpdatePages();
        _sharpenTimer.Stop();
        _sharpenTimer.Start();
    }

    private void SetOwnOffset(double y, double x)
    {
        _animation++;
        _ownOffset = Math.Clamp(y, 0, Math.Max(0, _layout!.Height - _viewport.Height));
        Scroller.Offset = new Vector(x, _ownOffset);
    }

    private void OnPageRequested(object? sender, int page)
    {
        _pendingPage = page;
        LayOutPages();
        ScrollToPage(page);
    }

    private void ScrollToPage(int page)
    {
        if (_layout is null)
        {
            // Comes back when the view has a size
            return;
        }

        _pendingPage = null;
        // A skipped page is not in the column: the start then, page turning left it out as well
        if (_layout.Find(page) is { } place)
        {
            SetOwnOffset(place.Top, Scroller.Offset.X);
            UpdatePages();
        }
    }

    private void OnScrolled()
    {
        if (_isLayingOut || _viewModel is null || _layout is not { IsEmpty: false } layout || _viewport.Height <= 0)
        {
            return;
        }

        if (double.IsNaN(_ownOffset) || Math.Abs(Offset - _ownOffset) > 1)
        {
            _ownOffset = double.NaN;
            _viewModel.SetPageFromScrolling(layout.PageInView(Offset, _viewport.Height));
        }

        UpdatePages();
    }

    #endregion

    #region Page bitmaps

    /// <summary>Loads the pages on the screen and near it, and drops the others</summary>
    /// <param name="sharpen">Also loads pages again that were decoded for a smaller width</param>
    private void UpdatePages(bool sharpen = false)
    {
        if (_viewModel is null || _layout is null)
        {
            return;
        }

        var (top, screen) = (Offset, _viewport.Height);
        var keep = _layout.PagesBetween(top - 1.5 * screen, top + 2.5 * screen).ToHashSet();
        var isChanged = false;
        foreach (var page in _loaded.Keys.Where(page => !keep.Contains(page)).ToList())
        {
            _loaded[page].Bitmap.Dispose();
            _loaded.Remove(page);
            isChanged = true;
        }

        foreach (var page in _loading.Keys.Where(page => !keep.Contains(page)).ToList())
        {
            _loading[page].Cancel();
            _loading.Remove(page);
        }

        if (isChanged)
        {
            ShowPages();
        }

        // First what is on the screen, then what comes next, then what was before
        var pixelWidth = (int)Math.Round(_layout.Width * (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1));
        var wanted = _layout.PagesBetween(top, top + screen)
            .Concat(_layout.PagesBetween(top + screen, top + 2 * screen))
            .Concat(_layout.PagesBetween(top - screen, top))
            .Distinct().ToList();
        foreach (var page in wanted)
        {
            if (!_loading.ContainsKey(page) && !_failed.Contains(page) &&
                (!_loaded.TryGetValue(page, out var loaded) || (sharpen && IsTooSmall(page, loaded, pixelWidth))))
            {
                _ = LoadPageAsync(page, pixelWidth);
            }
        }
    }

    /// <summary>The page is shown larger than it was decoded for, and the file has more detail</summary>
    private bool IsTooSmall(int page, LoadedPage loaded, int pixelWidth) =>
        pixelWidth > loaded.PixelWidth * 1.05 && _viewModel!.GetPageSize(page)?.Width > loaded.Bitmap.PixelSize.Width;

    private async Task LoadPageAsync(int page, int pixelWidth)
    {
        var cancellation = new CancellationTokenSource();
        _loading[page] = cancellation;
        var bitmap = await _viewModel!.LoadContinuousPageAsync(page, pixelWidth, cancellation.Token);
        if (cancellation.IsCancellationRequested)
        {
            bitmap?.Dispose();
            return;
        }

        _loading.Remove(page);
        if (bitmap is null)
        {
            _failed.Add(page);
            return;
        }

        if (_loaded.Remove(page, out var previous))
        {
            previous.Bitmap.Dispose();
        }

        _loaded[page] = new LoadedPage(bitmap, pixelWidth);
        ShowPages();
    }

    private void ShowPages() => Column.Show(_layout, _loaded.Select(page => KeyValuePair.Create(page.Key, page.Value.Bitmap)));

    private void Clear()
    {
        _sharpenTimer.Stop();
        _animation++;
        _pendingPage = null;
        _layout = null;
        foreach (var loading in _loading.Values)
        {
            loading.Cancel();
        }

        _loading.Clear();
        _failed.Clear();
        Column.Show(null, []);
        foreach (var page in _loaded.Values)
        {
            page.Bitmap.Dispose();
        }

        _loaded.Clear();
        _ownOffset = 0;
        Scroller.Offset = default;
    }

    #endregion

    #region Input

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        if (_viewModel is null || _wasPinching)
        {
            return;
        }

        // As in the normal mode: the sides turn (here: scroll by a screen), the middle shows the controls
        var x = e.GetPosition(Scroller).X / Math.Max(1, Scroller.Bounds.Width);
        if (x is >= 0.25 and <= 0.75)
        {
            _viewModel.ToggleControlsCommand.Execute(null);
        }
        else
        {
            ScrollByScreen(x > 0.75 != _viewModel.IsRightToLeftNavigation ? 1 : -1);
        }
    }

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_viewModel is null || e.Delta.Y == 0)
        {
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            _viewModel.AdjustZoom(e.Delta.Y);
            return;
        }

        _animation++;
        if (e.Delta.Y < 0 && IsAtEnd)
        {
            e.Handled = true;
            if (_wheelPageTurner.Process(e.Delta.Y) < 0)
            {
                _viewModel.GoToNextPageCommand.Execute(null);
            }
        }
        else if (e.Delta.Y > 0 && Offset <= 0)
        {
            e.Handled = true;
        }
    }

    /// <summary>Pulling the column further at its end asks what to read next</summary>
    private void OnScrollGesture(object? sender, ScrollGestureEventArgs e)
    {
        _animation++;
        if (e.Delta.Y <= 0 || !IsAtEnd)
        {
            _pulledAtEnd = 0;
            return;
        }

        var before = _pulledAtEnd;
        _pulledAtEnd += e.Delta.Y;
        if (before < PullAtEnd && _pulledAtEnd >= PullAtEnd)
        {
            _viewModel?.GoToNextPageCommand.Execute(null);
        }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _animation++;
        if (e.Pointer.IsPrimary)
        {
            // The first finger: whatever is left of an earlier gesture is over (its release isn't always seen)
            _touches.Clear();
            _wasPinching = false;
        }

        if (e.Pointer.Type != PointerType.Touch || _viewModel is null)
        {
            return;
        }

        _touches[e.Pointer.Id] = (e.GetPosition(Scroller), e.Pointer);
        if (_touches.Count == 2)
        {
            // Two fingers zoom, the ScrollViewer must not scroll with them
            e.Handled = true;
            _wasPinching = true;
            _pinchDistance = GetTouchDistance();
            _pinchZoom = _viewModel.ZoomLevel;
            foreach (var touch in _touches.Values.ToArray())
            {
                touch.Pointer.Capture(Scroller);
            }
        }
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_viewModel is null || !_touches.ContainsKey(e.Pointer.Id))
        {
            return;
        }

        _touches[e.Pointer.Id] = (e.GetPosition(Scroller), e.Pointer);
        if (_touches.Count == 2)
        {
            e.Handled = true;
            if (_pinchDistance > 10)
            {
                _viewModel.ZoomLevel = Math.Clamp(_pinchZoom * GetTouchDistance() / _pinchDistance, 1, 5);
            }
        }
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e) => EndTouch(e.Pointer);

    private void EndTouch(IPointer pointer) => _touches.Remove(pointer.Id);

    private double GetTouchDistance()
    {
        var points = _touches.Values.Take(2).Select(touch => touch.Position).ToArray();
        return points.Length < 2 ? 0 : Point.Distance(points[0], points[1]);
    }

    #endregion
}
