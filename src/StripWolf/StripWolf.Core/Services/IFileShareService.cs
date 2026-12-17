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
/// Hands a comic file to the share sheet of the operating system (Android, iOS), so the user can send it to another app,
/// a chat, a cloud drive or a nearby device. Desktops have no share sheet: there the share dialog offers "Show in folder".
/// </summary>
public interface IFileShareService
{
    /// <summary>
    /// True where the operating system has a share sheet
    /// </summary>
    bool IsSupported { get; }

    /// <summary>
    /// Opens the share sheet for the file; it returns once the sheet is shown, not when the user has picked a target
    /// </summary>
    /// <param name="filePath">The comic file on the device</param>
    /// <param name="mimeType">Its media type, see <see cref="ComicMediaTypes"/></param>
    /// <param name="title">Title of the share sheet, e.g. the comic's title</param>
    Task ShareFileAsync(string filePath, string mimeType, string title);
}

/// <summary>
/// Platforms without a share sheet (the desktops)
/// </summary>
public sealed class UnsupportedFileShareService : IFileShareService
{
    /// <inheritdoc />
    public bool IsSupported => false;

    /// <inheritdoc />
    public Task ShareFileAsync(string filePath, string mimeType, string title) =>
        throw new PlatformNotSupportedException("This platform has no share sheet");
}
