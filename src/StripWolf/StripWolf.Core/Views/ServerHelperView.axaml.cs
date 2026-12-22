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
using Avalonia.Threading;
using StripWolf.Core.ViewModels;

namespace StripWolf.Core.Views;

/// <summary>"Help a server" in the settings of the desktop app; its numbers are refreshed only while it is shown</summary>
public partial class ServerHelperView : UserControl
{
    private readonly DispatcherTimer _timer;
    private ServerHelperViewModel? _shown;

    public ServerHelperView()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            // the settings stay in the visual tree while another tab is shown
            if (IsEffectivelyVisible)
            {
                _shown?.Refresh();
            }
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Follow(DataContext as ServerHelperViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Follow(null);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (TopLevel.GetTopLevel(this) is not null)
        {
            Follow(DataContext as ServerHelperViewModel);
        }
    }

    private void Follow(ServerHelperViewModel? viewModel)
    {
        if (_shown == viewModel)
        {
            return;
        }
        _shown = viewModel;
        if (viewModel is null)
        {
            _timer.Stop();
            return;
        }
        viewModel.Show();
        _timer.Start();
    }
}
