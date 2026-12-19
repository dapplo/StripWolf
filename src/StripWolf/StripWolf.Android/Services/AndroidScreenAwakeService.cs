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


using Android.Views;
using StripWolf.Core.Services;

namespace StripWolf.Core.Android.Services;

/// <summary>
/// Android implementation of <see cref="IScreenAwakeService"/>: the window flag
/// <see cref="WindowManagerFlags.KeepScreenOn"/>. Android only honours it while the activity is visible, so switching
/// to another app or locking the device gives the screen back without any extra code, and no permission is needed.
/// </summary>
public class AndroidScreenAwakeService : IScreenAwakeService
{
    /// <inheritdoc />
    public void SetKeepScreenOn(bool keepScreenOn)
    {
        var activity = MainActivity.Current;
        if (activity?.Window is not { } window) return;

        activity.RunOnUiThread(() =>
        {
            if (keepScreenOn)
            {
                window.AddFlags(WindowManagerFlags.KeepScreenOn);
            }
            else
            {
                window.ClearFlags(WindowManagerFlags.KeepScreenOn);
            }
        });
    }
}
