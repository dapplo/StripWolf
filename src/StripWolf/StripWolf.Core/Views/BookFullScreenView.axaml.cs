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
using StripWolf.Core.ViewModels;

namespace StripWolf.Core.Views;

/// <summary>The 3D book full screen (see the XAML); it takes the keyboard while it is open, so Escape closes it</summary>
public partial class BookFullScreenView : UserControl
{
    public BookFullScreenView()
    {
        InitializeComponent();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && IsVisible)
        {
            Focus();
        }
    }

    /// <summary>A press beside the book closes it (the book itself takes its own presses)</summary>
    private void OnBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        (DataContext as ComicBookCoverViewModel)?.CloseFullScreenCommand.Execute(null);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && DataContext is ComicBookCoverViewModel { IsFullScreen: true } cover)
        {
            cover.CloseFullScreenCommand.Execute(null);
            e.Handled = true;
        }
    }
}
