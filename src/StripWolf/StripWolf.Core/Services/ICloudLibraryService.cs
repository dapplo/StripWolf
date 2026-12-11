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

using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;

namespace StripWolf.Core.Services;

/// <summary>
/// A bookmarked folder which could be opened, together with the bookmark it was opened from
/// </summary>
public sealed record BookmarkedFolder(string Bookmark, IStorageFolder Folder);

/// <summary>
/// A comic file found in a folder, with its path relative to that folder ('/' separated)
/// </summary>
public sealed record ComicStorageFile(IStorageFile File, string RelativePath);

/// <summary>
/// Service interface for cross-platform, cloud-agnostic comic library import and folder access.
/// Handles folder picking, folder access token persistence (bookmarking), and streaming data.
/// </summary>
public interface ICloudLibraryService
{
    /// <summary>
    /// Prompts the user to select a folder, saves its security-scoped bookmark, and persists it in settings.
    /// </summary>
    /// <param name="storageProvider">The platform storage provider.</param>
    /// <returns>The selected folder with its bookmark (empty when it couldn't be bookmarked), or null if cancelled.</returns>
    Task<BookmarkedFolder?> SelectAndBookmarkFolderAsync(IStorageProvider storageProvider);

    /// <summary>
    /// Restores all active folders from the persisted bookmarks.
    /// Folders which are currently not accessible (offline, unplugged) are skipped, only bookmarks whose access
    /// was revoked are removed.
    /// </summary>
    /// <param name="storageProvider">The platform storage provider.</param>
    /// <returns>A list of successfully restored storage folders, with their bookmark.</returns>
    Task<List<BookmarkedFolder>> GetBookmarkedFoldersAsync(IStorageProvider storageProvider);

    /// <summary>
    /// Recursively enumerates all supported comic files within the specified folder.
    /// </summary>
    /// <param name="folder">The folder to scan.</param>
    /// <returns>An async enumerable of comic storage files.</returns>
    IAsyncEnumerable<IStorageFile> EnumerateComicFilesAsync(IStorageFolder folder);

    /// <summary>
    /// Recursively enumerates all supported comic files within the specified folder, with their relative path.
    /// </summary>
    /// <param name="folder">The folder to scan.</param>
    /// <returns>An async enumerable of comic storage files with their path relative to the folder.</returns>
    IAsyncEnumerable<ComicStorageFile> EnumerateComicFilesWithRelativePathAsync(IStorageFolder folder);

    /// <summary>
    /// Copies the contents of a storage file to a local destination directory using stream copying (OpenReadAsync).
    /// </summary>
    /// <param name="file">The source storage file.</param>
    /// <param name="targetDirectory">The local directory to copy the file to.</param>
    /// <returns>The absolute path of the local file copy, or null if copy fails.</returns>
    Task<string?> CopyToLocalDirectoryAsync(IStorageFile file, string targetDirectory);

    /// <summary>
    /// Removes a folder bookmark from persistence.
    /// </summary>
    /// <param name="bookmark">The bookmark token to remove.</param>
    Task RemoveBookmarkAsync(string bookmark);
}
