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

/// <summary>
/// The panels of one page as a person fixed them in the app (the quick fix while reading in guided mode). Kept in the app's database,
/// not in the comic file, so a fix never changes a file by itself (a downloaded comic stays the server's file); the reader uses a fix
/// before the comic's ACBF frames and before the detection. "Save into the file" writes them into the CBZ as ACBF, "Send to server"
/// gives them to the StripWolf Server the comic came from.
/// </summary>
public class PanelFix
{
    /// <summary>
    /// "{ComicId}|{PageIndex}", one row per fixed page
    /// </summary>
    [PrimaryKey]
    public string Key { get; set; } = string.Empty;

    [Indexed]
    public int ComicId { get; set; }

    /// <summary>
    /// 0-based page index in the app's page order
    /// </summary>
    public int PageIndex { get; set; }

    /// <summary>
    /// The page's entry name in the archive when the fix was made (to find the page again if the file changes)
    /// </summary>
    public string? PageName { get; set; }

    /// <summary>
    /// The panels in reading order, normalized to 0..1 of the page, in the compact text form of
    /// <see cref="StripWolf.Formats.Panels.PanelCodec"/> (the server stores them the same way); empty for a page without panels
    /// (a text page shown whole)
    /// </summary>
    public string Panels { get; set; } = string.Empty;

    public long ModifiedUtcTicks { get; set; }

    /// <summary>
    /// The fix is in the comic file (written as ACBF) since its last change
    /// </summary>
    public bool SavedInFile { get; set; }

    /// <summary>
    /// The fix was sent to the StripWolf Server the comic came from since its last change
    /// </summary>
    public bool SentToServer { get; set; }

    public static string CreateKey(int comicId, int pageIndex) => $"{comicId}|{pageIndex}";
}
