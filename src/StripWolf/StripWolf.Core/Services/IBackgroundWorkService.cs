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
/// Keeps the app running while long work (an import of many files) is in progress, also when the user leaves the app.
/// On Android this is a foreground service with a progress notification: without it Android suspends or kills the
/// app in the background and the import stops halfway. Other platforms don't need it.
/// </summary>
public interface IBackgroundWorkService
{
    /// <summary>
    /// Starts (or updates) the background work, shows the progress where the platform has a place for it
    /// </summary>
    /// <param name="title">e.g. "Importing comics"</param>
    /// <param name="text">e.g. the current file</param>
    /// <param name="done">Finished items</param>
    /// <param name="total">All items</param>
    void Update(string title, string text, int done, int total);

    /// <summary>
    /// The work is finished, the app may be suspended again
    /// </summary>
    void Stop();
}

/// <summary>
/// Desktop and iOS: nothing to do (iOS gets no background time for this, the import continues on the next start)
/// </summary>
public sealed class DefaultBackgroundWorkService : IBackgroundWorkService
{
    public void Update(string title, string text, int done, int total)
    {
    }

    public void Stop()
    {
    }
}
