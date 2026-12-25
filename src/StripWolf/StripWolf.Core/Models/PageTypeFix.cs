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
/// The type of one page as a person set it in the app while reading (an advertisement, a scanner's page, a back cover). Kept like
/// <see cref="PanelFix"/>: in the app's database, used by the reader before the type in the comic's ComicInfo.xml, written into the
/// file and sent to the StripWolf Server on request.
/// </summary>
public class PageTypeFix
{
    /// <summary>
    /// "{ComicId}|{PageIndex}", one row per page (<see cref="PanelFix.CreateKey"/>)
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
    /// The page's entry name in the archive when the type was set (to find the page again if the file changes)
    /// </summary>
    public string? PageName { get; set; }

    /// <summary>
    /// The ComicInfo page type (the name of a <see cref="ComicPageType"/>), empty for a page that has none
    /// </summary>
    public string Type { get; set; } = string.Empty;

    public long ModifiedUtcTicks { get; set; }

    /// <summary>
    /// The type is in the comic file (its ComicInfo.xml) since its last change
    /// </summary>
    public bool SavedInFile { get; set; }

    /// <summary>
    /// The type was sent to the StripWolf Server the comic came from since its last change
    /// </summary>
    public bool SentToServer { get; set; }

    /// <summary>
    /// <see cref="Type"/> as a value, null for none
    /// </summary>
    [Ignore]
    public ComicPageType? PageType => Enum.TryParse<ComicPageType>(Type, out var type) ? type : null;
}
