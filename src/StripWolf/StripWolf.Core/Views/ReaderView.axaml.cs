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

using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Core.Services;
using StripWolf.Core.ViewModels;

namespace StripWolf.Core.Views;

public partial class ReaderView : UserControl
{
    private ReaderViewModel? _subscribedViewModel;
    private readonly WheelPageTurner _wheelPageTurner = new();

    public ReaderView()
    {
        InitializeComponent();
        
        // Handle keyboard navigation globally for the reader
        KeyDown += OnKeyDown;
        
        // Handle scroll wheel globally for page navigation
        PointerWheelChanged += OnPointerWheelChanged;

        // Every tap, click, key or wheel step in the reader counts as reading: the screen stays on for the full time
        // again (see ReaderScreenAwake). Tunnel + handled events too, so controls which handle the input still count.
        AddHandler(PointerPressedEvent, OnReadingInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnReadingInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerWheelChangedEvent, OnReadingInput, RoutingStrategies.Tunnel, handledEventsToo: true);

        // Update decode dimensions when size changes
        this.SizeChanged += (s, e) => UpdateDecodeDimensions();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        // Unsubscribe from previous view model
        if (_subscribedViewModel is not null)
        {
            _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedViewModel.BookmarkNoteOpened -= OnBookmarkNoteOpened;
            _subscribedViewModel = null;
        }

        if (DataContext is ReaderViewModel vm)
        {
            _subscribedViewModel = vm;
            vm.PropertyChanged += OnViewModelPropertyChanged;
            vm.BookmarkNoteOpened += OnBookmarkNoteOpened;
        }
    }

    // After the layout: the box is not there before
    private void OnBookmarkNoteOpened(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (this.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(box => box.IsEffectivelyVisible) is { } note)
        {
            note.Focus();
            note.CaretIndex = note.Text?.Length ?? 0;
        }
    }, DispatcherPriority.Loaded);

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReaderViewModel.IsFullScreen) && sender is ReaderViewModel vm)
        {
            SetWindowFullScreen(vm.IsFullScreen);
        }
    }

    private void OnReadingInput(object? sender, RoutedEventArgs e)
    {
        (DataContext as ReaderViewModel)?.OnReadingActivity();
    }

    private void SetWindowFullScreen(bool fullScreen)
    {
        var fullScreenService = global::StripWolf.App.Services?.GetService<IFullScreenService>();
        fullScreenService?.SetFullScreen(fullScreen);
    }

    private void UpdateDecodeDimensions()
    {
        if (DataContext is not ReaderViewModel vm) return;

        // Get the scaling factor (DPI)
        var topLevel = TopLevel.GetTopLevel(this);
        var scaling = topLevel?.RenderScaling ?? 1.0;

        // Calculate needed pixels (physical pixels)
        // We add a 20% buffer to avoid blurriness during small zooms
        vm.DecodeWidth = (int)(Bounds.Width * scaling * 1.2);
        vm.DecodeHeight = (int)(Bounds.Height * scaling * 1.2);
    }

    private void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (DataContext is not ReaderViewModel vm) return;

        // Only handle wheel if not Ctrl (zoom)
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            if (e.Delta.Y == 0)
            {
                return;
            }

            e.Handled = true;
            var direction = _wheelPageTurner.Process(e.Delta.Y);
            if (direction > 0)
            {
                if (vm.IsGuidedMode) vm.GoToPreviousPanelCommand.Execute(null);
                else vm.GoToPreviousPageCommand.Execute(null);
            }
            else if (direction < 0)
            {
                if (vm.IsGuidedMode) vm.GoToNextPanelCommand.Execute(null);
                else vm.GoToNextPageCommand.Execute(null);
            }
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not ReaderViewModel vm)
        {
            return;
        }

        if (vm.IsFixingPanels)
        {
            // While editing the page the keys edit its panels, they don't turn pages
            switch (e.Key)
            {
                case Key.Escape:
                    vm.CancelPanelFixCommand.Execute(null);
                    break;
                case Key.Delete:
                case Key.Back:
                    vm.PanelFixDeleteCommand.Execute(null);
                    break;
                case Key.Enter:
                    vm.SavePanelFixCommand.Execute(null);
                    break;
            }

            e.Handled = true;
            return;
        }

        if (e.Source is TextBox)
        {
            // Writing the note of a bookmark
            if (e.Key == Key.Enter)
            {
                vm.SaveBookmarkNoteCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                vm.HandleBack();
                e.Handled = true;
            }
            return;
        }

        switch (e.Key)
        {
            case Key.B:
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) vm.ToggleBookmarkByKeyCommand.Execute(null);
                else vm.ToggleBookmarksPanelCommand.Execute(null);
                e.Handled = true;
                break;

            case Key.Escape when vm.IsBookmarksPanelVisible:
                vm.HandleBack();
                e.Handled = true;
                break;

            case Key.Left:
            case Key.PageUp:
                if (vm.IsRightToLeftNavigation) ExecuteForward(vm);
                else ExecuteBackward(vm);
                e.Handled = true;
                break;
                
            case Key.Right:
            case Key.PageDown:
            case Key.Space:
                if (vm.IsRightToLeftNavigation) ExecuteBackward(vm);
                else ExecuteForward(vm);
                e.Handled = true;
                break;
                
            case Key.Up when vm.IsContinuousMode:
            case Key.Down when vm.IsContinuousMode:
                ContinuousView.ScrollByStep(e.Key == Key.Down ? 1 : -1);
                e.Handled = true;
                break;

            case Key.Home:
                vm.GoToPageCommand.Execute(vm.ReadingStartPageIndex);
                e.Handled = true;
                break;
                
            case Key.End:
                vm.GoToPageCommand.Execute(vm.ReadingEndPageIndex);
                e.Handled = true;
                break;
                
            case Key.M:
                vm.CycleReadingModeCommand.Execute(null);
                e.Handled = true;
                break;
                
            case Key.I:
                vm.ToggleInfoPanelCommand.Execute(null);
                e.Handled = true;
                break;
                
            case Key.E:
                vm.StartPageEditCommand.Execute(null);
                e.Handled = true;
                break;

            case Key.F:
                vm.ToggleFullScreenCommand.Execute(null);
                e.Handled = true;
                break;

            case Key.Escape:
                if (vm.IsFullScreen) vm.ToggleFullScreenCommand.Execute(null);
                else vm.GoBackCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    private void ExecuteForward(ReaderViewModel vm)
    {
        if (vm.IsGuidedMode) vm.GoToNextPanelCommand.Execute(null);
        else if (vm.IsContinuousMode) ContinuousView.ScrollByScreen(1);
        else vm.GoToNextPageCommand.Execute(null);
    }

    private void ExecuteBackward(ReaderViewModel vm)
    {
        if (vm.IsGuidedMode) vm.GoToPreviousPanelCommand.Execute(null);
        else if (vm.IsContinuousMode) ContinuousView.ScrollByScreen(-1);
        else vm.GoToPreviousPageCommand.Execute(null);
    }
}
