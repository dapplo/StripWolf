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
using System.Diagnostics.CodeAnalysis;

namespace StripWolf.Core.Models;

/// <summary>
/// The reader's own bookmark on a page of a comic, kept on this device. For a comic of a StripWolf Server it is synced with the
/// bookmarks of the server's user (<see cref="Services.PageBookmarkService"/>); without a server it simply stays here.
/// </summary>
[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicFields)]
public class PageBookmark
{
    /// <summary>
    /// Comic and page, see <see cref="CreateKey"/>: a page has one bookmark
    /// </summary>
    [PrimaryKey]
    public string Key { get; set; } = string.Empty;

    [Indexed]
    public int ComicId { get; set; }

    /// <summary>
    /// 0-based page index in the comic
    /// </summary>
    public int PageIndex { get; set; }

    /// <summary>
    /// What the reader wrote about the page, empty for nothing
    /// </summary>
    public string Note { get; set; } = string.Empty;

    /// <summary>
    /// The last change: on a server the newest change of a page wins
    /// </summary>
    public long ModifiedUtcTicks { get; set; }

    /// <summary>
    /// Removed, but the server doesn't know yet
    /// </summary>
    public bool Deleted { get; set; }

    public PageBookmarkState State { get; set; }

    /// <summary>
    /// Only for a change which was not sent before its comic was removed from the library: the server and the book it is for
    /// </summary>
    public int? ServerId { get; set; }

    /// <inheritdoc cref="ServerId"/>
    public string? BookId { get; set; }

    public static string CreateKey(int comicId, int pageIndex) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{comicId}:{pageIndex}");
}

/// <summary>
/// What a server knows about a <see cref="PageBookmark"/>
/// </summary>
public enum PageBookmarkState
{
    /// <summary>
    /// Changed here, not sent. Also every bookmark of a comic without a server: it is sent if the comic ever gets one.
    /// </summary>
    Pending = 0,

    /// <summary>
    /// The same as on the server
    /// </summary>
    Synced = 1,

    /// <summary>
    /// The server doesn't take it (its book has no such page): it stays on this device
    /// </summary>
    Refused = 2
}
