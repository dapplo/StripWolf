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


namespace StripWolf.Core.Services;

/// <summary>
/// Keeps the device's screen from turning off (dimming, locking) by its own screen timeout.
/// Implemented per platform; the device's global timeout setting is never changed.
/// </summary>
public interface IScreenAwakeService
{
    /// <summary>
    /// Keeps the screen on (<c>true</c>), or gives the screen back to the device's own screen timeout (<c>false</c>).
    /// Calling it again with the same value changes nothing. It can be called from any thread.
    /// </summary>
    void SetKeepScreenOn(bool keepScreenOn);
}

/// <summary>
/// Used where a platform can't keep the screen on: the device's screen timeout simply applies.
/// </summary>
public sealed class UnsupportedScreenAwakeService : IScreenAwakeService
{
    /// <inheritdoc />
    public void SetKeepScreenOn(bool keepScreenOn)
    {
    }
}
