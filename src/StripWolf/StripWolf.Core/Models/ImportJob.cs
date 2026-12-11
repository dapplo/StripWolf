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

using SQLite;

namespace StripWolf.Core.Models;

public enum ImportJobState
{
    Queued = 0,
    Completed = 1,
    Failed = 2
}

/// <summary>
/// One file of a local import, stored so an import which was interrupted (app closed, killed by the OS) continues on
/// the next start, and so every file of an import stays visible with its state until the user clears the list.
/// </summary>
public class ImportJob
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    /// <summary>
    /// Shown in the import list
    /// </summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>
    /// A local file path, or (for a file from the system file picker) the storage URI of the file
    /// </summary>
    public string SourcePath { get; set; } = string.Empty;

    /// <summary>
    /// Bookmark of the source file (Android: persisted permission of the content URI), to open it again after a restart
    /// </summary>
    public string? FileBookmark { get; set; }

    /// <summary>
    /// The bookmarked folder the file comes from (as stored in the settings), with <see cref="RelativePath"/>
    /// </summary>
    public string? FolderBookmark { get; set; }

    /// <summary>
    /// Path of the file relative to <see cref="FolderBookmark"/>, '/' separated
    /// </summary>
    public string? RelativePath { get; set; }

    /// <summary>
    /// The copy in the app's comics directory, once the source was copied
    /// </summary>
    public string? LocalCopyPath { get; set; }

    /// <summary>
    /// The directory a local folder import started from, for the series name of files in sub directories
    /// </summary>
    public string? ImportRootDirectory { get; set; }

    public string? SeriesNameFallback { get; set; }

    /// <summary>
    /// Use <see cref="SeriesNameFallback"/> as is, also when it's empty (the user chose no series name)
    /// </summary>
    public bool SuppressAutomaticDirectoryFallback { get; set; }

    [Indexed]
    public ImportJobState State { get; set; }

    public string? ErrorMessage { get; set; }

    public int? ComicId { get; set; }

    public long CreatedUtcTicks { get; set; } = DateTime.UtcNow.Ticks;
}
