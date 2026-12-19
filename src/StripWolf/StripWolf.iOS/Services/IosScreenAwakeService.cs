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


using UIKit;
using StripWolf.Core.Services;

namespace StripWolf.Core.iOS.Services;

/// <summary>
/// iOS implementation of <see cref="IScreenAwakeService"/>: <see cref="UIApplication.IdleTimerDisabled"/>.
/// iOS only honours it while the app is in front, so switching to another app gives the screen back by itself.
/// </summary>
public class IosScreenAwakeService : IScreenAwakeService
{
    /// <inheritdoc />
    public void SetKeepScreenOn(bool keepScreenOn)
    {
        // UIKit may only be used on the main thread, the reader's timer calls from a pool thread
        var application = UIApplication.SharedApplication;
        application.BeginInvokeOnMainThread(() => application.IdleTimerDisabled = keepScreenOn);
    }
}
